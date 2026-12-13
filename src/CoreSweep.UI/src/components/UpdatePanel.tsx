import { useEffect, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import { ArrowsClockwise, CheckCircle, DownloadSimple, X } from '@phosphor-icons/react';
import { bridge } from '../lib/bridge';
import type { UpdateStatus } from '../types/ipc';

export function UpdatePanel({ version }: { version?: string }) {
  const dialog = useRef<HTMLDialogElement>(null);
  const [state, setState] = useState<UpdateStatus>();
  const [error, setError] = useState('');
  const [saving, setSaving] = useState(false);
  const [manual, setManual] = useState(false);

  useEffect(() => {
    const unsubscribe = bridge.onUpdateStatus(setState);
    bridge.getUpdateStatus().then(status => setState(previous => previous ?? status))
      .catch(() => setError('Update settings could not be loaded.'));
    return unsubscribe;
  }, []);

  async function change(enabled: boolean) {
    setError('');
    setSaving(true);
    try { setState(await bridge.setAutomaticUpdates(enabled)); }
    catch { setError('Unable to save your update preference.'); }
    finally { setSaving(false); }
  }

  async function check() {
    setError('');
    setManual(true);
    try { setState(await bridge.checkUpdates()); }
    catch { setError('Unable to start the update check.'); }
    finally { setManual(false); }
  }

  const phase = state?.phase ?? 'idle';
  const busy = manual || ['checking', 'downloading', 'verifying', 'waiting', 'opening'].includes(phase);
  const label = {
    idle: 'Updates', checking: 'Checking…', current: 'Up to date',
    downloading: `Downloading ${state?.percent ?? 0}%`, verifying: 'Verifying…',
    waiting: 'Update ready', opening: 'Opening Setup…', opened: 'Setup launched',
    available: 'Update available', error: 'Check failed'
  }[phase];
  const Icon = phase === 'current' ? CheckCircle : busy ? ArrowsClockwise : DownloadSimple;
  return <>
    <button className="update-trigger" type="button" disabled={!state && !error} aria-label="Software updates"
      data-phase={phase} onClick={() => dialog.current?.showModal()}>
      <Icon size={15} /><span>{label}</span><span>v{version}</span>
    </button>
    {createPortal(<dialog ref={dialog} className="update-panel panel" aria-labelledby="update-heading">
      <header className="row">
        <h2 id="update-heading">Software updates</h2>
        <button className="icon-btn dismiss-update" onClick={() => dialog.current?.close()} aria-label="Close updates"><X /></button>
      </header>
      <p>CoreSweep v{version} · Stable releases</p>
      <section aria-live="polite">
        <strong>{phase === 'idle' ? (state?.enabled ? 'Automatic updates on' : 'Manual checks only') : label}
          {state?.version && ` · v${state.version}`}</strong>
        {phase === 'downloading' && <progress value={state?.percent} max={100} aria-label="Setup download" />}
        {phase === 'waiting' && <p>Setup will open when the current operation finishes.</p>}
        {phase === 'opened' && <p>Close CoreSweep to finish updating in Setup. You can run another check to reopen Setup.</p>}
        {phase === 'available' && <p>Choose Check now to retry Setup.</p>}
        {state?.checkedAt && <p>Last checked {new Date(state.checkedAt).toLocaleString()}</p>}
        {(error || state?.message) && <p role="alert">{error || state?.message}</p>}
      </section>
      <label><input type="checkbox" checked={!!state?.enabled} disabled={saving || !state}
        onChange={event => void change(event.target.checked)} />Check automatically every 6 hours</label>
      <p>While CoreSweep is open, checks start 30 seconds after launch. Only update requests go to GitHub. Your scans and app list stay on this device.</p>
      <p>Any check that finds a newer release downloads and verifies Setup, then opens it automatically. Windows may ask for administrator approval. Confirm installation in Setup.</p>
      <button className="action primary" disabled={busy || saving} onClick={() => void check()}>
        <ArrowsClockwise />{busy ? label : 'Check now'}
      </button>
    </dialog>, document.body)}
  </>;
}
