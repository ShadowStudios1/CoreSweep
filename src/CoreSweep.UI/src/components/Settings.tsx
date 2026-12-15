import { useEffect, useState, type ReactNode } from 'react';
import { ArrowClockwise, ChartLineUp, Desktop, DownloadSimple, FolderOpen, GearSix, Palette, Pulse } from '@phosphor-icons/react';
import { bridge } from '../lib/bridge';
import type { UpdateStatus } from '../types/ipc';
import type { useDisplaySettings } from './DisplaySettings';

type Startup = {startWithWindows:boolean; keepInTray:boolean; trayAvailable:boolean};
type MonitorOptions = {usage:boolean;folder:string|null;minutes:number};
type Props = ReturnType<typeof useDisplaySettings> & {
  saveScans:boolean;
  toggleSaving:(value:boolean)=>void;
  version?:string;
};

function Choice({title,detail,value,disabled,change}:{
  title:string; detail:string; value:boolean; disabled?:boolean; change:(value:boolean)=>void;
}) {
  return <label className="setting-choice">
    <span><b>{title}</b><span>{detail}</span></span>
    <input type="checkbox" role="switch" checked={value} disabled={disabled} onChange={event=>change(event.target.checked)}/>
  </label>;
}

function Group({title, icon, children}:{title:string;icon:ReactNode;children:ReactNode}) {
  return <section className="panel setting-group"><h2>{icon}{title}</h2>{children}</section>;
}

