using System.Collections.Concurrent;
using CoreSweep.Core.Models;
using CoreSweep.Core.Safety;

namespace CoreSweep.Core.Scanning;

/// <summary>
/// Compact in-memory storage tree supporting O(1) child queries, treemap slices,
/// top largest files, and fast path lookup across 1.5M+ filesystem nodes.
/// </summary>
public sealed class ScannedVolumeTree
{
    private readonly CompactTreeNode[] _nodes;
    private readonly int _rootIndex;
    private readonly ConcurrentDictionary<string, int> _pathCache = new(StringComparer.OrdinalIgnoreCase);

    public string RootPath { get; }
    public string EngineUsed { get; }
    public bool IsElevated { get; }
    public long TotalAllocatedBytes => _rootIndex >= 0 ? _nodes[_rootIndex].AllocatedBytes : 0;
    public long TotalLogicalBytes => _rootIndex >= 0 ? _nodes[_rootIndex].LogicalBytes : 0;
    public long TotalFiles => _rootIndex >= 0 ? _nodes[_rootIndex].FileCount : 0;
    public long TotalDirectories => _rootIndex >= 0 ? _nodes[_rootIndex].DirCount : 0;
    public long SkippedReparsePoints { get; }
    public long AccessDeniedCount { get; }
    public long ElapsedMs { get; }
    public int RootNodeId => _rootIndex;
    public int NodeCount => _nodes.Length;

    private ScannedVolumeTree(
        string rootPath,
        string engineUsed,
        bool isElevated,
        CompactTreeNode[] nodes,
        int rootIndex,
        long skippedReparsePoints,
        long accessDeniedCount,
        long elapsedMs)
    {
        RootPath = rootPath;
        EngineUsed = engineUsed;
        IsElevated = isElevated;
        _nodes = nodes;
        _rootIndex = rootIndex;
        SkippedReparsePoints = skippedReparsePoints;
        AccessDeniedCount = accessDeniedCount;
        ElapsedMs = elapsedMs;
        if (_rootIndex >= 0)
            _pathCache[rootPath.TrimEnd('\\')] = _rootIndex;
    }

    /// <summary>
    /// Links flat MFT nodes via ParentFileRefNumber -> ParentIndex and propagates
    /// sizes/counts bottom-up in linear time O(N).
    /// </summary>
    public static ScannedVolumeTree BuildFromFlatNodes(
        string rootPath,
        string engineUsed,
        bool isElevated,
        CompactTreeNode[] nodes,
        int[] mftRecordToNodeIndex,
        int rootNodeIndex,
        long skippedReparse,
        long accessDeniedCount,
        long elapsedMs)
    {
        // Step 1: Link parent-child relationships
        for (int i = 0; i < nodes.Length; i++)
        {
            if (i == rootNodeIndex) continue;

            ulong pRef = nodes[i].ParentFileRefNumber;
            int pIdx = pRef < (ulong)mftRecordToNodeIndex.Length ? mftRecordToNodeIndex[pRef] : -1;
            if (pIdx < 0 || pIdx == i) continue;

            nodes[i].ParentIndex = pIdx;
            nodes[i].NextSiblingIndex = nodes[pIdx].FirstChildIndex;
            nodes[pIdx].FirstChildIndex = i;
        }

        // Step 2: Iterative post-order traversal to aggregate sizes/counts safely without stack overflow
        PropagateBottomUp(nodes, rootNodeIndex);

        return new ScannedVolumeTree(rootPath, engineUsed, isElevated, nodes, rootNodeIndex, skippedReparse, accessDeniedCount, elapsedMs);
    }

