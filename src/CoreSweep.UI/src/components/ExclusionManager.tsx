import { useState } from 'react';
import { Lock, Plus, ShieldCheck, Trash } from '@phosphor-icons/react';
import type { ExclusionConfig } from '../types/ipc';
import { formatDate } from '../utils/format';

interface ExclusionManagerProps {
  config: ExclusionConfig;
  onAddRule: (pattern: string, matchType: 'ExactPath' | 'PathPrefix' | 'Glob', note?: string) => void;
  onRemoveRule: (id: string) => void;
  onUpdateShields: (shields: Omit<ExclusionConfig, 'rules'>) => void;
}

const IMMUTABLE_RULES = [
  'Windows OS core (System32, SysWOW64, WinSxS direct access, Boot, servicing, Fonts)',
  'Kernel & system files (hiberfil.sys, pagefile.sys, swapfile.sys, NTUSER.DAT, $MFT)',
  'NTFS Reparse Points / Junctions (Documents and Settings, AppData\\Local\\Application Data)',
  'Windows\\Installer direct writes (only COM-verified unreferenced patches permitted)',
  'SoftwareDistribution & $WinREAgent automatically locked when RebootPending is active',
  'Folders containing DO NOT DELETE, _KEEP, or PRIORITY HIGH markers',
];

