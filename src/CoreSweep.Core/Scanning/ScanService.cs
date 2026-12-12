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
            if (!d.IsReady) continue;
            if (d.DriveType is not (DriveType.Fixed or DriveType.Removable)) continue;

            result.Add(new DriveSummary
            {
                Letter = d.Name[..1].ToUpperInvariant(),
                RootPath = d.RootDirectory.FullName,
                Label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "Local Disk" : d.VolumeLabel,
                FileSystem = d.DriveFormat,
                DriveType = d.DriveType.ToString(),
                TotalBytes = d.TotalSize,
                FreeBytes = d.AvailableFreeSpace,
                SupportsNtfsMft = d.DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase),
                IsSystemDrive = d.RootDirectory.FullName.Equals(sysRoot, StringComparison.OrdinalIgnoreCase)
            });
        }
        return result;
    }

    public DriveScanSummary ScanDriveOrFolder(
        string targetPath,
        string scanId,
        bool preferMft = true,
        Action<ScanProgressEvent>? onProgress = null)
    {
        CancellationTokenSource cts;
        lock (_lock)
        {
            _activeScanCts?.Cancel();
            _activeScanCts?.Dispose();
            cts = new CancellationTokenSource();
            _activeScanCts = cts;
        }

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
            catch
            {
                // Clean automatic fallback if raw volume handle is blocked or MFT uses complex $ATTRIBUTE_LIST
                tree = _win32Scanner.ScanDirectory(fullRoot, scanId, isElevated, onProgress, cts.Token);
            }
        }
        else
        {
            tree = _win32Scanner.ScanDirectory(fullRoot, scanId, isElevated, onProgress, cts.Token);
        }

        lock (_lock)
        {
            _currentTree = tree;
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
            ElapsedMs = tree.ElapsedMs,
            RootNodeId = tree.RootNodeId,
            TopChildren = tree.GetChildren(tree.RootNodeId, "allocated", true, 0, 120),
            LargestFiles = tree.GetTopLargestFiles(120),
            LargestFolders = tree.GetTopLargestFolders(120, "subtree", minDepth: 2)
        };
    }

    public void CancelActiveScan()
    {
        lock (_lock)
        {
            _activeScanCts?.Cancel();
        }
    }
}
