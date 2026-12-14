import { useState } from 'react';
import { FolderOpen, GameController, Globe, Image, Lock, Moon, ShieldCheck } from '@phosphor-icons/react';
import { bridge } from '../lib/bridge';
import type { ExclusionConfig } from '../types/ipc';

type RuleType = 'ExactPath' | 'PathPrefix' | 'Glob';
type Shields = Omit<ExclusionConfig, 'rules'>;

interface ExclusionManagerProps {
  config: ExclusionConfig;
  onAddRule: (pattern: string, matchType: RuleType, note?: string) => Promise<boolean>;
  onRemoveRule: (id: string) => Promise<void>;
  onUpdateShields: (shields: Shields) => Promise<void>;
}

const protections = [
  {key:'protectActiveBrowsers', name:'Browser data', icon:Globe,
    help:'Keep data from browsers you use, including bookmarks, history and sign-ins.'},
  {key:'protectPersonalLibraries', name:'Personal files', icon:Image,
    help:'Keep photos, videos, music and documents in common Windows folders.'},
  {key:'protectGameSaves', name:'Game saves', icon:GameController,
    help:'Keep progress and profiles in known game save folders.'},
  {key:'protectHibernation', name:'Windows hibernation', icon:Moon,
    help:'Keep Hibernate and Fast Startup available.'},
] as const;

const ruleNames: Record<RuleType, string> = {
  PathPrefix: 'Folder and everything inside',
  ExactPath: 'One file or folder',
  Glob: 'Name pattern',
};

export function ExclusionManager({ config, onAddRule, onRemoveRule, onUpdateShields }: ExclusionManagerProps) {
  const [pattern, setPattern] = useState('');
  const [type, setType] = useState<RuleType>('PathPrefix');
  const [note, setNote] = useState('');
  const [pending, setPending] = useState(false);
  const [error, setError] = useState('');
  const [confirm, setConfirm] = useState<string>();
  const active = protections.filter(item => config[item.key]).length;
  async function protect(path: string, match: RuleType, reason?: string) {
    if (!path.trim()) return;
    if (await onAddRule(path.trim(), match, reason)) {
      setPattern('');
      setNote('');
    }
  }
  async function choose() {
    setPending(true);
    setError('');
    try {
      const path = await bridge.chooseFolder();
      if (path) await protect(path, 'PathPrefix');
    } catch {
      setError('Could not open the folder picker. You can enter the path below.');
    } finally {
      setPending(false);
    }
  }

  return <section className="page protection-page appear">
    <header className="page-head"><h1>File protection</h1>
      <p>Choose what CoreSweep should leave alone when you clean up.</p></header>
    <article className="panel protection-summary">
      <span className="symbol"><ShieldCheck size={30} weight="duotone" /></span>
      <div><h2>{active === 4 ? 'Recommended protections are on' : active + ' of 4 extra protections are on'}</h2>
        <p>CoreSweep always skips essential Windows files. You choose which other files to keep.</p></div>
    </article>

    <section className="panel protected-folders" aria-labelledby="keep-heading">
      <div className="row"><div><h2 id="keep-heading">Files and folders to keep</h2>
        <p>Add a folder to keep everything inside it during cleanup.</p></div>
        <button type="button" className="action primary" disabled={pending} onClick={() => void choose()}><FolderOpen /> Choose a folder to keep</button>
      </div>
      {error && <p role="alert">{error}</p>}
      {config.rules.length === 0 && <p className="protection-empty">Folders you choose will appear here.</p>}
      {config.rules.map(rule => <div key={rule.id} className="kept-file">
        <div><b>{rule.pattern}</b><p>{ruleNames[rule.matchType]}{rule.note && ' · ' + rule.note}</p></div>
        {confirm === rule.id ? <div className="actions">
          <button type="button" className="action" disabled={pending} onClick={() => setConfirm(undefined)}>Cancel</button>
          <button type="button" className="action danger" disabled={pending} onClick={async () => {
            setPending(true);
            try { await onRemoveRule(rule.id); setConfirm(undefined); }
            finally { setPending(false); }
          }}>Remove protection</button>
        </div> : <button type="button" className="action" disabled={pending}
          aria-label={'Stop protecting ' + rule.pattern} onClick={() => setConfirm(rule.id)}>Stop protecting</button>}
        {confirm === rule.id && <p className="kept-warning" role="status">Cleanup may include this location after you remove protection.</p>}
      </div>)}
      <details className="protection-details"><summary>Enter a path or name pattern</summary>
        <form onSubmit={async event => {
          event.preventDefault();
          setPending(true);
          try { await protect(pattern, type, note.trim() || undefined); }
          finally { setPending(false); }
        }}>
          <label>What to keep<select className="field" value={type} onChange={event => setType(event.target.value as RuleType)}>
            {Object.entries(ruleNames).map(([key, name]) => <option value={key} key={key}>{name}</option>)}
          </select></label>
          <label>{type === 'Glob' ? 'Name pattern (for example *.psd)' : 'Full path to keep'}
            <input className="field" value={pattern} onChange={event => setPattern(event.target.value)} required />
          </label>
          <label>Note (optional)<input className="field" value={note} onChange={event => setNote(event.target.value)} /></label>
          <button className="action primary" disabled={pending || !pattern.trim()}>Keep this location</button>
        </form>
      </details>
    </section>

    <section className="panel protection-options" aria-labelledby="protection-options-title">
      <h2 id="protection-options-title">Extra protection</h2>
      <p>Keep these on unless you have a specific reason to change them.</p>
      <fieldset disabled={pending}>
        {protections.map(({key, name, icon:Icon, help}) => <label key={key} className="protection-option">
          <Icon size={22} aria-hidden="true" />
          <span><b>{name}</b><span id={'help-' + key}>{help}</span></span>
          <input type="checkbox" role="switch" aria-label={'Protect ' + name.toLowerCase()}
            aria-describedby={'help-' + key} checked={config[key]} onChange={async event => {
              const { rules: _rules, ...shields } = config;
              const checked = event.target.checked;
              setPending(true);
              try { await onUpdateShields({ ...shields, [key]: checked }); }
              finally { setPending(false); }
            }} />
        </label>)}
      </fieldset>
    </section>

    <details className="panel protection-details">
      <summary><Lock size={18} /> What CoreSweep always protects</summary>
      <p>CoreSweep keeps essential Windows files and skips shortcuts that point to other storage locations. It protects certain Windows update folders while a restart is pending. Folders marked with a keep file are also left alone.</p>
    </details>
  </section>;
}
