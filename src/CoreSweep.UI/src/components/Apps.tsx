import { useEffect, useRef, useState } from 'react';
import { ArrowClockwise, ArrowSquareOut, BookmarkSimple, CheckCircle, Trash } from '@phosphor-icons/react';
import { motion } from 'motion/react';
import { bridge } from '../lib/bridge';
import type { AppInventory, AppReview, InstalledApp } from '../types/ipc';
import { formatBytes, formatNumber } from '../utils/format';
import { AppLogo, useLogos } from './AppLogo';
import '../styles/apps.css';

const filters = ['All apps', 'Suggested', 'Recent', 'Unknown', 'Other'] as const;
type Filter = typeof filters[number];
const day = 86400000;
const pageSize = 24;
const age = (a: InstalledApp) => a.lastLaunch ? Math.floor((Date.now() - a.lastLaunch) / day) : 0;
function launchLabel(a: InstalledApp) {
  if (a.running) return 'Running now';
  if (!a.lastLaunch) return 'Unknown';
  const days = age(a);
  return days === 0 ? 'Today' : days === 1 ? 'Yesterday' : String(days) + ' days ago';
}
const score = (a: InstalledApp) => Math.log2(2 + a.bytes / 1048576) * Math.min(age(a), 365);
const estimate = (bytes: number) => bytes ? formatBytes(bytes, 1) : '—';

function getKept(): string[] {
  try {
    const ids = JSON.parse(localStorage.getItem('keptApps') || '[]');
    return Array.isArray(ids) ? ids : [];
  } catch { return []; }
}

function Confirm({ app, review, selected, close, accept }: {
  app: InstalledApp; review: AppReview | null; selected: string[];
  close: () => void; accept: () => void;
}) {
  const ref = useRef<HTMLDialogElement>(null);
  useEffect(() => { ref.current?.showModal(); }, []);
  const folders = review?.folders?.filter(f => selected.includes(f.id));
  return <dialog ref={ref} className="app-confirm panel appear" aria-labelledby="app-confirm-title" onCancel={close}>
    <h2 id="app-confirm-title">{folders ? 'Move selected folders to the Recycle Bin?' :
      app.uninstaller ? `Start the uninstaller for ${app.name}?` : 'Open Windows Installed apps?'}</h2>
    {folders ? <>
      <p>These folders can include saved work, settings and profiles. Check each path before continuing.</p>
      {folders.map(f => <p key={f.id}><b>{f.path}</b> · {formatBytes(f.bytes, 1)}</p>)}
    </> : <>
      <p>{[app.name, app.version, app.publisher || 'Unknown publisher', app.scope].filter(Boolean).join(' · ')}</p>
      {app.uninstaller ? <><p>Only continue if you trust this registered uninstaller. It may remove app data.</p>
        <p><b>{app.uninstaller}</b></p></> :
        <p>Find {app.name} in Windows and choose Uninstall. CoreSweep can then check for remaining folders.</p>}
      {app.shared && <p className="caution">Other software may depend on this component.</p>}
      <p>Keep CoreSweep open to review leftovers after removal.</p>
    </>}
    <div className="actions"><button className="action" autoFocus onClick={close}>Cancel</button>
      <button className="action primary" onClick={accept}>{folders ? 'Move to Recycle Bin' :
        app.uninstaller ? 'Launch uninstaller' : 'Open Settings'}</button></div>
  </dialog>;
}

