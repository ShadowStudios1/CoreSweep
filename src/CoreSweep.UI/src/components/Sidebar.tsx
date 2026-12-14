import { ChartLineUp, AppWindow, Broom, ClockCounterClockwise, FolderOpen, HardDrives, ShieldCheck, Wrench } from '@phosphor-icons/react';
import { motion } from 'motion/react';
import type { AppView } from '../types/ipc';
import { UpdatePanel } from './UpdatePanel';
import { formatBytes } from '../utils/format';

interface SidebarProps {
  activeView: AppView;
  onNavigate: (v: AppView) => void;
  isElevated: boolean;
  hasScan: boolean;
  reclaimableBytes: number;
  manualGuideCount: number;
  exclusionCount: number;
  version?: string;
}

export function Sidebar(p: SidebarProps) {
  const entries: [AppView, string, typeof HardDrives, string?][] = [
    ['drives', 'Overview', HardDrives],
    ['explorer', 'Explorer', FolderOpen],
    ['cleaner', 'Cleanup', Broom, p.reclaimableBytes ? formatBytes(p.reclaimableBytes, 1) : ''],
    ['apps', 'Apps', AppWindow],
    ['exclusions', 'Protection', ShieldCheck, p.exclusionCount ? String(p.exclusionCount) : ''],
    ['remediation', 'Guided fixes', Wrench, p.manualGuideCount ? String(p.manualGuideCount) : ''],
    ['audit', 'Cleanup log', ClockCounterClockwise],
    ['snapshots', 'Snapshots', ChartLineUp],
  ];
  return <aside className="rail">
    <header><img src="./coresweep-icon.png" width="39" height="39" alt="" />CoreSweep</header>
    <nav aria-label="Main">
      {entries.map(([id, label, Icon, count], i) => {
        const active = id === p.activeView;
        const disabled = !p.hasScan && (id === 'explorer' || id === 'cleaner');
        return <div key={id}>
          {(i === 0 || i === 4) && <h2>{i === 0 ? 'Workspace' : 'Tools'}</h2>}
          <button aria-current={active ? 'page' : undefined} disabled={disabled}
            title={disabled ? 'Scan a drive or folder first' : undefined} onClick={() => p.onNavigate(id)}>
            {active && <motion.span layoutId="active-view" className="rail-active" transition={{ type: 'spring', bounce: 0.1, duration: 0.32 }} />}
            <Icon size={19} weight={active ? 'fill' : 'regular'} /> {label}
            {count && <small>{count}</small>}
          </button>
        </div>;
      })}
    </nav>
    <footer><div><span className="status-dot" /> {p.isElevated ? 'Administrator' : 'Standard access'}</div>
      <UpdatePanel version={p.version} />
    </footer>
  </aside>;
}
