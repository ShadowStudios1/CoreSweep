import { useEffect, useState } from 'react';
import {
  ArrowLeft,
  ArrowSquareOut,
  CaretRight,
  File,
  FolderOpen,
  MagnifyingGlass,
  ShieldCheck,
  ShieldPlus,
  Trash,
} from '@phosphor-icons/react';
import { AnimatePresence, motion } from 'motion/react';
import { bridge } from '../lib/bridge';
import type { DriveScanSummary, StorageNodeDto } from '../types/ipc';
import { formatBytes, formatDate, formatNumber, scanLabel } from '../utils/format';

interface StorageExplorerProps {
  scan: DriveScanSummary;
  onExcludePath: (path: string, note: string) => void;
  onRequestDeletePath: (node: StorageNodeDto) => void;
  onOpenFolder: (path: string) => void;
  initialType?: string;
}

type ExplorerTab = 'tree' | 'largestFolders' | 'largest' | 'search';

const TREEMAP_PALETTE = [
  'bg-emerald-500/25 border-emerald-400/40 text-emerald-100',
  'bg-sky-500/22 border-sky-400/35 text-sky-100',
  'bg-amber-500/20 border-amber-400/35 text-amber-100',
  'bg-teal-500/22 border-teal-400/35 text-teal-100',
  'bg-indigo-500/20 border-indigo-400/30 text-indigo-100',
  'bg-slate-600/25 border-slate-400/30 text-slate-200',
];

