import { CheckCircle, ClockCounterClockwise } from '@phosphor-icons/react';
import type { AuditLogEntry } from '../types/ipc';
import { formatBytes, formatNumber } from '../utils/format';

interface AuditHistoryProps {
  entries: AuditLogEntry[];
}

export function AuditHistory({ entries }: AuditHistoryProps) {
  return (
    <div className="h-full overflow-y-auto px-7 py-6 space-y-5">
      <div>
        <h2 className="text-[20px] font-semibold tracking-tight text-[#edf2f7]">
          Cleanup Audit History
        </h2>
        <p className="mt-1 text-[13px] text-slate-400">
          Verified record of every cleanup run stored locally under <span className="font-mono-num">%AppData%\CoreSweep\logs</span>.
        </p>
      </div>

      {entries.length === 0 ? (
        <div className="rounded-xl bg-[#111620] border border-slate-200/[0.08] p-10 text-center space-y-2">
          <ClockCounterClockwise size={28} className="text-slate-500 mx-auto" />
          <p className="text-[13px] text-slate-400">No cleanup runs recorded yet.</p>
        </div>
      ) : (
        <div className="space-y-3">
          {entries.map((e) => (
            <div
              key={e.id}
              className="rounded-xl bg-[#111620] border border-slate-200/[0.08] p-4 space-y-3"
            >
              <div className="flex flex-wrap items-center justify-between gap-4">
                <div className="flex items-center gap-2.5">
                  <CheckCircle size={18} weight="fill" className="text-emerald-400" />
                  <span className="text-[14px] font-semibold text-[#edf2f7]">
                    Drive {e.driveRoot} — {new Date(e.timestampUnixMs).toLocaleString()}
                  </span>
                  <span className="px-2 py-0.5 rounded text-[10px] bg-slate-800 text-slate-300">
                    {e.permanentDelete ? 'Permanent' : 'Recycle Bin'}
                  </span>
                </div>
                <span className="font-mono-num text-[15px] font-semibold text-emerald-400">
                  +{formatBytes(e.netReclaimedBytes)}
                </span>
              </div>

              <div className="flex flex-wrap gap-4 text-[12px] text-slate-400 font-mono-num">
                <span>{formatNumber(e.deletedFiles)} files removed</span>
                <span>{e.succeededItems} items cleaned</span>
                {e.blockedItems > 0 && <span className="text-rose-300">{e.blockedItems} blocked by SafetyGuard</span>}
                {e.lockedOrFailedItems > 0 && <span className="text-amber-300">{e.lockedOrFailedItems} locked/manual</span>}
              </div>

              {e.deletedTitles.length > 0 && (
                <div className="text-[11px] text-slate-500 truncate">
                  Cleaned: {e.deletedTitles.slice(0, 6).join(' · ')}
                  {e.deletedTitles.length > 6 ? ` (+${e.deletedTitles.length - 6} more)` : ''}
                </div>
              )}
            </div>
          ))}
        </div>
      )}
    </div>
  );
}
