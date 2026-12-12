import { useMemo, useState } from 'react';
import {
  Broom,
  CheckCircle,
  CheckSquare,
  CircleNotch,
  Cpu,
  Funnel,
  Lightning,
  LockKey,
  MagnifyingGlass,
  ShieldCheck,
  ShieldPlus,
  Square,
  Trash,
  WarningCircle,
} from '@phosphor-icons/react';
import { motion } from 'motion/react';
import type { AnalysisProgressEvent, AnalysisReport, CleanupCandidate } from '../types/ipc';
import { formatBytes, formatCategoryLabel, formatDuration, formatNumber } from '../utils/format';
import { AnimatedBytes, AnimatedNumber } from './AnimatedCounter';

interface SmartCleanerProps {
  report: AnalysisReport | null;
  isAnalyzing: boolean;
  analyzeProgress: AnalysisProgressEvent | null;
  selectedIds: Set<string>;
  onToggleSelect: (id: string) => void;
  onSelectPreset: (preset: 'safe' | 'safe-regen' | 'none') => void;
  onExcludeCandidate: (candidate: CleanupCandidate) => void;
  onRunAnalyze: () => void;
  onStartClean: (permanentDelete: boolean) => void;
  onOpenGuides: () => void;
}

export function SmartCleaner({
  report,
  isAnalyzing,
  analyzeProgress,
  selectedIds,
  onToggleSelect,
  onSelectPreset,
  onExcludeCandidate,
  onRunAnalyze,
  onStartClean,
  onOpenGuides,
}: SmartCleanerProps) {
  const [tierFilter, setTierFilter] = useState<string>('ALL');
  const [categoryFilter, setCategoryFilter] = useState<string>('ALL');
  const [search, setSearch] = useState('');
  const [permanentDelete, setPermanentDelete] = useState(true);

  const visibleCandidates = useMemo(() => {
    if (!report) return [];
    return report.candidates.filter((c) => {
      if (tierFilter !== 'ALL' && c.tier !== tierFilter) return false;
      if (categoryFilter !== 'ALL' && c.category !== categoryFilter) return false;
      if (
        search.trim() &&
        !c.title.toLowerCase().includes(search.toLowerCase()) &&
        !c.path.toLowerCase().includes(search.toLowerCase()) &&
        !c.detectionReason.toLowerCase().includes(search.toLowerCase())
      ) {
        return false;
      }
      return true;
    });
  }, [report, tierFilter, categoryFilter, search]);

  const categories = useMemo(() => {
    if (!report) return [];
    return Array.from(new Set(report.candidates.map((c) => c.category)));
  }, [report]);

  const selectedBytes = useMemo(() => {
    if (!report) return 0;
    return report.candidates
      .filter((c) => selectedIds.has(c.id) && !c.isExcluded && !c.isProtected && c.canDeleteDirectly)
      .reduce((acc, c) => acc + c.bytes, 0);
  }, [report, selectedIds]);

  const selectedCount = useMemo(() => {
    if (!report) return 0;
    return report.candidates.filter(
      (c) => selectedIds.has(c.id) && !c.isExcluded && !c.isProtected && c.canDeleteDirectly
    ).length;
  }, [report, selectedIds]);

  if (isAnalyzing) {
    const pct = Math.max(8, Math.min(100, analyzeProgress?.percentComplete ?? 14));
    const stages =
      analyzeProgress?.stages && analyzeProgress.stages.length > 0
        ? analyzeProgress.stages
        : [
            { id: 'registry', label: 'OS Registry, Games & Browsers', status: 'running' as const, detail: 'Querying live hives & RAM browser profiles', elapsedMs: 0 },
            { id: 'msi', label: 'Native MSI Orphan Audit', status: 'pending' as const, detail: 'Queued for msi.dll package tables', elapsedMs: 0 },
            { id: 'windows', label: 'OS Caches, Drivers & IDE Leftovers', status: 'pending' as const, detail: 'Queued for in-memory tree inspection', elapsedMs: 0 },
            { id: 'dev', label: 'Multi-Core Dev Artifact Scan', status: 'pending' as const, detail: 'Queued for parallel MFT scan', elapsedMs: 0 },
            { id: 'servicing', label: 'Shadow Copies & Component Store', status: 'pending' as const, detail: 'Queued for VSS/DISM telemetry', elapsedMs: 0 },
          ];

    return (
      <div className="h-full flex items-center justify-center p-7 overflow-y-auto">
        <motion.div
          initial={{ opacity: 0, transform: 'translateY(8px)' }}
          animate={{ opacity: 1, transform: 'translateY(0px)' }}
          transition={{ duration: 0.22, ease: [0.23, 1, 0.32, 1] }}
          className="w-full max-w-[760px] rounded-2xl bg-[#111620] border border-emerald-500/25 p-6 space-y-5 shadow-2xl"
        >
          {/* Live Telemetry Header */}
          <div className="flex flex-wrap items-center justify-between gap-4">
            <div className="flex items-center gap-3.5">
              <div className="w-11 h-11 rounded-xl bg-emerald-500/15 border border-emerald-500/30 flex items-center justify-center text-emerald-400">
                <Lightning size={22} weight="fill" />
              </div>
              <div>
                <div className="flex items-center gap-2">
                  <h2 className="text-[17px] font-semibold tracking-tight text-[#edf2f7]">
                    {analyzeProgress?.phase ?? 'Launching Multi-Core Analysis'}
                  </h2>
                  <span className="px-2 py-0.5 rounded text-[11px] font-mono-num bg-emerald-500/15 text-emerald-300 border border-emerald-500/25">
                    Parallel Engine
                  </span>
                </div>
                <p className="text-[12px] text-slate-400 mt-0.5">
                  {analyzeProgress?.activeDetail ?? 'Correlating in-memory $MFT tree with live OS probes'}
                </p>
              </div>
            </div>

            <div className="text-right">
              <div className="font-mono-num text-[22px] font-semibold text-emerald-400 leading-none">
                {pct}%
              </div>
              <div className="text-[11px] font-mono-num text-slate-400 mt-1">
                {formatDuration(analyzeProgress?.elapsedMs ?? 0)}
              </div>
            </div>
          </div>

          {/* Smooth Animated Progress Bar */}
          <div className="space-y-1.5">
            <div className="h-2.5 w-full rounded-full bg-[#1a2232] overflow-hidden border border-slate-200/[0.06]">
              <div
                className="h-full rounded-full bg-gradient-to-r from-emerald-500 to-cyan-400 transition-[width] duration-200 ease-out"
                style={{ width: `${pct}%` }}
              />
            </div>
            <div className="flex items-center justify-between text-[11px] text-slate-400 font-mono-num">
              <span>
                Stages completed: {analyzeProgress?.completedStages ?? 0} / {analyzeProgress?.totalStages ?? stages.length}
              </span>
              <span>Zero disk re-crawl (MFT RAM backed)</span>
            </div>
          </div>

          {/* Live Metrics */}
          <div className="grid grid-cols-1 sm:grid-cols-3 gap-3">
            <div className="rounded-xl bg-[#151b27] border border-slate-200/[0.07] p-3.5">
              <span className="text-[11px] text-slate-400 block">Reclaimable Discovered</span>
              <AnimatedBytes
                bytes={analyzeProgress?.reclaimableBytesSoFar ?? 0}
                className="text-[19px] font-semibold text-emerald-400 block mt-1"
              />
            </div>
            <div className="rounded-xl bg-[#151b27] border border-slate-200/[0.07] p-3.5">
              <span className="text-[11px] text-slate-400 block">Cleanup Groups Found</span>
              <AnimatedNumber
                value={analyzeProgress?.candidatesFound ?? 0}
                className="text-[19px] font-semibold text-[#edf2f7] block mt-1"
              />
            </div>
            <div className="rounded-xl bg-[#151b27] border border-slate-200/[0.07] p-3.5">
              <span className="text-[11px] text-slate-400 block">Worker Pipeline</span>
              <span className="text-[15px] font-semibold text-cyan-300 flex items-center gap-1.5 mt-1.5">
                <Cpu size={16} />
                Multi-Core Active
              </span>
            </div>
          </div>

          {/* Per-Stage Worker Feed */}
          <div className="space-y-2 pt-1">
            {stages.map((st) => (
              <div
                key={st.id}
                className={`px-3.5 py-2.5 rounded-xl border flex items-center justify-between gap-3 transition-colors duration-150 ${
                  st.status === 'done'
                    ? 'bg-emerald-500/[0.06] border-emerald-500/20'
                    : st.status === 'running'
                      ? 'bg-[#171e2c] border-cyan-500/30'
                      : 'bg-[#131823] border-slate-200/[0.06] opacity-75'
                }`}
              >
                <div className="flex items-center gap-2.5 min-w-0">
                  {st.status === 'done' ? (
                    <CheckCircle size={16} weight="fill" className="text-emerald-400 shrink-0" />
                  ) : st.status === 'running' ? (
                    <CircleNotch size={16} className="text-cyan-400 animate-spin shrink-0" />
                  ) : (
                    <span className="w-2 h-2 rounded-full bg-slate-600 mx-1 shrink-0" />
                  )}
                  <div className="min-w-0">
                    <div className="text-[12px] font-medium text-[#edf2f7] truncate">{st.label}</div>
                    <div className="text-[11px] text-slate-400 truncate">{st.detail}</div>
                  </div>
                </div>
                <span className="text-[11px] font-mono-num text-slate-400 shrink-0">
                  {st.status === 'done' ? formatDuration(st.elapsedMs) : st.status === 'running' ? 'Running' : 'Queued'}
                </span>
              </div>
            ))}
          </div>
        </motion.div>
      </div>
    );
  }

  if (!report) {
    return (
      <div className="h-full flex flex-col items-center justify-center p-8 text-center">
        <div className="w-12 h-12 rounded-xl bg-emerald-500/15 border border-emerald-500/30 flex items-center justify-center text-emerald-400 mb-4">
          <Broom size={24} />
        </div>
        <h2 className="text-[18px] font-semibold text-[#edf2f7]">
          Run Intelligent System Analysis
        </h2>
        <p className="mt-1.5 text-[13px] text-slate-400 max-w-[46ch]">
          Cross-references your scanned filesystem against Windows Registry, MSI COM, DISM, Steam/Epic games, browsers, and dev project manifests.
        </p>
        <button
          type="button"
          onClick={onRunAnalyze}
          className="cs-btn mt-5 min-h-[42px] px-5 py-2.5 rounded-lg bg-emerald-500 hover:bg-emerald-400 text-[#07110d] font-semibold text-[13px]"
        >
          Analyze System Now
        </button>
      </div>
    );
  }

  return (
    <div className="h-full flex flex-col overflow-hidden">
      {/* Header & Summary Strip */}
      <div className="px-6 pt-5 pb-4 border-b border-slate-200/[0.07] bg-[#111620] space-y-4 shrink-0">
        <div className="flex flex-wrap items-center justify-between gap-4">
          <div>
            <h2 className="text-[20px] font-semibold tracking-tight text-[#edf2f7]">
              System-Aware Cleanup Suggestions
            </h2>
            <p className="text-[12px] text-slate-400 mt-0.5">
              Analyzed in <span className="font-mono-num text-slate-200">{formatDuration(report.elapsedMs)}</span> ·{' '}
              {report.systemSnapshot.installedAppCount} installed apps checked · Active browsers protected:{' '}
              <span className="text-emerald-300">
                {report.systemSnapshot.activeBrowsersDetected.length > 0
                  ? report.systemSnapshot.activeBrowsersDetected.join(', ')
                  : 'None detected'}
              </span>
            </p>
          </div>

          <div className="flex items-center gap-2">
            {report.dismAnalysisPending && (
              <span className="h-[36px] px-3 rounded-lg bg-cyan-500/10 border border-cyan-500/25 text-cyan-300 text-[12px] font-medium inline-flex items-center gap-1.5">
                <CircleNotch size={14} className="animate-spin" />
                Checking WinSxS Component Store...
              </span>
            )}
            {report.windowsUpdateRebootPending && (
              <button
                type="button"
                onClick={onOpenGuides}
                className="cs-btn h-[36px] px-3 rounded-lg bg-amber-500/12 border border-amber-500/30 text-amber-300 text-[12px] font-medium flex items-center gap-1.5"
              >
                <WarningCircle size={15} weight="bold" />
                Update Reboot Pending
              </button>
            )}
            <button
              type="button"
              onClick={onRunAnalyze}
              className="cs-btn h-[36px] px-3.5 rounded-lg bg-[#171d2a] hover:bg-[#1d2534] border border-slate-200/[0.1] text-[12px] font-medium text-slate-200"
            >
              Re-Analyze
            </button>
          </div>
        </div>

        {/* Tier metric cards */}
        <div className="grid grid-cols-1 sm:grid-cols-3 gap-3">
          <button
            type="button"
            onClick={() => setTierFilter(tierFilter === 'SafeRecommended' ? 'ALL' : 'SafeRecommended')}
            className={`cs-btn text-left rounded-xl p-3.5 border ${
              tierFilter === 'SafeRecommended'
                ? 'bg-emerald-500/12 border-emerald-500/35'
                : 'bg-[#151b27] border-slate-200/[0.07] hover:border-slate-200/[0.14]'
            }`}
          >
            <div className="flex items-center justify-between text-[11px] text-emerald-300 font-medium">
              <span>Safe & Recommended</span>
              <span>Tier 1</span>
            </div>
            <AnimatedBytes bytes={report.safeRecommendedBytes} className="text-[19px] font-semibold text-[#edf2f7] block mt-1" />
          </button>

          <button
            type="button"
            onClick={() =>
              setTierFilter(tierFilter === 'RegenerableDevAndCache' ? 'ALL' : 'RegenerableDevAndCache')
            }
            className={`cs-btn text-left rounded-xl p-3.5 border ${
              tierFilter === 'RegenerableDevAndCache'
                ? 'bg-amber-500/12 border-amber-500/35'
                : 'bg-[#151b27] border-slate-200/[0.07] hover:border-slate-200/[0.14]'
            }`}
          >
            <div className="flex items-center justify-between text-[11px] text-amber-300 font-medium">
              <span>Regenerable Dev & Caches</span>
              <span>Tier 2</span>
            </div>
            <AnimatedBytes bytes={report.regenerableBytes} className="text-[19px] font-semibold text-[#edf2f7] block mt-1" />
          </button>

          <button
            type="button"
            onClick={() => setTierFilter(tierFilter === 'ReviewOptional' ? 'ALL' : 'ReviewOptional')}
            className={`cs-btn text-left rounded-xl p-3.5 border ${
              tierFilter === 'ReviewOptional'
                ? 'bg-sky-500/12 border-sky-500/35'
                : 'bg-[#151b27] border-slate-200/[0.07] hover:border-slate-200/[0.14]'
            }`}
          >
            <div className="flex items-center justify-between text-[11px] text-sky-300 font-medium">
              <span>Review / Optional</span>
              <span>Tier 3</span>
            </div>
            <AnimatedBytes bytes={report.reviewOptionalBytes} className="text-[19px] font-semibold text-[#edf2f7] block mt-1" />
          </button>
        </div>

        {/* Filter & Preset Toolbar */}
        <div className="flex flex-wrap items-center justify-between gap-2.5">
          <div className="flex flex-wrap items-center gap-2">
            <div className="relative">
              <MagnifyingGlass
                size={14}
                className="absolute left-3 top-1/2 -translate-y-1/2 text-slate-500 pointer-events-none"
              />
              <input
                id="cleaner-search"
                aria-label="Filter suggestions or paths"
                type="search"
                value={search}
                onChange={(e) => setSearch(e.target.value)}
                placeholder="Filter suggestions or paths..."
                className="h-[34px] w-[220px] pl-8 pr-3 rounded-lg bg-[#0b0e14] border border-slate-200/[0.12] text-[12px] text-[#edf2f7] placeholder:text-slate-500"
              />
            </div>

            <div className="flex items-center gap-1.5">
              <Funnel size={14} className="text-slate-500" />
              <select
                aria-label="Filter by category"
                value={categoryFilter}
                onChange={(e) => setCategoryFilter(e.target.value)}
                className="h-[34px] px-2.5 rounded-lg bg-[#0b0e14] border border-slate-200/[0.12] text-[12px] text-slate-200"
              >
                <option value="ALL">All Categories</option>
                {categories.map((cat) => (
                  <option key={cat} value={cat}>
                    {formatCategoryLabel(cat)}
                  </option>
                ))}
              </select>
            </div>
          </div>

          <div className="flex items-center gap-1.5 text-[12px]">
            <button
              type="button"
              onClick={() => onSelectPreset('safe')}
              className="cs-btn h-[34px] px-2.5 rounded-lg bg-[#171d2a] hover:bg-[#1d2534] border border-slate-200/[0.08] text-emerald-300"
            >
              Select Safe
            </button>
            <button
              type="button"
              onClick={() => onSelectPreset('safe-regen')}
              className="cs-btn h-[34px] px-2.5 rounded-lg bg-[#171d2a] hover:bg-[#1d2534] border border-slate-200/[0.08] text-slate-200"
            >
              Safe + Caches
            </button>
            <button
              type="button"
              onClick={() => onSelectPreset('none')}
              className="cs-btn h-[34px] px-2.5 rounded-lg bg-[#171d2a] hover:bg-[#1d2534] border border-slate-200/[0.08] text-slate-400"
            >
              Clear
            </button>
          </div>
        </div>
      </div>

      {/* Recommendations List */}
      <div className="flex-1 overflow-y-auto px-6 py-4 space-y-2">
        {visibleCandidates.length === 0 ? (
          <div className="rounded-xl bg-[#111620] border border-slate-200/[0.07] p-10 text-center text-[13px] text-slate-400">
            No cleanup items match your current filter.
          </div>
        ) : (
          visibleCandidates.map((cand, idx) => {
            const isChecked = selectedIds.has(cand.id);
            const disabled = cand.isExcluded || cand.isProtected || !cand.canDeleteDirectly;

            return (
              <motion.div
                key={cand.id}
                initial={{ opacity: 0, transform: 'translateY(5px)' }}
                animate={{ opacity: 1, transform: 'translateY(0px)' }}
                transition={{
                  duration: 0.18,
                  delay: Math.min(idx * 0.015, 0.18),
                  ease: [0.23, 1, 0.32, 1],
                }}
                className={`rounded-xl border px-4 py-3 flex items-start justify-between gap-4 ${
                  cand.isExcluded
                    ? 'bg-[#0e121a] border-slate-200/[0.04] opacity-55'
                    : isChecked && !disabled
                      ? 'bg-[#141c28] border-emerald-500/35'
                      : 'bg-[#111620] border-slate-200/[0.07]'
                }`}
              >
                <div className="flex items-start gap-3 min-w-0 flex-1">
                  <button
                    type="button"
                    disabled={disabled}
                    onClick={() => onToggleSelect(cand.id)}
                    aria-label={`Select ${cand.title}`}
                    className="mt-0.5 text-slate-400 hover:text-emerald-400 disabled:opacity-30 disabled:cursor-not-allowed shrink-0"
                  >
                    {isChecked && !disabled ? (
                      <CheckSquare size={20} weight="fill" className="text-emerald-400" />
                    ) : (
                      <Square size={20} />
                    )}
                  </button>

                  <div className="min-w-0 flex-1 space-y-1">
                    <div className="flex flex-wrap items-center gap-2">
                      <span className="text-[13px] font-semibold text-[#edf2f7]">{cand.title}</span>
                      <span
                        className={`px-1.5 py-0.5 rounded text-[10px] font-medium ${
                          cand.tier === 'SafeRecommended'
                            ? 'bg-emerald-500/12 text-emerald-300'
                            : cand.tier === 'RegenerableDevAndCache'
                              ? 'bg-amber-500/12 text-amber-300'
                              : cand.tier === 'ManualGuidedOnly'
                                ? 'bg-rose-500/12 text-rose-300'
                                : 'bg-sky-500/12 text-sky-300'
                        }`}
                      >
                        {formatCategoryLabel(cand.category)}
                      </span>
                      {cand.requiresAdmin && (
                        <span className="px-1.5 py-0.5 rounded text-[10px] bg-slate-800 text-slate-300 inline-flex items-center gap-1">
                          <LockKey size={10} />
                          Admin
                        </span>
                      )}
                      {cand.isProtected && (
                        <span className="px-1.5 py-0.5 rounded text-[10px] bg-rose-500/15 text-rose-300 inline-flex items-center gap-1">
                          <ShieldCheck size={11} />
                          {cand.protectionReason ?? 'Protected'}
                        </span>
                      )}
                      {cand.isExcluded && (
                        <span className="px-1.5 py-0.5 rounded text-[10px] bg-slate-800 text-slate-400">
                          Excluded
                        </span>
                      )}
                    </div>

                    <div className="text-[11px] font-mono-num text-slate-500 truncate">{cand.path}</div>
                    <p className="text-[12px] text-slate-300">{cand.detectionReason}</p>
                  </div>
                </div>

                <div className="flex items-center gap-3 shrink-0">
                  <div className="text-right">
                    <div className="font-mono-num text-[14px] font-semibold text-[#edf2f7]">
                      {formatBytes(cand.bytes)}
                    </div>
                    <div className="font-mono-num text-[11px] text-slate-500">
                      {formatNumber(cand.fileCount)} files
                    </div>
                  </div>

                  {!cand.isExcluded && !cand.isProtected && (
                    <button
                      type="button"
                      onClick={() => onExcludeCandidate(cand)}
                      title="Exclude forever (add to Safety Rules)"
                      className="cs-btn h-[34px] px-2.5 rounded-lg bg-[#171d2a] hover:bg-emerald-500/15 border border-slate-200/[0.08] hover:border-emerald-500/30 text-[12px] text-slate-300 hover:text-emerald-300 flex items-center gap-1.5"
                    >
                      <ShieldPlus size={14} />
                      Exclude
                    </button>
                  )}
                </div>
              </motion.div>
            );
          })
        )}
      </div>

      {/* Sticky Action Bar */}
      <div className="px-6 py-3.5 border-t border-slate-200/[0.08] bg-[#111620] flex flex-wrap items-center justify-between gap-4 shrink-0">
        <div className="flex items-center gap-5">
          <div>
            <span className="text-[11px] text-slate-400 block">Selected to Clean ({selectedCount} items)</span>
            <AnimatedBytes bytes={selectedBytes} className="text-[18px] font-semibold text-emerald-400" />
          </div>

          <label
            htmlFor="permanent-delete-checkbox"
            className="flex items-center gap-2 text-[12px] text-slate-300 cursor-pointer"
          >
            <input
              id="permanent-delete-checkbox"
              type="checkbox"
              checked={permanentDelete}
              onChange={(e) => setPermanentDelete(e.target.checked)}
              className="w-4 h-4 accent-emerald-500 rounded"
            />
            <span>Permanent Delete (bypass Recycle Bin)</span>
          </label>
        </div>

        <button
          type="button"
          disabled={selectedCount === 0}
          onClick={() => onStartClean(permanentDelete)}
          className="cs-btn min-h-[42px] px-5 py-2 rounded-lg bg-emerald-500 hover:bg-emerald-400 disabled:opacity-40 disabled:cursor-not-allowed text-[#07110d] font-semibold text-[13px] flex items-center gap-2"
        >
          <Trash size={16} weight="bold" />
          Clean {selectedCount > 0 ? formatBytes(selectedBytes) : 'Selected'}
        </button>
      </div>
    </div>
  );
}
