import { useEffect, useState } from 'react';
import { ArrowRight, ArrowsClockwise, FolderOpen, HardDrive, MagnifyingGlass, Scan, StopCircle, CheckCircle, ArrowSquareOut } from '@phosphor-icons/react';
import { bridge } from '../lib/bridge';
import type { AnalysisReport, DriveScanSummary, DriveSummary, ScanProgressEvent } from '../types/ipc';
import { formatBytes, formatDuration, formatNumber, scanLabel, relativePath } from '../utils/format';
import { AnimatedBytes, AnimatedNumber } from './AnimatedCounter';
import { SpaceMap, Dial } from './SpaceMap';
import { Ring, AgeChart, Meter } from './Charts';

interface DriveOverviewProps {
  drives: DriveSummary[];
  isElevated: boolean;
  isScanning: boolean;
  scanProgress: ScanProgressEvent | null;
  lastScan: DriveScanSummary | null;
  report: AnalysisReport | null;
  onStartScan: (path: string, preferMft: boolean, refresh?: boolean) => void;
  saveScans: boolean;
  toggleSaving: (enabled: boolean) => void;
  showSnapshots: () => void;
  onCancelScan: () => void;
  onOpenExplorer: (type?: string) => void;
  onReview: () => void;
  isAnalyzing: boolean;
}

