import { useEffect, useState } from 'react';
import { ArrowRight, ChartLineUp, FolderOpen, MagnifyingGlass, Trash } from '@phosphor-icons/react';
import { bridge } from '../lib/bridge';
import type { SavedIndex, SavedMatch, ScanPoint, SpaceBucket } from '../types/ipc';
import { formatBytes, formatNumber } from '../utils/format';
import '../styles/snapshots.css';

const date = (point: ScanPoint) => new Date(point.at).toLocaleString();
const delta = (n: number) => (n > 0 ? '+' : n < 0 ? '−' : '') + formatBytes(Math.abs(n), 1);
const scope = (point: ScanPoint) => JSON.stringify([point.root, point.engine]);

function differences(before: SpaceBucket[], after: SpaceBucket[], complete: boolean) {
  const a = new Map(before.map(item => [item.label, item.bytes]));
  const b = new Map(after.map(item => [item.label, item.bytes]));
  return Array.from(new Set([...a.keys(), ...b.keys()]))
    .filter(name => complete || (a.has(name) && b.has(name)))
    .map(name => ({ name, change: (b.get(name) ?? 0) - (a.get(name) ?? 0), size: b.get(name) ?? 0 }))
    .filter(row => row.change !== 0)
    .sort((x, y) => Math.abs(y.change) - Math.abs(x.change));
}

function HistoryChart({ points, selected, choose }: { points: ScanPoint[]; selected: string; choose: (id: string) => void }) {
  const series = points.slice().reverse();
  const low = Math.min(...series.map(p => p.bytes));
  const high = Math.max(...series.map(p => p.bytes));
  const xy = series.map((point, i) => ({
    x: series.length > 1 ? i * 96 / (series.length - 1) + 2 : 50,
    y: high === low ? 50 : 88 - 76 * (point.bytes - low) / (high - low)
  }));
  const line = xy.map(({ x, y }) => `${x},${y}`).join(' ');
  return <>
    <div className="history-chart">
      <svg viewBox="0 0 100 100" preserveAspectRatio="none" aria-hidden="true">
        <defs><linearGradient id="growth-fill" x1="0" y1="0" x2="0" y2="1">
          <stop stopColor="#60e2b9" stopOpacity=".25" /><stop offset="1" stopColor="#60e2b9" stopOpacity="0" />
        </linearGradient></defs>
        <polygon fill="url(#growth-fill)" points={`${xy[0].x},100 ${line} ${xy[xy.length - 1].x},100`} />
        <polyline vectorEffect="non-scaling-stroke" points={line} fill="none" stroke="var(--mint)" strokeWidth="2" />
      </svg>
      {series.map((p, i) => <button key={p.id} aria-pressed={selected === p.id} onClick={() => choose(p.id)}
        title={`${date(p)} · ${formatBytes(p.bytes, 1)}`} aria-label={`View ${date(p)}, ${formatBytes(p.bytes, 1)}`}
        style={{ left: `${xy[i].x}%`, top: `${xy[i].y}%` }} />)}
    </div>
    <div className="row muted"><span>{date(series[0])}</span><span>By scan · {points.length} saved</span>
      <span>{date(points[0])}</span></div>
  </>;
}

