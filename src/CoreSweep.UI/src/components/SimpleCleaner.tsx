import { ArrowRight, Broom, CaretRight, CheckCircle, Clock, Code, FolderOpen, HardDrive, ShieldCheck, SlidersHorizontal, Stack, WarningCircle } from '@phosphor-icons/react';
import type { SmartCleanerProps } from './SmartCleaner';
import type { CleanupCandidate } from '../types/ipc';
import { formatBytes, formatNumber, scanLabel } from '../utils/format';

const total = (items:CleanupCandidate[])=>items.reduce((n,c)=>n+c.bytes,0);
const groups = [
  {title:'Temporary files', note:'Short-term files and error reports. Files still in use may be skipped.', icon:Clock},
  {title:'App and graphics caches', note:'Apps will rebuild these files. The next launch may take longer.',icon:Stack},
  {title:'Project files you can rebuild',note:'Keep these unless you work on these projects and know how to rebuild them.',icon:Code},
  {title:'Check before removing',note:'These may include installers or app data. Read the details and keep anything you’re unsure about.',icon:WarningCircle},
];
function section(c:CleanupCandidate) {
  if (c.category==='DevBuildArtifacts') return 2;
  if (c.tier==='ReviewOptional' || c.tier==='ManualGuidedOnly') return 3;
  if (c.category==='TempAndCrashDumps') return 0;
  if (['DriverAndGpuCaches','PackageAndIdeCaches'].includes(c.category)) return 1;
  return 3;
}

export function SimpleCleaner(p:SmartCleanerProps & {advanced:()=>void}) {
  const report = p.report;
  const eligible = report?.candidates.filter(c=>c.canDeleteDirectly && !c.isExcluded && !c.isProtected) ?? [];
  const suggested = eligible.filter(c=>c.tier==='SafeRecommended' && section(c)<2);
  const selected = eligible.filter(c=>p.selectedIds.has(c.id));
  const bytes = total(selected);
  const possible = total(eligible);
  const permanent = selected.some(c=>!c.canRecycle);
  const cacheButton = <button className="cache-shortcut" onClick={p.onCache}>
    <div className="symbol"><Stack weight="duotone"/></div>
    <div><b>Cache cleaner</b><p>Pick apps and clear temporary copies without scanning a whole drive.</p></div>
    <CaretRight size={19}/></button>;
  return <section className="page friendly appear">
    <div className="row page-head"><div className="min-w-0"><h1>Cleanup</h1>
      <p className="truncate">{report ? 'Suggestions for '+scanLabel(report.rootPath) : 'Find space you can free up in a few steps.'}</p></div>
      {report && <div className="actions"><button className="action" onClick={p.onOverview}><HardDrive/>Scan options</button>
        <button className="action advanced" onClick={p.advanced}><SlidersHorizontal/>Advanced</button></div>}
    </div>
    {!report ? <>
      <article className="friendly-hero launch-clean">
        <div><span className="eyebrow">Start here</span>
          <h2>{p.scanning?'Checking your drive…':p.hasScan?'Check your scan for cleanup ideas':'What can I safely remove?'}</h2>
          <p>We’ll look for temporary files and other items you can review. Nothing is removed during the scan.</p>
          <div className="actions mt-5">
            {p.scanning ? <button className="action primary" onClick={p.onOverview}>View progress <ArrowRight/></button> :
            <><button className="action primary quick-scan" onClick={p.hasScan ? ()=>p.onRunAnalyze(false) : p.onScan}><Broom/>{p.hasScan?'Find suggestions':p.drive?'Scan drive '+p.drive:'Choose a drive'}</button>
              <button className="action" onClick={p.onOverview}><FolderOpen/>Choose another location</button></>}
          </div>
        </div>
        <div className="launch-art" aria-hidden="true"><Broom weight="duotone"/></div>
      </article>
      {cacheButton}
    </> : <>
      <article className="friendly-hero">
        <div><span className="eyebrow">Available for review</span><strong>{formatBytes(possible,1)}</strong>
          <p>{eligible.length} items · {formatNumber(eligible.reduce((n,c)=>n+c.fileCount,0))} files</p></div>
        <div className="quick-choice"><h2><ShieldCheck weight="duotone"/>{suggested.length?'Start with recommended items':'Review your options'}</h2>
          {suggested.length ? <><p>Choose {formatBytes(total(suggested),1)} of temporary files and caches. You can change this selection.</p>
            <button className="action primary" onClick={()=>p.onPlan(suggested.map(c=>c.id))}>Select recommended</button></> :
            <p>{possible?'There are no quick picks here. Review the groups below, or check app caches.':'No items to clean in this location. Try the cache cleaner or scan another folder.'}</p>}
        </div>
      </article>
      {cacheButton}
      {report.windowsUpdateRebootPending && <p className="caution">Windows needs a restart. Update files are protected.</p>}
      {!!eligible.length && <><div className="row choice-heading"><h2>Choose what to remove</h2><span className="muted">Open a group to see individual items</span></div>
      <div className="friendly-list">
        {groups.map(({title,note,icon:Icon},i)=>{
          const items = eligible.filter(c=>section(c)===i);
          if (!items.length) return null;
          const count = items.filter(c=>p.selectedIds.has(c.id)).length;
          const bulk = (on:boolean) => {
            const next = new Set(p.selectedIds);
            for(const c of items) { if(on) next.add(c.id); else next.delete(c.id); }
            p.onPlan([...next]);
          };
          return <article className="choice-group" key={title} data-on={count>0}>
            <input type="checkbox" aria-label={'Select '+title} checked={count===items.length}
              ref={el=>{if(el)el.indeterminate=count>0 && count<items.length;}} onChange={e=>bulk(e.target.checked)}/>
            <details>
              <summary><span className="symbol"><Icon weight="duotone"/></span>
                <div><b>{title}</b><p>{note}</p></div>
                <div className="choice-size"><b>{formatBytes(total(items),1)}</b><p>{count} of {items.length} selected</p></div><CaretRight className="caret" size={17}/></summary>
              {items.map(c=><div className="choice-item" key={c.id}>
                <label><input type="checkbox" checked={p.selectedIds.has(c.id)} onChange={()=>p.onToggleSelect(c.id)}/>
                  <div><b>{c.title}</b><p>{c.detectionReason}</p><p className="break-all">{c.path}</p>
                  {!c.canRecycle && <p className="caution">Permanent removal only</p>}</div></label>
                <b>{formatBytes(c.bytes,1)}</b><button className="icon-btn" aria-label={'Show '+c.title+' in Explorer'} title="Show in Explorer" onClick={()=>p.onInspect(c.path)}><FolderOpen/></button>
              </div>)}
            </details>
          </article>;
        })}
      </div></>}
      {report.candidates.length>eligible.length && <p className="protection-note"><CheckCircle/> {report.candidates.length-eligible.length} protected or unavailable items are left out. See Advanced for details.</p>}
      {!!eligible.length && <footer className="decision row"><div aria-live="polite">
        <b>{formatBytes(bytes,1)} selected</b>
        <p className={permanent?'caution':''}>{permanent?'This selection skips the Recycle Bin. Review carefully.':selected.length?'You’ll confirm before anything is removed.':'Choose items above to get started.'}</p>
      </div>
      <div className="actions"><button className="text-link" disabled={!selected.length} onClick={()=>p.onPlan([])}>Clear selection</button>
        <button className="action primary simple-review" disabled={!selected.length} onClick={()=>p.onStartClean(permanent)}>Review cleanup <ArrowRight/></button>
      </div></footer>}
    </>}
  </section>;
}
