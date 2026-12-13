using System.Collections.Concurrent;
using CoreSweep.Core.Models;
using CoreSweep.Core.Safety;

namespace CoreSweep.Core.Scanning;

/// <summary>
/// Compact in-memory storage tree supporting O(1) child queries, treemap slices,
/// top largest files, and fast path lookup across 1.5M+ filesystem nodes.
/// </summary>
public sealed partial class ScannedVolumeTree
{
    private readonly NodeStore _nodes;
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
        NodeStore nodes,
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

    public static ScannedVolumeTree BuildFromLinkedNodes(
        string rootPath, string engineUsed, bool isElevated, CompactTreeNode[] nodes, int rootNodeIndex,
        long skippedReparse, long accessDeniedCount, long elapsedMs)
    {
        var store = new NodeStore();
        store.Append(nodes);
        return Build(rootPath, engineUsed, isElevated, store, rootNodeIndex, skippedReparse, accessDeniedCount, elapsedMs, default);
    }

    internal static ScannedVolumeTree Build(
        string rootPath, string engineUsed, bool isElevated, NodeStore nodes, int rootNodeIndex,
        long skippedReparse, long accessDeniedCount, long elapsedMs, CancellationToken ct, int[]? recordMap = null)
    {
        if ((uint)rootNodeIndex >= nodes.Length || !nodes[rootNodeIndex].IsDirectory)
            throw new IOException("Missing scan root.");
        var timer = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < nodes.Length; i++)
        {
            ref var node = ref nodes[i];
            node.FirstChildIndex = node.NextSiblingIndex = -1;
            node.Flags &= 0xef;
            node.NameMask = PairMask(node.Name, ushort.MaxValue);
        }
        nodes[rootNodeIndex].ParentIndex = -1;
        for (int i = 0; i < nodes.Length; i++)
        {
            if ((i & 8191) == 0) ct.ThrowIfCancellationRequested();
            if (i == rootNodeIndex) continue;
            ref var node = ref nodes[i];
            int p = node.ParentIndex;
            if (recordMap != null) p = (uint)p < recordMap.Length ? recordMap[p] : -1;
            node.ParentIndex = p;
            if ((uint)p >= nodes.Length || p == i || !nodes[p].IsDirectory || nodes[p].IsReparsePoint) continue;
            node.NextSiblingIndex = nodes[p].FirstChildIndex;
            nodes[p].FirstChildIndex = i;
        }