function Compare({ points }: { points: ScanPoint[] }) {
  const [focus, setFocus] = useState(points[0].id);
  const [base, setBase] = useState('');
  const [types, setTypes] = useState(false);
  const [showAll, setShowAll] = useState(false);
  const at = points.findIndex(p => p.id === focus);
  const current = points[at];
  const older = points.slice(at + 1);
  const previous = older.find(p => p.id === base) ?? older[0];
  const change = previous ? current.bytes - previous.bytes : 0;
  const complete = types || (current.completeBreakdown && previous?.completeBreakdown);
  const rows = !previous ? [] : types ? differences(previous.types, current.types, true)
    : differences(previous.children, current.children, complete);
  const growing = rows.filter(row => row.change > 0)[0];
  const recurring = older.length < 2 ? [] : current.children.flatMap(c => {
    const a = older[0].children.find(x => x.label === c.label);
    const b = older[1].children.find(x => x.label === c.label);
    return a && b && c.bytes > a.bytes && a.bytes > b.bytes ? [{label:c.label,bytes:c.bytes-b.bytes}] : [];
  }).sort((a,b) => b.bytes-a.bytes).slice(0,3);
  function choose(id: string) { setFocus(id); setBase(''); setShowAll(false); }
  return <>
    <article className="panel">
      <div className="row snapshot-dates">
        <label>Snapshot<select className="field" value={focus} onChange={e => choose(e.target.value)}>
          {points.map((p, i) => <option value={p.id} key={p.id}>{i === 0 ? 'Latest · ' : ''}{date(p)}</option>)}
        </select></label>
        <label>Compare with<select className="field" disabled={!previous} value={previous?.id ?? ''} onChange={e => setBase(e.target.value)}>
          {!previous && <option value="">No earlier scan</option>}
          {older.map(p => <option key={p.id} value={p.id}>{date(p)}</option>)}
        </select></label>
      </div>
      <div className="summary-strip">
        <div><span>Scanned size</span><strong>{formatBytes(current.bytes, 1)}</strong></div>
        <div><span>Net change</span><strong className={change > 0 ? 'growth' : 'mint'}>{previous ? delta(change) : '—'}</strong></div>
        <div><span>Files</span><strong>{formatNumber(current.files)}</strong></div>
      </div>
      {recurring.map(r => <p key={r.label}><b className="growth">{r.label} · {delta(r.bytes)}</b> grew across three consecutive scans.</p>)}
      {points.length > 1 ? <HistoryChart points={points} selected={focus} choose={choose} /> :
        <p>Refresh this location with saving on to see how it changes over time.</p>}
      {(current.denied > 0 || previous?.denied > 0) && <p className="growth">Some folders were inaccessible. Differences can reflect access changes.</p>}
    </article>
    {previous && <article className="panel snapshot-diff">
      <div className="row"><h2>What changed</h2>
        <div className="segments"><button aria-pressed={!types} onClick={() => setTypes(false)}>Top level</button>
          <button aria-pressed={types} onClick={() => setTypes(true)}>File types</button></div>
      </div>
      {growing && <p className="biggest-growth">Largest increase · <b>{growing.name}</b> grew by {formatBytes(growing.change, 1)}</p>}
      {!complete && <p>Only entries among the largest 120 in both scans are compared.</p>}
      {!rows.length && <p>No size changes among comparable entries.</p>}
      {rows.slice(0, showAll ? rows.length : 8).map(row => <div className="diff-line" key={row.name}>
        <span className="truncate" title={row.name}>{row.name}</span>
        <div><i className={row.change > 0 ? 'growth' : 'mint'} style={{ width: `${Math.max(1, 100 * Math.abs(row.change / rows[0].change))}%` }} /></div>
        <span className="muted">{formatBytes(row.size, 1)}</span>
        <b className={row.change > 0 ? 'growth' : 'mint'}>{delta(row.change)}</b>
      </div>)}
      {rows.length > 8 && <button className="text-link" onClick={() => setShowAll(!showAll)}>{showAll ? 'Show less' : `Show all ${rows.length} changes`}</button>}
      <p>Bars show the size of each change. Moves and renames can appear as separate gains and losses.</p>
    </article>}
  </>;
}

