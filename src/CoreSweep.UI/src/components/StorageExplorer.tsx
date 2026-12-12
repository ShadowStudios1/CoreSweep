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
import { formatBytes, formatDate, formatNumber } from '../utils/format';

interface StorageExplorerProps {
  scan: DriveScanSummary;
  onExcludePath: (path: string, note: string) => void;
  onRequestDeletePath: (node: StorageNodeDto) => void;
  onOpenFolder: (path: string) => void;
  refreshToken: number;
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
  refreshToken,
}: StorageExplorerProps) {
  const [tab, setTab] = useState<ExplorerTab>('tree');
  const [currentNodeId, setCurrentNodeId] = useState<number>(scan.rootNodeId);
  const [breadcrumb, setBreadcrumb] = useState<StorageNodeDto[]>([]);
  const [children, setChildren] = useState<StorageNodeDto[]>(scan.topChildren);
  const [largestFiles, setLargestFiles] = useState<StorageNodeDto[]>(scan.largestFiles);
  const [largestFolders, setLargestFolders] = useState<StorageNodeDto[]>(scan.largestFolders ?? []);
  const [folderMode, setFolderMode] = useState<'subtree' | 'direct'>('subtree');
  const [searchQuery, setSearchQuery] = useState('');
  const [searchResults, setSearchResults] = useState<StorageNodeDto[]>([]);
  const [sortBy, setSortBy] = useState<'allocated' | 'files' | 'name' | 'modified'>('allocated');
  const [loading, setLoading] = useState(false);

  useEffect(() => {
    setCurrentNodeId(scan.rootNodeId);
    setChildren(scan.topChildren);
    setLargestFiles(scan.largestFiles);
    setLargestFolders(scan.largestFolders ?? []);
  }, [scan, refreshToken]);

  useEffect(() => {
    let active = true;
    if (tab !== 'largestFolders') return;
    setLoading(true);
    bridge
      .getTopFolders(150, folderMode, undefined, folderMode === 'direct' ? 1 : 2)
      .then((folders) => {
        if (!active) return;
        setLargestFolders(folders);
      })
      .catch(() => {})
      .finally(() => {
        if (active) setLoading(false);
      });
    return () => {
      active = false;
    };
  }, [tab, folderMode, scan, refreshToken]);

  useEffect(() => {
    let active = true;
    if (tab !== 'tree') return;
    setLoading(true);
    Promise.all([
      bridge.getChildren(currentNodeId, sortBy, true, 0, 250),
      bridge.getBreadcrumb(currentNodeId),
    ])
      .then(([kids, crumbs]) => {
        if (!active) return;
        setChildren(kids);
        setBreadcrumb(crumbs);
      })
      .catch(() => {})
      .finally(() => {
        if (active) setLoading(false);
      });
    return () => {
      active = false;
    };
  }, [currentNodeId, sortBy, tab, refreshToken]);

  const handleSearch = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!searchQuery.trim()) return;
    setTab('search');
    setLoading(true);
    try {
      const res = await bridge.searchTree(searchQuery.trim(), 120);
      setSearchResults(res);
    } finally {
      setLoading(false);
    }
  };

  const activeList =
    tab === 'tree'
      ? children
      : tab === 'largestFolders'
        ? largestFolders
        : tab === 'largest'
          ? largestFiles
          : searchResults;
  const treemapNodes = tab === 'tree' ? children.filter((c) => c.allocatedBytes > 0).slice(0, 7) : [];
  const treemapTotal = treemapNodes.reduce((acc, n) => acc + n.allocatedBytes, 0) || 1;

  const canGoUp = breadcrumb.length > 1;
  const parentCrumb = canGoUp ? breadcrumb[breadcrumb.length - 2] : null;

  return (
    <div className="h-full flex flex-col overflow-hidden">
      {/* Top Toolbar */}
      <div className="px-6 py-4 border-b border-slate-200/[0.07] bg-[#111620] space-y-3 shrink-0">
        <div className="flex flex-wrap items-center justify-between gap-3">
          <div className="flex items-center gap-2">
            {(['tree', 'largestFolders', 'largest', 'search'] as ExplorerTab[]).map((t) => {
              const label =
                t === 'tree'
                  ? 'Directory Tree'
                  : t === 'largestFolders'
                    ? 'Largest Folders'
                    : t === 'largest'
                      ? 'Largest Files'
                      : 'Search Results';
              const active = tab === t;
              return (
                <button
                  key={t}
                  type="button"
                  onClick={() => setTab(t)}
                  className={`cs-btn h-[36px] px-3.5 rounded-lg text-[13px] font-medium border ${
                    active
                      ? 'bg-[#1d2534] border-slate-200/[0.16] text-[#edf2f7]'
                      : 'bg-transparent border-transparent text-slate-400 hover:text-slate-200 hover:bg-slate-200/[0.04]'
                  }`}
                >
                  {label}
                </button>
              );
            })}
          </div>

          <div className="flex items-center gap-2.5">
            {tab === 'largestFolders' && (
              <div className="inline-flex items-center p-0.5 rounded-lg bg-[#0b0e14] border border-slate-200/[0.12]">
                <button
                  type="button"
                  onClick={() => setFolderMode('subtree')}
                  className={`cs-btn h-[30px] px-2.5 rounded-md text-[12px] font-medium ${
                    folderMode === 'subtree'
                      ? 'bg-[#1d2534] text-[#edf2f7]'
                      : 'text-slate-400 hover:text-slate-200'
                  }`}
                >
                  Subfolder Total Size
                </button>
                <button
                  type="button"
                  onClick={() => setFolderMode('direct')}
                  className={`cs-btn h-[30px] px-2.5 rounded-md text-[12px] font-medium ${
                    folderMode === 'direct'
                      ? 'bg-[#1d2534] text-[#edf2f7]'
                      : 'text-slate-400 hover:text-slate-200'
                  }`}
                >
                  Direct Files in Folder
                </button>
              </div>
            )}

            {tab === 'tree' && (
              <select
                aria-label="Sort storage items"
                value={sortBy}
                onChange={(e) => setSortBy(e.target.value as typeof sortBy)}
                className="h-[36px] px-2.5 rounded-lg bg-[#0b0e14] border border-slate-200/[0.12] text-[12px] text-slate-200"
              >
                <option value="allocated">Sort: Size on Disk</option>
                <option value="files">Sort: File Count</option>
                <option value="modified">Sort: Last Modified</option>
                <option value="name">Sort: Name</option>
              </select>
            )}

            <form onSubmit={handleSearch} className="flex items-center gap-1.5">
              <div className="relative">
                <MagnifyingGlass
                  size={15}
                  className="absolute left-3 top-1/2 -translate-y-1/2 text-slate-500 pointer-events-none"
                />
                <input
                  id="explorer-search"
                  aria-label="Search files and folders"
                  type="search"
                  value={searchQuery}
                  onChange={(e) => setSearchQuery(e.target.value)}
                  placeholder="Search 1M+ files instantly..."
                  className="h-[36px] w-[240px] pl-8 pr-3 rounded-lg bg-[#0b0e14] border border-slate-200/[0.12] text-[12px] text-[#edf2f7] placeholder:text-slate-500"
                />
              </div>
              <button
                type="submit"
                className="cs-btn h-[36px] px-3 rounded-lg bg-[#171d2a] hover:bg-[#1d2534] border border-slate-200/[0.1] text-[12px] font-medium text-slate-200"
              >
                Find
              </button>
            </form>
          </div>
        </div>

        {/* Breadcrumb bar */}
        {tab === 'tree' && (
          <div className="flex items-center gap-1.5 text-[12px] overflow-x-auto pb-0.5">
            <button
              type="button"
              disabled={!canGoUp}
              onClick={() => parentCrumb && setCurrentNodeId(parentCrumb.nodeId)}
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
                    onClick={() => setCurrentNodeId(b.nodeId)}
                    className={`cs-btn px-2 py-1 rounded text-[12px] font-mono-num ${
                      idx === breadcrumb.length - 1
                        ? 'bg-emerald-500/12 text-emerald-300 font-medium'
                        : 'text-slate-400 hover:text-slate-200 hover:bg-slate-200/[0.05]'
                    }`}
                  >
                    {b.name}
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
            <span>Top Space Consumers in Current Folder (click a block to drill down)</span>
            <span className="font-mono-num">{formatBytes(treemapTotal)} shown</span>
          </div>
          <div className="h-[58px] w-full flex gap-1.5 rounded-lg overflow-hidden">
            {treemapNodes.map((node, idx) => {
              const pct = Math.max(6, (node.allocatedBytes / treemapTotal) * 100);
              const colorCls = TREEMAP_PALETTE[idx % TREEMAP_PALETTE.length];
              return (
                <button
                  key={node.nodeId}
                  type="button"
                  disabled={!node.isDirectory}
                  onClick={() => node.isDirectory && setCurrentNodeId(node.nodeId)}
                  style={{ width: `${pct}%` }}
                  title={`${node.name} — ${formatBytes(node.allocatedBytes)} (${node.percentOfParent}%)`}
                  className={`cs-btn h-full rounded-md border px-2.5 py-1.5 text-left flex flex-col justify-between overflow-hidden ${colorCls} ${
                    node.isDirectory ? 'cursor-pointer' : 'cursor-default opacity-80'
                  }`}
                >
                  <span className="text-[11px] font-medium truncate w-full">{node.name}</span>
                  <span className="text-[11px] font-mono-num opacity-85 truncate">
                    {formatBytes(node.allocatedBytes, 1)}
                  </span>
                </button>
              );
            })}
          </div>
        </div>
      )}

      {/* Main Directory / File List */}
      <div className="flex-1 overflow-y-auto px-6 py-3">
        <div className="rounded-xl border border-slate-200/[0.08] bg-[#111620] overflow-hidden">
          <div className="grid grid-cols-[1fr_140px_96px_96px_118px] gap-3 px-4 py-2.5 border-b border-slate-200/[0.07] text-[11px] font-medium text-slate-400 bg-[#141a26]">
            <span>Name & Path</span>
            <span className="text-right">Size on Disk</span>
            <span className="text-right">Share</span>
            <span className="text-right">Files</span>
            <span className="text-right">Actions</span>
          </div>

          {loading ? (
            <div className="p-4 space-y-2.5">
              {Array.from({ length: 8 }).map((_, i) => (
                <div key={i} className="h-10 rounded-lg cs-skeleton" />
              ))}
            </div>
          ) : activeList.length === 0 ? (
            <div className="p-10 text-center text-[13px] text-slate-400">
              {tab === 'search' ? 'No matching files or folders found.' : 'This folder is empty.'}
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
                    className="cs-row-hover grid grid-cols-[1fr_140px_96px_96px_118px] gap-3 items-center px-4 py-2.5 text-[13px]"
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
                                setCurrentNodeId(node.nodeId);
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
                              title={node.protectionReason ?? 'Protected by SafetyGuard'}
                              className="inline-flex items-center gap-1 px-1.5 py-0.5 rounded text-[10px] font-medium bg-rose-500/12 text-rose-300 border border-rose-500/25 shrink-0"
                            >
                              <ShieldCheck size={11} weight="bold" />
                              Protected
                            </span>
                          )}

                          {node.isReparsePoint && (
                            <span className="px-1.5 py-0.5 rounded text-[10px] bg-slate-800 text-slate-400 shrink-0">
                              Junction
                            </span>
                          )}
                        </div>

                        {tab !== 'tree' ? (
                          <div className="text-[11px] text-slate-500 font-mono-num truncate">
                            {node.fullPath}
                          </div>
                        ) : (
                          <div className="text-[11px] text-slate-500 font-mono-num">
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
                              Math.max(2, tab === 'tree' ? node.percentOfParent : node.percentOfVolume * 4)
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
                        title="Open in Windows Explorer"
                        aria-label={`Open ${node.name} in Explorer`}
                        onClick={() => onOpenFolder(node.fullPath)}
                        className="cs-btn w-8 h-8 rounded-md flex items-center justify-center text-slate-400 hover:text-slate-100 hover:bg-slate-200/[0.07]"
                      >
                        <ArrowSquareOut size={15} />
                      </button>
                      <button
                        type="button"
                        title="Add to Exclusions (Keep Forever)"
                        aria-label={`Exclude ${node.name}`}
                        onClick={() => onExcludePath(node.fullPath, `Excluded from Storage Explorer (${node.name})`)}
                        className="cs-btn w-8 h-8 rounded-md flex items-center justify-center text-slate-400 hover:text-emerald-300 hover:bg-emerald-500/12"
                      >
                        <ShieldPlus size={15} />
                      </button>
                      <button
                        type="button"
                        disabled={node.isProtected}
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
    </div>
  );
}
