import { useMemo, useState } from 'react';
import { ArrowsClockwise, ArrowSquareOut, Broom, ShieldPlus, LockKey, Target, WarningCircle } from '@phosphor-icons/react';
import type { AnalysisProgressEvent, AnalysisReport, CleanupCandidate } from '../types/ipc';
import { formatBytes, formatCategoryLabel, formatDate, formatDuration, formatNumber, relativePath } from '../utils/format';
import { SimpleCleaner } from './SimpleCleaner';
import { CacheRules } from './CacheRules';
import { AnimatedBytes } from './AnimatedCounter';
import { Meter, palette } from './Charts';

export interface SmartCleanerProps {
  onCache: () => void;
  onOverview: () => void;
  onScan: () => void;
  drive?: string;
  scanning:boolean;
  hasScan:boolean;
  scanned: number;
  report: AnalysisReport | null;
  isAnalyzing: boolean;
  analyzeProgress: AnalysisProgressEvent | null;
  selectedIds: Set<string>;
  onToggleSelect: (id: string) => void;
  onSelectPreset: (preset: 'safe' | 'safe-regen' | 'none') => void;
  onExcludeCandidate: (candidate: CleanupCandidate) => void;
  onRunAnalyze: (systemAudit?: boolean) => void;
  onPlan: (ids: string[]) => void;
  onInspect: (path: string) => void;
  canAudit: boolean;
  onStartClean: (permanentDelete: boolean) => void;
  onOpenGuides: () => void;
}

const tiers = {
  SafeRecommended: 'Recommended', RegenerableDevAndCache: 'Rebuildable',
  ReviewOptional: 'Review first', ManualGuidedOnly: 'Guided only',
};
const eligible = (c: CleanupCandidate) => !c.isExcluded && !c.isProtected && c.canDeleteDirectly;

// Prefer low-risk items. Within the same tier first consider older items,
// then take the smallest single item that can close the gap.
export function planSpace(items: CleanupCandidate[], target: number): string[] {
  const ids: string[] = [];
  const recent = Date.now() - 30 * 86400000;
  for (const tier of ['SafeRecommended', 'RegenerableDevAndCache']) {
    const options = items.filter(c => eligible(c) && c.tier === tier && c.bytes > 0)
      .sort((a, b) => b.bytes - a.bytes);
    for (const old of [true, false]) {
      const group = options.filter(c => (c.lastModifiedUnixMs > 0 && c.lastModifiedUnixMs < recent) === old);
      for (let i = 0; i < group.length && target > 0; i++) {
        if (group[i].bytes >= target) {
          while (i + 1 < group.length && group[i + 1].bytes >= target) i++;
        }
        ids.push(group[i].id);
        target -= group[i].bytes;
      }
    }
  }
  return ids;
}