export default function Settings({display,setDisplay,saveScans,toggleSaving,version}:Props) {
  const [startup,setStartup] = useState<Startup>();
  const [monitor,setMonitor] = useState<MonitorOptions>();
  const [updates,setUpdates] = useState<UpdateStatus>();
  const [busy,setBusy] = useState(false);
  const [error,setError] = useState('');
  useEffect(() => {
    const release = bridge.onUpdateStatus(setUpdates);
    Promise.all([
      bridge.tool<Startup>('getStartupOptions').then(setStartup),
      bridge.tool<{options:MonitorOptions}>('getMonitor').then(value=>setMonitor(value.options)),
      bridge.getUpdateStatus().then(setUpdates),
    ]).catch(()=>setError('Some settings couldn’t load. Reopen Settings to try again.'));
    return release;
  },[]);
  async function save(action:()=>Promise<void>) {
    setError(''); setBusy(true);
    try { await action(); }
    catch (error) { setError(error instanceof Error ? error.message : 'Couldn’t save that change.'); }
    finally { setBusy(false); }
  }
  const startupChange = (next:Startup) => void save(async()=>setStartup(await bridge.tool('setStartupOptions',next)));
  const saveMonitor = (next:MonitorOptions) => void save(async()=>{
    const value = await bridge.tool<{options:MonitorOptions}>('configureMonitor',{...next,clear:false});
    setMonitor(value.options);
  });
  const ongoing = updates && ['checking','downloading','verifying','waiting','opening'].includes(updates.phase);
  const status = updates?.phase === 'ready' ? (updates.enabled ?
    'Update ready. Quit CoreSweep and reopen it to install.' : 'Update ready to install.') :
    updates?.phase === 'downloading' ? 'Downloading update · ' + updates.percent + '%' :
    updates?.phase === 'current' ? 'CoreSweep is up to date.' :
    updates?.message || (ongoing ? 'Checking for an update…' : '');
  return <section className="page settings-page appear">
    <header className="page-head"><h1>Settings</h1><p>Choose how CoreSweep looks, what it saves, and what it does in the background.</p></header>
    <div className="settings-banner"><GearSix size={28} weight="duotone"/><div><b>CoreSweep {version && 'v' + version}</b><p>Changes are saved as you make them.</p></div>
      <button className="action" onClick={()=>void bridge.tool('quitCoreSweep')}>Quit CoreSweep</button></div>
    {error && <p className="setting-error" role="alert">{error}</p>}
    <div className="settings-grid">
      <Group title="Windows and background" icon={<Desktop/>}>
        <Choice title="Start with Windows" detail="Start quietly in the notification area next to the clock."
          value={!!startup?.startWithWindows} disabled={busy || !startup?.trayAvailable} change={value=>startup && startupChange({...startup,startWithWindows:value})}/>
        <Choice title="Keep running after I close the window" detail="Use Quit from the CoreSweep icon next to the clock to close it fully."
          value={!!startup?.keepInTray} disabled={busy || !startup?.trayAvailable} change={value=>startup && startupChange({...startup,keepInTray:value})}/>
        <Choice title="Remember which apps I use" detail="Keep local app activity to help you find apps you rarely use."
          value={!!monitor?.usage} disabled={busy || !monitor} change={value=>monitor && saveMonitor({...monitor,usage:value})}/>
        <details className="setting-details">
          <summary><Pulse /> Scan one folder when the PC is idle</summary>
          <p>{monitor?.folder || 'Choose a folder if you want CoreSweep to check it in the background.'}</p>
          <div className="actions">
            <button className="action" disabled={busy || !monitor} onClick={()=>void save(async()=>{
              const folder=await bridge.chooseFolder();
              if (!folder || !monitor) return;
              const value=await bridge.tool<{options:MonitorOptions}>('configureMonitor',{...monitor,folder,clear:false});
              setMonitor(value.options);
            })}><FolderOpen/> Choose folder</button>
            {monitor?.folder && <button className="action" disabled={busy}
              onClick={()=>saveMonitor({...monitor,folder:null})}>Stop folder checks</button>}
          </div>
          {monitor?.folder && <label className="actions mt-3">Check every
            <select className="field" value={monitor.minutes} disabled={busy} onChange={e=>saveMonitor({...monitor,minutes:Number(e.target.value)})}>
              {[...new Set([5,15,30,60,120,monitor.minutes])].sort((a,b)=>a-b).map(n=><option key={n} value={n}>{n} minutes</option>)}
            </select></label>}
        </details>
      </Group>
      <Group title="Saved scans" icon={<ChartLineUp/>}>
        <Choice title="Save snapshots on this PC" detail="Keep file names, paths and sizes so you can compare scans and search later."
          value={saveScans} change={toggleSaving}/>
      </Group>
      <Group title="Display" icon={<Palette/>}>
        <div className="setting-look"><label>Theme<select className="field" value={display.theme} onChange={e=>setDisplay({...display,theme:e.target.value})}>
          <option value="graphite">Graphite</option><option value="midnight">Midnight</option><option value="plum">Plum</option>
        </select></label><label>Accent color<select className="field" value={display.accent} onChange={e=>setDisplay({...display,accent:e.target.value})}>
          <option value="lime">Lime</option><option value="sky">Sky</option><option value="apricot">Apricot</option><option value="iris">Iris</option>
        </select></label></div>
        <Choice title="Use larger text" detail="Make navigation, buttons and descriptions easier to read." value={display.largeText} change={v=>setDisplay({...display,largeText:v})}/>
        <Choice title="Reduce animation" detail="Use fewer moving effects across the app." value={display.reduced} change={v=>setDisplay({...display,reduced:v})}/>
        <Choice title="Compact sidebar" detail="Show icons to leave more room for the page." value={display.compact} change={v=>setDisplay({...display,compact:v})}/>
        <Choice title="Hindi navigation" detail="Show sidebar page names in हिन्दी." value={display.hindi} change={v=>setDisplay({...display,hindi:v})}/>
      </Group>
      <Group title="Software updates" icon={<DownloadSimple/>}>
        <Choice title="Check and download updates automatically" detail="Check once an hour while CoreSweep is running. Install a downloaded update the next time you open CoreSweep after quitting."
          value={!!updates?.enabled} disabled={busy || !updates} change={enabled=>void save(async()=>setUpdates(await bridge.setAutomaticUpdates(enabled)))}/>
        <div className="actions setting-updates"><button className="action" disabled={busy || !!ongoing}
          onClick={()=>void save(async()=>setUpdates(await bridge.checkUpdates()))}><ArrowClockwise/> Check now</button>
          {updates?.phase === 'ready' && <button className="action primary" disabled={busy}
            onClick={()=>void save(async()=>{
              const launched=await bridge.tool<boolean>('applyDownloadedUpdate');
              if (!launched) setUpdates(await bridge.getUpdateStatus());
            })}>Install now</button>}
          {status && <p role="status">{status}</p>}</div>
      </Group>
    </div>
  </section>;
}
