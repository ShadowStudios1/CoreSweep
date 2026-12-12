import { useState } from 'react';
import {
  ArrowRight,
  Cpu,
  FolderSimple,
  HardDrive,
  Lightning,
  MagnifyingGlass,
  StopCircle,
  Warning,
} from '@phosphor-icons/react';
import { motion } from 'motion/react';
import type { DriveScanSummary, DriveSummary, ScanProgressEvent } from '../types/ipc';
import { formatBytes, formatDuration, formatNumber } from '../utils/format';
import { AnimatedBytes } from './AnimatedCounter';

interface DriveOverviewProps {
  drives: DriveSummary[];
  isElevated: boolean;
  isScanning: boolean;
  scanProgress: ScanProgressEvent | null;
  lastScan: DriveScanSummary | null;
  onStartScan: (path: string, preferMft: boolean) => void;
  onCancelScan: () => void;
  onOpenExplorer: () => void;
  onRunAnalyze: () => void;
  isAnalyzing: boolean;
}

export function DriveOverview({
  drives,
  isElevated,
  isScanning,
  scanProgress,
  lastScan,
  onStartScan,
  onCancelScan,
  onOpenExplorer,
  onRunAnalyze,
  isAnalyzing,
}: DriveOverviewProps) {
  const [customPath, setCustomPath] = useState('');

  const handleCustomScan = (e: React.FormEvent) => {
    e.preventDefault();
    if (!customPath.trim() || isScanning) return;
    onStartScan(customPath.trim(), false);
  };

  return (
    <div className="h-full overflow-y-auto px-7 py-6 space-y-6">
      {/* Header */}
      <div className="flex flex-wrap items-end justify-between gap-4">
        <div>
          <h2 className="text-[22px] font-semibold tracking-tight text-[#edf2f7]">
            Storage Volumes & Deep Scan
          </h2>
          <p className="mt-1 text-[13px] text-slate-400 max-w-[65ch]">
            Reads the NTFS Master File Table ($MFT) directly at kernel-volume speed, then cross-checks live Windows Registry, COM, and project manifests.
          </p>
        </div>

        {!isElevated && (
          <div className="flex items-center gap-2 px-3 py-2 rounded-lg bg-amber-500/10 border border-amber-500/25 text-amber-200 text-[12px]">
            <Warning size={16} weight="bold" className="text-amber-400 shrink-0" />
            <span>Running without Admin: falling back to Win32 parallel scan.</span>
          </div>
        )}
      </div>

      {/* Live Scan Telemetry Banner */}
      {isScanning && scanProgress && (
        <motion.div
          initial={{ opacity: 0, transform: 'translateY(-6px)' }}
          animate={{ opacity: 1, transform: 'translateY(0px)' }}
          transition={{ duration: 0.2, ease: [0.23, 1, 0.32, 1] }}
          className="rounded-xl bg-[#111620] border border-emerald-500/30 p-5 space-y-4"
        >
          <div className="flex items-center justify-between gap-4">
            <div className="flex items-center gap-3">
              <div className="w-9 h-9 rounded-lg bg-emerald-500/15 flex items-center justify-center text-emerald-400">
                <Lightning size={20} weight="fill" />
              </div>
              <div>
                <div className="flex items-center gap-2">
                  <span className="text-[14px] font-semibold text-[#edf2f7]">
                    Scanning {scanProgress.driveRoot}
                  </span>
                  <span className="px-2 py-0.5 rounded text-[11px] font-mono-num bg-emerald-500/15 text-emerald-300">
                    {scanProgress.engine}
                  </span>
                </div>
                <p className="text-[12px] text-slate-400 mt-0.5">{scanProgress.phase}</p>
              </div>
            </div>

            <button
              type="button"
              onClick={onCancelScan}
              className="cs-btn min-h-[38px] px-3 py-1.5 rounded-lg bg-rose-500/12 border border-rose-500/30 text-rose-300 text-[12px] font-medium flex items-center gap-1.5 hover:bg-rose-500/20"
            >
              <StopCircle size={16} />
              Cancel Scan
            </button>
          </div>

          {/* Progress track */}
          <div className="h-2 rounded-full bg-slate-800 overflow-hidden">
            <div
              className="h-full bg-emerald-500 rounded-full transition-[width] duration-150 ease-out"
              style={{ width: `${Math.max(4, Math.min(100, scanProgress.percentComplete || 15))}%` }}
            />
          </div>

          <div className="grid grid-cols-3 gap-4 pt-1 text-[12px]">
            <div>
              <span className="text-slate-500 block">Records Parsed</span>
              <span className="font-mono-num text-[14px] text-[#edf2f7] font-medium">
                {formatNumber(scanProgress.recordsProcessed)}
              </span>
            </div>
            <div>
              <span className="text-slate-500 block">Throughput</span>
              <span className="font-mono-num text-[14px] text-emerald-400 font-medium">
                {formatNumber(scanProgress.recordsPerSecond)} rec/s
              </span>
            </div>
            <div>
              <span className="text-slate-500 block">Elapsed</span>
              <span className="font-mono-num text-[14px] text-[#edf2f7] font-medium">
                {formatDuration(scanProgress.elapsedMs)}
              </span>
            </div>
          </div>
        </motion.div>
      )}

      {/* Drive Cards */}
      <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
        {drives.map((d) => {
          const isLastScanned = lastScan?.rootPath.startsWith(d.rootPath);
          return (
            <div
              key={d.rootPath}
              className="rounded-xl bg-[#111620] border border-slate-200/[0.08] p-5 flex flex-col justify-between gap-5"
            >
              <div className="flex items-start justify-between gap-4">
                <div className="flex items-center gap-3.5">
                  <div className="w-11 h-11 rounded-xl bg-[#171d2a] border border-slate-200/[0.08] flex items-center justify-center text-emerald-400">
                    <HardDrive size={22} />
                  </div>
                  <div>
                    <div className="flex items-center gap-2">
                      <h3 className="text-[16px] font-semibold text-[#edf2f7]">
                        {d.label} ({d.letter}:)
                      </h3>
                      {d.isSystemDrive && (
                        <span className="px-1.5 py-0.5 rounded text-[10px] font-medium bg-slate-800 text-slate-300 border border-slate-200/[0.08]">
                          OS Drive
                        </span>
                      )}
                    </div>
                    <div className="mt-1 flex items-center gap-2 text-[12px] text-slate-400">
                      <span className="font-mono-num">{d.fileSystem}</span>
                      <span>·</span>
                      <span>{d.driveType}</span>
                      {d.supportsNtfsMft && isElevated && (
                        <>
                          <span>·</span>
                          <span className="text-emerald-400 font-medium inline-flex items-center gap-1">
                            <Lightning size={12} weight="fill" />
                            $MFT Direct Ready
                          </span>
                        </>
                      )}
                    </div>
                  </div>
                </div>

                <div className="text-right">
                  <div className="text-[16px] font-semibold font-mono-num text-[#edf2f7]">
                    {formatBytes(d.freeBytes)}
                  </div>
                  <div className="text-[11px] text-slate-400">
                    free of {formatBytes(d.totalBytes)}
                  </div>
                </div>
              </div>

              {/* Capacity gauge */}
              <div className="space-y-2">
                <div className="h-2 rounded-full bg-[#1a2232] overflow-hidden">
                  <div
                    className={`h-full rounded-full transition-[width] duration-300 ease-out ${
                      d.usedPercent > 88 ? 'bg-rose-500' : d.usedPercent > 75 ? 'bg-amber-500' : 'bg-emerald-500'
                    }`}
                    style={{ width: `${d.usedPercent}%` }}
                  />
                </div>
                <div className="flex items-center justify-between text-[12px] text-slate-400 font-mono-num">
                  <span>Used: {formatBytes(d.usedBytes)} ({d.usedPercent}%)</span>
                  <span>Free: {formatBytes(d.freeBytes)}</span>
                </div>
              </div>

              <div className="flex items-center gap-2.5 pt-1">
                <button
                  type="button"
                  disabled={isScanning}
                  onClick={() => onStartScan(d.rootPath, true)}
                  className="cs-btn flex-1 min-h-[42px] px-4 py-2 rounded-lg bg-emerald-500 hover:bg-emerald-400 disabled:opacity-50 text-[#07110d] font-semibold text-[13px] flex items-center justify-center gap-2"
                >
                  <MagnifyingGlass size={16} weight="bold" />
                  {isLastScanned ? `Rescan ${d.letter}: Drive` : `Deep Scan ${d.letter}: Drive`}
                </button>

                {isLastScanned && (
                  <button
                    type="button"
                    onClick={onOpenExplorer}
                    className="cs-btn min-h-[42px] px-3.5 py-2 rounded-lg bg-[#171d2a] hover:bg-[#1d2534] border border-slate-200/[0.1] text-[#edf2f7] text-[13px] font-medium flex items-center gap-1.5"
                  >
                    Explore Tree
                    <ArrowRight size={15} />
                  </button>
                )}
              </div>
            </div>
          );
        })}
      </div>

      {/* Last Scan Snapshot */}
      {lastScan && !isScanning && (
        <motion.div
          initial={{ opacity: 0, transform: 'translateY(6px)' }}
          animate={{ opacity: 1, transform: 'translateY(0px)' }}
          transition={{ duration: 0.22, ease: [0.23, 1, 0.32, 1] }}
          className="rounded-xl bg-[#111620] border border-slate-200/[0.08] p-5"
        >
          <div className="flex flex-wrap items-center justify-between gap-4 pb-4 border-b border-slate-200/[0.07]">
            <div className="flex items-center gap-3">
              <div className="w-9 h-9 rounded-lg bg-emerald-500/12 border border-emerald-500/25 flex items-center justify-center text-emerald-400">
                <Cpu size={19} />
              </div>
              <div>
                <h3 className="text-[14px] font-semibold text-[#edf2f7]">
                  Last Scan Summary — {lastScan.rootPath}
                </h3>
                <p className="text-[12px] text-slate-400">
                  Engine: <span className="text-emerald-300 font-medium">{lastScan.engineUsed}</span> · Completed in{' '}
                  <span className="font-mono-num text-slate-200">{formatDuration(lastScan.elapsedMs)}</span>
                </p>
              </div>
            </div>

            <div className="flex items-center gap-2.5">
              <button
                type="button"
                onClick={onOpenExplorer}
                className="cs-btn min-h-[40px] px-4 py-2 rounded-lg bg-[#171d2a] hover:bg-[#1d2534] border border-slate-200/[0.1] text-[#edf2f7] text-[13px] font-medium"
              >
                Open Storage Tree
              </button>
              <button
                type="button"
                disabled={isAnalyzing}
                onClick={onRunAnalyze}
                className="cs-btn min-h-[40px] px-4 py-2 rounded-lg bg-emerald-500 hover:bg-emerald-400 disabled:opacity-50 text-[#07110d] text-[13px] font-semibold flex items-center gap-2"
              >
                <Lightning size={16} weight="bold" />
                {isAnalyzing ? 'Analyzing System...' : 'Run Smart Cleanup Analysis'}
              </button>
            </div>
          </div>

          <div className="grid grid-cols-2 sm:grid-cols-4 gap-4 pt-4">
            <div>
              <span className="text-[11px] text-slate-500 block">Allocated on Disk</span>
              <AnimatedBytes bytes={lastScan.totalAllocatedBytes} className="text-[18px] font-semibold text-[#edf2f7]" />
            </div>
            <div>
              <span className="text-[11px] text-slate-500 block">Total Files</span>
              <span className="font-mono-num text-[18px] font-semibold text-[#edf2f7]">
                {formatNumber(lastScan.totalFiles)}
              </span>
            </div>
            <div>
              <span className="text-[11px] text-slate-500 block">Total Folders</span>
              <span className="font-mono-num text-[18px] font-semibold text-[#edf2f7]">
                {formatNumber(lastScan.totalDirectories)}
              </span>
            </div>
            <div>
              <span className="text-[11px] text-slate-500 block">Reparse Junctions Skipped</span>
              <span className="font-mono-num text-[18px] font-semibold text-slate-300">
                {formatNumber(lastScan.skippedReparsePoints)}
              </span>
            </div>
          </div>
        </motion.div>
      )}

      {/* Targeted Folder Scan */}
      <form
        onSubmit={handleCustomScan}
        className="rounded-xl bg-[#111620] border border-slate-200/[0.08] p-4 flex flex-wrap items-end gap-3"
      >
        <div className="flex-1 min-w-[260px] space-y-1.5">
          <label htmlFor="custom-scan-path" className="block text-[12px] font-medium text-slate-300">
            Targeted Folder Scan (Optional)
          </label>
          <input
            id="custom-scan-path"
            type="text"
            value={customPath}
            onChange={(e) => setCustomPath(e.target.value)}
            placeholder="e.g. C:\Users\aritr\Downloads"
            className="w-full h-[40px] px-3 rounded-lg bg-[#0b0e14] border border-slate-200/[0.12] text-[13px] text-[#edf2f7] placeholder:text-slate-500 font-mono-num"
          />
        </div>
        <button
          type="submit"
          disabled={isScanning || !customPath.trim()}
          className="cs-btn h-[40px] px-4 rounded-lg bg-[#171d2a] hover:bg-[#1d2534] disabled:opacity-45 border border-slate-200/[0.12] text-[#edf2f7] text-[13px] font-medium flex items-center gap-2"
        >
          <FolderSimple size={16} />
          Scan Folder
        </button>
      </form>
    </div>
  );
}