    /// <summary>
    /// Builds a ScannedVolumeTree from nodes already linked by ParentIndex (used by Win32 fallback).
    /// </summary>
    public static ScannedVolumeTree BuildFromLinkedNodes(
        string rootPath,
        string engineUsed,
        bool isElevated,
        CompactTreeNode[] nodes,
        int rootNodeIndex,
        long skippedReparse,
        long accessDeniedCount,
        long elapsedMs)
    {
        for (int i = 0; i < nodes.Length; i++)
        {
            nodes[i].FirstChildIndex = -1;
            nodes[i].NextSiblingIndex = -1;
        }

        for (int i = 0; i < nodes.Length; i++)
        {
            if (i == rootNodeIndex) continue;
            int pIdx = nodes[i].ParentIndex;
            if (pIdx < 0 || pIdx >= nodes.Length || pIdx == i) continue;

            nodes[i].NextSiblingIndex = nodes[pIdx].FirstChildIndex;
            nodes[pIdx].FirstChildIndex = i;
        }

        PropagateBottomUp(nodes, rootNodeIndex);
        return new ScannedVolumeTree(rootPath, engineUsed, isElevated, nodes, rootNodeIndex, skippedReparse, accessDeniedCount, elapsedMs);
    }

    private static void PropagateBottomUp(CompactTreeNode[] nodes, int rootNodeIndex)
    {
        if (rootNodeIndex < 0 || rootNodeIndex >= nodes.Length) return;

        var order = new List<int>(Math.Min(nodes.Length, 250_000));
        var stack = new Stack<int>(4096);
        var visited = new bool[nodes.Length];

        stack.Push(rootNodeIndex);
        visited[rootNodeIndex] = true;

        while (stack.Count > 0)
        {
            int cur = stack.Pop();
            order.Add(cur);
            int child = nodes[cur].FirstChildIndex;
            while (child >= 0)
            {
                if (!visited[child])
                {
                    visited[child] = true;
                    stack.Push(child);
                }
                child = nodes[child].NextSiblingIndex;
            }
        }

        // Reverse BFS/DFS order guarantees every child is processed before its parent
        for (int k = order.Count - 1; k >= 0; k--)
        {
            int idx = order[k];
            int p = nodes[idx].ParentIndex;
            if (p >= 0 && p < nodes.Length && p != idx)
            {
                nodes[p].LogicalBytes += nodes[idx].LogicalBytes;
                nodes[p].AllocatedBytes += nodes[idx].AllocatedBytes;
                nodes[p].FileCount += nodes[idx].FileCount;
                nodes[p].DirCount += nodes[idx].DirCount + (nodes[idx].IsDirectory ? 1 : 0);
            }
        }
    }

    public string ReconstructPath(int nodeId)
    {
        if (nodeId < 0 || nodeId >= _nodes.Length) return RootPath;
        if (nodeId == _rootIndex) return RootPath;

        var segments = new Stack<string>(16);
        int cur = nodeId;
        int guard = 0;
        while (cur >= 0 && cur != _rootIndex && guard++ < 256)
        {
            segments.Push(_nodes[cur].Name);
            cur = _nodes[cur].ParentIndex;
        }

        string full = RootPath.TrimEnd('\\') + "\\" + string.Join('\\', segments);
        return full;
    }

    public List<StorageNodeDto> GetChildren(int nodeId, string sortBy = "allocated", bool descending = true, int offset = 0, int limit = 200)
    {
        if (nodeId < 0 || nodeId >= _nodes.Length) return [];

        long parentBytes = Math.Max(1, _nodes[nodeId].AllocatedBytes);
        long volumeBytes = Math.Max(1, TotalAllocatedBytes);
        string parentPath = ReconstructPath(nodeId).TrimEnd('\\');

        var list = new List<StorageNodeDto>(64);
        int child = _nodes[nodeId].FirstChildIndex;
        while (child >= 0)
        {
            ref readonly var n = ref _nodes[child];
            string childPath = parentPath + "\\" + n.Name;
            var (isProtected, protReason) = SafetyGuard.InspectProtectionStatus(childPath);

            list.Add(new StorageNodeDto
            {
                NodeId = child,
                ParentId = nodeId,
                Name = n.Name,
                FullPath = childPath,
                IsDirectory = n.IsDirectory,
                IsReparsePoint = n.IsReparsePoint,
                IsProtected = isProtected,
                ProtectionReason = protReason,
                LogicalBytes = n.LogicalBytes,
                AllocatedBytes = n.AllocatedBytes,
                FileCount = n.FileCount,
                FolderCount = n.DirCount,
                PercentOfParent = Math.Round((double)n.AllocatedBytes / parentBytes * 100.0, 2),
                PercentOfVolume = Math.Round((double)n.AllocatedBytes / volumeBytes * 100.0, 2),
                LastModifiedUnixMs = n.LastModifiedUtcTicks > 0 ? new DateTimeOffset(n.LastModifiedUtcTicks, TimeSpan.Zero).ToUnixTimeMilliseconds() : 0,
                Extension = n.IsDirectory ? string.Empty : Path.GetExtension(n.Name).ToLowerInvariant(),
                HasChildren = n.FirstChildIndex >= 0
            });
            child = n.NextSiblingIndex;
        }

        IEnumerable<StorageNodeDto> ordered = sortBy.ToLowerInvariant() switch
        {
            "name" => descending ? list.OrderByDescending(x => x.Name, StringComparer.OrdinalIgnoreCase) : list.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase),
            "files" => descending ? list.OrderByDescending(x => x.FileCount) : list.OrderBy(x => x.FileCount),
            "modified" => descending ? list.OrderByDescending(x => x.LastModifiedUnixMs) : list.OrderBy(x => x.LastModifiedUnixMs),
            "logical" => descending ? list.OrderByDescending(x => x.LogicalBytes) : list.OrderBy(x => x.LogicalBytes),
            _ => descending ? list.OrderByDescending(x => x.AllocatedBytes).ThenByDescending(x => x.LogicalBytes) : list.OrderBy(x => x.AllocatedBytes)
        };

