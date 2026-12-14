using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using CoreSweep.Core.Models;

namespace CoreSweep.Core.Scanning;

/// <summary>Buffered native directory reads. No shell, indexer, WMI or per-file stat for ordinary files.</summary>
public sealed class FastWin32Scanner
{
    private const FileAttributes Recall = FileAttributes.Offline | (FileAttributes)0x40000 | (FileAttributes)0x400000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetCompressedFileSizeW(string lpFileName, out uint lpFileSizeHigh);

    private static readonly EnumerationOptions Options = new()
    {
        AttributesToSkip = 0, IgnoreInaccessible = false, RecurseSubdirectories = false,
        BufferSize = 64 * 1024
    };

    internal static void CheckRoot(string root)
    {
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("Choose an accessible local folder.");
        for (var dir = new DirectoryInfo(root); dir != null; dir = dir.Parent)
            if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Choose the original folder instead of a link or junction.");
    }

    internal static FileSystemEnumerable<CompactTreeNode> Entries(string path, NameCache names) =>
        new(path, (ref FileSystemEntry entry) => ReadEntry(ref entry, names), Options);

    internal static bool HasHeadroom(long bytes)
    {
        var memory = GC.GetGCMemoryInfo();
        return memory.TotalAvailableMemoryBytes - GC.GetTotalMemory(false) > bytes + (128L << 20) &&
            (memory.MemoryLoadBytes == 0 || memory.HighMemoryLoadThresholdBytes - memory.MemoryLoadBytes > bytes);
    }

    public ScannedVolumeTree ScanDirectory(string rootPath, string scanId, bool isElevated,
        Action<ScanProgressEvent>? onProgress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
        CheckRoot(root);
        var sw = Stopwatch.StartNew();
        var nodes = new NodeStore();
        nodes.Add(new() { Name = root.TrimEnd('\\'), ParentIndex = -1, Flags = 1 });
        var pending = new ConcurrentQueue<int>();
        pending.Enqueue(0);
        int workers = Math.Clamp(Environment.ProcessorCount, 1, HasHeadroom(512L << 20) ? 8 : 2);
        using var signal = new SemaphoreSlim(1);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // Counts queued AND claimed work. A worker cannot terminate the scan while
        // another has dequeued the last folder and is about to publish its children.
        int outstanding = 1;
        long skipped = 0, denied = 0, lastReport = 0, discovered = 0;
        string engine = "Parallel folders";

        async Task Worker()
        {
            var batch = new CompactTreeNode[256];
            var names = new NameCache();
            int used = 0;
            long bytes = 0;
            void Flush()
            {
                if (used == 0) return;
                int start;
                lock (nodes)
                {
                    start = nodes.Length;
                    nodes.Append(batch.AsSpan(0, used));
                }
                for (int i = 0; i < used; i++)
                {
                    if (batch[i].IsReparsePoint) Interlocked.Increment(ref skipped);
                    else if (batch[i].IsDirectory)
                    {
                        Interlocked.Increment(ref outstanding);
                        pending.Enqueue(start + i);
                        signal.Release();
                    }
                }
                long total = Interlocked.Add(ref discovered, bytes);
                long now = sw.ElapsedMilliseconds, last = Volatile.Read(ref lastReport);
                if (now - last >= 100 && Interlocked.CompareExchange(ref lastReport, now, last) == last)
                    onProgress?.Invoke(new ScanProgressEvent
                    {
                        ScanId = scanId, DriveRoot = root, Engine = engine, Phase = "Reading folders",
                        RecordsProcessed = start + used, ElapsedMs = now, BytesDiscovered = total
                    });
                used = 0;
                bytes = 0;
            }

            try
            {
                while (true)
                {
                    await signal.WaitAsync(stop.Token).ConfigureAwait(false);
                    if (!pending.TryDequeue(out var dir)) return; // termination signal
                    try
                    {
                        string path;
                        lock (nodes) path = nodes.PathFor(dir, root);
                        var entries = Entries(path, names);
                        foreach (var entry in entries)
                        {
                            stop.Token.ThrowIfCancellationRequested();
                            batch[used] = entry;
                            batch[used++].ParentIndex = dir;
                            bytes += entry.AllocatedBytes;
                            if (used == batch.Length) Flush();
                        }
                    }
                    catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                    {
                        if (dir == 0) throw;
                        Interlocked.Increment(ref denied);
                    }
                    Flush();
                    if (Interlocked.Decrement(ref outstanding) == 0)
                    {
                        signal.Release(workers);
                        return;
                    }
                }
            }
            catch
            {
                stop.Cancel();
                throw;
            }
        }

        var tasks = Enumerable.Range(0, workers).Select(_ => Task.Run(Worker)).ToArray();
        Task.WhenAll(tasks).GetAwaiter().GetResult();
        ct.ThrowIfCancellationRequested();
        var tree = ScannedVolumeTree.Build(root, engine, isElevated, nodes, 0, skipped, denied, sw.ElapsedMilliseconds, ct);
        onProgress?.Invoke(new ScanProgressEvent
        {
            ScanId = scanId, DriveRoot = root, Engine = engine, Phase = "Complete",
            RecordsProcessed = nodes.Length, TotalEstimatedRecords = nodes.Length,
            BytesDiscovered = tree.TotalAllocatedBytes, ElapsedMs = sw.ElapsedMilliseconds,
            PercentComplete = 100, IsComplete = true
        });
        return tree;
    }

    private static CompactTreeNode ReadEntry(ref FileSystemEntry entry, NameCache names)
    {
        var attrs = entry.Attributes;
        bool link = (attrs & FileAttributes.ReparsePoint) != 0;
        long logical = entry.IsDirectory ? 0 : entry.Length;
        long allocated = link || (attrs & Recall) != 0 ? 0 : logical;
        if (allocated > 0 && (attrs & (FileAttributes.Compressed | FileAttributes.SparseFile)) != 0)
        {
            uint lo = GetCompressedFileSizeW(@"\\?\" + entry.ToFullPath(), out uint hi);
            if (lo != uint.MaxValue || Marshal.GetLastWin32Error() == 0)
                allocated = ((long)hi << 32) | lo;
        }
        return new()
        {
            Name = names.Get(entry.FileName), LogicalBytes = logical, AllocatedBytes = allocated,
            FileCount = entry.IsDirectory ? 0 : 1, LastModifiedUtcTicks = entry.LastWriteTimeUtc.UtcTicks,
            Flags = (byte)((entry.IsDirectory ? 1 : 0) | (link ? 2 : 0) |
                ((attrs & FileAttributes.Hidden) != 0 ? 4 : 0) | ((attrs & FileAttributes.System) != 0 ? 8 : 0))
        };
    }
}
