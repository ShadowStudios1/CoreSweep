import { useEffect } from 'react';
import { CheckCircle, ShieldCheck, Trash, Warning, X } from '@phosphor-icons/react';
import { AnimatePresence, motion } from 'motion/react';
import type { CleanExecutionResult, CleanProgressEvent } from '../types/ipc';
import { formatBytes, formatDuration, formatNumber } from '../utils/format';
import { AnimatedBytes } from './AnimatedCounter';

interface CleanModalProps {
  open: boolean;
  phase: 'confirm' | 'running' | 'done';
  itemCount: number;
  estimatedBytes: number;
  permanentDelete: boolean;
  onChangePermanent: (permanent: boolean) => void;
  canRecycle: boolean;
  targets: {title:string;path:string;bytes:number}[];
  customLabel?: string;
  progress: CleanProgressEvent | null;
  result: CleanExecutionResult | null;
  onConfirm: () => void;
  onClose: () => void;
  onOpenGuides: () => void;
}

export function CleanModal({
  open,
  phase,
  itemCount,
  estimatedBytes,
  permanentDelete, onChangePermanent, canRecycle, targets,
  customLabel,
  progress,
  result,
  onConfirm,
  onClose,
  onOpenGuides,
}: CleanModalProps) {
  useEffect(() => {
    if (!open || phase === 'running') return;
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') onClose();
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [open, phase, onClose]);

  return (
    <AnimatePresence>
      {open && (
        <motion.div
          role="dialog"
          aria-modal="true"
          aria-label="Cleanup execution"
          initial={{ opacity: 0 }}
          animate={{ opacity: 1 }}
          exit={{ opacity: 0 }}
          transition={{ duration: 0.16 }}
          className="fixed inset-0 z-50 bg-black/65 backdrop-blur-sm flex items-center justify-center p-4"
        >
          <motion.div
            initial={{ opacity: 0, transform: 'scale(0.96) translateY(8px)' }}
            animate={{ opacity: 1, transform: 'scale(1) translateY(0px)' }}
            exit={{ opacity: 0, transform: 'scale(0.96) translateY(6px)' }}
            transition={{ duration: 0.2, ease: [0.23, 1, 0.32, 1] }}
            className="w-full max-w-[560px] max-h-[94vh] overflow-y-auto rounded-2xl bg-[#111620] border border-slate-200/[0.12] shadow-2xl"
          >
            {/* Header */}
            <div className="px-6 py-4 border-b border-slate-200/[0.07] flex items-center justify-between">
              <div className="flex items-center gap-2.5">
                {phase === 'done' ? (
                  <CheckCircle size={20} weight="fill" className="text-emerald-400" />
                ) : (
                  <ShieldCheck size={20} weight="fill" className="text-emerald-400" />
                )}
                <h3 className="text-[16px] font-semibold text-[#edf2f7]">
                  {phase === 'confirm'
                    ? 'Review before removing files'
                    : phase === 'running'
                      ? 'Removing selected files…'
                      : 'Cleanup finished'}
                </h3>
              </div>
              {phase !== 'running' && (
                <button
                  type="button"
                  aria-label="Close modal"
                  onClick={onClose}
                  className="cs-btn w-8 h-8 rounded-lg flex items-center justify-center text-slate-400 hover:text-slate-100 hover:bg-slate-200/[0.08]"
                >
                  <X size={16} />
                </button>
              )}
            </div>

            {/* Body */}
            <div className="p-6 space-y-5">
              {phase === 'confirm' && (
                <>
                  <div className="rounded-xl bg-[#0b0e14] border border-slate-200/[0.08] p-4 space-y-2">
                    <div className="flex items-center justify-between text-[13px]">
                      <span className="text-slate-400">Your selection</span>
                      <span className="font-semibold text-[#edf2f7] break-all text-right max-w-[80%]">
                        {customLabel ?? `${itemCount} selected items`}
                      </span>
                    </div>
                    <div className="flex items-center justify-between text-[13px]">
                      <span className="text-slate-400">Selected size</span>
                      <span className="font-mono-num font-semibold text-emerald-400">
                        {formatBytes(estimatedBytes)}
                      </span>
                    </div>
                    <div className="flex items-center justify-between text-[13px]">
                      <span className="text-slate-400">How to remove</span>
                      <span className={permanentDelete ? 'text-rose-300 font-medium' : 'text-slate-200'}>
                        {permanentDelete ? 'Delete permanently' : 'Move to Recycle Bin'}
                      </span>
                    </div>
                  </div>

                  {targets.length > 0 && <ul className="max-h-32 overflow-y-auto text-xs text-slate-300 space-y-2 break-all">
                    {targets.map(({title,path,bytes}) => <li key={path}>
                      <b>{title} · {formatBytes(bytes)}</b>
                      <p className="text-slate-400">{path}</p>
                    </li>)}
                  </ul>}
                  <label className="flex gap-3 items-center text-sm">
                    <input type="checkbox" className="accent-rose-400" checked={permanentDelete} disabled={!canRecycle}
                      onChange={e => onChangePermanent(e.target.checked)} /> Delete permanently
                  </label>
                  <p className={permanentDelete ? 'text-rose-300 text-xs' : 'text-slate-300 text-xs'}>
                    {permanentDelete ? 'This cannot be undone. ' + (!canRecycle ? 'Some targets cannot be recycled. Cancel to change your selection.' : '')
                      : 'Space becomes available after you empty the Recycle Bin.'}
                  </p>
                </>
              )}

              {phase === 'running' && (
                <div className="space-y-4">
                  <div className="h-2 rounded-full bg-slate-800 overflow-hidden">
                    <div
                      className="h-full bg-emerald-500 transition-[width] duration-150"
                      style={{
                        width: `${
                          progress && progress.totalItems > 0
                            ? Math.max(8, Math.round((progress.completedItems / progress.totalItems) * 100))
                            : 25
                        }%`,
                      }}
                    />
                  </div>
                  <div className="text-[12px] text-slate-300 truncate">
                    Processing: <span className="font-medium text-[#edf2f7]">{progress?.currentTarget ?? 'Preparing...'}</span>
                  </div>
                  <div className="flex items-center justify-between text-[12px] text-slate-400 font-mono-num">
                    <span>{formatNumber(progress?.filesRemovedSoFar ?? 0)} files removed</span>
                    <span className="text-emerald-400">{formatBytes(progress?.bytesReclaimedSoFar ?? 0)} processed</span>
                  </div>
                </div>
              )}

              {phase === 'done' && result && (
                <div className="space-y-4">
                  <div className="rounded-xl bg-emerald-500/10 border border-emerald-500/30 p-5 text-center space-y-1">
                    <span className="text-[12px] text-emerald-300 font-medium block">
                      Space freed on this drive
                    </span>
                    <AnimatedBytes
                      bytes={result.netDriveReclaimedBytes}
                      className="text-[30px] font-bold text-[#edf2f7]"
                    />
                    <p className="text-[12px] text-slate-400 font-mono-num">
                      {formatNumber(result.deletedFileCount)} files removed in {formatDuration(result.elapsedMs)}
                    </p>
                  </div>

                  <div className="grid grid-cols-2 gap-3 text-[12px]">
                    <div className="rounded-lg bg-[#0b0e14] border border-slate-200/[0.07] p-3">
                      <span className="text-slate-500 block">Free space before</span>
                      <span className="font-mono-num text-[14px] text-slate-200 font-medium">
                        {formatBytes(result.driveFreeBeforeBytes)}
                      </span>
                    </div>
                    <div className="rounded-lg bg-[#0b0e14] border border-slate-200/[0.07] p-3">
                      <span className="text-slate-500 block">Free space after</span>
                      <span className="font-mono-num text-[14px] text-emerald-400 font-medium">
                        {formatBytes(result.driveFreeAfterBytes)}
                      </span>
                    </div>
                  </div>

                  {result.outcomes.some(o => o.status !== 'Deleted') && <div className="text-xs text-amber-200 space-y-2 max-h-28 overflow-auto">
                    {result.outcomes.filter(o => o.status !== 'Deleted').map(o => <p key={o.candidateId}>{o.title} — {o.message}</p>)}
                  </div>}
                  {result.followUpGuides.length > 0 && (
                    <div className="rounded-xl bg-amber-500/10 border border-amber-500/25 p-3.5 flex items-center justify-between gap-3">
                      <div className="flex items-center gap-2 text-[12px] text-amber-200">
                        <Warning size={16} className="text-amber-400 shrink-0" />
                        <span>{result.followUpGuides.length} items may need you to close an app first.</span>
                      </div>
                      <button
                        type="button"
                        onClick={() => {
                          onClose();
                          onOpenGuides();
                        }}
                        className="cs-btn shrink-0 px-3 py-1.5 rounded-lg bg-amber-500/20 text-amber-200 text-[12px] font-medium"
                      >
                        View Steps
                      </button>
                    </div>
                  )}
                </div>
              )}
            </div>

            {/* Footer */}
            {phase !== 'running' && (
              <div className="px-6 py-4 border-t border-slate-200/[0.07] flex items-center justify-end gap-2.5 bg-[#0e121a]">
                {phase === 'confirm' ? (
                  <>
                    <button
                      type="button"
                      autoFocus onClick={onClose}
                      className="cs-btn min-h-[38px] px-4 rounded-lg bg-[#171d2a] hover:bg-[#1d2534] border border-slate-200/[0.1] text-slate-200 text-[13px] font-medium"
                    >
                      Cancel
                    </button>
                    <button
                      type="button"
                      disabled={!permanentDelete && !canRecycle} onClick={onConfirm}
                      className={permanentDelete ? "action danger" : "action primary"}
                    >
                      <Trash size={15} weight="bold" />
                      {permanentDelete ? 'Delete permanently' : 'Move to Recycle Bin'}
                    </button>
                  </>
                ) : (
                  <button
                    type="button"
                    onClick={onClose}
                    className="cs-btn min-h-[38px] px-5 rounded-lg bg-emerald-500 hover:bg-emerald-400 text-[#07110d] text-[13px] font-semibold"
                  >
                    Done
                  </button>
                )}
              </div>
            )}
          </motion.div>
        </motion.div>
      )}
    </AnimatePresence>
  );
}
