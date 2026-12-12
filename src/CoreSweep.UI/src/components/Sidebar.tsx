import {
  Broom,
  ClockCounterClockwise,
  FolderOpen,
  HardDrives,
  ShieldCheck,
  Wrench,
} from '@phosphor-icons/react';
import { motion } from 'motion/react';
import type { AppView } from '../types/ipc';
import { formatBytes } from '../utils/format';

interface SidebarProps {
  activeView: AppView;
  onNavigate: (v: AppView) => void;
  isElevated: boolean;
  hasScan: boolean;
  reclaimableBytes: number;
  manualGuideCount: number;
  exclusionCount: number;
}

export function Sidebar({
  activeView,
  onNavigate,
  isElevated,
  hasScan,
  reclaimableBytes,
  manualGuideCount,
  exclusionCount,
}: SidebarProps) {
  const navItems: Array<{
    id: AppView;
    label: string;
    icon: typeof HardDrives;
    badge?: string;
    disabled?: boolean;
  }> = [
    { id: 'drives', label: 'Drives & Scan', icon: HardDrives },
    { id: 'explorer', label: 'Storage Tree', icon: FolderOpen, disabled: !hasScan },
    {
      id: 'cleaner',
      label: 'Smart Cleanup',
      icon: Broom,
      badge: reclaimableBytes > 0 ? formatBytes(reclaimableBytes, 1) : undefined,
      disabled: !hasScan,
    },
    {
      id: 'exclusions',
      label: 'Safety & Rules',
      icon: ShieldCheck,
      badge: exclusionCount > 0 ? String(exclusionCount) : undefined,
    },
    {
      id: 'remediation',
      label: 'Guided Fixes',
      icon: Wrench,
      badge: manualGuideCount > 0 ? String(manualGuideCount) : undefined,
    },
    { id: 'audit', label: 'Audit History', icon: ClockCounterClockwise },
  ];

  return (
    <aside className="w-[232px] shrink-0 bg-[#111620] border-r border-slate-200/[0.07] flex flex-col h-full">
      {/* Brand header */}
      <div className="px-4 pt-5 pb-4 border-b border-slate-200/[0.07]">
        <div className="flex items-center justify-between gap-2">
          <div className="flex items-center gap-2.5">
            <img
              src="./coresweep-icon.png"
              alt="CoreSweep icon"
              width={32}
              height={32}
              className="w-8 h-8 rounded-lg shrink-0 select-none"
            />
            <div>
              <h1 className="text-[15px] font-semibold tracking-tight text-[#edf2f7] leading-tight">
                CoreSweep
              </h1>
              <p className="text-[11px] text-slate-400 leading-tight">NTFS MFT Cleaner</p>
            </div>
          </div>
        </div>

        <div className="mt-3 flex items-center gap-1.5">
          <span
            className={`inline-flex items-center gap-1.5 px-2 py-0.5 rounded text-[11px] font-medium border ${
              isElevated
                ? 'bg-emerald-500/12 text-emerald-300 border-emerald-500/25'
                : 'bg-amber-500/12 text-amber-300 border-amber-500/25'
            }`}
          >
            <span
              className={`w-1.5 h-1.5 rounded-full ${
                isElevated ? 'bg-emerald-400' : 'bg-amber-400'
              }`}
            />
            {isElevated ? 'Admin Privileges' : 'Standard User'}
          </span>
        </div>
      </div>

      {/* Navigation */}
      <nav aria-label="Primary navigation" className="flex-1 p-2.5 space-y-1 overflow-y-auto">
        {navItems.map((item) => {
          const Icon = item.icon;
          const active = activeView === item.id;
          return (
            <button
              key={item.id}
              type="button"
              disabled={item.disabled}
              onClick={() => onNavigate(item.id)}
              className={`cs-btn relative w-full min-h-[40px] px-3 py-2 rounded-lg flex items-center justify-between text-[13px] font-medium text-left ${
                active
                  ? 'text-[#edf2f7]'
                  : item.disabled
                    ? 'text-slate-600 cursor-not-allowed'
                    : 'text-slate-400 hover:text-slate-200 hover:bg-slate-200/[0.04]'
              }`}
            >
              {active && (
                <motion.div
                  layoutId="sidebar-active-pill"
                  transition={{ type: 'spring', stiffness: 440, damping: 36 }}
                  className="absolute inset-0 rounded-lg bg-[#1d2534] border border-slate-200/[0.1]"
                />
              )}
              <span className="relative z-10 flex items-center gap-2.5 truncate">
                <Icon
                  size={17}
                  weight={active ? 'fill' : 'regular'}
                  className={active ? 'text-emerald-400' : 'text-current'}
                />
                <span className="truncate">{item.label}</span>
              </span>
              {item.badge && (
                <span
                  className={`relative z-10 ml-2 px-1.5 py-0.5 rounded text-[11px] font-mono-num ${
                    item.id === 'remediation'
                      ? 'bg-amber-500/15 text-amber-300'
                      : 'bg-emerald-500/15 text-emerald-300'
                  }`}
                >
                  {item.badge}
                </span>
              )}
            </button>
          );
        })}
      </nav>

      {/* Footer note */}
      <div className="p-3 border-t border-slate-200/[0.07] text-[11px] text-slate-500 flex items-center justify-between">
        <span>4-Layer Safety Active</span>
        <span className="font-mono-num text-slate-400">v1.0.0</span>
      </div>
    </aside>
  );
}
