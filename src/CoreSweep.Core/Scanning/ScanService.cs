using System.Security.Principal;
using CoreSweep.Core.Models;

namespace CoreSweep.Core.Scanning;

/// <summary>
/// Orchestrates volume discovery, ultra-fast NTFS MFT scanning with Win32 fallback,
/// and cached in-memory tree exploration.
/// </summary>
public sealed class ScanService
{
    private readonly NtfsMftScanner _mftScanner = new();
    private readonly FastWin32Scanner _win32Scanner = new();
    private readonly object _lock = new();
    private ScannedVolumeTree? _currentTree;
    private CancellationTokenSource? _activeScanCts;
    private CancellationTokenSource? _comparison;
    private string? _scanId;
    private List<SpaceInsight> _insights = [];

    public ScannedVolumeTree? CurrentTree
    {
        get { lock (_lock) return _currentTree; }
    }

    public static bool IsProcessElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    public List<DriveSummary> GetDrives()
    {
        string sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        var result = new List<DriveSummary>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType is not (DriveType.Fixed or DriveType.Removable)) continue;

                if (!d.IsReady) continue;
                string label = d.VolumeLabel, format = d.DriveFormat;
                result.Add(new DriveSummary
                {
                    Letter = d.Name[..1].ToUpperInvariant(),
                    RootPath = d.RootDirectory.FullName,
                    Label = string.IsNullOrWhiteSpace(label) ? "Local Disk" : label,
                    FileSystem = format,
                    DriveType = d.DriveType.ToString(),
                    TotalBytes = d.TotalSize,
                    FreeBytes = d.AvailableFreeSpace,
                    SupportsNtfsMft = format.Equals("NTFS", StringComparison.OrdinalIgnoreCase),
                    IsSystemDrive = d.RootDirectory.FullName.Equals(sysRoot, StringComparison.OrdinalIgnoreCase)
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A removable drive may disappear between discovery and reading capacity.
            }
        }
        return result;
    }

    public DriveScanSummary ScanDriveOrFolder(
        string targetPath,
        string scanId,
        bool preferMft = true,
        Action<ScanProgressEvent>? onProgress = null)
    {
        if (!Path.IsPathFullyQualified(targetPath) || targetPath.StartsWith(@"\\") ||
            new DriveInfo(targetPath).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new ArgumentException("Choose a local drive or folder.");
        var timer = System.Diagnostics.Stopwatch.StartNew();
        CancellationTokenSource cts;
        lock (_lock)
        {
            _activeScanCts?.Cancel();
            _comparison?.Cancel();
            _scanId = null;
            _insights = [];
            _currentTree = null;
            cts = new CancellationTokenSource();
            _activeScanCts = cts;
        }

        try
        {
            bool isElevated = IsProcessElevated();
            string fullRoot = Path.GetFullPath(targetPath);
            bool isDriveRoot = fullRoot.Length <= 3 && fullRoot.EndsWith(":\\", StringComparison.Ordinal);

            ScannedVolumeTree tree;
            if (preferMft && isDriveRoot && isElevated)
            {
                try
                {
                    var drive = new DriveInfo(fullRoot[..1]);
                    if (drive.DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase))
                    {
                        tree = _mftScanner.ScanVolume(fullRoot[..1], scanId, onProgress, cts.Token);
                    }
                    else
                    {
                        tree = _win32Scanner.ScanDirectory(fullRoot, scanId, isElevated, onProgress, cts.Token);
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OverflowException or ArgumentException)
                {
                    // Clean automatic fallback if raw volume handle is blocked or MFT uses complex $ATTRIBUTE_LIST
                    tree = _win32Scanner.ScanDirectory(fullRoot, scanId, isElevated, onProgress, cts.Token);
                }
            }
            else
            {
                tree = _win32Scanner.ScanDirectory(fullRoot, scanId, isElevated, onProgress, cts.Token);
            }

            var profile = tree.Profile(cts.Token);
            var children = tree.GetChildren(tree.RootNodeId, "allocated", true, 0, 120);
            lock (_lock)
            {
                cts.Token.ThrowIfCancellationRequested();
                _currentTree = tree;
                _scanId = scanId;
                _insights = profile.Insights;
            }

            return new DriveScanSummary
            {
                ScanId = scanId,
                RootPath = tree.RootPath,
                EngineUsed = tree.EngineUsed,
                IsElevated = isElevated,
                TotalAllocatedBytes = tree.TotalAllocatedBytes,
                TotalLogicalBytes = tree.TotalLogicalBytes,
                TotalFiles = tree.TotalFiles,
                TotalDirectories = tree.TotalDirectories,
                SkippedReparsePoints = tree.SkippedReparsePoints,
                AccessDeniedCount = tree.AccessDeniedCount,
                ElapsedMs = timer.ElapsedMilliseconds,
                RootNodeId = tree.RootNodeId,
                TopChildren = children,
                LargestFiles = profile.Largest,
                FileTypes = profile.FileTypes,
                AgeBands = profile.AgeBands,
                Insights = profile.Insights
            };
        }
        finally
        {
            lock (_lock)
            {
                if (ReferenceEquals(_activeScanCts, cts)) _activeScanCts = null;
                cts.Dispose();
            }
        }
    }

    // Only compare pairs returned by this scan. Never accept arbitrary paths from the UI.
    public bool CompareCopies(string scanId, int index)
    {
        SpaceInsight pair;
        using var cancel = new CancellationTokenSource();
        lock (_lock)
        {
            if (scanId != _scanId || (uint)index >= _insights.Count || !_insights[index].CanCompare)
                throw new InvalidOperationException("Refresh the scan to compare these files.");
            if (_comparison != null) throw new InvalidOperationException("A comparison is already running.");
            pair = _insights[index];
            _comparison = cancel;
        }

        static FileStream Open(StorageNodeDto item)
        {
            for (string? p = item.FullPath; p != null; p = Path.GetDirectoryName(p))
                if ((File.GetAttributes(p) & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                    throw new IOException("Cannot compare linked or offline files.");
            return new FileStream(item.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
        }

        try
        {
            using var first = Open(pair.Items[0]);
            using var second = Open(pair.Items[1]);
            long left = first.Length;
            if (left != pair.Items[0].LogicalBytes || left != second.Length)
                throw new IOException("File sizes changed. Refresh the scan.");
            byte[] a = new byte[65536], b = new byte[65536];
            while (left > 0)
            {
                cancel.Token.ThrowIfCancellationRequested();
                int count = (int)Math.Min(a.Length, left);
                first.ReadExactly(a, 0, count);
                second.ReadExactly(b, 0, count);
                if (!a.AsSpan(0, count).SequenceEqual(b.AsSpan(0, count))) return false;
                left -= count;
            }
            return true;
        }
        finally
        {
            lock (_lock) _comparison = null;
        }
    }

    public void CancelComparison()
    {
        lock (_lock) _comparison?.Cancel();
    }

    public void CancelActiveScan()
    {
        lock (_lock)
        {
            _activeScanCts?.Cancel();
        }
    }
}