export function ExclusionManager({
  config,
  onAddRule,
  onRemoveRule,
  onUpdateShields,
}: ExclusionManagerProps) {
  const [pattern, setPattern] = useState('');
  const [matchType, setMatchType] = useState<'PathPrefix' | 'ExactPath' | 'Glob'>('PathPrefix');
  const [note, setNote] = useState('');

  const handleSubmit = (e: React.FormEvent) => {
    e.preventDefault();
    if (!pattern.trim()) return;
    onAddRule(pattern.trim(), matchType, note.trim() || undefined);
    setPattern('');
    setNote('');
  };

  const toggleShield = (key: keyof Omit<ExclusionConfig, 'rules'>) => {
    onUpdateShields({
      protectActiveBrowsers: config.protectActiveBrowsers,
      protectPersonalLibraries: config.protectPersonalLibraries,
      protectGameSaves: config.protectGameSaves,
      protectHibernation: config.protectHibernation,
      [key]: !config[key],
    });
  };

  const shieldItems: Array<{
    key: keyof Omit<ExclusionConfig, 'rules'>;
    title: string;
    desc: string;
  }> = [
    {
      key: 'protectActiveBrowsers',
      title: 'Protect Active Browser Profiles',
      desc: 'Never delete bookmarks, cookies, history, or extensions from actively used browsers (e.g., Opera GX, Chrome).',
    },
    {
      key: 'protectPersonalLibraries',
      title: 'Protect Personal Media & Documents',
      desc: 'Blocks deletion of photos, videos, audio, and documents inside Pictures, Videos, Music, and OneDrive.',
    },
    {
      key: 'protectGameSaves',
      title: 'Protect Game Saves & Profiles',
      desc: 'Preserves Saved Games, My Games, and local emulator/game save folders.',
    },
    {
      key: 'protectHibernation',
      title: 'Preserve Hibernation (hiberfil.sys)',
      desc: 'Keeps Windows Hibernate & Fast Startup intact and blocks any hibernation removal.',
    },
  ];

  return (
    <div className="h-full overflow-y-auto px-7 py-6 space-y-6">
      <div>
        <h2 className="text-[20px] font-semibold tracking-tight text-[#edf2f7]">
          Multi-Layer Safety & Exclusions
        </h2>
        <p className="mt-1 text-[13px] text-slate-400">
          Every deletion request passes through 4 backend validation layers before touching disk.
        </p>
      </div>

      {/* Layer 3 Configurable Protection Shields */}
      <section className="space-y-3">
        <h3 className="text-[13px] font-semibold text-slate-200">
          Context Protection Shields (Layer 3)
        </h3>
        <div className="grid grid-cols-1 md:grid-cols-2 gap-3">
          {shieldItems.map((s) => {
            const enabled = config[s.key];
            return (
              <div
                key={s.key}
                className="rounded-xl bg-[#111620] border border-slate-200/[0.08] p-4 flex items-start justify-between gap-4"
              >
                <div className="space-y-1">
                  <div className="flex items-center gap-2 text-[13px] font-semibold text-[#edf2f7]">
                    <ShieldCheck
                      size={16}
                      weight="fill"
                      className={enabled ? 'text-emerald-400' : 'text-slate-500'}
                    />
                    {s.title}
                  </div>
                  <p className="text-[12px] text-slate-400 leading-relaxed">{s.desc}</p>
                </div>
                <button
                  type="button"
                  role="switch"
                  aria-checked={enabled}
                  aria-label={s.title}
                  onClick={() => toggleShield(s.key)}
                  className={`cs-btn shrink-0 w-11 h-6 rounded-full p-0.5 transition-colors ${
                    enabled ? 'bg-emerald-500' : 'bg-slate-700'
                  }`}
                >
                  <span
                    className={`block w-5 h-5 rounded-full bg-[#edf2f7] transition-transform duration-150 ${
                      enabled ? 'translate-x-5' : 'translate-x-0'
                    }`}
                  />
                </button>
              </div>
            );
          })}
        </div>
      </section>

      {/* Layer 4 Custom Exclusions */}
      <section className="space-y-3">
        <h3 className="text-[13px] font-semibold text-slate-200">
          Custom Exclusions (Layer 4)
        </h3>

        <form
          onSubmit={handleSubmit}
          className="rounded-xl bg-[#111620] border border-slate-200/[0.08] p-4 grid grid-cols-1 md:grid-cols-[1fr_160px_200px_auto] gap-3 items-end"
        >
          <div className="space-y-1.5">
            <label htmlFor="excl-pattern" className="block text-[12px] font-medium text-slate-300">
              Folder, File Path, or Glob Pattern
            </label>
            <input
              id="excl-pattern"
              type="text"
              value={pattern}
              onChange={(e) => setPattern(e.target.value)}
              placeholder="e.g. C:\Users\aritr\Downloads\_KEEP"
              className="w-full h-[38px] px-3 rounded-lg bg-[#0b0e14] border border-slate-200/[0.12] text-[12px] text-[#edf2f7] placeholder:text-slate-500 font-mono-num"
            />
          </div>

          <div className="space-y-1.5">
            <label htmlFor="excl-type" className="block text-[12px] font-medium text-slate-300">
              Match Type
            </label>
            <select
              id="excl-type"
              value={matchType}
              onChange={(e) => setMatchType(e.target.value as typeof matchType)}
              className="w-full h-[38px] px-2.5 rounded-lg bg-[#0b0e14] border border-slate-200/[0.12] text-[12px] text-slate-200"
            >
              <option value="PathPrefix">Folder & Subtree</option>
              <option value="ExactPath">Exact Path</option>
              <option value="Glob">Glob Pattern</option>
            </select>
          </div>

          <div className="space-y-1.5">
            <label htmlFor="excl-note" className="block text-[12px] font-medium text-slate-300">
              Note (Optional)
            </label>
            <input
              id="excl-note"
              type="text"
              value={note}
              onChange={(e) => setNote(e.target.value)}
              placeholder="Reason..."
              className="w-full h-[38px] px-3 rounded-lg bg-[#0b0e14] border border-slate-200/[0.12] text-[12px] text-[#edf2f7] placeholder:text-slate-500"
            />
          </div>

          <button
            type="submit"
            disabled={!pattern.trim()}
            className="cs-btn h-[38px] px-4 rounded-lg bg-emerald-500 hover:bg-emerald-400 disabled:opacity-40 text-[#07110d] font-semibold text-[12px] flex items-center justify-center gap-1.5"
          >
            <Plus size={15} weight="bold" />
            Add Rule
          </button>
        </form>

        <div className="rounded-xl bg-[#111620] border border-slate-200/[0.08] overflow-hidden">
          {config.rules.length === 0 ? (
            <div className="p-6 text-center text-[13px] text-slate-500">
              No custom exclusion rules added yet. Click &ldquo;Exclude&rdquo; on any item in Storage Tree or Smart Cleanup.
            </div>
          ) : (
            <div className="divide-y divide-slate-200/[0.06]">
              {config.rules.map((r) => (
                <div key={r.id} className="px-4 py-3 flex items-center justify-between gap-4">
                  <div className="min-w-0">
                    <div className="flex items-center gap-2">
                      <span className="font-mono-num text-[12px] text-[#edf2f7] truncate">
                        {r.pattern}
                      </span>
                      <span className="px-1.5 py-0.5 rounded text-[10px] bg-slate-800 text-slate-300">
                        {r.matchType}
                      </span>
                    </div>
                    <div className="text-[11px] text-slate-500 mt-0.5">
                      {r.note ? `${r.note} · ` : ''}Added {formatDate(r.createdUnixMs)}
                    </div>
                  </div>
                  <button
                    type="button"
                    aria-label={`Remove exclusion ${r.pattern}`}
                    onClick={() => onRemoveRule(r.id)}
                    className="cs-btn w-8 h-8 rounded-md flex items-center justify-center text-slate-400 hover:text-rose-300 hover:bg-rose-500/12"
                  >
                    <Trash size={15} />
                  </button>
                </div>
              ))}
            </div>
          )}
        </div>
      </section>

      {/* Layer 1 & 2 Immutable OS Guards */}
      <section className="space-y-3">
        <h3 className="text-[13px] font-semibold text-slate-200 flex items-center gap-2">
          <Lock size={15} className="text-rose-400" />
          Immutable Core Safety Rules (Layers 1 &amp; 2 — Always Enforced)
        </h3>
        <div className="rounded-xl bg-[#111620] border border-slate-200/[0.08] p-4 space-y-2">
          {IMMUTABLE_RULES.map((rule) => (
            <div key={rule} className="flex items-start gap-2.5 text-[12px] text-slate-300">
              <span className="w-1.5 h-1.5 rounded-full bg-rose-400 mt-1.5 shrink-0" />
              <span>{rule}</span>
            </div>
          ))}
        </div>
      </section>
    </div>
  );
}
