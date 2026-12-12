using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using CoreSweep.Core.Models;

namespace CoreSweep.Core.Scanning;

/// <summary>
/// High-throughput multi-threaded Win32 directory scanner using FindFirstFileExW
/// (FindExInfoBasic + FIND_FIRST_EX_LARGE_FETCH) and \\?\ long-path support.
/// Used automatically as fallback for non-NTFS volumes, non-admin runs, or targeted scans.
/// </summary>
public sealed class FastWin32Scanner
{
    private const int FindExInfoBasic = 1;
    private const int FindExSearchNameMatch = 0;
    private const uint FIND_FIRST_EX_LARGE_FETCH = 2;
    private static readonly IntPtr INVALID_HANDLE = new(-1);

    private const uint FILE_ATTRIBUTE_HIDDEN = 0x0002;
    private const uint FILE_ATTRIBUTE_SYSTEM = 0x0004;
    private const uint FILE_ATTRIBUTE_DIRECTORY = 0x0010;
    private const uint FILE_ATTRIBUTE_SPARSE_FILE = 0x0200;
    private const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x0400;
    private const uint FILE_ATTRIBUTE_COMPRESSED = 0x0800;
    private const uint FILE_ATTRIBUTE_OFFLINE = 0x1000;
    private const uint FILE_ATTRIBUTE_RECALL_ON_OPEN = 0x00040000;
    private const uint FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS = 0x00400000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WIN32_FIND_DATAW
    {
        public uint dwFileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftCreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftLastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME ftLastWriteTime;
        public uint nFileSizeHigh;
        public uint nFileSizeLow;
        public uint dwReserved0;
        public uint dwReserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string cFileName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
        public string cAlternateFileName;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindFirstFileExW(
        string lpFileName,
        int fInfoLevelId,
        out WIN32_FIND_DATAW lpFindFileData,
        int fSearchOp,
        IntPtr lpSearchFilter,
        uint dwAdditionalFlags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool FindNextFileW(IntPtr hFindFile, out WIN32_FIND_DATAW lpFindFileData);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FindClose(IntPtr hFindFile);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetCompressedFileSizeW(string lpFileName, out uint lpFileSizeHigh);

    public ScannedVolumeTree ScanDirectory(
        string rootPath,
        string scanId,
        bool isElevated,
        Action<ScanProgressEvent>? onProgress,
        CancellationToken ct)
    {
        string cleanRoot = rootPath.TrimEnd('\\');
        if (cleanRoot.Length == 2 && cleanRoot[1] == ':')
            cleanRoot += "\\";

        var sw = Stopwatch.StartNew();
        var nodes = new List<CompactTreeNode>(131_072);
        var sync = new object();

        // Root node at index 0
        nodes.Add(new CompactTreeNode
        {
            Name = cleanRoot.TrimEnd('\\'),
            ParentIndex = -1,
            FirstChildIndex = -1,
            NextSiblingIndex = -1,
            Flags = 1
        });

        long totalRecords = 1;
        long skippedReparse = 0;
        long accessDenied = 0;
        long lastReportMs = 0;

        var pending = new ConcurrentQueue<(string DirPath, int NodeIndex, int Depth)>();
        pending.Enqueue((cleanRoot, 0, 0));

        int activeWorkers = 0;
        int workerCount = Math.Clamp(Environment.ProcessorCount, 2, 8);
        using var doneEvent = new ManualResetEventSlim(false);

        void WorkerLoop()
        {
            var localNodes = new List<CompactTreeNode>(256);

            while (!ct.IsCancellationRequested)
            {
                if (!pending.TryDequeue(out var work))
                {
                    if (Volatile.Read(ref activeWorkers) == 0 && pending.IsEmpty)
                    {
                        doneEvent.Set();
                        break;
                    }
                    Thread.Sleep(2);
                    continue;
                }

                Interlocked.Increment(ref activeWorkers);
                try
                {
                    if (work.Depth > 120) continue;
                    string searchPattern = ToLongPath(work.DirPath.TrimEnd('\\') + @"\*");

                    IntPtr handle = FindFirstFileExW(searchPattern, FindExInfoBasic, out var fd, FindExSearchNameMatch, IntPtr.Zero, FIND_FIRST_EX_LARGE_FETCH);
                    if (handle == INVALID_HANDLE)
                    {
                        handle = FindFirstFileExW(searchPattern, 0, out fd, FindExSearchNameMatch, IntPtr.Zero, 0);
                    }
                    if (handle == INVALID_HANDLE)
                    {
                        Interlocked.Increment(ref accessDenied);
                        continue;
                    }

                    localNodes.Clear();
                    var subDirsToQueue = new List<(string Path, int LocalOffset)>();

                    try
                    {
                        do
                        {
                            string name = fd.cFileName;
                            if (name is "." or "..") continue;

                            uint attrs = fd.dwFileAttributes;
                            bool isDir = (attrs & FILE_ATTRIBUTE_DIRECTORY) != 0;
                            bool isReparse = (attrs & FILE_ATTRIBUTE_REPARSE_POINT) != 0;
                            string childPath = work.DirPath.TrimEnd('\\') + "\\" + name;

                            if (isReparse)
                                Interlocked.Increment(ref skippedReparse);

                            long logical = 0;
                            long allocated = 0;
                            if (!isDir)
                            {
                                logical = (((long)fd.nFileSizeHigh) << 32) | fd.nFileSizeLow;
                                allocated = GetAllocatedFileBytes(ToLongPath(childPath), attrs, logical);
                            }

                            long utcTicks = ExtractFileTimeUtcTicks(fd.ftLastWriteTime);
                            byte flags = 0;
                            if (isDir) flags |= 1;
                            if (isReparse) flags |= 2;
                            if ((attrs & FILE_ATTRIBUTE_HIDDEN) != 0) flags |= 4;
                            if ((attrs & FILE_ATTRIBUTE_SYSTEM) != 0) flags |= 8;

                            int localOffset = localNodes.Count;
                            localNodes.Add(new CompactTreeNode
                            {
                                Name = name,
                                ParentIndex = work.NodeIndex,
                                FirstChildIndex = -1,
                                NextSiblingIndex = -1,
                                LogicalBytes = logical,
                                AllocatedBytes = allocated,
                                FileCount = isDir ? 0 : 1,
                                LastModifiedUtcTicks = utcTicks,
                                Flags = flags
                            });

                            if (isDir && !isReparse)
                            {
                                subDirsToQueue.Add((childPath, localOffset));
                            }
                        } while (!ct.IsCancellationRequested && FindNextFileW(handle, out fd));
                    }
                    finally
                    {
                        FindClose(handle);
                    }

                    if (localNodes.Count > 0)
                    {
                        int baseIdx;
                        lock (sync)
                        {
                            baseIdx = nodes.Count;
                            nodes.AddRange(localNodes);
                        }

                        long countNow = Interlocked.Add(ref totalRecords, localNodes.Count);
                        foreach (var sub in subDirsToQueue)
                        {
                            pending.Enqueue((sub.Path, baseIdx + sub.LocalOffset, work.Depth + 1));
                        }

                        long nowMs = sw.ElapsedMilliseconds;
                        long prevMs = Interlocked.Read(ref lastReportMs);
                        if (nowMs - prevMs >= 100 && Interlocked.CompareExchange(ref lastReportMs, nowMs, prevMs) == prevMs)
                        {
                            onProgress?.Invoke(new ScanProgressEvent
                            {
                                ScanId = scanId,
                                DriveRoot = cleanRoot,
                                Engine = "Win32 Parallel",
                                Phase = "Scanning Directory Tree",
                                RecordsProcessed = countNow,
                                ElapsedMs = nowMs,
                                PercentComplete = 50.0
                            });
                        }
                    }
                }
                finally
                {
                    if (Interlocked.Decrement(ref activeWorkers) == 0 && pending.IsEmpty)
                    {
                        doneEvent.Set();
                    }
                }
            }
        }

        var tasks = new Task[workerCount];
        for (int i = 0; i < workerCount; i++)
        {
            tasks[i] = Task.Run(WorkerLoop, ct);
        }

        try
        {
            doneEvent.Wait(ct);
        }
        finally
        {
            Task.WaitAll(tasks);
        }

        var nodeArray = nodes.ToArray();
        var tree = ScannedVolumeTree.BuildFromLinkedNodes(
            cleanRoot,
            "Win32 Parallel",
            isElevated,
            nodeArray,
            0,
            skippedReparse,
            accessDenied,
            sw.ElapsedMilliseconds);

        onProgress?.Invoke(new ScanProgressEvent
        {
            ScanId = scanId,
            DriveRoot = cleanRoot,
            Engine = "Win32 Parallel",
            Phase = "Complete",
            RecordsProcessed = nodeArray.Length,
            TotalEstimatedRecords = nodeArray.Length,
            BytesDiscovered = tree.TotalAllocatedBytes,
            ElapsedMs = sw.ElapsedMilliseconds,
            PercentComplete = 100.0,
            IsComplete = true
        });

        return tree;
    }

    private static string ToLongPath(string p)
    {
        if (p.StartsWith(@"\\?\", StringComparison.Ordinal)) return p;
        if (p.StartsWith(@"\\", StringComparison.Ordinal)) return @"\\?\UNC\" + p[2..];
        return @"\\?\" + p;
    }

    private static long GetAllocatedFileBytes(string longPath, uint attrs, long logicalSize)
    {
        if ((attrs & (FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS | FILE_ATTRIBUTE_RECALL_ON_OPEN | FILE_ATTRIBUTE_OFFLINE)) != 0)
        {
            uint lo = GetCompressedFileSizeW(longPath, out uint hi);
            if (lo == 0xFFFFFFFF && Marshal.GetLastWin32Error() != 0) return 0;
            return (((long)hi) << 32) | lo;
        }
        if ((attrs & (FILE_ATTRIBUTE_SPARSE_FILE | FILE_ATTRIBUTE_COMPRESSED)) != 0)
        {
            uint lo = GetCompressedFileSizeW(longPath, out uint hi);
            if (lo == 0xFFFFFFFF && Marshal.GetLastWin32Error() != 0) return logicalSize;
            return (((long)hi) << 32) | lo;
        }
        return logicalSize;
    }

    private static long ExtractFileTimeUtcTicks(System.Runtime.InteropServices.ComTypes.FILETIME ft)
    {
        long hft = (((long)ft.dwHighDateTime) << 32) | (uint)ft.dwLowDateTime;
        if (hft <= 0 || hft > 2650467743999999999L) return 0;
        try { return DateTime.FromFileTimeUtc(hft).Ticks; } catch { return 0; }
    }
}
