import { useEffect, useRef, useState } from 'react';
import { Command, GearSix, Stack, Copy, Pulse, Archive, ChartLineUp, AppWindow, Broom, ClockCounterClockwise, FolderOpen, HardDrives, ShieldCheck, Wrench } from '@phosphor-icons/react';
import { motion } from 'motion/react';
import type { AppView } from '../types/ipc';
import { formatBytes } from '../utils/format';

interface SidebarProps {
  hindi: boolean;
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
  const dialog = useRef<HTMLDialogElement>(null);
  const [query, setQuery] = useState('');
  function open() {
    setQuery('');
    dialog.current?.showModal();
  }
  useEffect(() => {
    const key = (e: KeyboardEvent) => {
      if (e.ctrlKey && e.key.toLowerCase() === 'k' && !document.querySelector('dialog[open], [role=dialog]')) {
        e.preventDefault();
        open();
      }
    };
    window.addEventListener('keydown', key);
    return () => window.removeEventListener('keydown', key);
  }, []);
  const hindi = ['भंडारण', 'फ़ाइलें', 'सफ़ाई', 'कैश', 'ऐप्स', 'सुरक्षा', 'सहायता', 'सफ़ाई इतिहास', 'स्नैपशॉट', 'प्रतिलिपियाँ', 'रिकवरी', 'गतिविधि'];
  const entries: [AppView, string, typeof HardDrives, string?][] = [
    ['drives', 'Storage overview', HardDrives],
    ['explorer', 'Browse files', FolderOpen],
    ['cleaner', 'Cleanup', Broom, p.reclaimableBytes ? formatBytes(p.reclaimableBytes, 1) : ''],
    ['cache', 'Cache cleaner', Stack],
    ['apps', 'Apps', AppWindow],
    ['exclusions', 'File protection', ShieldCheck, p.exclusionCount ? String(p.exclusionCount) : ''],
    ['remediation', 'Cleanup help', Wrench, p.manualGuideCount ? String(p.manualGuideCount) : ''],
    ['audit', 'Cleanup history', ClockCounterClockwise],
    ['snapshots', 'Snapshots', ChartLineUp],
    ['copies', 'Duplicates', Copy],
    ['recovery', 'Recovery', Archive],
    ['monitor', 'Background checks', Pulse],
  ];
  const disabledView = (_id: AppView) => false;
  const filtered = entries.filter(([id,label],i) => !disabledView(id) &&
    (label + ' ' + hindi[i]).toLowerCase().includes(query.toLowerCase()));
  function navigate(id: AppView) { dialog.current?.close(); p.onNavigate(id); }
  return <><aside className="rail">
    <header><img src="./coresweep-icon.png" width="39" height="39" alt="" /><span>CoreSweep</span></header>
    <button className="palette-open" title="Find a page (Ctrl+K)" aria-label="Find a page" onClick={() => open()}><Command size={18}/><span>Find a page</span><small>Ctrl K</small></button>
    <nav aria-label="Main">
      {entries.map(([id, label, Icon, count], i) => {
        const active = id === p.activeView;
        const disabled = disabledView(id);
        return <div key={id}>
          {(i === 0 || i === 5 || i === 9) && <h2>{i === 0 ? 'Storage and cleanup' : i === 5 ? 'Safety and history' : 'File tools'}</h2>}
          <button data-view={id} aria-label={p.hindi ? hindi[i] : label} aria-current={active ? 'page' : undefined} disabled={disabled}
            title={disabled ? 'Scan a drive or folder first' : label} onClick={() => p.onNavigate(id)}>
            {active && <motion.span layoutId="active-view" className="rail-active" transition={{ type: 'spring', bounce: 0.1, duration: 0.32 }} />}
            <Icon size={19} weight={active ? 'fill' : 'regular'} /><span>{p.hindi ? hindi[i] : label}</span>
            {count && <small>{count}</small>}
          </button>
        </div>;
      })}
    </nav>
    <button title="Settings" aria-label="Settings" data-view="settings" aria-current={p.activeView === 'settings' ? 'page' : undefined}
      className="prefs" onClick={() => p.onNavigate('settings')}><GearSix size={19}/><span>Settings</span></button>
    <footer><small>CoreSweep {p.version && 'v' + p.version}</small></footer>
  </aside>
    <dialog className="panel command" ref={dialog} aria-labelledby="menu-heading" onClose={() => setQuery('')}>
      <div className="row mb-4"><h2 id="menu-heading">Find a page</h2>
        <button className="action" onClick={() => dialog.current?.close()}>Close</button></div>
        <input className="field w-full" autoFocus ref={input => input?.focus()} value={query} placeholder="Search pages" aria-label="Search pages" onChange={e => setQuery(e.target.value)}
          onKeyDown={e => { if (e.key === 'Enter' && filtered.length) navigate(filtered[0][0]); }}/>
        {filtered.map(([id,label,Icon]) => <button key={id} className="jump" onClick={() => navigate(id)}><Icon size={18}/>{label}</button>)}
                {'settings display updates startup'.includes(query.toLowerCase().trim()) &&
          <button className="jump" onClick={() => navigate('settings')}><GearSix size={18}/>Settings</button>}
        {!filtered.length && !'settings display updates startup'.includes(query.toLowerCase().trim()) && <p>No available pages match.</p>}
    </dialog></>;
}