function IndexSearch({ data }: { data: SavedIndex }) {
  const [query, setQuery] = useState('');
  const [matches, setMatches] = useState<SavedMatch[]>();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [folderMessage, setFolderMessage] = useState<{ text: string; error: boolean }>();
  const latest = data.points[0];
  async function openContainingFolder(path: string) {
    setFolderMessage(undefined);
    try {
      const result = await bridge.executeRemediation('OpenContainingFolder', path);
      setFolderMessage({ text: result.message, error: !result.ok });
    } catch (error) {
      setFolderMessage({ text: String(error), error: true });
    }
  }
  return <article className="panel index-search">
    <h2><MagnifyingGlass />Find a file in the latest saved scan</h2>
    <p>{latest.root} · {formatNumber(data.indexed)} entries · {date(latest)}</p>
    <p>These results show where files were when you saved this scan. Some may have moved.</p>
    {data.indexed < latest.files + latest.directories && <p>Some names weren’t saved. Scan the drive or folder again to see current files.</p>}
    <form className="actions" onSubmit={async e => {
      e.preventDefault();
      if (busy || !query.trim()) return;
      setError(''); setBusy(true);
      try { setMatches(await bridge.searchSnapshot(latest.id, query.trim())); }
      catch (e) { setError(String(e)); }
      finally { setBusy(false); }
    }}>
      <input className="field grow" type="search" aria-label="Search saved names" value={query} disabled={busy}
        placeholder="File or folder name" onChange={e => { setQuery(e.target.value); setMatches(undefined); setFolderMessage(undefined); }} />
      <button type="submit" className="action" disabled={busy || !query.trim()}>{busy ? 'Searching…' : 'Search'}</button>
    </form>
    {error && <p role="alert">{error}</p>}
    {matches && <p role="status">{matches.length === 100 ? 'Showing first 100 matches' : `${matches.length} matches`}</p>}
    {folderMessage && <p className="folder-message" role={folderMessage.error ? 'alert' : 'status'}>{folderMessage.text}</p>}
    {matches?.map(m => <div className="saved-match" key={m.path}>
      <p>{m.path}{m.directory ? ' (folder)' : ''}</p>
      <b>{formatBytes(m.bytes, 1)}</b>
      <button type="button" className="action" aria-label={'Open containing folder for ' + m.path}
        onClick={() => void openContainingFolder(m.path)}><FolderOpen /> Open containing folder</button>
    </div>)}
  </article>;
}

export default function Snapshots({ enabled, toggle, scan }: { enabled: boolean; toggle: (enabled: boolean) => void; scan: () => void }) {
  const [data, setData] = useState<SavedIndex>();
  const [choice, setChoice] = useState('');
  const [error, setError] = useState('');
  const [confirm, setConfirm] = useState(false);
  const [clearing, setClearing] = useState(false);
  useEffect(() => { bridge.getSnapshots().then(setData).catch(e => setError(String(e))); }, []);
  const roots = new Map(data?.points.map(p => [scope(p), p]));
  const active = choice || (data?.points.length ? scope(data.points[0]) : '');
  const points = data?.points.filter(p => scope(p) === active) ?? [];
  return <section className="page appear snapshots">
    <div className="page-head row"><div><h1>Snapshots</h1><p>Find a file from your latest saved scan or see how storage changed over time.</p></div>
      <button className="action" onClick={scan}>Overview <ArrowRight /></button>
    </div>
    {data && data.indexed > 0 && <IndexSearch key={data.points[0]?.id} data={data} />}
    <div className="index-bar row snapshot-controls">
      <div><label className="actions"><input type="checkbox" checked={enabled} onChange={e => toggle(e.target.checked)} />Save snapshots on this PC</label>
        <p>{data ? `${data.points.length} of 90 saved · ${formatBytes(data.diskBytes, 1)} on disk` : 'Reading saved scans…'} · Includes file names and paths</p></div>
      {!!data?.points.length && <button className="text-link" onClick={() => setConfirm(true)}><Trash />Clear history</button>}
    </div>
    {confirm && <div className="panel"><h2>Remove all saved snapshots and the name index?</h2>
      <p>Your files and cleanup log will stay in place. This cannot be undone.</p>
      <div className="actions mt-3"><button className="action" disabled={clearing} onClick={() => setConfirm(false)}>Cancel</button>
        <button className="action danger" disabled={clearing} onClick={async () => {
          setClearing(true);
          try { setData(await bridge.clearSnapshots()); setChoice(''); setConfirm(false); }
          catch (e) { setError(String(e)); }
          finally { setClearing(false); }
        }}>Clear snapshots</button></div></div>}
    {error && <p role="alert">{error}</p>}
    {data && !data.points.length && <article className="panel"><h2><ChartLineUp className="mint" />Start a storage history</h2>
      <p>Turn on saving, then scan a drive or folder. Refresh it later to compare sizes and find growing folders.</p></article>}
    {data && !!points.length && <>
      <h2 className="snapshot-section-title">Compare saved scans</h2>
      <select aria-label="Saved location" value={active} onChange={e => setChoice(e.target.value)} className="field history-location">
        {Array.from(roots, ([key, p]) => <option key={key} value={key}>{p.root} · {p.engine}</option>)}
      </select>
      <Compare key={active} points={points} />
    </>}
  </section>;
}
