import { ArrowSquareOut, CheckCircle, Copy, Wrench } from '@phosphor-icons/react';
import type { RemediationGuide } from '../types/ipc';
import { formatBytes } from '../utils/format';

interface RemediationHubProps {
  guides: RemediationGuide[];
  onExecuteAction: (actionKind: string, target: string) => void;
}

export function RemediationHub({ guides, onExecuteAction }: RemediationHubProps) {
  return (
    <div className="h-full overflow-y-auto px-7 py-6 space-y-5">
      <div>
        <h2 className="text-[20px] font-semibold tracking-tight text-[#edf2f7]">
          Guided Manual Remediation
        </h2>
        <p className="mt-1 text-[13px] text-slate-400 max-w-[68ch]">
          These items only appear when direct automated deletion is blocked by Windows locks, active browser protection, pending update reboots, or OS safety boundaries.
        </p>
      </div>

      {guides.length === 0 ? (
        <div className="rounded-xl bg-[#111620] border border-slate-200/[0.08] p-10 text-center space-y-2">
          <CheckCircle size={28} className="text-emerald-400 mx-auto" />
          <h3 className="text-[15px] font-semibold text-[#edf2f7]">
            No Manual Interventions Needed
          </h3>
          <p className="text-[13px] text-slate-400">
            Everything detected so far can be cleaned automatically by CoreSweep, or no blocked items remain.
          </p>
        </div>
      ) : (
        <div className="space-y-4">
          {guides.map((g) => (
            <div
              key={g.id}
              className="rounded-xl bg-[#111620] border border-amber-500/25 p-5 space-y-4"
            >
              <div className="flex flex-wrap items-start justify-between gap-4">
                <div className="flex items-start gap-3">
                  <div className="w-9 h-9 rounded-lg bg-amber-500/12 border border-amber-500/25 flex items-center justify-center text-amber-400 shrink-0">
                    <Wrench size={18} />
                  </div>
                  <div>
                    <h3 className="text-[15px] font-semibold text-[#edf2f7]">{g.title}</h3>
                    <p className="text-[12px] text-slate-300 mt-1 max-w-[70ch]">{g.whyManual}</p>
                    <p className="text-[11px] font-mono-num text-slate-500 mt-1 break-all">
                      {g.targetPath}
                    </p>
                  </div>
                </div>

                {g.estimatedBytes > 0 && (
                  <span className="px-2.5 py-1 rounded-lg bg-amber-500/12 border border-amber-500/25 font-mono-num text-[13px] font-semibold text-amber-300">
                    {formatBytes(g.estimatedBytes)}
                  </span>
                )}
              </div>

              <ol className="space-y-2 pl-5 list-decimal text-[13px] text-slate-200">
                {g.steps.map((step, idx) => (
                  <li key={idx} className="leading-relaxed">
                    {step}
                  </li>
                ))}
              </ol>

              {g.actions.length > 0 && (
                <div className="flex flex-wrap items-center gap-2.5 pt-1">
                  {g.actions.map((act, idx) => (
                    <button
                      key={idx}
                      type="button"
                      onClick={() => onExecuteAction(act.actionKind, act.target)}
                      className="cs-btn min-h-[38px] px-3.5 py-1.5 rounded-lg bg-[#171d2a] hover:bg-[#1d2534] border border-slate-200/[0.12] text-[#edf2f7] text-[12px] font-medium flex items-center gap-2"
                    >
                      {act.actionKind === 'CopyCommand' ? (
                        <Copy size={14} className="text-emerald-400" />
                      ) : (
                        <ArrowSquareOut size={14} className="text-emerald-400" />
                      )}
                      {act.label}
                    </button>
                  ))}
                </div>
              )}
            </div>
          ))}
        </div>
      )}
    </div>
  );
}