        // Each entry has one parent. A cycle cannot be reachable from a
        // parentless root. Walk down first-child links and back up via parents,
        // rolling totals into each parent exactly once on the way out.
        int cur = rootNodeIndex;
        int visited = 0;
        while (true)
        {
            if ((visited++ & 8191) == 0) ct.ThrowIfCancellationRequested();
            nodes[cur].Flags |= 16;
            if (nodes[cur].FirstChildIndex >= 0)
            {
                cur = nodes[cur].FirstChildIndex;
                continue;
            }
            while (cur != rootNodeIndex)
            {
                ref readonly var node = ref nodes[cur];
                ref var parent = ref nodes[node.ParentIndex];
                parent.LogicalBytes += node.LogicalBytes;
                parent.AllocatedBytes += node.AllocatedBytes;
                parent.FileCount += node.FileCount;
                parent.DirCount += node.DirCount + (node.IsDirectory ? 1 : 0);
                if (node.NextSiblingIndex >= 0)
                {
                    cur = node.NextSiblingIndex;
                    break;
                }
                cur = node.ParentIndex;
            }
            if (cur == rootNodeIndex) break;
        }
        return new ScannedVolumeTree(rootPath, engineUsed, isElevated, nodes, rootNodeIndex,
            skippedReparse, accessDeniedCount, elapsedMs + timer.ElapsedMilliseconds);
    }

    public string ReconstructPath(int nodeId)
    {
        if ((uint)nodeId >= _nodes.Length || !_nodes[nodeId].IsReachable)
            throw new ArgumentOutOfRangeException(nameof(nodeId));
        if (nodeId == _rootIndex) return RootPath;
        int length = RootPath.TrimEnd('\\').Length;
        for (int i = nodeId; i != _rootIndex; i = _nodes[i].ParentIndex)
            length += _nodes[i].Name.Length + 1;
        return string.Create(length, (tree: this, nodeId), static (dest, state) =>
        {
            var tree = state.tree;
            for (int i = state.nodeId; i != tree._rootIndex; i = tree._nodes[i].ParentIndex)
            {
                string name = tree._nodes[i].Name;
                name.CopyTo(dest[^name.Length..]);
                dest = dest[..^name.Length];
                dest[^1] = '\\';
                dest = dest[..^1];
            }
            tree.RootPath.AsSpan().TrimEnd('\\').CopyTo(dest);
        });
    }

    private StorageNodeDto Describe(int id, long? directSize = null)
    {
        ref readonly var n = ref _nodes[id];
        string path = ReconstructPath(id);
        var (blocked, reason) = SafetyGuard.InspectProtectionStatus(path);
        long size = directSize ?? n.AllocatedBytes;
        long parent = n.ParentIndex >= 0 ? _nodes[n.ParentIndex].AllocatedBytes : TotalAllocatedBytes;
        return new()
        {
            NodeId = id, ParentId = n.ParentIndex, FullPath = path, Name = id == _rootIndex ? RootPath : n.Name,
            IsDirectory = n.IsDirectory, IsReparsePoint = n.IsReparsePoint,
            IsProtected = blocked || n.IsReparsePoint || id == _rootIndex,
            ProtectionReason = n.IsReparsePoint ? "Link or junction" : reason,
            LogicalBytes = directSize ?? n.LogicalBytes, AllocatedBytes = size,
            FileCount = n.FileCount, FolderCount = n.DirCount, HasChildren = n.FirstChildIndex >= 0,
            PercentOfParent = Math.Round(size * 100d / Math.Max(1, parent), 2),
            PercentOfVolume = Math.Round(size * 100d / Math.Max(1, TotalAllocatedBytes), 2),
            LastModifiedUnixMs = n.LastModifiedUtcTicks > 0 ? new DateTimeOffset(n.LastModifiedUtcTicks, TimeSpan.Zero).ToUnixTimeMilliseconds() : 0,
            Extension = n.IsDirectory ? "" : Path.GetExtension(n.Name).ToLowerInvariant()
        };
    }

    // Cache one sorted vector of integer IDs for pagination. Even a million siblings
    // require just 4 MB, and paths/protection badges are built only for the page.
    private readonly object _pageLock = new();
    private (int Node, string Sort, bool Desc, int[] Ids)? _page;

    public List<StorageNodeDto> GetChildren(int nodeId, string sortBy = "allocated", bool descending = true, int offset = 0, int limit = 200)
    {
        if ((uint)nodeId >= _nodes.Length || !_nodes[nodeId].IsReachable) return [];
        sortBy = sortBy.ToLowerInvariant();
        offset = Math.Max(0, offset);
        limit = Math.Clamp(limit, 1, 1000);
        int[] ids;
        lock (_pageLock)
        {
            if (_page is { } page && page.Node == nodeId && page.Sort == sortBy && page.Desc == descending)
                ids = page.Ids;
            else
            {
                int count = 0;
                for (int i = _nodes[nodeId].FirstChildIndex; i >= 0; i = _nodes[i].NextSiblingIndex) count++;
                ids = new int[count];
                int pos = 0;
                for (int i = _nodes[nodeId].FirstChildIndex; i >= 0; i = _nodes[i].NextSiblingIndex) ids[pos++] = i;
                Array.Sort(ids, Compare);
                _page = (nodeId, sortBy, descending, ids);
            }
        }

        int Compare(int a, int b)
        {
            ref readonly var x = ref _nodes[a];
            ref readonly var y = ref _nodes[b];
            int order = sortBy switch
            {
                "name" => StringComparer.OrdinalIgnoreCase.Compare(x.Name, y.Name),
                "files" => x.FileCount.CompareTo(y.FileCount),
                "modified" => x.LastModifiedUtcTicks.CompareTo(y.LastModifiedUtcTicks),
                "logical" => x.LogicalBytes.CompareTo(y.LogicalBytes),
                _ => x.AllocatedBytes.CompareTo(y.AllocatedBytes)
            };
            if (order == 0 && sortBy == "allocated") order = x.LogicalBytes.CompareTo(y.LogicalBytes);
            return order == 0 ? a.CompareTo(b) : descending ? -order : order;
        }

        var result = new List<StorageNodeDto>(limit);
        for (int i = offset; i < ids.Length && result.Count < limit; i++) result.Add(Describe(ids[i]));
        return result;
    }

    public List<StorageNodeDto> GetTopLargestFiles(int limit = 150, string? pathFilter = null, string? extensionFilter = null)
    {
        limit = Math.Clamp(limit, 1, 1000);
        var pq = new PriorityQueue<int, long>(limit + 1);
        string? extNorm = string.IsNullOrWhiteSpace(extensionFilter) ? null : (extensionFilter.StartsWith('.') ? extensionFilter.ToLowerInvariant() : "." + extensionFilter.ToLowerInvariant());

        int? scopeNodeId = null;
        if (!string.IsNullOrWhiteSpace(pathFilter))
        {
            scopeNodeId = FindNodeIdByPath(pathFilter.Trim());
            if (!scopeNodeId.HasValue && Path.IsPathFullyQualified(pathFilter)) return [];
        }

        if (scopeNodeId.HasValue)
        {
            var stack = new Stack<int>(64);
            stack.Push(scopeNodeId.Value);
            while (stack.Count > 0)
            {
                int idx = stack.Pop();
                if (_nodes[idx].IsDirectory)
                {
                    int c = _nodes[idx].FirstChildIndex;
                    while (c >= 0)
                    {
                        ref readonly var child = ref _nodes[c];
                        if (!child.IsReparsePoint && child.AllocatedBytes > 0)
                        {
                            if (child.IsDirectory) stack.Push(c);
                            else if (extNorm == null || child.Name.EndsWith(extNorm, StringComparison.OrdinalIgnoreCase))
                                EnqueueTop(pq, c, child.AllocatedBytes, limit);
                        }
                        c = child.NextSiblingIndex;
                    }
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
                if (!_nodes[i].IsReachable || _nodes[i].IsDirectory || _nodes[i].IsReparsePoint) continue;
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

        return indices.Select(i => Describe(i)).ToList();
    }

    /// <summary>
    /// Finds the largest folders / subfolders across the scanned tree in RAM.
    /// Supports both total nested subtree size ("subtree") and direct self-contained file bytes ("direct").
    /// </summary>
    public List<StorageNodeDto> GetTopLargestFolders(int limit = 150, string mode = "subtree", string? pathFilter = null, int minDepth = 1)
    {
        limit = Math.Clamp(limit, 1, 1000);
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

        return items.Select(i => Describe(i.idx, directMode ? i.rankBytes : null)).ToList();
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
    public List<(string FullPath, long AllocatedBytes, long FileCount, long LastModifiedUnixMs, string[] Siblings)> FindDirectoriesByNames(
        HashSet<string> targetNames,
        long minBytes = 1024 * 1024)
    {
        if (_rootIndex < 0) return [];

        // Normalize lookup set with OrdinalIgnoreCase so zero ToLowerInvariant allocations happen during traversal
        var lookup = targetNames.Comparer == StringComparer.OrdinalIgnoreCase
            ? targetNames
            : new HashSet<string>(targetNames, StringComparer.OrdinalIgnoreCase);

        var directHits = new ConcurrentBag<(string, long, long, long, string[])>();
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
                () => new List<(string, long, long, long, string[])>(8),
                (subRoot, _, localList) =>
                {
                    var stack = new Stack<int>(64);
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

        (string, long, long, long, string[]) BuildMatchTuple(int parentIdx, int childIdx)
        {
            var sibs = new List<string>(16);
            int s = _nodes[parentIdx].FirstChildIndex;
            while (s >= 0)
            {
                if (!_nodes[s].IsDirectory && !_nodes[s].IsReparsePoint) sibs.Add(_nodes[s].Name);
                s = _nodes[s].NextSiblingIndex;
            }
            long modMs = _nodes[childIdx].LastModifiedUtcTicks > 0
                ? new DateTimeOffset(_nodes[childIdx].LastModifiedUtcTicks, TimeSpan.Zero).ToUnixTimeMilliseconds()
                : 0;
            return (ReconstructPath(childIdx), _nodes[childIdx].AllocatedBytes, _nodes[childIdx].FileCount, modMs, sibs.ToArray());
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

    // Lossy ASCII bigram filter. Collisions only add work. Non-ASCII names
    // and queries bypass the filter so ordinal Unicode semantics are preserved.
    private static ushort PairMask(string name, ushort fallback)
    {
        if (name.Length < 2) return 0;
        int previous = name[0] | 32;
        if (previous > 127) return fallback;
        int mask = 0;
        for (int i = 1; i < name.Length; i++)
        {
            int next = name[i] | 32;
            if (next > 127) return fallback;
            mask |= 1 << ((previous * 11 + next) & 15);
            previous = next;
        }
        return (ushort)mask;
    }

    public List<StorageNodeDto> Search(string query, int limit = 100, long minBytes = 0, int olderDays = 0,
        string kind = "all", string? fileType = null)
    {
        string q = query.Trim();
        ushort required = PairMask(q, 0);
        if (q.Length == 0 && minBytes <= 0 && olderDays <= 0 && kind == "all" && fileType == null) return [];
        limit = Math.Clamp(limit, 1, 500);
        long cutoff = DateTime.UtcNow.AddDays(-Math.Clamp(olderDays, 0, 36500)).Ticks;
        var pq = new PriorityQueue<int, long>(limit);
        long floor = Math.Max(0, minBytes);
        for (int i = 0; i < _nodes.Length; i++)
        {
            ref readonly var n = ref _nodes[i];
            if (n.AllocatedBytes < floor || (n.NameMask & required) != required || !n.IsReachable || i == _rootIndex) continue;
            if (kind == "files" && n.IsDirectory || kind == "folders" && !n.IsDirectory) continue;
            if (olderDays > 0 && (n.LastModifiedUtcTicks == 0 || n.LastModifiedUtcTicks > cutoff)) continue;
            if (q.Length > 0 && !n.Name.Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
            if (fileType != null && (n.IsDirectory || SpaceProfile.Classify(n.Name) != fileType)) continue;
            EnqueueTop(pq, i, n.AllocatedBytes, limit);
            if (pq.Count == limit && pq.TryPeek(out _, out long smallest))
                floor = smallest == long.MaxValue ? smallest : smallest + 1;
        }
        var result = new List<StorageNodeDto>(pq.Count);
        while (pq.Count > 0) result.Add(Describe(pq.Dequeue()));
        result.Reverse();
        return result;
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

        if (_pathCache.Count < 2048) _pathCache.TryAdd(norm, cur);
        return cur;
    }

    public List<StorageNodeDto> GetBreadcrumb(int nodeId)
    {
        if ((uint)nodeId >= _nodes.Length || !_nodes[nodeId].IsReachable) return [];
        var trail = new List<StorageNodeDto>();
        for (int i = nodeId; i >= 0; i = _nodes[i].ParentIndex) trail.Add(Describe(i));
        trail.Reverse();
        return trail;
    }
}
