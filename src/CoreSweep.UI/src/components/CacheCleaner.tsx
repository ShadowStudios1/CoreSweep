import { useEffect, useRef, useState } from 'react';
import { ArrowClockwise, ArrowRight, CheckCircle, Clock, ShieldCheck, Trash } from '@phosphor-icons/react';
import { bridge } from '../lib/bridge';
import { formatBytes, formatNumber } from '../utils/format';
import type { AppFolder, CleanExecutionResult } from '../types/ipc';
import { AppLogo, useLogos } from './AppLogo';

type CacheApp = {name:string; category:string; blocked:string|null; folders:AppFolder[]};
type Inventory = {apps:CacheApp[]; skipped:number};
const size = (folders:AppFolder[]) => folders.reduce((n,f)=>n+f.bytes,0);

export default function CacheCleaner({changed}:{changed:()=>void}) {
  const [state,setState] = useState<Inventory>();
  const [busy,setBusy] = useState('Looking for app caches…');
  const [selected,setSelected] = useState<string[]>([]);
  const [query,setQuery] = useState('');
  const [error,setError] = useState('');
  const [result,setResult] = useState<CleanExecutionResult>();
  const [permanent,setPermanent] = useState(false);
  const [cleaning,setCleaning] = useState(false);
  const [current,setCurrent] = useState('');
  const dialog = useRef<HTMLDialogElement>(null);
  const apps = state?.apps ?? [];
  const available = apps.filter(a=>!a.blocked);
  const visible = apps.filter(a=>(a.name+' '+a.category).toLowerCase().includes(query.trim().toLowerCase()));
  const logos = useLogos(apps.map(a=>a.folders[0].id));
  const ready = visible.filter(a=>!a.blocked).flatMap(a=>a.folders);
  const chosen = available.flatMap(a=>a.folders).filter(f=>selected.includes(f.id));
  const all = ready.length>0 && ready.every(f=>selected.includes(f.id));
  const total = size(available.flatMap(a=>a.folders));

  async function scan() {
    setBusy('Looking for app caches…'); setError(''); setSelected([]); setState(undefined);
    try { setState(await bridge.tool<Inventory>('scanAppCaches')); }
    catch(e) { setError(String(e)); }
    finally { setBusy(''); }
  }
  useEffect(()=>{ void scan(); return bridge.onCleanProgress(ev=>setCurrent(ev.currentTarget)); },[]);
  function toggle(folders:AppFolder[],on:boolean) {
    const ids = folders.map(f=>f.id);
    setSelected(old=>on ? [...new Set([...old,...ids])] : old.filter(id=>!ids.includes(id)));
  }
  async function clean() {
    if (!chosen.length || cleaning) return;
    setCleaning(true); setError(''); setCurrent('Rechecking your choices…');
    try {
      const res = await bridge.tool<CleanExecutionResult>('cleanAppCaches',{ids:chosen.map(f=>f.id),permanent});
      setResult(res); changed(); setQuery(''); await scan();
    } catch(e) { setError(String(e)); setSelected([]); }
    finally { setCleaning(false); dialog.current?.close(); }
  }
  return <section className="page friendly appear cache-page" aria-busy={!!busy}>
    <div className="row page-head"><div><h1>Cache cleaner</h1>
      <p>Remove temporary copies that apps can download or create again.</p></div>
      <button className="action" disabled={!!busy || cleaning} onClick={()=>{setResult(undefined);void scan();}}><ArrowClockwise/> Refresh</button>
    </div>
    {result && <article className="panel cache-receipt" role="status"><div className="row"><h2><CheckCircle/>{result.succeededItemCount} folders {result.permanentDelete ? 'cleaned' : 'moved to the Recycle Bin'}</h2>
      <button className="text-link" onClick={()=>setResult(undefined)}>Dismiss</button></div>
      <p>{result.permanentDelete ? formatBytes(result.netDriveReclaimedBytes)+' increase in drive space' : 'Empty the Recycle Bin when you’re ready to free up disk space.'}</p>
      {result.outcomes.filter(o=>o.status!=='Deleted').map(o=><p key={o.candidateId}>{o.title} · {o.message}</p>)}</article>}
    {error && <div role="alert">{error}</div>}
    {busy && <div className="panel checking" role="status"><ArrowClockwise className="animate-spin"/>{busy}</div>}
    {state && <>
      <article className="friendly-hero">
        <div><span className="eyebrow">Available to clean</span><strong>{formatBytes(total,1)}</strong>
          <p>{available.length} of {apps.length} apps ready · {apps.length-available.length} protected or open</p></div>
        <div className="assurance"><ShieldCheck size={30}/><div><b>Personal data stays put</b>
          <p>Only known cache folders are listed. Passwords, bookmarks, chats and sign-ins stay outside the selection. Apps may load more slowly next time.</p></div></div>
      </article>
      {!!state.skipped && <p className="mb-3">{state.skipped} locations skipped due to exclusions, links, long paths or access restrictions.</p>}
      {apps.length ? <>
        <div className="row cache-tools"><input type="search" className="field" placeholder="Find an app" aria-label="Find an app" value={query} onChange={e=>setQuery(e.target.value)}/>
          <button className="text-link" disabled={!ready.length} onClick={()=>toggle(ready,!all)}>{all?'Deselect shown':'Select available'} ({ready.length} folders)</button></div>
        <div className="friendly-list">{visible.map(a=>{
          const amount = size(a.folders);
          const count = a.folders.filter(f=>selected.includes(f.id)).length;
          return <article className="cache-item" key={a.folders[0].id} data-on={count>0}>
            <label className="cache-row">
              <input type="checkbox" disabled={!!a.blocked} aria-label={a.name} checked={count===a.folders.length}
                ref={c=>{if(c)c.indeterminate=count>0 && count<a.folders.length;}} onChange={e=>toggle(a.folders,e.target.checked)}/>
              <AppLogo name={a.name} src={logos[a.folders[0].id]}/>
              <div><b>{a.name}</b><p>{a.category} · {formatNumber(a.folders.reduce((s,f)=>s+f.files,0))} files</p></div>
              <div className="cache-status">{a.blocked ? <span><Clock/>{a.blocked}</span> :
                <div className="cache-proportion"><i style={{width:(100*amount/(total||1))+'%'}}/></div>}</div>
              <b>{formatBytes(amount,1)}</b>
            </label>
            <details><summary>View {a.folders.length} cache {a.folders.length===1?'folder':'folders'}</summary>
              {a.folders.map(f=><label className="folder-pick" key={f.id}><input type="checkbox" disabled={!!a.blocked} checked={selected.includes(f.id)} onChange={e=>toggle([f],e.target.checked)}/>
                <span>{f.path}</span><b>{formatBytes(f.bytes,1)}</b></label>)}</details>
          </article>;
        })}{!visible.length && <p className="p-5">No apps match this search.</p>}</div>
        <footer className="decision row">
          <div><b>{formatBytes(size(chosen),1)} selected</b><p>{chosen.length} folders across {apps.filter(a=>a.folders.some(f=>selected.includes(f.id))).length} apps</p></div>
          <div className="actions"><button className="text-link" disabled={!chosen.length} onClick={()=>setSelected([])}>Clear selection</button>
          <button className="action primary cache-review" disabled={!chosen.length || !!error} onClick={()=>{setPermanent(false);dialog.current?.showModal();}}>Review cleanup <ArrowRight/></button></div>
        </footer>
      </> : <article className="panel"><h2><CheckCircle/>No supported caches found</h2><p>Only supported apps with measurable cache files appear here.</p></article>}
    </>}
    <dialog ref={dialog} className="panel cache-dialog" aria-labelledby="cache-heading" onCancel={e=>{if(cleaning)e.preventDefault();}}>
      <h2 id="cache-heading">{cleaning ? 'Cleaning caches…' : 'Review your caches'}</h2>
      {cleaning ? <p role="status">{current}</p> : <>
        <p>{chosen.length} folders · {formatBytes(size(chosen),1)}. Close these apps until cleanup finishes.</p>
        <ul>{available.filter(a=>a.folders.some(f=>selected.includes(f.id))).map(a=><li key={a.folders[0].id}>{a.name}<b>{formatBytes(size(a.folders.filter(f=>selected.includes(f.id))),1)}</b></li>)}</ul>
        <label className="actions"><input type="checkbox" checked={permanent} onChange={e=>setPermanent(e.target.checked)}/>Delete permanently to free space now</label>
        <p>{permanent?'This skips the Recycle Bin and cannot be undone.':'You can restore these files until you empty the Recycle Bin. They still use space until then.'}</p>
        <div className="actions justify-end mt-6"><button className="action" autoFocus onClick={()=>dialog.current?.close()}>Cancel</button>
          <button className={permanent?'action danger':'action primary'} disabled={!chosen.length} onClick={clean}><Trash/>{permanent?'Delete permanently':'Move to Recycle Bin'}</button></div>
      </>}
    </dialog>
  </section>;
}
