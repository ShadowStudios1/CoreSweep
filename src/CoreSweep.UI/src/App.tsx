import { useCallback, useEffect, useMemo, useState } from 'react';
import { AnimatePresence, MotionConfig, motion } from 'motion/react';
import { AuditHistory } from './components/AuditHistory';
import { CleanModal } from './components/CleanModal';
import { DriveOverview } from './components/DriveOverview';
import { ExclusionManager } from './components/ExclusionManager';
import { RemediationHub } from './components/RemediationHub';
import { Sidebar } from './components/Sidebar';
import { SmartCleaner } from './components/SmartCleaner';
import { StorageExplorer } from './components/StorageExplorer';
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

const DEFAULT_EXCLUSIONS: ExclusionConfig = {
  protectActiveBrowsers: true,
  protectPersonalLibraries: true,
  protectGameSaves: true,
  protectHibernation: true,
  rules: [],
};

export function App() {
  const [view, setView] = useState<AppView>('drives');
  const [status, setStatus] = useState<AppStatus | null>(null);
  const [exclusions, setExclusions] = useState<ExclusionConfig>(DEFAULT_EXCLUSIONS);
  const [auditLogs, setAuditLogs] = useState<AuditLogEntry[]>([]);

  const [isScanning, setIsScanning] = useState(false);
  const [scanProgress, setScanProgress] = useState<ScanProgressEvent | null>(null);
  const [lastScan, setLastScan] = useState<DriveScanSummary | null>(null);
  const [explorerRefresh, setExplorerRefresh] = useState(0);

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
    const unsubAnalysisUpdated = bridge.onAnalysisUpdated((updated) => {
      setReport(updated);
      setSelectedIds((prev) => {
        const next = new Set(prev);
        for (const c of updated.candidates) {
          if (
            c.id === 'dism-winsxs-cleanup' &&
            c.defaultSelected &&
            !c.isExcluded &&
            !c.isProtected &&
            c.canDeleteDirectly
          ) {
            next.add(c.id);
          }
        }
        return next;
      });
    });
    const unsubClean = bridge.onCleanProgress((ev) => setCleanProgress(ev));
    return () => {
      unsubScan();
      unsubAnalyze();
      unsubAnalysisUpdated();
      unsubClean();
    };
  }, [loadInitial]);

  const runAnalysis = useCallback(async (navigateToCleaner = false) => {
    setIsAnalyzing(true);
    setAnalyzeProgress({
      analysisId: '',
      phase: 'Launching Multi-Core Analysis',
      activeDetail: 'Initializing parallel OS, Registry, and RAM $MFT analyzers...',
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
    if (navigateToCleaner) setView('cleaner');
    try {
      const rep = await bridge.analyze();
      setReport(rep);
      setSelectedIds(
        new Set(
          rep.candidates
            .filter((c) => c.defaultSelected && !c.isExcluded && !c.isProtected && c.canDeleteDirectly)
            .map((c) => c.id)
        )
      );
      if (navigateToCleaner) setView('cleaner');
    } catch (err) {
      showToast(err instanceof Error ? err.message : 'Analysis failed');
    } finally {
      setIsAnalyzing(false);
    }
  }, [showToast]);

  const handleStartScan = async (path: string, preferMft: boolean) => {
    setIsScanning(true);
    setScanProgress({
      scanId: '',
      driveRoot: path,
      engine: preferMft ? 'NTFS MFT' : 'Win32 Parallel',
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
      const summary = await bridge.scanDrive(path, preferMft);
      setLastScan(summary);
      setExplorerRefresh((x) => x + 1);
      // Show Storage Tree first and foremost after deep scan completes!
      setView('explorer');
      // Kick off intelligent system-aware analysis immediately so suggestions populate seamlessly
      void runAnalysis(false);
    } catch (err) {
      showToast(err instanceof Error ? err.message : 'Scan cancelled or failed');
    } finally {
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
      showToast(`Added exclusion rule for ${pattern}`);
      if (report) {
        await runAnalysis(false);
      }
    } catch (err) {
      showToast(err instanceof Error ? err.message : 'Failed to add exclusion');
    }
  };

  const handleRemoveExclusion = async (id: string) => {
    try {
      const next = await bridge.removeExclusion(id);
      setExclusions(next);
      showToast('Exclusion removed');
      if (report) await runAnalysis(false);
    } catch (err) {
      showToast(err instanceof Error ? err.message : 'Failed to remove exclusion');
    }
  };

  const handleUpdateShields = async (shields: Omit<ExclusionConfig, 'rules'>) => {
    try {
      const next = await bridge.updateShields(shields);
      setExclusions(next);
      showToast('Protection shields updated');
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
    setPendingPermanent(true);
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
      if (res.followUpGuides.length > 0) {
        setExtraGuides((prev) => [...res.followUpGuides, ...prev]);
      }
      setModalPhase('done');

      // Refresh drive stats, audit log, and re-scan/re-analyze cleanly
      const [st, logs] = await Promise.all([bridge.getStatus(), bridge.getAuditLog()]);
      setStatus(st);
      setAuditLogs(logs);
      if (lastScan) {
        const refreshed = await bridge.scanDrive(lastScan.rootPath, lastScan.engineUsed === 'NTFS MFT');
        setLastScan(refreshed);
        setExplorerRefresh((x) => x + 1);
        await runAnalysis(false);
      }
    } catch (err) {
      setModalOpen(false);
      showToast(err instanceof Error ? err.message : 'Cleanup failed');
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
    <MotionConfig reducedMotion="user">
      <div className="h-dvh w-full flex bg-[#0b0e14] text-[#edf2f7] overflow-hidden">
        <Sidebar
          activeView={view}
          onNavigate={setView}
          isElevated={status?.isElevated ?? false}
          hasScan={Boolean(lastScan)}
          reclaimableBytes={report?.totalReclaimableBytes ?? 0}
          manualGuideCount={allGuides.length}
          exclusionCount={exclusions.rules.length}
        />

        <main className="flex-1 min-w-0 h-full overflow-hidden relative">
          {hostError && (
            <div className="m-6 rounded-xl bg-rose-500/12 border border-rose-500/30 p-4 text-[13px] text-rose-200">
              {hostError} — Launch via <span className="font-mono-num">CoreSweep.exe</span> for full native NTFS scanning.
            </div>
          )}

          {!hostError && view === 'drives' && (
            <DriveOverview
              drives={status?.drives ?? []}
              isElevated={status?.isElevated ?? false}
              isScanning={isScanning}
              scanProgress={scanProgress}
              lastScan={lastScan}
              onStartScan={handleStartScan}
              onCancelScan={handleCancelScan}
              onOpenExplorer={() => setView('explorer')}
              onRunAnalyze={() => runAnalysis(true)}
              isAnalyzing={isAnalyzing}
            />
          )}

          {!hostError && view === 'explorer' && lastScan && (
            <StorageExplorer
              scan={lastScan}
              onExcludePath={(p, note) => handleAddExclusion(p, 'PathPrefix', note)}
              onRequestDeletePath={handleRequestDeleteNode}
              onOpenFolder={(p) => handleExecuteRemediation('OpenFolder', p)}
              refreshToken={explorerRefresh}
            />
          )}

          {!hostError && view === 'cleaner' && (
            <SmartCleaner
              report={report}
              isAnalyzing={isAnalyzing}
              analyzeProgress={analyzeProgress}
              selectedIds={selectedIds}
              onToggleSelect={handleToggleSelect}
              onSelectPreset={handleSelectPreset}
              onExcludeCandidate={handleExcludeCandidate}
              onRunAnalyze={() => runAnalysis(false)}
              onStartClean={handleStartClean}
              onOpenGuides={() => setView('remediation')}
            />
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

          {!hostError && view === 'audit' && <AuditHistory entries={auditLogs} />}
        </main>

        <CleanModal
          open={modalOpen}
          phase={modalPhase}
          itemCount={customDeleteNode ? 1 : selectedIds.size}
          estimatedBytes={selectedEstimatedBytes}
          permanentDelete={pendingPermanent}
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
              className="fixed bottom-5 right-5 z-50 px-4 py-2.5 rounded-xl bg-[#171d2a] border border-slate-200/[0.14] text-[12px] text-[#edf2f7] shadow-xl max-w-[420px] truncate"
            >
              {toast}
            </motion.div>
          )}
        </AnimatePresence>
      </div>
    </MotionConfig>
  );
}

export default App;