export function StorageExplorer({
  scan,
  onExcludePath,
  onRequestDeletePath,
  onOpenFolder,
  initialType,
}: StorageExplorerProps) {
  const [tab, setTab] = useState<ExplorerTab>(initialType ? 'search' : 'tree');
  const [currentNodeId, setCurrentNodeId] = useState<number>(scan.rootNodeId);
  const [breadcrumb, setBreadcrumb] = useState<StorageNodeDto[]>([]);
  const [children, setChildren] = useState<StorageNodeDto[]>(scan.topChildren);
  const largestFiles = scan.largestFiles;
  const [largestFolders, setLargestFolders] = useState<StorageNodeDto[]>([]);
  const [folderMode, setFolderMode] = useState<'subtree' | 'direct'>('subtree');
  const [searchQuery, setSearchQuery] = useState('');
  const [searchResults, setSearchResults] = useState<StorageNodeDto[]>([]);
  const [sortBy, setSortBy] = useState<'allocated' | 'files' | 'name' | 'modified'>('allocated');
  const [loading, setLoading] = useState(false);

  const [folderOnly, setFolderOnly] = useState<'all' | 'folders' | 'files'>(initialType ? 'files' : 'all');
  const [type, setType] = useState(initialType ?? '');
  const [min, setMin] = useState(0);
  const [age, setAge] = useState(0);
  const [page, setPage] = useState(0);
  const [desc, setDesc] = useState(true);
  const [error, setError] = useState('');
  const pageSize = 100;
  const go = (id: number) => {
    setTab('tree');
    setPage(0);
    setCurrentNodeId(id);
  };

  useEffect(() => {
    let active = true;
    setError('');
    setLoading(tab !== 'largest');
    const load = async () => {
      try {
        if (tab === 'largestFolders') {
          const result = await bridge.getTopFolders(150, folderMode, undefined, 1);
          if (active) setLargestFolders(result);
        } else if (tab === 'tree') {
          const [kids, crumbs] = await Promise.all([
            bridge.getChildren(currentNodeId, sortBy, desc, page * pageSize, pageSize + 1),
            bridge.getBreadcrumb(currentNodeId),
          ]);
          if (active) { setChildren(kids); setBreadcrumb(crumbs); }
        } else if (tab === 'search') {
          const hits = await bridge.searchTree(searchQuery, 150, {
            minBytes: min * 1048576, olderDays: age, kind: folderOnly, fileType: type || undefined,
          });
          if (active) setSearchResults(hits);
        }
      } catch (e) {
        if (active) setError(String(e));
      } finally {
        if (active) setLoading(false);
      }
    };
    const timer = window.setTimeout(load, tab === 'search' ? 115 : 0);
    return () => { active = false; clearTimeout(timer); };
  }, [tab, currentNodeId, folderMode, sortBy, desc, page, searchQuery, min, age, folderOnly, type]);

  const activeList = tab === 'tree' ? children.slice(0, pageSize) :
    tab === 'largestFolders' ? largestFolders : tab === 'largest' ? largestFiles : searchResults;
  const treemapNodes = tab === 'tree' && !loading && !error && sortBy === 'allocated' && desc && page === 0
    ? children.filter(c => c.allocatedBytes > 0).slice(0, 7) : [];
  const treemapTotal = treemapNodes.reduce((sum, n) => sum + n.allocatedBytes, 0) || 1;
  const parentCrumb = breadcrumb.at(-2);
  const canGoUp = !!parentCrumb;

  return (
    <section className="browse-page h-full flex flex-col overflow-hidden appear">
      <div className="browse-toolbar">
        <div className="row browse-head">
          <div><h1>Browse files</h1><p>Explore the latest scan, or search for an item by name.</p></div>
          <div className="actions browse-search">
            <MagnifyingGlass size={19} />
            <input type="search" className="field" placeholder="Search files and folders" value={searchQuery} aria-label="Search files and folders"
              onChange={e => { setTab('search'); setSearchQuery(e.target.value); }} />
          </div>
        </div>
        <div className="row flex-wrap">
          <div className="segments">
            {(['tree', 'largestFolders', 'largest', 'search'] as const).map((key, i) =>
              <button key={key} aria-pressed={tab === key} onClick={() => setTab(key)}>
                {['Browse folders', 'Largest folders', 'Largest files', 'Search results'][i]}
              </button>)}
          </div>
          {tab === 'tree' && <div className="actions">
            <select className="field" aria-label="Sort files by" value={sortBy} onChange={e => { setSortBy(e.target.value as typeof sortBy); setPage(0); }}>
              <option value="allocated">Sort by size</option><option value="files">Sort by file count</option>
              <option value="name">Name</option><option value="modified">Last modified</option>
            </select>
            <button className="action" onClick={() => { setDesc(!desc); setPage(0); }}>{desc ? '↓ High to low' : '↑ Low to high'}</button>
          </div>}
          {tab === 'largestFolders' && <select className="field" aria-label="Rank folders by" value={folderMode} onChange={e => setFolderMode(e.target.value as typeof folderMode)}>
            <option value="subtree">Include subfolders</option><option value="direct">Direct files only</option>
          </select>}
        </div>
        {tab === 'search' && <div className="actions flex-wrap">
          <select className="field" aria-label="Entry kind" value={folderOnly} onChange={e => { setFolderOnly(e.target.value as typeof folderOnly); setType(''); }}>
            <option value="all">Files &amp; folders</option><option value="files">Files</option><option value="folders">Folders</option>
          </select>
          <select className="field" aria-label="File type" value={type} disabled={folderOnly === 'folders'} onChange={e => setType(e.target.value)}>
            <option value="">All types</option>{scan.fileTypes.map(g => <option key={g.label}>{g.label}</option>)}
          </select>
          <select className="field" aria-label="Minimum size" value={min} onChange={e => setMin(Number(e.target.value))}>
            <option value="0">Any size</option>{[1,10,100,500,1024].map(n => <option key={n} value={n}>{n} MB+</option>)}
          </select>
          <select className="field" aria-label="Last change" value={age} onChange={e => setAge(Number(e.target.value))}>
            <option value="0">Any age</option>{[7,30,90,180,365].map(n => <option key={n} value={n}>Unchanged {n}d+</option>)}
          </select>
          <button className="text-link" onClick={() => { setAge(0); setType(''); setFolderOnly('all'); setMin(0); setSearchQuery(''); }}>Clear</button>
        </div>}

        {/* Breadcrumb bar */}
        {tab === 'tree' && (
          <div className="flex items-center gap-1.5 text-[12px] overflow-x-auto pb-0.5">
            <button
              type="button"
              disabled={!canGoUp}
              onClick={() => parentCrumb && go(parentCrumb.nodeId)}
              aria-label="Go up one folder"
              className="cs-btn h-[30px] px-2 rounded bg-[#171d2a] border border-slate-200/[0.08] text-slate-300 disabled:opacity-35 flex items-center gap-1 shrink-0"
            >
              <ArrowLeft size={13} />
              Up
            </button>

            <div className="flex items-center gap-1 min-w-0">
              {breadcrumb.map((b, idx) => (
                <div key={b.nodeId} className="flex items-center gap-1 shrink-0">
                  {idx > 0 && <CaretRight size={12} className="text-slate-600" />}
                  <button
                    type="button"
                    onClick={() => go(b.nodeId)}
                    className={`cs-btn px-2 py-1 rounded text-[12px] font-mono-num ${
                      idx === breadcrumb.length - 1
                        ? 'bg-emerald-500/12 text-emerald-300 font-medium'
                        : 'text-slate-400 hover:text-slate-200 hover:bg-slate-200/[0.05]'
                    }`}
                  >
                    {idx === 0 ? scanLabel(b.name) : b.name}
                  </button>
                </div>
              ))}
            </div>
          </div>
        )}
      </div>

      {/* Visual Proportional Treemap Strip */}
      {tab === 'tree' && treemapNodes.length > 0 && (
        <div className="px-6 pt-4 pb-2 shrink-0">
          <div className="flex items-center justify-between text-[11px] text-slate-400 mb-2">
            <span>Largest items in this folder</span>
            <span className="font-mono-num">{formatBytes(treemapTotal)} shown</span>
          </div>
          <div className="h-[58px] w-full flex gap-1.5 rounded-lg overflow-hidden">
            {treemapNodes.map((node, idx) => {
              const pct = (node.allocatedBytes / treemapTotal) * 100;
              const colorCls = TREEMAP_PALETTE[idx % TREEMAP_PALETTE.length];
              return (
                <button
                  key={node.nodeId}
                  type="button"
                  disabled={!node.isDirectory || node.isReparsePoint}
                  onClick={() => node.isDirectory && go(node.nodeId)}
                  style={{ flex: pct, minWidth: 0, paddingInline: 0 }}
                  title={`${node.name} — ${formatBytes(node.allocatedBytes)} (${node.percentOfParent}%)`}
                  className={`cs-btn h-full rounded-md border px-2.5 py-1.5 text-left flex flex-col justify-between overflow-hidden ${colorCls} ${
                    node.isDirectory ? 'cursor-pointer' : 'cursor-default opacity-80'
                  }`}
                >
                  <span className="text-[11px] font-medium truncate px-2 w-full">{node.name}</span>
                  <span className="text-[11px] font-mono-num opacity-85 truncate px-2">
                    {formatBytes(node.allocatedBytes, 1)}
                  </span>
                </button>
              );
            })}
          </div>
        </div>
      )}

      {/* Main Directory / File List */}
      <div key={[tab, page, currentNodeId, sortBy, desc].join()} className="flex-1 overflow-y-auto px-6 py-3">
        <div className="rounded-xl border border-slate-200/[0.08] bg-[#111620] overflow-hidden">
          <div className="grid grid-cols-[minmax(0,1fr)_120px_64px_72px_105px] gap-3 px-4 py-2.5 border-b border-slate-200/[0.07] text-[11px] font-medium text-slate-400 bg-[#141a26]">
            <span>Name and location</span>
            <span className="text-right">Size on Disk</span>
            <span className="text-right">Of folder</span>
            <span className="text-right">Files</span>
            <span className="text-right">Actions</span>
          </div>

          {error ? <p role="alert" className="p-5">{error}</p> : loading ? (
            <div className="p-4 space-y-2.5">
              {Array.from({ length: 8 }).map((_, i) => (
                <div key={i} className="h-10 rounded-lg cs-skeleton" />
              ))}
            </div>
          ) : activeList.length === 0 ? (
            <div className="p-10 text-center text-[13px] text-slate-400">
              {tab === 'search' ? 'No files match these filters. Try a shorter name or clear the filters.' : 'No entries to show.'}
            </div>
          ) : (
            <AnimatePresence mode="wait">
              <motion.div
                key={`${tab}-${currentNodeId}-${sortBy}-${folderMode}`}
                initial={{ opacity: 0 }}
                animate={{ opacity: 1 }}
                exit={{ opacity: 0 }}
                transition={{ duration: 0.14 }}
                className="divide-y divide-slate-200/[0.05]"
              >
                {activeList.map((node) => (
                  <div
                    key={node.nodeId}
                    className="cs-row-hover grid grid-cols-[minmax(0,1fr)_120px_64px_72px_105px] gap-3 items-center px-4 py-2.5 text-[13px]"
                  >
                    <div className="min-w-0 flex items-center gap-2.5">
                      {node.isDirectory ? (
                        <FolderOpen size={17} weight="fill" className="text-amber-400/85 shrink-0" />
                      ) : (
                        <File size={17} className="text-slate-400 shrink-0" />
                      )}

                      <div className="min-w-0 flex-1">
                        <div className="flex items-center gap-2 min-w-0">
                          {node.isDirectory ? (
                            <button
                              type="button"
                              onClick={() => {
                                setTab('tree');
                                go(node.nodeId);
                              }}
                              className="font-medium text-[#edf2f7] hover:text-emerald-300 truncate text-left"
                            >
                              {node.name}
                            </button>
                          ) : (
                            <span className="font-medium text-slate-200 truncate">{node.name}</span>
                          )}

                          {node.isProtected && (
                            <span
                              title={node.protectionReason ?? 'Protected from cleanup'}
                              className="inline-flex items-center gap-1 px-1.5 py-0.5 rounded text-[10px] font-medium bg-rose-500/12 text-rose-300 border border-rose-500/25 shrink-0"
                            >
                              <ShieldCheck size={11} weight="bold" />
                              Protected
                            </span>
                          )}

                          {node.isReparsePoint && (
                            <span className="px-1.5 py-0.5 rounded text-[10px] bg-slate-800 text-slate-400 shrink-0">
                              Folder link
                            </span>
                          )}
                        </div>

                        {tab !== 'tree' ? (
                          <div className="text-[11px] text-slate-400 font-mono-num truncate">
                            {node.fullPath}
                          </div>
                        ) : (
                          <div className="text-[11px] text-slate-400 font-mono-num">
                            Modified {formatDate(node.lastModifiedUnixMs)}
                          </div>
                        )}
                      </div>
                    </div>

                    {/* Size & bar */}
                    <div className="text-right space-y-1">
                      <div className="font-mono-num font-medium text-[#edf2f7]">
                        {formatBytes(node.allocatedBytes)}
                      </div>
                      <div className="h-1 w-full bg-slate-800 rounded-full overflow-hidden">
                        <div
                          className="h-full bg-emerald-500/80 rounded-full"
                          style={{
                            width: `${Math.min(
                              100,
                              Math.max(0, tab === 'tree' ? node.percentOfParent : node.percentOfVolume)
                            )}%`,
                          }}
                        />
                      </div>
                    </div>

                    <div className="text-right font-mono-num text-[12px] text-slate-400">
                      {tab === 'tree' ? `${node.percentOfParent}%` : `${node.percentOfVolume}%`}
                    </div>

                    <div className="text-right font-mono-num text-[12px] text-slate-400">
                      {node.isDirectory ? formatNumber(node.fileCount) : '1'}
                    </div>

                    {/* Inline actions */}
                    <div className="flex items-center justify-end gap-1">
                      <button
                        type="button"
                        title="Show in File Explorer"
                        aria-label={`Open ${node.name} in File Explorer`}
                        onClick={() => onOpenFolder(node.fullPath)}
                        className="cs-btn w-8 h-8 rounded-md flex items-center justify-center text-slate-400 hover:text-slate-100 hover:bg-slate-200/[0.07]"
                      >
                        <ArrowSquareOut size={15} />
                      </button>
                      <button
                        type="button"
                        title="Keep this folder during cleanup"
                        aria-label={`Keep ${node.name} during cleanup`}
                        onClick={() => onExcludePath(node.fullPath, `Excluded from Storage Explorer (${node.name})`)}
                        className="cs-btn w-8 h-8 rounded-md flex items-center justify-center text-slate-400 hover:text-emerald-300 hover:bg-emerald-500/12"
                      >
                        <ShieldPlus size={15} />
                      </button>
                      <button
                        type="button"
                        disabled={node.isProtected || (tab === 'largestFolders' && folderMode === 'direct')}
                        title={
                          node.isProtected
                            ? node.protectionReason ?? 'Protected by 4-Layer SafetyGuard'
                            : 'Delete Item'
                        }
                        aria-label={`Delete ${node.name}`}
                        onClick={() => onRequestDeletePath(node)}
                        className="cs-btn w-8 h-8 rounded-md flex items-center justify-center text-slate-400 hover:text-rose-300 hover:bg-rose-500/15 disabled:opacity-25 disabled:cursor-not-allowed"
                      >
                        <Trash size={15} />
                      </button>
                    </div>
                  </div>
                ))}
              </motion.div>
            </AnimatePresence>
          )}
        </div>
      </div>
      {!error && !loading && <div className="row px-6 pb-4 text-xs text-slate-400">
        <span>{activeList.length} shown {tab !== 'tree' && activeList.length >= (tab === 'largest' ? 120 : 150) && '· largest results only'}</span>
        {tab === 'tree' && (page > 0 || children.length > pageSize) && <div className="actions">
          <button className="action" disabled={!page} onClick={() => setPage(page - 1)}>Previous</button>
          Page {page + 1}
          <button className="action" disabled={children.length <= pageSize} onClick={() => setPage(page + 1)}>Next</button>
        </div>}
      </div>}
    </section>
  );
}
