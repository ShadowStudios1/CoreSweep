import { useEffect, useState } from 'react';
import { Archive, ArrowCounterClockwise, FolderOpen, MagnifyingGlass, Pulse, Trash } from '@phosphor-icons/react';
import { bridge } from '../lib/bridge';
import type { AppView, DriveScanSummary } from '../types/ipc';
import { formatBytes } from '../utils/format';

type Item = {id:number; path:string; bytes:number; modified:number};
type Held = {id:string; path:string; bytes:number; review:number};
type Result = {groups:{exact:boolean;items:Item[]}[]; considered:number; skipped:number; limited:boolean};
type Options = {usage:boolean; folder:string|null; minutes:number};
type Monitor = {options:Options; running:boolean; error?:string; lastScan:number; stats:Record<string,{seconds:number}>; changes:string[]};

function Thumbnail({item}:{item:Item}) {
  const [image,setImage] = useState('');
  useEffect(() => {
    if (/\.(jpg|jpeg|png|bmp)$/i.test(item.path)) void bridge.tool<string>('previewCopy',{id:item.id}).then(setImage).catch(() => {});
  },[item]);
  return image ? <img alt="" src={image}/> : <span className="eyebrow">{item.path.split('.').pop()?.slice(0,8)}</span>;
}

export default function Library({view,scan,navigate,invalidate}:{view:AppView;scan:DriveScanSummary|null;navigate:(v:AppView)=>void;invalidate:()=>void}) {
  const [state,setState] = useState<Monitor>();
  const [options,setOptions] = useState<Options>({usage:false,folder:null,minutes:30});
  const [items,setItems] = useState<Held[]>([]);
  const [result,setResult] = useState<Result>();
  const [busy,setBusy] = useState('');
  const [message,setMessage] = useState('');
  const [mode,setMode] = useState(0);
  const [minimum,setMinimum] = useState(1);
  const [days,setDays] = useState(30);
  const [which,setWhich] = useState(0);
  const [keep,setKeep] = useState<number>();
  const [confirm,setConfirm] = useState('');
  const group = result?.groups[which];
  const keeper = keep ?? group?.items[0]?.id;
  async function run(label:string, fn:()=>Promise<void>) {
    setBusy(label); setMessage(''); setConfirm('');
    try { await fn(); }
    catch(e) { setMessage(e instanceof Error ? e.message : String(e)); }
    finally { setBusy(''); }
  }
  useEffect(() => {
    if (view === 'monitor') void run('Reading activity…',async () => {
      const s = await bridge.tool<Monitor>('getMonitor');
      setState(s); setOptions(s.options);
    });
    if (view === 'recovery') void run('Reading recovery folder…',async () => setItems(await bridge.tool('recovery')));
    return () => { if (view === 'copies') void bridge.tool('stopCopies').catch(() => {}); };
  },[view]);
  function configure(clear:boolean) {
    void run('Updating monitor…',async () => {
      const s = await bridge.tool<Monitor>('configureMonitor',clear ? {usage:false,folder:null,minutes:30,clear} : {...options,clear});
      setState(s); setOptions(s.options);
      setMessage(clear ? 'Activity cleared. Saved scan history is managed in Snapshots.' :
        s.running ? 'Monitor running. Reopen this page for fresh totals.' : s.options.usage || s.options.folder ? 'Monitor did not start.' : 'Monitor stopped.');
    });
  }
  function search() {
    void run('Comparing…',async () => {
      setResult(undefined); setWhich(0); setKeep(undefined);
      setResult(await bridge.tool('findCopies',{minimum:minimum*1048576,variants:mode===1,visual:mode===2}));
    });
  }
  const status = <>{busy && <p className="mint mb-4" role="status">{busy}</p>}{message && <div className="panel" role="status">{message}</div>}</>;
  if (view === 'monitor') return <section className="page appear">
    <div className="row page-head"><div><h1>Activity</h1><p>See what CoreSweep has noticed about the apps you use.</p></div>
      <span className="actions"><Pulse className={state?.running ? 'mint':''}/>{state?.running ? 'Running' : 'Stopped'}</span></div>
    {status}
    {state && <>
      <div className="summary-strip">
        <div><span>Apps observed</span><strong>{Object.keys(state.stats).length}</strong></div>
        <div><span>Active minutes</span><strong>{Math.floor(Object.values(state.stats).reduce((n,s)=>n+s.seconds,0)/60)}</strong></div>
        <div><span>Install changes</span><strong>{state.changes.length}</strong></div>
      </div>
      <article className="panel">
        <label className="actions"><input type="checkbox" checked={options.usage} onChange={e => setOptions({...options,usage:e.target.checked})}/><b>Use activity in app suggestions</b></label>
        <p>Sample the foreground app every 10 seconds while active. Save matched app IDs, session counts, last seen, estimated time and installation changes locally. Window titles and keystrokes are never recorded.</p>
        <hr className="my-5 opacity-20"/>
        <div className="row">
          <h2>Scan a folder while idle</h2>
          <select className="field" aria-label="Scan interval" value={options.minutes} onChange={e => setOptions({...options,minutes:Number(e.target.value)})}>
            {[5,15,30,60,240,1440].map(n => <option key={n} value={n}>Every {n} minutes</option>)}
          </select>
        </div>
        <p>After one minute without input, save folder names, paths and sizes to Snapshots. This replaces the latest searchable index.</p>
        <div className="actions my-4">
          <button className="action" onClick={() => void run('Choosing…',async () => {
            const path = await bridge.chooseFolder(); if (path) setOptions({...options,folder:path});
          })}><FolderOpen/>Choose folder</button>
          <span className="truncate" title={options.folder || ''}>{options.folder || 'Off'}</span>
          {options.folder && <button className="text-link" onClick={() => setOptions({...options,folder:null})}>Remove</button>}
        </div>
        {!!state.lastScan && <p>Last idle scan · {new Date(state.lastScan).toLocaleString()}</p>}
        {state.error && <p role="alert">{state.error}</p>}
        <div className="row mt-6"><button className="action primary save-monitor" disabled={!!busy} onClick={() => configure(false)}>Apply settings</button>
          <button className="text-link" disabled={!!busy} onClick={() => confirm === 'clear' ? configure(true) : setConfirm('clear')}>
            {confirm === 'clear' ? 'Confirm clearing activity' : 'Stop and clear activity'}</button></div>
        <p>The monitor stays open after you close the window and resumes when you next launch CoreSweep. Disable both options and apply to stop.</p>
      </article>
      <article className="panel"><div className="row"><h2>Installation changes</h2><button className="text-link" onClick={() => navigate('apps')}>Review apps</button></div>
        {state.changes.length ? state.changes.map((s,i) => <p key={i}>{s}</p>) : <p>Changes appear after two inventory checks, five minutes apart.</p>}</article>
    </>}
  </section>;
  if (view === 'recovery') return <section className="page appear">
    <div className="row page-head"><div><h1>Recovery</h1><p>Files you set aside still take up space. CoreSweep keeps them here until you restore or remove them.</p></div>
      <span className="mint">{formatBytes(items.reduce((n,h)=>n+h.bytes,0))} held</span></div>
    {status}
    {!items.length && <article className="panel"><h2><Archive/>No files set aside</h2><p>Verified duplicates you move here can be restored to their original folders.</p></article>}
    {items.map(h => {
      const release = (recycle:boolean) => void run('Checking file…',async () => {
        setItems(await bridge.tool('releaseCopy',{id:h.id,recycle})); invalidate();
      });
      return <article className="panel" key={h.id}><b className="break-all">{h.path}</b>
        <div className="row mt-3"><p>{formatBytes(h.bytes)} · {h.review < Date.now() ? 'Review due' : 'Review by '+new Date(h.review).toLocaleDateString()}</p>
          <div className="actions"><button className="action" disabled={!!busy} onClick={() => release(false)}><ArrowCounterClockwise/>Restore</button>
            <button className="action" disabled={!!busy} onClick={() => confirm === h.id ? release(true) : setConfirm(h.id)}><Trash/>{confirm===h.id ? 'Confirm recycle' : 'Recycle'}</button></div></div></article>;
    })}
  </section>;
  return <section className="page appear">
    <div className="row page-head"><div><h1>Duplicates</h1><p>Find copies you can set aside after checking which one to keep.</p></div>
      <button className="action" onClick={() => navigate('recovery')}><Archive/> Files in Recovery</button></div>
    {!scan && <article className="panel empty-workspace"><h2>Start with a scan</h2>
      <p>Scan a drive or folder to give CoreSweep a place to look for copies.</p>
      <button className="action primary" onClick={()=>navigate('drives')}>Choose what to scan</button></article>}
    {status}
    {scan && <article className="panel duplicate-controls">
      <h2>What would you like to find?</h2>
      <div className="row flex-wrap">
        <div className="actions">{['Identical files','Similar names','Similar images'].map((label,i) => <button className="action" disabled={!!busy} key={label}
          aria-pressed={mode === i} onClick={() => {setMode(i); setResult(undefined);}}>{label}</button>)}</div>
        <div className="actions"><select className="field" aria-label="Minimum file size" disabled={!!busy} value={minimum} onChange={e => {setResult(undefined);setMinimum(Number(e.target.value));}}>
          {[0,1,10,100].map(n => <option key={n} value={n}>{n ? n+' MB and larger' : 'Any nonempty file'}</option>)}</select>
          {busy === 'Comparing…' ? <button className="action" onClick={() => void bridge.tool('stopCopies')}>Stop</button> :
          <button className="action primary find-copies" disabled={!!busy || !scan} onClick={search}><MagnifyingGlass/>Find matches</button>}</div>
      </div>
      <p>{mode === 2 ? 'Look for pictures that resemble each other. Open them to check before making changes.' : mode === 1 ? 'Find names that look alike. Open each result to check whether its contents match.' :
        'Looks for files with matching contents. Protected files and files available only online are skipped.'}</p>
    </article>}
    {result && <div className="row mb-4 copy-result"><b>{result.groups.length} groups · {result.considered} considered · {result.skipped} skipped {result.limited && '· Result limit reached'}</b>
      {group && <select className="field" aria-label="Group" value={which} onChange={e => {setWhich(Number(e.target.value)); setKeep(undefined); setConfirm('');}}>
        {result.groups.map((g,i) => <option value={i} key={i}>{i+1} · {g.items[0].path.split('\\').pop()?.slice(0,26)} ({g.items.length})</option>)}</select>}</div>}
    {group && <>
      {group.exact && <div className="row mb-4"><p>Choose the copy to keep. You can set aside the others in Recovery.</p>
        <select className="field" aria-label="Review after" value={days} onChange={e => setDays(+e.target.value)}>
          {[7,30,90].map(n => <option key={n} value={n}>Review in {n} days</option>)}</select></div>}
      <div className="copy-grid">{group.items.map(item => <article className="panel" key={item.id}>
        <div className="preview"><Thumbnail item={item}/></div>
        <b className="break-all">{item.path.split('\\').at(-1)}</b>
        <p className="break-all">{item.path}</p>
        <p>{formatBytes(item.bytes)} · {new Date(item.modified).toLocaleDateString()}</p>
        <div className="actions mt-4">
          <button className="icon-btn" title="Show in File Explorer" aria-label="Show in File Explorer" onClick={() => void run('Opening…',async () => {
            const r = await bridge.executeRemediation('OpenFolder',item.path); if (!r.ok) setMessage(r.message);
          })}><FolderOpen/></button>
          {group.exact && <><button className="action" disabled={!!busy} aria-pressed={item.id===keeper} onClick={() => {setKeep(item.id);setConfirm('');}}>Keep</button>
          {keeper !== item.id && <button className="action" disabled={!!busy} onClick={() => {
            if (confirm !== String(item.id)) return setConfirm(String(item.id));
            void run('Rechecking both files…',async () => {
              await bridge.tool('holdCopy',{id:item.id,keep:keeper,days}); invalidate(); navigate('recovery');
            });
          }}>{confirm === String(item.id) ? 'Confirm move' : 'Move to recovery'}</button>}</>}
        </div>
      </article>)}</div>
    </>}
  </section>;
}