export function SmartCleaner(p: SmartCleanerProps) {
  const [advanced, setAdvanced] = useState(false);
  const [tier, setTier] = useState('');
  const [category, setCategory] = useState('');
  const [search, setSearch] = useState('');
  const [goal, setGoal] = useState('1');
  const [limit, setLimit] = useState(60);
  const [onlySelected, setOnlySelected] = useState(false);
  const { report, analyzeProgress: progress, selectedIds } = p;
  const target = Math.round(Number(goal) * 1024 ** 3);
  const items = report?.candidates ?? [];
  const selected = items.filter(c => selectedIds.has(c.id) && eligible(c));
  const bytes = selected.reduce((sum, c) => sum + c.bytes, 0);
  const filtered = useMemo(() => {
    const q = search.trim().toLowerCase();
    return items.filter(c => (!tier || c.tier === tier) && (!category || c.category === category)
      && (!onlySelected || selectedIds.has(c.id)) && (!q || [c.title, c.path, c.detectionReason].some(v => v.toLowerCase().includes(q))))
      .sort((a, b) => Number(eligible(b)) - Number(eligible(a)) || b.bytes - a.bytes);
  }, [items, tier, category, onlySelected, selectedIds, search]);
  const reset = () => { setOnlySelected(false); setTier(''); setSearch(''); setCategory(''); setLimit(60); };

  if (p.isAnalyzing) return <section className="page center-page">
    <div className="panel scan-panel appear">
      <span className="eyebrow">Cleanup</span><h1>{progress?.phase}</h1><p>{progress?.activeDetail}</p>
      <div className="my-6"><Meter ratio={(progress?.percentComplete ?? 0) / 100} /></div>
      {progress?.stages.map(stage => <div className="row my-3" key={stage.id}><span>{stage.label}</span>
        <span className="mint">{stage.status === 'done' ? 'Done' : stage.status === 'running' ? 'Checking…' : 'Waiting'}</span></div>)}
    </div>
  </section>;

  if (!advanced || !report) return <SimpleCleaner {...p} advanced={()=>setAdvanced(true)}/>;

  return <section className="page cleaner appear">
    <div className="row page-head">
      <div><h1>Advanced cleanup</h1><p>{report ? `${items.length} suggestions · ${formatDuration(report.elapsedMs)} analysis` : 'Check the current scan for suggestions.'}</p></div>
      <div className="actions">
        <button className="action" onClick={()=>{reset();setAdvanced(false);}}>Simple view</button>
        {p.canAudit && <button className="action" title="Optional installed-app checks. Administrator mode also runs MSI, DISM and shadow copy checks, which may take a minute."
          onClick={() => { reset(); p.onRunAnalyze(true); }}>Windows audit</button>}
        <button className="action" onClick={() => { reset(); p.onRunAnalyze(false); }}><ArrowsClockwise /> Recheck</button>
      </div>
    </div>
    {report && <>
      {report.windowsUpdateRebootPending && <p className="caution"><WarningCircle/> Windows needs a restart. Update staging is protected.</p>}
      <article className="panel plan">
        <div>
          <span className="muted">Available for review</span>
          <h2 className="total">{formatBytes(report.totalReclaimableBytes)}</h2>
          <div className="mix">{[report.safeRecommendedBytes, report.regenerableBytes, report.reviewOptionalBytes].map((size, i) =>
            <i key={i} style={{ background: palette[i], flex: size }} />)}</div>
          <div className="keys">{Object.values(tiers).slice(0, 3).map((label, i) =>
            <span key={label}><i style={{ background: palette[i] }} />{label}</span>)}</div>
        </div>
        <div>
          <h2><Target size={19}/> Space target</h2>
          <div className="actions my-3">
            <input type="number" min="0.01" step="0.1" className="field w-24" aria-label="Space target in GB" value={goal} onChange={e => setGoal(e.target.value)} /> GB
            <button className="action" disabled={!Number.isFinite(target) || target <= 0 || !(report.safeRecommendedBytes + report.regenerableBytes)}
              onClick={() => { reset(); p.onPlan(planSpace(items, target)); setOnlySelected(true); }}>Suggest a plan</button>
          </div>
          <p>Prioritizes older caches, then rebuildable files. Review-only items stay out.</p>
        </div>
      </article>
      {selected.length > 0 && <section className="panel simulation appear">
        <div className="row"><h2>Cleanup preview</h2><b className="mint">{formatBytes(p.scanned)} → {formatBytes(Math.max(0,p.scanned-bytes))}</b></div>
        <div className="my-3"><Meter ratio={Math.min(1,bytes/Math.max(1,p.scanned))}/></div>
        <p>Up to {formatBytes(bytes)} from {formatNumber(selected.reduce((n,c)=>n+c.fileCount,0))} files in this scan. Locked files may stay. Recycled files use space until the bin is emptied.</p>
        {selected.some(c=>c.tier==='RegenerableDevAndCache') && <p>{formatBytes(selected.filter(c=>c.tier==='RegenerableDevAndCache').reduce((n,c)=>n+c.bytes,0))} may need rebuilding or downloading again.</p>}
        {selected.some(c=>!c.canRecycle) && <p className="caution">This selection requires permanent deletion. Remove items that cannot be recycled to use the Recycle Bin.</p>}
      </section>}
      <CacheRules inspect={p.onInspect}/>
      {report.manualGuides.length > 0 && <button className="text-link mb-4" onClick={p.onOpenGuides}>{report.manualGuides.length} guided fixes available →</button>}
      {items.length > 0 ? <>
        <div className="row flex-wrap mb-3">
          <div className="actions flex-wrap">
            <input type="search" className="field w-44" aria-label="Filter suggestions" value={search} onChange={e => setSearch(e.target.value)} placeholder="Filter suggestions" />
            <select className="field" aria-label="Risk level" value={tier} onChange={e => setTier(e.target.value)}>
              <option value="">All levels</option>{Object.entries(tiers).map(([key, label]) => <option value={key} key={key}>{label}</option>)}
            </select>
            <select className="field" aria-label="Category" value={category} onChange={e => setCategory(e.target.value)}>
              <option value="">All categories</option>{Array.from(new Set(items.map(c => c.category))).map(c => <option key={c} value={c}>{formatCategoryLabel(c)}</option>)}
            </select>
            <button className="action" aria-pressed={onlySelected} onClick={() => setOnlySelected(!onlySelected)}>Selected ({selected.length})</button>
          </div>
          <select className="field" aria-label="Selection preset" value="" onChange={e => { reset(); p.onSelectPreset(e.target.value as 'safe' | 'safe-regen' | 'none'); }}>
            <option disabled value="">Select across all</option><option value="safe">Recommended</option>
            <option value="safe-regen">Include rebuildable</option><option value="none">Clear selection</option>
          </select>
        </div>
        <div className="suggestions">
          {!filtered.length && <p className="p-6">No matching suggestions. <button className="text-link" onClick={reset}>Reset filters</button></p>}
          {filtered.slice(0, limit).map((c, i) => <article key={c.id + i} className="candidate" data-active={selectedIds.has(c.id)}>
            <input type="checkbox" disabled={!eligible(c)} aria-label={c.title} checked={eligible(c) && selectedIds.has(c.id)} onChange={() => p.onToggleSelect(c.id)}/>
            <div className="min-w-0">
              <div className="actions"><h3 className="truncate" title={c.title}>{c.title}</h3>
                <small style={{ color: palette[Object.keys(tiers).indexOf(c.tier)] }}>{eligible(c) ? tiers[c.tier] : c.isExcluded ? 'Excluded' : 'Protected'}</small></div>
              <p className="truncate" title={c.path}>{relativePath(report.rootPath, c.path)}</p>
              <details><summary>Why this item?</summary>
                <p>{c.detectionReason}</p><p>{c.evidenceTags.join(' · ')} · Modified {formatDate(c.lastModifiedUnixMs)}</p>
                {!eligible(c) && <p>{c.protectionReason ?? (c.requiresAdmin ? 'Administrator access required.' : 'Review in Guided fixes.')}</p>}
              </details>
            </div>
            <div className="text-right"><b>{formatBytes(c.bytes, 1)}</b><p>{formatNumber(c.fileCount)} {c.fileCount === 1 ? 'file' : 'files'}</p></div>
            <div className="actions"><button className="icon-btn" title="Show in Explorer" aria-label={`Locate ${c.title}`} onClick={() => p.onInspect(c.path)}><ArrowSquareOut/></button>
              {c.isExcluded ? <LockKey /> : <button className="icon-btn" title="Protect this path" aria-label={`Protect ${c.title}`} onClick={() => p.onExcludeCandidate(c)}><ShieldPlus/></button>}</div>
          </article>)}
          {filtered.length > limit && <button className="action m-4" onClick={() => setLimit(limit + 60)}>Show more</button>}
        </div>
        <footer className="review-bar row">
          <div><b>{selected.length} selected · <AnimatedBytes bytes={bytes} className="mint" /></b>
            <p>{selected.length && target > 0 ? (bytes >= target ? 'Estimated target met' : `${formatBytes(target - bytes)} short of target`) : 'Select items to review before removal.'}</p></div>
          <div className="actions"><button className="text-link" disabled={!selected.length} onClick={() => { reset(); p.onSelectPreset('none'); }}>Clear</button>
            <button className="action primary" disabled={!selected.length} onClick={() => p.onStartClean(selected.some(c => !c.canRecycle))}><Broom /> Review selection</button></div>
        </footer>
      </> : <article className="panel"><h2>No cleanup matches</h2><p>Try a wider scan or use Explorer to review large files.</p></article>}
    </>}
  </section>;
}