export function DriveOverview(p: DriveOverviewProps) {
  const [path, setPath] = useState('');
  const [selected, setSelected] = useState('');
  const [preferMft, setPreferMft] = useState(true);
  const [choosing, setChoosing] = useState(false);
  const [error, setError] = useState('');
  const drive = p.drives.find(d => d.rootPath === selected) ?? p.drives[0];
  const scan = p.lastScan;
  useEffect(() => {
    if (scan?.scanId) setChoosing(false);
  }, [scan?.scanId]);
  const progress = p.scanProgress;
  const [checking, setChecking] = useState(-1);
  const [results, setResults] = useState<Record<number, string>>({});
  useEffect(() => {
    setResults({});
    return () => { void bridge.cancelCompare().catch(() => {}); };
  }, [scan?.scanId]);
  const compare = async (i: number) => {
    if (!scan) return;
    setChecking(i);
    try {
      const same = await bridge.compareCopies(scan.scanId, i);
      setResults(r => ({ ...r, [i]: same ? 'Contents match byte for byte. Keep at least one copy.' : 'The contents differ.' }));
    } catch (e) {
      setResults(r => ({ ...r, [i]: e instanceof Error ? e.message : 'Could not compare this pair.' }));
    } finally { setChecking(-1); }
  };
  const busy = p.isScanning || p.isAnalyzing || checking >= 0;
  const pick = async () => {
    try {
      setError('');
      const choice = await bridge.chooseFolder();
      if (choice) setPath(choice);
    } catch (e) { setError(String(e)); }
  };

  if (p.isScanning && progress) {
    const known = progress.totalEstimatedRecords > 0;
    return <section className="page center-page">
      <div className="panel scan-panel appear">
        <div className="scan-icon"><Scan size={36}/></div>
        <span className="eyebrow">{progress.engine}</span>
        <h1>{progress.isComplete ? 'Preparing scan results' : 'Scanning your storage'}</h1>
        <p className="truncate">{progress.driveRoot}</p>
        <div className="flex items-center justify-between my-5">
          <b><AnimatedNumber value={progress.recordsProcessed} /> entries</b>
          <span>{known ? `${Math.round(progress.percentComplete)}%` : <AnimatedBytes bytes={progress.bytesDiscovered} />}</span>
        </div>
        {known ? <Meter ratio={progress.percentComplete / 100} /> : <div className="meter cs-skeleton" />}
        <div className="row mt-6"><p>{formatNumber(progress.recordsPerSecond)} entries/s · {formatDuration(progress.elapsedMs)}</p>
          <button className="action" onClick={p.onCancelScan}><StopCircle /> Stop scan</button></div>
      </div>
    </section>;
  }

  if (scan && !choosing) return <section className="page appear">
    <div className="row page-head">
      <div className="min-w-0"><h1>Storage map</h1><p className="truncate" title={scan.rootPath}>{scanLabel(scan.rootPath)} &nbsp; · &nbsp; {scan.engineUsed} &nbsp; · &nbsp; {formatDuration(scan.elapsedMs)}</p></div>
      <div className="actions"><button className="action refresh-scan" disabled={busy} onClick={() => p.onStartScan(scan.rootPath, scan.engineUsed === 'NTFS MFT', true)}><ArrowsClockwise/> Refresh</button>
        <button className="action primary" disabled={busy} onClick={() => setChoosing(true)}><Scan/> New scan</button></div>
    </div>
    <div className="summary-strip">
      <div><span>Scanned size</span><strong>{formatBytes(scan.totalAllocatedBytes, 1)}</strong></div>
      <div><span>Files</span><strong>{formatNumber(scan.totalFiles)}</strong></div>
      <div><span>Folders</span><strong>{formatNumber(scan.totalDirectories)}</strong></div>
      <div><span>Cleanup estimate</span><strong className="mint">{p.isAnalyzing ? 'Checking…' : p.report ? formatBytes(p.report.totalReclaimableBytes, 1) : '—'}</strong></div>
      <button className="action primary" onClick={p.onReview}>Review cleanup <ArrowRight/></button>
    </div>
    <div className="row index-bar">
      <div><b>{scan.refreshMode}</b>
        {scan.foldersReused > 0 && <span> · {formatNumber(scan.foldersRead)} folders read · {formatNumber(scan.foldersReused)} reused</span>}
        {scan.saved && <span> · Saved in {formatDuration(scan.saveMs)}</span>}
        <p>{scan.tracking ? 'Refresh checks changed folders. Run a full scan to recheck every file.' : 'Refresh reads this location in full.'}</p>
      </div>
      <div className="actions">
        {scan.tracking && <button disabled={busy} className="text-link full-reread" onClick={() => p.onStartScan(scan.rootPath, false)}>Full scan</button>}
        <button className="action open-snapshots" onClick={p.showSnapshots}>Saved scans</button>
      </div>
    </div>
    {scan.storageWarning && <p role="alert">{scan.storageWarning}</p>}
    <SpaceMap key={scan.scanId} scan={scan}/>
    <div className="chart-grid">
      <article className="panel">
        <div className="row"><h2>Space by file type</h2><button className="text-link" onClick={() => p.onOpenExplorer()}>Explore <ArrowRight /></button></div>
        <Ring groups={scan.fileTypes} label="Scanned" value={formatBytes(scan.totalAllocatedBytes, 1)} onPick={p.onOpenExplorer} />
      </article>
      <article className="panel">
        <h2>Last modified</h2>
        <AgeChart groups={scan.ageBands}/>
      </article>
    </div>
    <article className="panel">
      <div className="row"><h2>Worth a closer look</h2><span className="muted">Review only · excluded from estimates</span></div>
      {scan.insights.length ? scan.insights.map((x, i) =>
        <details className="signal" key={i} open={i === 0}>
          <summary>{x.title}<b>{formatBytes(x.bytes, 1)}</b></summary>
          <div className="row">
            <p role="status">{results[i] || x.detail}</p>
            {x.canCompare && (checking === i
              ? <button className="text-link shrink-0" onClick={() => void bridge.cancelCompare()}>Stop comparison</button>
              : <button className="text-link shrink-0" disabled={checking >= 0} title="Read both local files to compare their contents"
                  onClick={() => void compare(i)}>Compare contents</button>)}
          </div>
          {x.items.map(item => <button className="file-link" key={item.nodeId} title={item.fullPath}
            onClick={() => bridge.executeRemediation('OpenFolder', item.fullPath).then(r => setError(r.ok ? '' : r.message)).catch(e => setError(String(e)))}>
            <span className="truncate">{relativePath(scan.rootPath, item.fullPath)}</span><ArrowSquareOut /></button>)}
        </details>) : <p className="mt-3">No large copy matches, old archives or stalled downloads stood out in this scan.</p>}
      {error && <p role="alert">{error}</p>}
    </article>
    <p className="footnote">{formatNumber(scan.skippedReparsePoints)} links skipped · {formatNumber(scan.accessDeniedCount)} inaccessible folders · Sizes are estimates. File age reflects writes, not usage.</p>
  </section>;

  return <section className="page appear">
    <div className="row page-head">
      <div><h1>Storage overview</h1><p>Choose a drive or focus on one folder.</p></div>
      {scan && <button className="action" onClick={() => setChoosing(false)}>Back to overview</button>}
    </div>
    <div className="row index-bar">
      <div><label className="actions"><input className="save-scans" type="checkbox" checked={p.saveScans} onChange={e => p.toggleSaving(e.target.checked)} />Save snapshots on this PC</label>
        <p>See how storage changes over time and find files from your last saved scan.</p></div>
      <button className="action" onClick={p.showSnapshots}>Saved scans</button>
    </div>
    <article className="panel capacity">
      <div className="row mb-4"><h2>Local drives</h2><span className="muted">{p.drives.length} available</span></div>
      <div className="actions flex-wrap">{p.drives.map(d =>
        <button key={d.rootPath} className="drive-option" aria-pressed={drive === d} onClick={() => setSelected(d.rootPath)}>
          <HardDrive size={19} />{d.label} ({d.letter}&#58;) {drive === d && <CheckCircle weight="fill" size={16}/>}
        </button>)}</div>
      {drive ? <div className="focus-drive" key={drive.letter}>
        <Dial percent={drive.usedPercent} />
        <div className="capacity-info">
          <span className="eyebrow">{drive.fileSystem} &nbsp; · &nbsp; {drive.isSystemDrive ? 'System drive' : drive.driveType}</span>
          <h2>{formatBytes(drive.freeBytes, 1)} <span>free</span></h2>
          <p>{formatBytes(drive.usedBytes, 1)} used of {formatBytes(drive.totalBytes, 1)}</p>
          {p.isElevated && drive.supportsNtfsMft ?
            <label><input type="checkbox" checked={preferMft} onChange={e => setPreferMft(e.target.checked)} /> Use the faster scan (NTFS)</label> :
            <p className="mt-4">This drive will be scanned folder by folder.{drive.supportsNtfsMft && ' '}</p>}
          <button className="action primary" disabled={busy} onClick={() => { setChoosing(false); p.onStartScan(drive.rootPath, preferMft && p.isElevated && drive.supportsNtfsMft); }}>
            <Scan /> Scan drive {drive.letter}</button>
        </div>
      </div> : <p>No accessible drives found. Try a local folder below.</p>}
    </article>
    <form className="panel" onSubmit={e => { e.preventDefault(); if (path.trim() && !busy) { setChoosing(false); p.onStartScan(path.trim(), false); } }}>
      <h2>Scan a folder</h2><p>Focus on one project, download folder or local library.</p>
      <div className="actions mt-4">
        <input className="field grow" aria-label="Folder path" value={path} placeholder="Enter a local folder path" onChange={e => setPath(e.target.value)} />
        <button type="button" className="action" onClick={pick}><FolderOpen/> Choose folder</button>
        <button type="submit" className="action" disabled={!path.trim() || busy}><MagnifyingGlass/> Scan folder</button>
      </div>{error && <p role="alert">{error}</p>}
    </form>
    <p className="footnote">A scan checks names, sizes and dates on this PC. You’ll review any cleanup before files are removed.</p>
  </section>;
}