        return ordered.Skip(Math.Max(0, offset)).Take(Math.Clamp(limit, 1, 1000)).ToList();
    }

    public List<StorageNodeDto> GetTopLargestFiles(int limit = 150, string? pathFilter = null, string? extensionFilter = null)
    {
        var pq = new PriorityQueue<int, long>(limit + 1);
        string? extNorm = string.IsNullOrWhiteSpace(extensionFilter) ? null : (extensionFilter.StartsWith('.') ? extensionFilter.ToLowerInvariant() : "." + extensionFilter.ToLowerInvariant());

        int? scopeNodeId = null;
        if (!string.IsNullOrWhiteSpace(pathFilter))
        {
            scopeNodeId = FindNodeIdByPath(pathFilter.Trim());
        }

        if (scopeNodeId.HasValue)
        {
            var stack = new Stack<int>(1024);
            stack.Push(scopeNodeId.Value);
            while (stack.Count > 0)
            {
                int idx = stack.Pop();
                if (_nodes[idx].IsDirectory)
                {
                    int c = _nodes[idx].FirstChildIndex;
                    while (c >= 0) { stack.Push(c); c = _nodes[c].NextSiblingIndex; }
                    continue;
                }

                long sz = _nodes[idx].AllocatedBytes;
                if (sz <= 0) continue;
                if (extNorm != null && !_nodes[idx].Name.EndsWith(extNorm, StringComparison.OrdinalIgnoreCase)) continue;
                EnqueueTop(pq, idx, sz, limit);
            }
        }
        else
        {
            bool hasTextFilter = !string.IsNullOrWhiteSpace(pathFilter);
            for (int i = 0; i < _nodes.Length; i++)
            {
                if (_nodes[i].IsDirectory) continue;
                long sz = _nodes[i].AllocatedBytes;
                if (sz <= 0) continue;
                if (extNorm != null && !_nodes[i].Name.EndsWith(extNorm, StringComparison.OrdinalIgnoreCase)) continue;
                if (hasTextFilter)
                {
                    string fp = ReconstructPath(i);
                    if (!fp.Contains(pathFilter!, StringComparison.OrdinalIgnoreCase)) continue;
                }
                EnqueueTop(pq, i, sz, limit);
            }
        }

        var indices = new List<int>(pq.Count);
        while (pq.Count > 0) indices.Add(pq.Dequeue());
        indices.Reverse();

        long volumeBytes = Math.Max(1, TotalAllocatedBytes);
        var result = new List<StorageNodeDto>(indices.Count);
        foreach (int idx in indices)
        {
            string fullPath = ReconstructPath(idx);
            ref readonly var n = ref _nodes[idx];
            var (isProtected, protReason) = SafetyGuard.InspectProtectionStatus(fullPath);
            result.Add(new StorageNodeDto
            {
                NodeId = idx,
                ParentId = n.ParentIndex,
                Name = n.Name,
                FullPath = fullPath,
                IsDirectory = false,
                IsReparsePoint = n.IsReparsePoint,
                IsProtected = isProtected,
                ProtectionReason = protReason,
                LogicalBytes = n.LogicalBytes,
                AllocatedBytes = n.AllocatedBytes,
                FileCount = 1,
                FolderCount = 0,
                PercentOfParent = 0,
                PercentOfVolume = Math.Round((double)n.AllocatedBytes / volumeBytes * 100.0, 2),
                LastModifiedUnixMs = n.LastModifiedUtcTicks > 0 ? new DateTimeOffset(n.LastModifiedUtcTicks, TimeSpan.Zero).ToUnixTimeMilliseconds() : 0,
                Extension = Path.GetExtension(n.Name).ToLowerInvariant(),
                HasChildren = false
            });
        }
        return result;
    }

    /// <summary>
    /// Finds the largest folders / subfolders across the scanned tree in RAM.
    /// Supports both total nested subtree size ("subtree") and direct self-contained file bytes ("direct").
    /// </summary>
    public List<StorageNodeDto> GetTopLargestFolders(int limit = 150, string mode = "subtree", string? pathFilter = null, int minDepth = 1)
    {
        bool directMode = mode.Equals("direct", StringComparison.OrdinalIgnoreCase);
        var pq = new PriorityQueue<(int idx, long rankBytes), long>(limit + 1);

        int? scopeNodeId = null;
        if (!string.IsNullOrWhiteSpace(pathFilter))
            scopeNodeId = FindNodeIdByPath(pathFilter.Trim());

        long ComputeDirectFileBytes(int dirIdx)
        {
            long direct = 0;
            int c = _nodes[dirIdx].FirstChildIndex;
            while (c >= 0)
            {
                if (!_nodes[c].IsDirectory)
                    direct += _nodes[c].AllocatedBytes;
                c = _nodes[c].NextSiblingIndex;
            }
            return direct;
        }

        int GetDepth(int nodeIdx)
        {
            int d = 0;
            int cur = nodeIdx;
            while (cur >= 0 && cur != _rootIndex && d < 64)
            {
                cur = _nodes[cur].ParentIndex;
                d++;
            }
            return d;
        }

        void ConsiderFolder(int idx, int depth)
        {
            if (idx == _rootIndex || _nodes[idx].IsReparsePoint) return;
            if (depth < minDepth) return;

            long rankBytes = directMode ? ComputeDirectFileBytes(idx) : _nodes[idx].AllocatedBytes;
            if (rankBytes <= 0) return;

            if (pq.Count < limit)
            {
                pq.Enqueue((idx, rankBytes), rankBytes);
            }
            else if (pq.TryPeek(out _, out long minSz) && rankBytes > minSz)
            {
                pq.Dequeue();
                pq.Enqueue((idx, rankBytes), rankBytes);
            }
        }

        int startRoot = scopeNodeId ?? _rootIndex;
        if (startRoot >= 0 && startRoot < _nodes.Length)
        {
            bool textFilter = !scopeNodeId.HasValue && !string.IsNullOrWhiteSpace(pathFilter);
            var stack = new Stack<(int idx, int depth)>(4096);
            int baseDepth = scopeNodeId.HasValue ? GetDepth(scopeNodeId.Value) : 0;
            stack.Push((startRoot, baseDepth));

            while (stack.Count > 0)
            {
                var (cur, depth) = stack.Pop();
                int child = _nodes[cur].FirstChildIndex;
                while (child >= 0)
                {
                    if (_nodes[child].IsDirectory && !_nodes[child].IsReparsePoint && _nodes[child].AllocatedBytes > 0)
                    {
                        if (!textFilter || ReconstructPath(child).Contains(pathFilter!, StringComparison.OrdinalIgnoreCase))
                        {
                            ConsiderFolder(child, depth + 1);
                        }
                        stack.Push((child, depth + 1));
                    }
                    child = _nodes[child].NextSiblingIndex;
                }
            }
        }

        var items = new List<(int idx, long rankBytes)>(pq.Count);
        while (pq.Count > 0) items.Add(pq.Dequeue());
        items.Reverse();

        long volumeBytes = Math.Max(1, TotalAllocatedBytes);
        var result = new List<StorageNodeDto>(items.Count);
        foreach (var (idx, rankBytes) in items)
        {
            ref readonly var n = ref _nodes[idx];
            string fullPath = ReconstructPath(idx);
            var (isProtected, protReason) = SafetyGuard.InspectProtectionStatus(fullPath);

            result.Add(new StorageNodeDto
            {
                NodeId = idx,
                ParentId = n.ParentIndex,
                Name = n.Name,
                FullPath = fullPath,
                IsDirectory = true,
                IsReparsePoint = n.IsReparsePoint,
                IsProtected = isProtected,
                ProtectionReason = protReason,
                LogicalBytes = directMode ? rankBytes : n.LogicalBytes,
                AllocatedBytes = directMode ? rankBytes : n.AllocatedBytes,
                FileCount = n.FileCount,
                FolderCount = n.DirCount,
                PercentOfParent = 0,
                PercentOfVolume = Math.Round((double)rankBytes / volumeBytes * 100.0, 2),
                LastModifiedUnixMs = n.LastModifiedUtcTicks > 0 ? new DateTimeOffset(n.LastModifiedUtcTicks, TimeSpan.Zero).ToUnixTimeMilliseconds() : 0,
                Extension = string.Empty,
                HasChildren = n.FirstChildIndex >= 0
            });
        }
        return result;
    }

    private static void EnqueueTop(PriorityQueue<int, long> pq, int idx, long sz, int limit)
    {
        if (pq.Count < limit)
        {
            pq.Enqueue(idx, sz);
        }
        else if (pq.TryPeek(out _, out long minSz) && sz > minSz)
        {
            pq.Dequeue();
            pq.Enqueue(idx, sz);
        }
    }

    /// <summary>
    /// Fast multi-core parallel in-memory search for directories matching target names
    /// (e.g., node_modules, .next, bin) without descending into already matched directories
    /// or allocating per-node lowercase strings.
    /// </summary>
    public List<(string FullPath, long AllocatedBytes, long FileCount, long LastModifiedUnixMs, string SiblingNamesJoined)> FindDirectoriesByNames(
        HashSet<string> targetNames,
        long minBytes = 1024 * 1024)
    {
        if (_rootIndex < 0) return [];

        // Normalize lookup set with OrdinalIgnoreCase so zero ToLowerInvariant allocations happen during traversal
        var lookup = targetNames.Comparer == StringComparer.OrdinalIgnoreCase
            ? targetNames
            : new HashSet<string>(targetNames, StringComparer.OrdinalIgnoreCase);

        var directHits = new ConcurrentBag<(string, long, long, long, string)>();
        var subtreeRoots = new List<int>(256);

        void CollectOrExpand(int parentIdx, int depth)
        {
            int child = _nodes[parentIdx].FirstChildIndex;
            while (child >= 0)
            {
                ref readonly var cn = ref _nodes[child];
                if (cn.IsDirectory && !cn.IsReparsePoint)
                {
                    if (lookup.Contains(cn.Name))
                    {
                        if (cn.AllocatedBytes >= minBytes)
                        {
                            directHits.Add(BuildMatchTuple(parentIdx, child));
                        }
                    }
                    else if (depth < 2)
                    {
                        // Skip massive OS/program trees early at depth 0/1 when scanning C:\
                        if (!(depth == 0 && (cn.Name.Equals("Windows", StringComparison.OrdinalIgnoreCase) ||
                                             cn.Name.Equals("Program Files", StringComparison.OrdinalIgnoreCase) ||
                                             cn.Name.Equals("Program Files (x86)", StringComparison.OrdinalIgnoreCase) ||
                                             cn.Name.Equals("ProgramData", StringComparison.OrdinalIgnoreCase) ||
                                             cn.Name.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase))))
                        {
                            CollectOrExpand(child, depth + 1);
                        }
                    }
                    else
                    {
                        subtreeRoots.Add(child);
                    }
                }
                child = cn.NextSiblingIndex;
            }
        }

        CollectOrExpand(_rootIndex, 0);

        if (subtreeRoots.Count > 0)
        {
            Parallel.ForEach(
                subtreeRoots,
                () => new List<(string, long, long, long, string)>(8),
                (subRoot, _, localList) =>
                {
                    var stack = new Stack<int>(1024);
                    stack.Push(subRoot);
                    while (stack.Count > 0)
                    {
                        int cur = stack.Pop();
                        int child = _nodes[cur].FirstChildIndex;
                        while (child >= 0)
                        {
                            ref readonly var cn = ref _nodes[child];
                            if (cn.IsDirectory && !cn.IsReparsePoint)
                            {
                                if (lookup.Contains(cn.Name))
                                {
                                    if (cn.AllocatedBytes >= minBytes)
                                    {
                                        localList.Add(BuildMatchTuple(cur, child));
                                    }
                                }
                                else if (cn.FirstChildIndex >= 0 && cn.AllocatedBytes >= minBytes)
                                {
                                    stack.Push(child);
                                }
                            }
                            child = cn.NextSiblingIndex;
                        }
                    }
                    return localList;
                },
                localList =>
                {
                    foreach (var item in localList)
                        directHits.Add(item);
                });
        }

        return directHits.ToList();

        (string, long, long, long, string) BuildMatchTuple(int parentIdx, int childIdx)
        {
            var sibs = new List<string>(16);
            int s = _nodes[parentIdx].FirstChildIndex;
            while (s >= 0)
            {
                if (s != childIdx) sibs.Add(_nodes[s].Name);
                s = _nodes[s].NextSiblingIndex;
            }
            long modMs = _nodes[childIdx].LastModifiedUtcTicks > 0
                ? new DateTimeOffset(_nodes[childIdx].LastModifiedUtcTicks, TimeSpan.Zero).ToUnixTimeMilliseconds()
                : 0;
            return (ReconstructPath(childIdx), _nodes[childIdx].AllocatedBytes, _nodes[childIdx].FileCount, modMs, string.Join('|', sibs));
        }
    }

    /// <summary>
    /// Fast zero-disk-I/O check for a named child file or subfolder inside a path already in the MFT tree.
    /// </summary>
    public bool HasChild(string dirPath, string childName)
    {
        int? id = FindNodeIdByPath(dirPath);
        if (!id.HasValue) return false;
        int child = _nodes[id.Value].FirstChildIndex;
        while (child >= 0)
        {
            if (_nodes[child].Name.Equals(childName, StringComparison.OrdinalIgnoreCase))
                return true;
            child = _nodes[child].NextSiblingIndex;
        }
        return false;
    }

    /// <summary>
    /// Ultra-fast lightweight direct children summary straight from RAM without building full DTOs.
    /// </summary>
    public List<(string Name, string FullPath, long AllocatedBytes, long FileCount, long LastModifiedUtcTicks, bool IsDirectory)> GetLightweightChildren(string dirPath)
    {
        int? id = FindNodeIdByPath(dirPath);
        if (!id.HasValue) return [];

        string parentNorm = dirPath.TrimEnd('\\');
        var list = new List<(string, string, long, long, long, bool)>(32);
        int child = _nodes[id.Value].FirstChildIndex;
        while (child >= 0)
        {
            ref readonly var n = ref _nodes[child];
            list.Add((n.Name, parentNorm + "\\" + n.Name, n.AllocatedBytes, n.FileCount, n.LastModifiedUtcTicks, n.IsDirectory));
            child = n.NextSiblingIndex;
        }
        return list;
    }

    public (bool Found, long AllocatedBytes, long LogicalBytes, long FileCount, long LastModifiedUnixMs, bool IsDir) GetNodeStats(string path)
    {
        int? id = FindNodeIdByPath(path);
        if (!id.HasValue) return (false, 0, 0, 0, 0, false);
        ref readonly var n = ref _nodes[id.Value];
        long modMs = n.LastModifiedUtcTicks > 0 ? new DateTimeOffset(n.LastModifiedUtcTicks, TimeSpan.Zero).ToUnixTimeMilliseconds() : 0;
        return (true, n.AllocatedBytes, n.LogicalBytes, n.FileCount, modMs, n.IsDirectory);
    }

    public List<StorageNodeDto> Search(string query, int limit = 100)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];
        var matches = new List<(int idx, long size)>();
        string q = query.Trim();

        for (int i = 0; i < _nodes.Length; i++)
        {
            if (_nodes[i].Name.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                matches.Add((i, _nodes[i].AllocatedBytes));
            }
        }

        long volumeBytes = Math.Max(1, TotalAllocatedBytes);
        return matches
            .OrderByDescending(m => m.size)
            .Take(Math.Clamp(limit, 1, 500))
            .Select(m =>
            {
                ref readonly var n = ref _nodes[m.idx];
                string fullPath = ReconstructPath(m.idx);
                var (isProtected, protReason) = SafetyGuard.InspectProtectionStatus(fullPath);
                return new StorageNodeDto
                {
                    NodeId = m.idx,
                    ParentId = n.ParentIndex,
                    Name = n.Name,
                    FullPath = fullPath,
                    IsDirectory = n.IsDirectory,
                    IsReparsePoint = n.IsReparsePoint,
                    IsProtected = isProtected,
                    ProtectionReason = protReason,
                    LogicalBytes = n.LogicalBytes,
                    AllocatedBytes = n.AllocatedBytes,
                    FileCount = n.FileCount,
                    FolderCount = n.DirCount,
                    PercentOfParent = 0,
                    PercentOfVolume = Math.Round((double)n.AllocatedBytes / volumeBytes * 100.0, 2),
                    LastModifiedUnixMs = n.LastModifiedUtcTicks > 0 ? new DateTimeOffset(n.LastModifiedUtcTicks, TimeSpan.Zero).ToUnixTimeMilliseconds() : 0,
                    Extension = n.IsDirectory ? string.Empty : Path.GetExtension(n.Name).ToLowerInvariant(),
                    HasChildren = n.FirstChildIndex >= 0
                };
            }).ToList();
    }

    public int? FindNodeIdByPath(string targetPath)
    {
        string norm = targetPath.TrimEnd('\\');
        if (_pathCache.TryGetValue(norm, out int cached))
            return cached;

        string rootNorm = RootPath.TrimEnd('\\');
        if (norm.Equals(rootNorm, StringComparison.OrdinalIgnoreCase))
            return _rootIndex;

        if (!norm.StartsWith(rootNorm + "\\", StringComparison.OrdinalIgnoreCase))
            return null;

        string rel = norm[(rootNorm.Length + 1)..];
        string[] parts = rel.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        int cur = _rootIndex;
        foreach (string part in parts)
        {
            int child = _nodes[cur].FirstChildIndex;
            int found = -1;
            while (child >= 0)
            {
                if (_nodes[child].Name.Equals(part, StringComparison.OrdinalIgnoreCase))
                {
                    found = child;
                    break;
                }
                child = _nodes[child].NextSiblingIndex;
            }
            if (found < 0) return null;
            cur = found;
        }

        _pathCache[norm] = cur;
        return cur;
    }

    public List<StorageNodeDto> GetBreadcrumb(int nodeId)
    {
        var trail = new Stack<StorageNodeDto>();
        int cur = nodeId;
        int guard = 0;
        long volumeBytes = Math.Max(1, TotalAllocatedBytes);
        while (cur >= 0 && guard++ < 128)
        {
            ref readonly var n = ref _nodes[cur];
            trail.Push(new StorageNodeDto
            {
                NodeId = cur,
                ParentId = n.ParentIndex,
                Name = cur == _rootIndex ? RootPath : n.Name,
                FullPath = ReconstructPath(cur),
                IsDirectory = n.IsDirectory,
                AllocatedBytes = n.AllocatedBytes,
                LogicalBytes = n.LogicalBytes,
                FileCount = n.FileCount,
                FolderCount = n.DirCount,
                PercentOfVolume = Math.Round((double)n.AllocatedBytes / volumeBytes * 100.0, 2),
                HasChildren = n.FirstChildIndex >= 0
            });
            if (cur == _rootIndex) break;
            cur = n.ParentIndex;
        }
        return trail.ToList();
    }
}
