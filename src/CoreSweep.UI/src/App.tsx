import { lazy, Suspense, useCallback, useEffect, useMemo, useState } from 'react';
import { AnimatePresence, MotionConfig, motion } from 'motion/react';
import { AuditHistory } from './components/AuditHistory';
import { CleanModal } from './components/CleanModal';
import { DriveOverview } from './components/DriveOverview';
import { ExclusionManager } from './components/ExclusionManager';
import { RemediationHub } from './components/RemediationHub';
import { useDisplaySettings } from './components/DisplaySettings';
import { Sidebar } from './components/Sidebar';
import { SmartCleaner } from './components/SmartCleaner';
const StorageExplorer = lazy(() => import('./components/StorageExplorer').then(module => ({ default: module.StorageExplorer })));
import { bridge } from './lib/bridge';
import type {
  AnalysisProgressEvent,
  AnalysisReport,
  AppStatus,
  AppView,
  AuditLogEntry,
  CleanupCandidate,
  CleanExecutionResult,
  CleanProgressEvent,
  DriveScanSummary,
  ExclusionConfig,
  RemediationGuide,
  ScanProgressEvent,
  StorageNodeDto,
} from './types/ipc';

const Settings = lazy(() => import('./components/Settings'));
const CacheCleaner = lazy(() => import('./components/CacheCleaner'));
const Library = lazy(() => import('./components/Library'));
const Snapshots = lazy(() => import('./components/Snapshots'));
const Apps = lazy(() => import('./components/Apps').then(module => ({ default: module.Apps })));

const DEFAULT_EXCLUSIONS: ExclusionConfig = {
  protectActiveBrowsers: true,
  protectPersonalLibraries: true,
  protectGameSaves: true,
  protectHibernation: true,
  rules: [],
};

