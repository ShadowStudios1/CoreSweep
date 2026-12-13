namespace CoreSweep.Core.Models;

/// <summary>
/// Risk and confidence tier for an intelligent cleanup suggestion.
/// </summary>
public enum CleanupTier
{
    SafeRecommended = 1,
    RegenerableDevAndCache = 2,
    ReviewOptional = 3,
    ManualGuidedOnly = 4
}

/// <summary>
/// High-level category grouping for cleanup items.
/// </summary>
public enum CleanupCategory
{
    WindowsInstallerOrphans,
    WindowsUpdateAndLogs,
    DriverAndGpuCaches,
    UninstalledAppLeftovers,
    UnusedBrowsers,
    InstallersAndArchives,
    DevBuildArtifacts,
    PackageAndIdeCaches,
    TempAndCrashDumps,
    BrowserSiteBloatAdvisory,
    SystemRestoreAndHibernation
}

/// <summary>
/// A system-aware cleanup candidate discovered by the intelligent analyzer.
/// </summary>
public sealed class CleanupCandidate
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Path { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public string Tier { get; init; } = nameof(CleanupTier.SafeRecommended);
    public long Bytes { get; init; }
    public long FileCount { get; init; }
    public long LastModifiedUnixMs { get; init; }
    public bool IsDirectory { get; init; }
    public bool DefaultSelected { get; init; }
    public bool RequiresAdmin { get; init; }
    public bool CanDeleteDirectly { get; init; } = true;
    public bool CanRecycle => Cleaning.CleanupEngine.CanRecycle(this);
    public bool IsExcluded { get; set; }
    public bool IsProtected { get; set; }
    public string? ProtectionReason { get; set; }
    public string DetectionReason { get; init; } = string.Empty;
    public List<string> EvidenceTags { get; init; } = [];
    public string? CleanActionType { get; init; } // "DeletePath" | "ClearChildren" | "DismComponentCleanup" | "ManualOnly"
    public RemediationGuide? Remediation { get; init; }
}

/// <summary>
/// Step-by-step guided instructions surfaced ONLY when an item cannot be deleted directly/safely.
/// </summary>
public sealed class RemediationGuide
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string WhyManual { get; init; } = string.Empty;
    public string TargetPath { get; init; } = string.Empty;
    public long EstimatedBytes { get; init; }
    public List<string> Steps { get; init; } = [];
    public List<RemediationAction> Actions { get; init; } = [];
}

/// <summary>
/// Deep-link action button inside a Guided Remediation card.
/// </summary>
public sealed class RemediationAction
{
    public string Label { get; init; } = string.Empty;
    public string ActionKind { get; init; } = string.Empty; // "OpenUri" | "LaunchTool" | "OpenFolder" | "CopyCommand"
    public string Target { get; init; } = string.Empty;
    public string? Arguments { get; init; }
}

/// <summary>
/// Per-stage progress snapshot during parallel intelligent system analysis.
/// </summary>
public sealed class AnalysisStageStatus
{
    public string Id { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string Status { get; init; } = "pending"; // "pending" | "running" | "done"
    public string Detail { get; init; } = string.Empty;
    public long ElapsedMs { get; init; }
}

/// <summary>
/// Live telemetry streamed over IPC while IntelligentAnalyzer runs concurrently.
/// </summary>
public sealed class AnalysisProgressEvent
{
    public string AnalysisId { get; init; } = string.Empty;
    public string Phase { get; init; } = string.Empty;
    public string ActiveDetail { get; init; } = string.Empty;
    public int CompletedStages { get; init; }
    public int TotalStages { get; init; }
    public int PercentComplete { get; init; }
    public int CandidatesFound { get; init; }
    public long ReclaimableBytesSoFar { get; init; }
    public long ElapsedMs { get; init; }
    public bool DismPending { get; init; }
    public bool IsComplete { get; init; }
    public List<AnalysisStageStatus> Stages { get; init; } = [];
}

/// <summary>
/// Full intelligent analysis report returned to the UI.
/// </summary>
public sealed class AnalysisReport
{
    public string RootPath { get; init; } = string.Empty;
    public bool IsElevated { get; init; }
    public bool WindowsUpdateRebootPending { get; init; }
    public bool DismAnalysisPending { get; init; }
    public long ElapsedMs { get; init; }
    public long TotalReclaimableBytes { get; init; }
    public long SafeRecommendedBytes { get; init; }
    public long RegenerableBytes { get; init; }
    public long ReviewOptionalBytes { get; init; }
    public List<CleanupCandidate> Candidates { get; init; } = [];
    public List<RemediationGuide> ManualGuides { get; init; } = [];
    public SystemHealthSnapshot SystemSnapshot { get; init; } = new();
}

/// <summary>
/// Live OS & toolchain facts gathered dynamically during analysis.
/// </summary>
public sealed class SystemHealthSnapshot
{
    public int InstalledAppCount { get; init; }
    public int ActiveStoreAppCount { get; init; }
    public List<string> ActiveBrowsersDetected { get; init; } = [];
    public bool RebootPending { get; init; }
    public long WinSxSReclaimableBytes { get; init; }
    public long VssUsedBytes { get; init; }
    public long VssMaxBytes { get; init; }
    public int RestorePointCount { get; init; }
    public long HibernationBytes { get; init; }
}

/// <summary>
/// Persistent user exclusion rule & protection shield settings.
/// </summary>
public sealed class ExclusionConfig
{
    public bool ProtectActiveBrowsers { get; set; } = true;
    public bool ProtectPersonalLibraries { get; set; } = true;
    public bool ProtectGameSaves { get; set; } = true;
    public bool ProtectHibernation { get; set; } = true;
    public List<ExclusionRule> Rules { get; set; } = [];
}

public sealed class ExclusionRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Pattern { get; set; } = string.Empty;
    public string MatchType { get; set; } = "PathPrefix"; // "ExactPath" | "PathPrefix" | "Glob"
    public string? Note { get; set; }
    public long CreatedUnixMs { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}

/// <summary>
/// Live progress update during cleanup execution.
/// </summary>
public sealed class CleanProgressEvent
{
    public int CompletedItems { get; init; }
    public int TotalItems { get; init; }
    public string CurrentTarget { get; init; } = string.Empty;
    public long BytesReclaimedSoFar { get; init; }
    public long FilesRemovedSoFar { get; init; }
}

/// <summary>
/// Final verified report after executing a cleanup batch.
/// </summary>
public sealed class CleanExecutionResult
{
    public bool PermanentDelete { get; init; }
    public long DriveFreeBeforeBytes { get; init; }
    public long DriveFreeAfterBytes { get; init; }
    public long NetDriveReclaimedBytes => Math.Max(0, DriveFreeAfterBytes - DriveFreeBeforeBytes);
    public long ReportedDeletedBytes { get; init; }
    public long DeletedFileCount { get; init; }
    public int SucceededItemCount { get; init; }
    public int BlockedBySafetyCount { get; init; }
    public int FailedOrLockedCount { get; init; }
    public long ElapsedMs { get; init; }
    public List<CleanItemOutcome> Outcomes { get; init; } = [];
    public List<RemediationGuide> FollowUpGuides { get; init; } = [];
}

public sealed class CleanItemOutcome
{
    public string CandidateId { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Path { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty; // "Deleted" | "PartialLocked" | "BlockedSafety" | "NeedsManual" | "Error"
    public long BytesFreed { get; init; }
    public long FilesDeleted { get; init; }
    public string? Message { get; init; }
}
