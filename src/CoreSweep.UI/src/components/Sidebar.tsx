import { useEffect, useRef, useState } from 'react';
import { Command, Palette, Stack, Copy, Pulse, Archive, SidebarSimple, ChartLineUp, AppWindow, Broom, ClockCounterClockwise, FolderOpen, HardDrives, ShieldCheck, Wrench } from '@phosphor-icons/react';
import { motion } from 'motion/react';
import type { AppView } from '../types/ipc';
import { UpdatePanel } from './UpdatePanel';
import { formatBytes } from '../utils/format';

interface SidebarProps {
  reduced: boolean;
  toggleMotion: () => void;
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
  const [appearance, setAppearance] = useState(false);
  const [prefs, setPrefs] = useState(() => ({
    theme: localStorage.theme || 'graphite', accent: localStorage.accent || 'lime',
    largeText: localStorage.largeText === 'true', compact: localStorage.compact === 'true', hindi: localStorage.hindi === 'true'
  }));
  function open(settings: boolean) {
    setQuery(''); setAppearance(settings); dialog.current?.showModal();
  }
  useEffect(() => {
    const key = (e: KeyboardEvent) => {
      if (e.ctrlKey && e.key.toLowerCase() === 'k' && !document.querySelector('dialog[open], [role=dialog]')) {
        e.preventDefault(); open(false);
      }
    };
    window.addEventListener('keydown', key);
    return () => window.removeEventListener('keydown', key);
  }, []);
  useEffect(() => {
    for (const [key, value] of Object.entries(prefs)) {
      document.documentElement.dataset[key] = String(value);
      localStorage.setItem(key, String(value));
    }
  }, [prefs]);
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
  const disabledView = (id: AppView) => !p.hasScan && ['explorer','copies'].includes(id);
  const filtered = entries.filter(([id,label],i) => !disabledView(id) &&
    (label + ' ' + hindi[i]).toLowerCase().includes(query.toLowerCase()));
  function navigate(id: AppView) { dialog.current?.close(); p.onNavigate(id); }
  return <><aside className="rail">
    <header><img src="./coresweep-icon.png" width="39" height="39" alt="" /><span>CoreSweep</span></header>
    <button className="palette-open" title="Find a page (Ctrl+K)" aria-label="Find a page" onClick={() => open(false)}><Command size={18}/><span>Find a page</span><small>Ctrl K</small></button>
    <nav aria-label="Main">
      {entries.map(([id, label, Icon, count], i) => {
        const active = id === p.activeView;
        const disabled = disabledView(id);
        return <div key={id}>
          {(i === 0 || i === 5 || i === 9) && <h2>{i === 0 ? 'Storage and cleanup' : i === 5 ? 'Safety and history' : 'File tools'}</h2>}
          <button data-view={id} aria-label={prefs.hindi ? hindi[i] : label} aria-current={active ? 'page' : undefined} disabled={disabled}
            title={disabled ? 'Scan a drive or folder first' : label} onClick={() => p.onNavigate(id)}>
            {active && <motion.span layoutId="active-view" className="rail-active" transition={{ type: 'spring', bounce: 0.1, duration: 0.32 }} />}
            <Icon size={19} weight={active ? 'fill' : 'regular'} /><span>{prefs.hindi ? hindi[i] : label}</span>
            {count && <small>{count}</small>}
          </button>
        </div>;
      })}
    </nav>
    <button title="Display settings" aria-label="Display settings" className="prefs" onClick={() => open(true)}><Palette size={19}/><span>Display settings</span></button>
    <footer><div><span className="status-dot" /> {p.isElevated ? 'Administrator' : 'Standard access'}</div>
      <UpdatePanel version={p.version} />
    </footer>
  </aside>
    <dialog className="panel command" ref={dialog} aria-labelledby="menu-heading" onClose={() => setQuery('')}>
      <div className="row mb-4"><h2 id="menu-heading">{appearance ? 'Display settings' : 'Find a page'}</h2>
        <button className="action" onClick={() => dialog.current?.close()}>Close</button></div>
      {appearance ? <>
        <h3>Theme</h3>
        <div className="actions">{['graphite','midnight','plum'].map(theme =>
          <button key={theme} className="action capitalize" aria-pressed={theme === prefs.theme} onClick={() => setPrefs({...prefs, theme})}>{theme}</button>)}</div>
        <h3>Accent color</h3>
        <div className="actions">{['lime','sky','apricot','iris'].map(accent =>
          <button className="action capitalize" key={accent} aria-pressed={accent === prefs.accent} onClick={() => setPrefs({...prefs, accent})}>{accent}</button>)}</div>
        <label><input type="checkbox" checked={prefs.compact} onChange={() => setPrefs({...prefs, compact: !prefs.compact})}/><SidebarSimple/> Compact sidebar</label>
        <label><input type="checkbox" checked={prefs.largeText} onChange={() => setPrefs({...prefs, largeText: !prefs.largeText})}/>Use larger text</label>
        <label><input type="checkbox" checked={p.reduced} onChange={p.toggleMotion}/>Reduce animation</label>
        <label><input type="checkbox" checked={prefs.hindi} onChange={() => setPrefs({...prefs, hindi: !prefs.hindi})}/>हिन्दी · Hindi navigation</label>
      </> : <>
        <input className="field w-full" autoFocus ref={input => input?.focus()} value={query} placeholder="Search pages" aria-label="Search pages" onChange={e => setQuery(e.target.value)}
          onKeyDown={e => { if (e.key === 'Enter' && filtered.length) navigate(filtered[0][0]); }}/>
        {filtered.map(([id,label,Icon]) => <button key={id} className="jump" onClick={() => navigate(id)}><Icon size={18}/>{label}</button>)}
        {!filtered.length && <p>No available pages match.</p>}
      </>}
    </dialog></>;
}