export function App() {
  const display = useDisplaySettings();
  const [view, setView] = useState<AppView>('drives');
  const [status, setStatus] = useState<AppStatus | null>(null);
  const [exclusions, setExclusions] = useState<ExclusionConfig>(DEFAULT_EXCLUSIONS);
  const [auditLogs, setAuditLogs] = useState<AuditLogEntry[]>([]);

  const [saveScans, setSaveScans] = useState(() => localStorage.getItem('saveScans') !== 'no');
  const toggleSaving = (enabled: boolean) => {
    localStorage.setItem('saveScans', enabled ? 'yes' : 'no');
    setSaveScans(enabled);
  };
  const [isScanning, setIsScanning] = useState(false);
  const [scanProgress, setScanProgress] = useState<ScanProgressEvent | null>(null);
  const [lastScan, setLastScan] = useState<DriveScanSummary | null>(null);
  const [fileType, setFileType] = useState<string>();

  const [isAnalyzing, setIsAnalyzing] = useState(false);
  const [analyzeProgress, setAnalyzeProgress] = useState<AnalysisProgressEvent | null>(null);
  const [report, setReport] = useState<AnalysisReport | null>(null);
  const [selectedIds, setSelectedIds] = useState<Set<string>>(new Set());
  const [extraGuides, setExtraGuides] = useState<RemediationGuide[]>([]);

  const [modalOpen, setModalOpen] = useState(false);
  const [modalPhase, setModalPhase] = useState<'confirm' | 'running' | 'done'>('confirm');
  const [pendingPermanent, setPendingPermanent] = useState(true);
  const [customDeleteNode, setCustomDeleteNode] = useState<StorageNodeDto | null>(null);
  const [cleanProgress, setCleanProgress] = useState<CleanProgressEvent | null>(null);
  const [cleanResult, setCleanResult] = useState<CleanExecutionResult | null>(null);

  const [toast, setToast] = useState<string | null>(null);
  const [hostError, setHostError] = useState<string | null>(null);

  const showToast = useCallback((msg: string) => {
    setToast(msg);
  }, []);

  useEffect(() => {
    if (!toast) return;
    const t = setTimeout(() => setToast(null), 3200);
    return () => clearTimeout(t);
  }, [toast]);

  const loadInitial = useCallback(async () => {
    try {
      const [st, logs] = await Promise.all([bridge.getStatus(), bridge.getAuditLog()]);
      setStatus(st);
      setExclusions(st.exclusions);
      setAuditLogs(logs);
      setHostError(null);
    } catch (err) {
      setHostError(err instanceof Error ? err.message : 'Unable to reach CoreSweep engine');
    }
  }, []);

  useEffect(() => {
    loadInitial();
    const unsubScan = bridge.onScanProgress((ev) => setScanProgress(ev));
    const unsubAnalyze = bridge.onAnalyzeProgress((ev) => setAnalyzeProgress(ev));
    const unsubClean = bridge.onCleanProgress((ev) => setCleanProgress(ev));
    return () => {
      unsubScan();
      unsubAnalyze();
      unsubClean();
    };
  }, [loadInitial]);

  const runAnalysis = useCallback(async (systemAudit = false) => {
    setIsAnalyzing(true);
    setAnalyzeProgress({
      analysisId: '',
      phase: systemAudit ? 'Checking Windows' : 'Checking cleanup options',
      activeDetail: systemAudit ? 'Checking installed apps and system services' : 'Matching folders and file metadata',
      completedStages: 0,
      totalStages: 5,
      percentComplete: 10,
      candidatesFound: 0,
      reclaimableBytesSoFar: 0,
      elapsedMs: 0,
      dismPending: false,
      isComplete: false,
      stages: [],
    });
    try {
      const rep = await bridge.analyze(systemAudit);
      setReport(rep);
      setSelectedIds(new Set());
    } catch (err) {
      showToast(err instanceof Error ? err.message : 'Analysis failed');
    } finally {
      setIsAnalyzing(false);
    }
  }, [showToast]);

  const handleStartScan = async (path: string, preferMft: boolean, followUp: RemediationGuide[] = [], refresh = false, goToCleanup = false) => {
    setView('drives');
    setReport(null);
    setLastScan(null);
    setFileType(undefined);
    setExtraGuides(followUp);
    setSelectedIds(new Set());
    setIsScanning(true);
    setScanProgress({
      scanId: '',
      driveRoot: path,
      engine: preferMft ? 'NTFS MFT' : 'Parallel folders',
      phase: 'Starting Volume Scan...',
      recordsProcessed: 0,
      totalEstimatedRecords: 0,
      bytesDiscovered: 0,
      elapsedMs: 0,
      recordsPerSecond: 0,
      percentComplete: 6,
      isComplete: false,
    });

    try {
      const summary = await bridge.scanDrive(path, preferMft, refresh, saveScans);
      setLastScan(summary);
      if (goToCleanup) setView(current => current === 'drives' ? 'cleaner' : current);
      void bridge.getStatus().then(setStatus).catch(() => {});
      void runAnalysis(false);
    } catch (err) {
      showToast(err instanceof Error ? err.message : 'Scan cancelled or failed');
    } finally {
      setScanProgress(null);
      setIsScanning(false);
    }
  };

  const handleCancelScan = async () => {
    await bridge.cancelScan().catch(() => {});
  };

  const handleAddExclusion = async (
    pattern: string,
    matchType: 'ExactPath' | 'PathPrefix' | 'Glob',
    note?: string
  ) => {
    try {
      const next = await bridge.addExclusion(pattern, matchType, note);
      setExclusions(next);
      showToast("Added to files and folders to keep.");
      if (report) {
        await runAnalysis(false);
      }
      return true;
    } catch {
      showToast("Couldn’t save this protection. Try again.");
      return false;
    }
  };

  const handleRemoveExclusion = async (id: string) => {
    try {
      const next = await bridge.removeExclusion(id);
      setExclusions(next);
      showToast('Custom protection removed.');
      if (report) await runAnalysis(false);
    } catch (err) {
      showToast(err instanceof Error ? err.message : 'Failed to remove exclusion');
    }
  };

  const handleUpdateShields = async (shields: Omit<ExclusionConfig, 'rules'>) => {
    try {
      const next = await bridge.updateShields(shields);
      setExclusions(next);
      showToast('Protection settings saved.');
      if (report) await runAnalysis(false);
    } catch (err) {
      showToast(err instanceof Error ? err.message : 'Failed to update shields');
    }
  };

  const handleToggleSelect = (id: string) => {
    setSelectedIds((prev) => {
      const next = new Set(prev);
      if (next.has(id)) next.delete(id);
      else next.add(id);
      return next;
    });
  };

  const handleSelectPreset = (preset: 'safe' | 'safe-regen' | 'none') => {
    if (!report || preset === 'none') {
      setSelectedIds(new Set());
      return;
    }
    const allowedTiers =
      preset === 'safe'
        ? new Set(['SafeRecommended'])
        : new Set(['SafeRecommended', 'RegenerableDevAndCache']);

    setSelectedIds(
      new Set(
        report.candidates
          .filter((c) => allowedTiers.has(c.tier) && !c.isExcluded && !c.isProtected && c.canDeleteDirectly)
          .map((c) => c.id)
      )
    );
  };

  const handleExcludeCandidate = async (c: CleanupCandidate) => {
    setSelectedIds((prev) => {
      const next = new Set(prev);
      next.delete(c.id);
      return next;
    });
    await handleAddExclusion(c.path, 'PathPrefix', `Excluded from Smart Cleanup (${c.title})`);
  };

  const invalidateScan = () => {
    setLastScan(null); setReport(null); setSelectedIds(new Set()); setExtraGuides([]);
    void loadInitial();
  };
  const handleStartClean = (permanent: boolean) => {
    setCustomDeleteNode(null);
    setPendingPermanent(permanent);
    setCleanResult(null);
    setCleanProgress(null);
    setModalPhase('confirm');
    setModalOpen(true);
  };

  const handleRequestDeleteNode = (node: StorageNodeDto) => {
    setCustomDeleteNode(node);
    setPendingPermanent(node.fullPath.length >= 245 || /\\Temp$/i.test(node.fullPath));
    setCleanResult(null);
    setCleanProgress(null);
    setModalPhase('confirm');
    setModalOpen(true);
  };

  const handleConfirmClean = async () => {
    setModalPhase('running');
    try {
      const res = customDeleteNode
        ? await bridge.deleteCustomPath(customDeleteNode.fullPath, pendingPermanent)
        : await bridge.executeClean(Array.from(selectedIds), pendingPermanent);

      setCleanResult(res);
      setModalPhase('done');
      setSelectedIds(new Set());
      void loadInitial();
      if (lastScan && (res.deletedFileCount > 0 || res.succeededItemCount > 0)) {
        void handleStartScan(lastScan.rootPath, lastScan.engineUsed === 'NTFS MFT', res.followUpGuides);
      } else {
        setExtraGuides(res.followUpGuides);
        if (lastScan) void runAnalysis(false);
      }
    } catch (err) {
      setModalOpen(false);
      showToast(err instanceof Error ? err.message : 'Cleanup failed');
      if (lastScan) void runAnalysis(false);
    }
  };

  const handleExecuteRemediation = async (actionKind: string, target: string) => {
    if (actionKind === 'CopyCommand') {
      try {
        await navigator.clipboard.writeText(target);
        showToast(`Copied: ${target}`);
      } catch {
        showToast(target);
      }
      return;
    }
    try {
      const res = await bridge.executeRemediation(actionKind, target);
      showToast(res.message);
    } catch (err) {
      showToast(err instanceof Error ? err.message : 'Action failed');
    }
  };

  const allGuides = useMemo(() => {
    const map = new Map<string, RemediationGuide>();
    for (const g of report?.manualGuides ?? []) map.set(g.id, g);
    for (const g of extraGuides) map.set(g.id, g);
    return Array.from(map.values());
  }, [report, extraGuides]);

  const selectedEstimatedBytes = useMemo(() => {
    if (customDeleteNode) return customDeleteNode.allocatedBytes;
    if (!report) return 0;
    return report.candidates
      .filter((c) => selectedIds.has(c.id) && !c.isExcluded && !c.isProtected && c.canDeleteDirectly)
      .reduce((acc, c) => acc + c.bytes, 0);
  }, [customDeleteNode, report, selectedIds]);

  return (
    <MotionConfig reducedMotion={display.display.reduced ? 'always' : 'user'}>
      <div inert={modalOpen} className="h-dvh w-full flex bg-[#0b0e14] text-[#edf2f7] overflow-hidden">
        <a className="skip-content" href="#main-content" onClick={event => {
          event.preventDefault();
          document.getElementById('main-content')?.focus();
        }}>Skip to page content</a>
        <Sidebar
          hindi={display.display.hindi}
          activeView={view}
          onNavigate={(next) => {
            setFileType(undefined);
            setView(next);
            requestAnimationFrame(() => document.getElementById('main-content')?.focus());
          }}
          version={status?.appVersion}
          isElevated={status?.isElevated ?? false}
          hasScan={Boolean(lastScan)}
          reclaimableBytes={report?.totalReclaimableBytes ?? 0}
          manualGuideCount={allGuides.length}
          exclusionCount={exclusions.rules.length}
        />

        <main id="main-content" tabIndex={-1} aria-label="Current page" className="flex-1 min-w-0 h-full overflow-hidden relative">
          {hostError && (
            <div className="m-6 rounded-xl bg-rose-500/12 border border-rose-500/30 p-4 text-[13px] text-rose-200">
              Open CoreSweep from your Start menu or double-click CoreSweep.exe.
              <details><summary>Error details</summary><p>{hostError}</p></details>
            </div>
          )}

          {!hostError && !status && <div className="cs-skeleton m-8 rounded-xl h-48" />}
          {status && !hostError && view === 'drives' && (
            <DriveOverview
              drives={status?.drives ?? []}
              isElevated={status?.isElevated ?? false}
              isScanning={isScanning}
              scanProgress={scanProgress}
              lastScan={lastScan}
              onStartScan={(path, mft, refresh) => void handleStartScan(path, mft, [], refresh)}
              saveScans={saveScans}
              toggleSaving={toggleSaving}
              showSnapshots={() => setView('snapshots')}
              onCancelScan={handleCancelScan}
              onOpenExplorer={(type) => { setFileType(type); setView('explorer'); }}
              onReview={() => setView('cleaner')}
              report={report}
              isAnalyzing={isAnalyzing}
            />
          )}

          {!hostError && view === 'explorer' && !lastScan && (
            <section className="page appear"><header className="page-head"><h1>Browse files</h1>
              <p>See which folders and files take up the most space.</p></header>
              <article className="panel empty-workspace"><h2>Start with a scan</h2>
                <p>Choose a drive or folder. Its files will appear here when the scan finishes.</p>
                <button className="action primary" onClick={()=>setView('drives')}>Choose what to scan</button></article>
            </section>
          )}
          {!hostError && view === 'explorer' && lastScan && (
            <Suspense fallback={<section className="page">Opening explorer…</section>}><StorageExplorer
              scan={lastScan}
              onExcludePath={(p, note) => handleAddExclusion(p, 'PathPrefix', note)}
              onRequestDeletePath={handleRequestDeleteNode}
              onOpenFolder={(p) => handleExecuteRemediation('OpenFolder', p)}
              initialType={fileType}
            /></Suspense>
          )}

          {!hostError && view === 'cleaner' && (
            <SmartCleaner onCache={()=>setView('cache')} onOverview={()=>setView('drives')}
              onScan={()=> {
                const drive = status?.drives.find(d=>d.isSystemDrive) ?? status?.drives[0];
                if (drive) void handleStartScan(drive.rootPath, drive.supportsNtfsMft && !!status?.isElevated, [], false, true);
                else setView('drives');
              }}
              drive={status?.drives.find(d=>d.isSystemDrive)?.letter ?? status?.drives[0]?.letter}
              scanning={isScanning} hasScan={!!lastScan}
              scanned={lastScan?.totalAllocatedBytes ?? 0}
              report={report}
              isAnalyzing={isAnalyzing}
              analyzeProgress={analyzeProgress}
              selectedIds={selectedIds}
              onToggleSelect={handleToggleSelect}
              onSelectPreset={handleSelectPreset}
              onExcludeCandidate={handleExcludeCandidate}
              onRunAnalyze={runAnalysis}
              onPlan={(ids) => setSelectedIds(new Set(ids))}
              canAudit={Boolean(status?.drives.some(d => d.isSystemDrive && d.rootPath.toLowerCase() === lastScan?.rootPath.toLowerCase()))}
              onInspect={(path) => handleExecuteRemediation('OpenFolder', path)}
              onStartClean={handleStartClean}
              onOpenGuides={() => setView('remediation')}
            />
          )}

          {!hostError && view === 'cache' && (
            <Suspense fallback={<section className="page" role="status">Opening cache cleaner…</section>}>
              <CacheCleaner changed={invalidateScan}/>
            </Suspense>
          )}
          {!hostError && view === 'apps' && (
            <Suspense fallback={<section className="page" role="status">Loading Apps…</section>}>
              <Apps canUninstall={!!status?.canUninstall} onChanged={invalidateScan} />
            </Suspense>
          )}

          {!hostError && view === 'exclusions' && (
            <ExclusionManager
              config={exclusions}
              onAddRule={handleAddExclusion}
              onRemoveRule={handleRemoveExclusion}
              onUpdateShields={handleUpdateShields}
            />
          )}

          {!hostError && view === 'remediation' && (
            <RemediationHub guides={allGuides} onExecuteAction={handleExecuteRemediation} />
          )}

          {!hostError && view === 'settings' && (
            <Suspense fallback={<section className="page" role="status">Opening settings…</section>}>
              <Settings {...display} saveScans={saveScans} toggleSaving={toggleSaving} version={status?.appVersion} />
            </Suspense>
          )}
          {!hostError && view === 'snapshots' && (
            <Suspense fallback={<section className="page" role="status">Reading snapshots…</section>}>
              <Snapshots enabled={saveScans} toggle={toggleSaving} scan={() => setView('drives')} />
            </Suspense>
          )}
          {!hostError && (view === 'copies' || view === 'recovery' || view === 'monitor') && (
            <Suspense fallback={<section className="page">Opening…</section>}>
              <Library key={view} view={view} scan={lastScan} navigate={setView}
                invalidate={() => { setLastScan(null); setReport(null); setSelectedIds(new Set()); setExtraGuides([]); }} />
            </Suspense>
          )}
          {!hostError && view === 'audit'  && <AuditHistory entries={auditLogs} />}
        </main>

      </div>
        <CleanModal
          open={modalOpen}
          phase={modalPhase}
          itemCount={customDeleteNode ? 1 : selectedIds.size}
          estimatedBytes={selectedEstimatedBytes}
          permanentDelete={pendingPermanent}
          onChangePermanent={setPendingPermanent}
          canRecycle={customDeleteNode ? customDeleteNode.fullPath.length < 245 && !/\\Temp$/i.test(customDeleteNode.fullPath)
            : report?.candidates.every(c => !selectedIds.has(c.id) || c.canRecycle) ?? false}
          targets={customDeleteNode ? [] : report?.candidates.filter(c => selectedIds.has(c.id)).map(({title,path,bytes})=>({title,path,bytes})) ?? []}
          customLabel={customDeleteNode ? customDeleteNode.fullPath : undefined}
          progress={cleanProgress}
          result={cleanResult}
          onConfirm={handleConfirmClean}
          onClose={() => setModalOpen(false)}
          onOpenGuides={() => setView('remediation')}
        />

        {/* Toast */}
        <AnimatePresence>
          {toast && (
            <motion.div
              initial={{ opacity: 0, transform: 'translateY(12px)' }}
              animate={{ opacity: 1, transform: 'translateY(0px)' }}
              exit={{ opacity: 0, transform: 'translateY(8px)' }}
              transition={{ duration: 0.18, ease: [0.23, 1, 0.32, 1] }}
              role="status" className="fixed bottom-5 right-5 z-50 px-4 py-2.5 rounded-xl bg-[#171d2a] border border-slate-200/[0.14] text-[12px] text-[#edf2f7] shadow-xl max-w-[420px] truncate"
            >
              {toast}
            </motion.div>
          )}
        </AnimatePresence>
    </MotionConfig>
  );
}

export default App;
