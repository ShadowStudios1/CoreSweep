using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using CoreSweep.Core.Models;

namespace CoreSweep.Core.Scanning;

// Events are hints for one open directory handle, never a durable journal. Any gap retires the baseline.
internal sealed class FolderChanges : IDisposable
{
    private readonly FileSystemWatcher _watcher;
    private readonly object _gate = new();
    private readonly string _root;
    private readonly (uint Volume, ulong File) _identity;
    private HashSet<string> _parents = new(StringComparer.Ordinal);
    private HashSet<string> _replaced = new(StringComparer.OrdinalIgnoreCase);
    private bool _lost;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security,
        FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, [Out] uint[] info);

    private static (uint, ulong) Identity(string root)
    {
        using var handle = CreateFileW(root, 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero,
            FileMode.Open, 0x02000000 | 0x00200000, IntPtr.Zero);
        uint[] data = new uint[13]; // BY_HANDLE_FILE_INFORMATION
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, data) ||
            (data[0] & (uint)FileAttributes.ReparsePoint) != 0) throw new IOException("Cannot track this folder.");
        return (data[7], ((ulong)data[11] << 32) | data[12]);
    }

    private FolderChanges(string root)
    {
        _root = root;
        _identity = Identity(root);
        _watcher = new(root)
        {
            IncludeSubdirectories = true, InternalBufferSize = 65536,
            NotifyFilter = NotifyFilters.DirectoryName | NotifyFilters.FileName | NotifyFilters.Attributes |
                NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.Security
        };
        _watcher.Changed += (_, e) => Mark(e.FullPath, false);
        _watcher.Created += (_, e) => Mark(e.FullPath, true);
        _watcher.Deleted += (_, e) => Mark(e.FullPath, true);
        _watcher.Renamed += (_, e) => { Mark(e.OldFullPath, true); Mark(e.FullPath, true); };
        _watcher.Error += (_, _) => Invalidate();
        try { _watcher.EnableRaisingEvents = true; }
        catch { _watcher.Dispose(); throw; }
    }

    public static FolderChanges? Start(string path)
    {
        try { return new FolderChanges(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
            or System.ComponentModel.Win32Exception or NotSupportedException) { return null; }
    }

    internal void Invalidate() { lock (_gate) _lost = true; }

    private void Mark(string path, bool replaced)
    {
        lock (_gate)
        {
            if (_lost) return;
            string? parent = Path.GetDirectoryName(path);
            if (parent == null || _parents.Count + _replaced.Count >= 4096) { _lost = true; return; }
            _parents.Add(parent);
            if (replaced) _replaced.Add(path);
        }
    }

    internal bool Valid { get { lock (_gate) return !_lost; } }

    internal (HashSet<string> Parents, HashSet<string> Replaced)? Take(CancellationToken ct)
    {
        // Allow pending notifications from a just-finished write to reach the watcher.
        if (ct.WaitHandle.WaitOne(35)) ct.ThrowIfCancellationRequested();
        if (Identity(_root) != _identity) return null;
        lock (_gate)
        {
            if (_lost) return null;
            var changes = (_parents, _replaced);
            _parents = new(StringComparer.Ordinal);
            _replaced = new(StringComparer.OrdinalIgnoreCase);
            return changes;
        }
    }

    public void Dispose() => _watcher.Dispose();
}

public sealed partial class ScannedVolumeTree
{
    // Copy compact records, sharing immutable names. NextSiblingIndex temporarily carries the
    // previous directory ID until Build recreates all links and totals. No path list per file.
    internal ScannedVolumeTree? Refresh(FolderChanges changes, CancellationToken ct,
        out int foldersRead, out int reused)
    {
        foldersRead = reused = 0;
        var batch = changes.Take(ct);
        if (batch == null || AccessDeniedCount != 0) return null;
        var (parents, replaced) = batch.Value;
        if (parents.Count == 0)
        {
            reused = checked((int)(TotalDirectories + 1 - CountLinkedDirectories()));
            return this;
        }
        if (!FastWin32Scanner.HasHeadroom(NodeCount * 80L)) return null;
        HashSet<int> dirty = [];
        foreach (string parent in parents)
        {
            // A new or deleted subtree is covered by its nearest existing parent.
            if (FindNodeIdByPath(parent) is int id && _nodes[id].IsDirectory &&
                ReconstructPath(id).Equals(parent, StringComparison.OrdinalIgnoreCase)) dirty.Add(id);
            else return null;
        }

        var store = new NodeStore();
        store.Add(new() { Name = _nodes[_rootIndex].Name, ParentIndex = -1, Flags = 1, NextSiblingIndex = _rootIndex });
        var names = new NameCache();
        long skipped = 0;
        for (int i = 0; i < store.Length; i++)
        {
            if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
            ref var dir = ref store[i];
            if (dir.IsReparsePoint) { skipped++; continue; }
            if (!dir.IsDirectory) continue;
            int old = dir.NextSiblingIndex;
            if (old >= 0 && !dirty.Contains(old))
            {
                reused++;
                for (int child = _nodes[old].FirstChildIndex; child >= 0; child = _nodes[child].NextSiblingIndex)
                {
                    var node = _nodes[child];
                    node.ParentIndex = i;
                    node.NextSiblingIndex = child;
                    if (node.IsDirectory)
                    {
                        node.LogicalBytes = node.AllocatedBytes = 0;
                        node.FileCount = node.DirCount = 0;
                    }
                    store.Add(node);
                }
                continue;
            }

            foldersRead++;
            string path = old >= 0 ? ReconstructPath(old) : store.PathFor(i, RootPath);
            FastWin32Scanner.CheckRoot(path);
            Dictionary<string, int> known = new(StringComparer.Ordinal);
            if (old >= 0)
                for (int child = _nodes[old].FirstChildIndex; child >= 0; child = _nodes[child].NextSiblingIndex)
                    if (_nodes[child].IsDirectory && !_nodes[child].IsReparsePoint)
                        known[_nodes[child].Name] = child;
            foreach (var item in FastWin32Scanner.Entries(path, names))
            {
                ct.ThrowIfCancellationRequested();
                var node = item;
                node.ParentIndex = i;
                node.NextSiblingIndex = node.IsDirectory && known.TryGetValue(node.Name, out int original) &&
                    !replaced.Contains(Path.Join(path, node.Name)) ? original : -1;
                store.Add(node);
            }
        }
        if (!changes.Valid) return null;
        return Build(RootPath, EngineUsed, IsElevated, store, 0, skipped, 0, 0, ct);
    }

    internal int CountLinkedDirectories()
    {
        if (SkippedReparsePoints == 0) return 0;
        int count = 0;
        for (int i = 0; i < _nodes.Length; i++)
            if (_nodes[i].IsDirectory && _nodes[i].IsReparsePoint && _nodes[i].IsReachable) count++;
        return count;
    }
}
