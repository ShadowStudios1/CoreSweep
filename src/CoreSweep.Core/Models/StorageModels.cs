using System.Text.Json.Serialization;

namespace CoreSweep.Core.Models;

/// <summary>
/// Summary of a local filesystem volume available for scanning.
/// </summary>
public sealed class DriveSummary
{
    public string Letter { get; init; } = string.Empty;
    public string RootPath { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string FileSystem { get; init; } = string.Empty;
    public string DriveType { get; init; } = string.Empty;
    public long TotalBytes { get; init; }
    public long FreeBytes { get; init; }
    public long UsedBytes => Math.Max(0, TotalBytes - FreeBytes);
    public double UsedPercent => TotalBytes > 0 ? Math.Round((double)UsedBytes / TotalBytes * 100.0, 1) : 0;
    public bool SupportsNtfsMft { get; init; }
    public bool IsSystemDrive { get; init; }
}

/// <summary>
/// Live telemetry emitted while scanning a drive or folder tree.
/// </summary>
public sealed class ScanProgressEvent
{
    public string ScanId { get; init; } = string.Empty;
    public string DriveRoot { get; init; } = string.Empty;
    public string Engine { get; init; } = "NTFS MFT";
    public string Phase { get; init; } = "Initializing";
    public long RecordsProcessed { get; init; }
    public long TotalEstimatedRecords { get; init; }
    public long BytesDiscovered { get; init; }
    public long ElapsedMs { get; init; }
    public double RecordsPerSecond => ElapsedMs > 50 ? Math.Round(RecordsProcessed / (ElapsedMs / 1000.0), 0) : 0;
    public double PercentComplete { get; init; }
    public bool IsComplete { get; init; }
    public string? ErrorMessage { get; init; }
}

/// <summary>
/// Represents a single node (file or directory) returned to the storage explorer UI.
/// </summary>
public sealed class StorageNodeDto
{
    public int NodeId { get; init; }
    public int ParentId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string FullPath { get; init; } = string.Empty;
    public bool IsDirectory { get; init; }
    public bool IsReparsePoint { get; init; }
    public bool IsProtected { get; init; }
    public string? ProtectionReason { get; init; }
    public long LogicalBytes { get; init; }
    public long AllocatedBytes { get; init; }
    public long FileCount { get; init; }
    public long FolderCount { get; init; }
    public double PercentOfParent { get; init; }
    public double PercentOfVolume { get; init; }
    public long LastModifiedUnixMs { get; init; }
    public string Extension { get; init; } = string.Empty;
    public bool HasChildren { get; init; }
}

/// <summary>
/// Complete scan summary returned when a drive scan finishes.
/// </summary>
public sealed class DriveScanSummary
{
    public string ScanId { get; init; } = string.Empty;
    public string RootPath { get; init; } = string.Empty;
    public string EngineUsed { get; init; } = string.Empty;
    public bool IsElevated { get; init; }
    public long TotalAllocatedBytes { get; init; }
    public long TotalLogicalBytes { get; init; }
    public long TotalFiles { get; init; }
    public long TotalDirectories { get; init; }
    public long SkippedReparsePoints { get; init; }
    public long AccessDeniedCount { get; init; }
    public long ElapsedMs { get; init; }
    public int RootNodeId { get; init; }
    public long SaveMs { get; internal set; }
    public string RefreshMode { get; init; } = "Full scan";
    public int FoldersRead { get; init; }
    public int FoldersReused { get; init; }
    public bool Tracking { get; init; }
    public string? StorageWarning { get; internal set; }
    public bool Saved { get; internal set; }
    public List<StorageNodeDto> TopChildren { get; init; } = [];
    public List<StorageNodeDto> LargestFiles { get; init; } = [];
    public List<SpaceBucket> FileTypes { get; init; } = [];
    public List<SpaceBucket> AgeBands { get; init; } = [];
    public List<SpaceInsight> Insights { get; init; } = [];
}

public record SpaceBucket(string Label, long Bytes, int Files);
public record SpaceInsight(string Title, string Detail, long Bytes, List<StorageNodeDto> Items, bool CanCompare = false);

/// <summary>
/// Compact node stored in memory for millions of records with minimal GC overhead.
/// </summary>
public struct CompactTreeNode
{
    public int ParentIndex;
    public int FirstChildIndex;
    public int NextSiblingIndex;
    public string Name;
    public long LogicalBytes;
    public long AllocatedBytes;
    public int FileCount;
    public int DirCount;
    public long LastModifiedUtcTicks;
    // Fits in the existing padding. Bits represent pairs in the file name.
    internal ushort NameMask;
    public byte Flags; // bit 0: IsDir, bit 1: IsReparse, bit 2: IsHidden, bit 3: IsSystem, bit 4: reachable

    public readonly bool IsReachable => (Flags & 16) != 0;
    public readonly bool IsDirectory => (Flags & 1) != 0;
    public readonly bool IsReparsePoint => (Flags & 2) != 0;
}