export function Apps({ onChanged,canUninstall }: { onChanged: () => void; canUninstall:boolean }) {
  const [data, setData] = useState<AppInventory>({ apps: [], review: null });
  const [busy, setBusy] = useState('Reading installed apps…');
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const [query, setQuery] = useState('');
  const [sort, setSort] = useState('priority');
  const [filter, setFilter] = useState<Filter>('All apps');
  const [threshold, setThreshold] = useState(90);
  const [limit, setLimit] = useState(pageSize);
  const [kept, setKept] = useState(getKept);
  const [confirm, setConfirm] = useState<InstalledApp | null>(null);
  const [selected, setSelected] = useState<string[]>([]);
  const [queue, setQueue] = useState<string[]>([]);
  const [usage, setUsage] = useState<Record<string,{last:number;sessions:number;seconds:number}>>({});
  const { review } = data;
  const apps = data.apps.map(a => usage[a.id] ? {...a, lastLaunch: Math.max(a.lastLaunch ?? 0,usage[a.id].last)} : a);
  const next = apps.find(a => queue.includes(a.id) && !a.running);
  async function measure(id:string) {
    const m = await bridge.tool<{installed:number;data:number;cache:number;partial:boolean;missing:boolean;shared:boolean}>('footprint',{id});
    const title = apps.find(a => a.id === id)?.name;
    setNotice([title,m.shared ? 'Shared install · measurement skipped' :
      ['Install ' + formatBytes(m.installed), 'Data ' + formatBytes(m.data), 'Cache ' + formatBytes(m.cache)].join(' · '),
      m.partial && 'Partial result', m.missing && 'Registered folder missing or inaccessible'].filter(Boolean).join(' · '));
    document.querySelector('.apps-page')?.scrollTo(0,0);
  }

  async function run(label: string, task: () => Promise<void>) {
    setBusy(label);
    setNotice('');
    setError('');
    try { await task(); }
    catch (e) { setError(e instanceof Error ? e.message : 'Unable to complete this action. Try refreshing.'); }
    finally { setBusy(''); }
  }

  function refresh() {
    void bridge.tool<{stats: typeof usage}>('getMonitor').then(s => setUsage(s.stats || {})).catch(() => {});
    void run('Reading installed apps…', async () => {
      setData(await bridge.getApps());
      setSelected([]);
    });
  }

  useEffect(() => { refresh(); }, []);

  function check() {
    void run('Checking registration and matching folders…', async () => {
      setSelected([]);
      setData({ apps, review: review && { ...review, folders: null } });
      setData(await bridge.scanLeftovers());
      onChanged();
    });
  }

  function accept() {
    if (!confirm) return;
    setConfirm(null);
    if (!review) {
      void run('Opening uninstaller…', async () => {
        setData({ apps, review: await bridge.startUninstall(confirm.id) });
        setQueue(q => q.filter(id => id !== confirm.id));
        document.querySelector('.apps-page')?.scrollTo(0, 0);
      });
    } else {
      void run('Verifying and recycling folders…', async () => {
        setData({ apps, review: { ...review, folders: null } });
        setSelected([]);
        const result = await bridge.recycleLeftovers(selected);
        onChanged();
        setNotice(`Moved ${result.succeededItemCount} of ${selected.length} folders to the Recycle Bin. ${result.outcomes.find(o => o.status !== 'Deleted')?.message || ''}`);
        setData(await bridge.scanLeftovers());
      });
    }
  }

  function toggleKeep(id: string) {
    const next = kept.includes(id) ? kept.filter(k => k !== id) : [...kept, id];
    setKept(next);
    try { localStorage.setItem('keptApps', JSON.stringify(next)); }
    catch { setError('Could not save your preference for the next session.'); }
  }

  function classify(a: InstalledApp): Filter {
    if (a.running) return 'Recent';
    if (!a.lastLaunch) return 'Unknown';
    if (age(a) < threshold) return 'Recent';
    if (a.shared || kept.includes(a.id)) return 'Other';
    return 'Suggested';
  }

  const rows = apps.map(app => ({ app, group: classify(app) }));
  const suggestions = rows.filter(r => r.group === 'Suggested');
  const search = query.toLocaleLowerCase().trim();
  const visible = rows.filter(({ app: a, group }) => (filter === 'All apps' || filter === group) &&
    `${a.name} ${a.publisher}`.toLocaleLowerCase().includes(search));
  visible.sort(({ app: a, group: ga }, { app: b, group: gb }) => {
    if (sort === 'size') return b.bytes - a.bytes;
    if (sort === 'oldest') return (a.lastLaunch || Infinity) - (b.lastLaunch || Infinity);
    if (sort === 'priority') return Number(gb === 'Suggested') - Number(ga === 'Suggested') ||
      (ga === 'Suggested' ? score(b) - score(a) : b.bytes - a.bytes);
    return a.name.localeCompare(b.name);
  });

  const logos = useLogos(visible.slice(0,limit).map(row=>row.app.id));
  return <section className="page apps-page appear" aria-busy={!!busy}>
    <header className="row page-head">
      <div><h1>Apps</h1><p>See which apps take up space, remove apps you no longer use, and find files they left behind.</p></div>
      <div className="actions">
      {queue.length > 0 && <button className="action primary" disabled={!next || !!busy || !!review} onClick={() => next && setConfirm(next)}>Review queue ({queue.length})</button>}
      <button className="action" title="Move or uninstall eligible apps in Windows" onClick={() => void bridge.tool('installedSettings').catch(e => setError(String(e)))}>Store apps &amp; move</button>
      <button className="action" disabled={!!busy} onClick={refresh}><ArrowClockwise />Refresh</button></div>
    </header>
    {canUninstall && <section className="self-removal row">
      <div className="actions"><img src="./coresweep-icon.png" width={30} height={30} alt=""/><div><b>CoreSweep</b><p>Remove CoreSweep and choose which saved data to keep.</p></div></div>
      <button className="action" disabled={!!busy || !!review} onClick={()=>void run('Opening uninstall options…',async()=>{
        if (!await bridge.tool<boolean>('openUninstaller')) throw new Error('Could not open the uninstaller.');
      })}>Uninstall CoreSweep…</button>
    </section>}
    {busy && <p role="status" className="app-busy">{busy}</p>}
    {error && <div role="alert">{error}</div>}
    {notice && <div role="status" className="panel mint">{notice}</div>}

    {review && <section className="panel app-follow appear">
      <div className="row">
        <h2>{review.folders ? 'Files left behind' : 'Finish uninstalling'} · {review.app.name}</h2>
        <button className="text-link" disabled={!!busy} onClick={() => void run('Closing review…', async () => {
          await bridge.dismissReview();
          setData({ ...data, review: null });
          setSelected([]);
          setData(await bridge.getApps());
        })}>{review.folders ? 'Done' : 'Dismiss'}</button>
      </div>
      {!review.folders ? <p>Complete removal in {review.app.uninstaller ? 'the uninstaller' : 'Windows Settings'}, then check here. If you cancelled, dismiss this review.</p> :
        review.folders.length ? <p>Possible matches can contain personal data. Select only folders you recognize and no longer need.</p> :
          <p>No eligible folders found. CoreSweep skips shared, protected and uncertain matches.</p>}
      {review.folders?.map(f => <label className="app-folder" key={f.id}>
        <input type="checkbox" checked={selected.includes(f.id)} disabled={!!busy}
          onChange={e => setSelected(e.target.checked ? [...selected, f.id] : selected.filter(id => id !== f.id))} />
        <div><b>{f.path}</b><p>{f.source} · {formatNumber(f.files)} files</p></div>
        <b>{formatBytes(f.bytes, 1)}</b>
      </label>)}
      <div className="actions">
        <button className={review.folders ? 'action' : 'action primary'} disabled={!!busy} onClick={check}>
          {review.folders ? 'Scan again' : 'Check & scan leftovers'}</button>
        {!!review.folders?.length && <button className="action primary" disabled={!selected.length || !!busy}
          onClick={() => setConfirm(review.app)}><Trash />Review selected ({selected.length})</button>}
      </div>
    </section>}

    <section className="panel app-stats">
      <div className="row">
        <div><h2><CheckCircle className="mint" size={19} />{suggestions.length} suggested for review</h2>
          <p>{suggestions.some(r => r.app.bytes > 0) ? `${formatBytes(suggestions.reduce((n, r) => n + r.app.bytes, 0), 1)} reported · ` : ''}
            Ranked by time since launch and reported size</p></div>
        <select className="field" aria-label="Suggest after" value={threshold}
          onChange={e => { setThreshold(Number(e.target.value)); setLimit(pageSize); }}>
          {[30, 60, 90, 180, 365].map(n => <option value={n} key={n}>{n}+ days ago</option>)}
        </select>
      </div>
      <div className="usage-track" aria-hidden="true">{filters.slice(1).map((k, i) =>
        <motion.div key={k} className={`usage-${i}`} initial={{ width: 0 }}
          animate={{ width: `${100 * rows.filter(r => r.group === k).length / (rows.length || 1)}%` }} />)}
      </div>
      <div className="app-filters">{filters.map((k, i) =>
        <button key={k} aria-pressed={filter === k} onClick={() => { setFilter(k); setLimit(pageSize); }}>
          {i > 0 && <i className={`usage-${i - 1}`} />}{k} <b>{i ? rows.filter(r => r.group === k).length : rows.length}</b>
        </button>)}</div>
      <p>Launch history covers this Windows account and can miss activity. Unknown dates never trigger suggestions.</p>
      <details><summary>How suggestions work</summary><p>CoreSweep matches optional foreground samples and Explorer launch records to desktop executables.
        Running apps count as recent. Older apps marked Keep and likely shared components appear under Other.
        Sizes are estimates from installers. Check other users’ needs before uninstalling a shared app.
        Store-only apps may only appear in Windows Settings.</p></details>
    </section>

    <div className="actions app-search">
      <input className="field" type="search" placeholder="Search apps or publishers" aria-label="Search apps or publishers"
        value={query} onChange={e => { setQuery(e.target.value); setLimit(pageSize); }} />
      <select className="field" aria-label="Sort apps" value={sort} onChange={e => setSort(e.target.value)}>
        <option value="priority">Suggested first</option><option value="size">Largest first</option>
        <option value="oldest">Oldest launch</option><option value="name">Name A–Z</option>
      </select>
    </div>
    <section className="panel app-list">
      <div className="app-line eyebrow"><span>Application</span><span>Last activity</span><span>Size</span></div>
      {visible.slice(0, limit).map(({ app: a, group }) => <div key={a.id} className="app-line app-item">
        <div className="app-identity">
          <input type="checkbox" aria-label={'Queue ' + a.name} title="Queue for individual review" disabled={a.running && !queue.includes(a.id)} checked={queue.includes(a.id)}
            onChange={e => setQueue(e.target.checked ? [...queue,a.id] : queue.filter(id => id !== a.id))}/>
          <AppLogo name={a.name} src={logos[a.id]}/>
          <div><b>{a.name}</b><p>{[a.publisher || 'Publisher unknown', a.version, a.scope].filter(Boolean).join(' · ')}</p></div>
        </div>
        <div className={group === 'Suggested' ? 'mint' : ''}>
          {launchLabel(a)}
          {usage[a.id] && <p>{usage[a.id].sessions} sessions · {Math.ceil(usage[a.id].seconds/60)} min</p>}
          <p>{a.shared ? 'Possible dependency' : a.lastLaunch ? new Date(a.lastLaunch).toLocaleDateString() : 'No matching record'}</p>
        </div>
        <button className="text-link flex-col" disabled={!!busy} title="Measure install, data and cache" onClick={() => void run('Measuring folders…',() => measure(a.id))}>{estimate(a.bytes)}<small>Measure</small></button>
        <div className="actions">
          <button className="icon-btn" aria-pressed={kept.includes(a.id)} aria-label={`Keep ${a.name} out of suggestions`}
            title="Keep out of suggestions" onClick={() => toggleKeep(a.id)}>
            <BookmarkSimple weight={kept.includes(a.id) ? 'fill' : 'regular'} /></button>
          <button className="action app-uninstall" disabled={!!busy || !!review || a.running}
            title={a.running ? 'Close the app and refresh' : review ? 'Finish the current review first' : a.uninstaller || 'Open Windows Settings'}
            onClick={() => setConfirm(a)}>{a.uninstaller ? 'Uninstall' : <>Settings <ArrowSquareOut /></>}</button>
        </div>
      </div>)}
      {!busy && !visible.length && <p className="app-empty">{error && !apps.length ? 'Refresh to try again.' :
        filter === 'Suggested' && !query ? 'No apps meet this threshold.' : 'No matching desktop apps.'}</p>}
      {visible.length > limit && <button className="text-link" onClick={() => setLimit(limit + pageSize)}>
        Show more · {visible.length - limit} remaining</button>}
    </section>
    {confirm && <Confirm app={confirm} review={review} selected={selected} close={() => setConfirm(null)} accept={accept} />}
  </section>;
}
