using System.Diagnostics;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using CoreSweep.Core.Analysis;
using CoreSweep.Core.Models;
using CoreSweep.Core.Safety;

namespace CoreSweep.Core.Cleaning;

/// <summary>
/// Executes permanent Win32 long-path deletion or Recycle Bin moves with live progress,
/// 4-layer SafetyGuard re-validation, service lock handling, and automatic follow-up guides.
/// </summary>
public sealed class CleanupEngine
{
    private const int FindExInfoBasic = 1;
    private const uint FIND_FIRST_EX_LARGE_FETCH = 2;
    private static readonly IntPtr INVALID_HANDLE = new(-1);
    private const uint INVALID_FILE_ATTRIBUTES = 0xFFFFFFFF;
    private const uint FILE_ATTRIBUTE_DIRECTORY = 0x10;
    private const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x400;
    private const uint FILE_ATTRIBUTE_NORMAL = 0x80;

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
    private static extern IntPtr FindFirstFileExW(string lpFileName, int fInfoLevelId, out WIN32_FIND_DATAW lpFindFileData, int fSearchOp, IntPtr lpSearchFilter, uint dwAdditionalFlags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool FindNextFileW(IntPtr hFindFile, out WIN32_FIND_DATAW lpFindFileData);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FindClose(IntPtr hFindFile);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool DeleteFileW(string lpFileName);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool RemoveDirectoryW(string lpPathName);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetFileAttributesW(string lpFileName, uint dwFileAttributes);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFileAttributesW(string lpFileName);
    private readonly AuditLogService _auditLog;

    public CleanupEngine(AuditLogService? auditLog = null)
    {
        _auditLog = auditLog ?? new AuditLogService();
    }

    public CleanExecutionResult Execute(
        IReadOnlyList<CleanupCandidate> selectedCandidates,
        ExclusionConfig exclusions,
        bool permanentDelete,
        SystemProbe? probe = null,
        Action<CleanProgressEvent>? onProgress = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        probe ??= new SystemProbe();
        bool isElevated = CoreSweep.Core.Scanning.ScanService.IsProcessElevated();
        probe.RefreshSafety();

        string driveRoot = selectedCandidates.FirstOrDefault()?.Path is { Length: >= 2 } p
            ? p[..2] + "\\"
            : Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";

        long freeBefore = SafeGetDriveFreeBytes(driveRoot);
        var activeBrowserDirs = probe.Browsers
            .Where(b => b.IsInstalled && b.IsDefaultOrActive)
            .Select(b => b.LocalOrRoamingRoot)
            .ToList();

        var outcomes = new List<CleanItemOutcome>(selectedCandidates.Count);
        var followUpGuides = new List<RemediationGuide>();
        long totalDeletedBytes = 0;
        long totalDeletedFiles = 0;
        int succeeded = 0;
        int blockedSafety = 0;
        int failedOrLocked = 0;

        for (int i = 0; i < selectedCandidates.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var cand = selectedCandidates[i];

            onProgress?.Invoke(new CleanProgressEvent
            {
                CompletedItems = i,
                TotalItems = selectedCandidates.Count,
                CurrentTarget = cand.Title,
                BytesReclaimedSoFar = totalDeletedBytes,
                FilesRemovedSoFar = totalDeletedFiles
            });

            if (cand.IsProtected || cand.IsExcluded || !cand.CanDeleteDirectly ||
                cand.RequiresAdmin && !isElevated || !permanentDelete && !CanRecycle(cand))
            {
                blockedSafety++;
                outcomes.Add(new CleanItemOutcome
                {
                    CandidateId = cand.Id, Title = cand.Title, Path = cand.Path, Status = "BlockedSafety",
                    Message = !permanentDelete && !CanRecycle(cand)
                        ? "This target does not support recycling. No changes made."
                        : "This item is protected or needs administrator access."
                });
                continue;
            }

            if (cand.CleanActionType == "DismComponentCleanup")
            {
                var (ok, msg, freedEst) = RunDismComponentCleanup(isElevated, probe.WindowsUpdateRebootPending, cand.Bytes);
                if (ok)
                {
                    succeeded++;
                    totalDeletedBytes += freedEst;
                    outcomes.Add(new CleanItemOutcome { CandidateId = cand.Id, Title = cand.Title, Path = cand.Path, Status = "Deleted", BytesFreed = freedEst, FilesDeleted = cand.FileCount, Message = msg });
                }
                else
                {
                    failedOrLocked++;
                    outcomes.Add(new CleanItemOutcome { CandidateId = cand.Id, Title = cand.Title, Path = cand.Path, Status = "NeedsManual", Message = msg });
                    followUpGuides.Add(BuildDismManualGuide(cand.Path, cand.Bytes, msg));
                }
                continue;
            }

            if (cand.CleanActionType != null && cand.CleanActionType.StartsWith("CleanMsiOrphans:", StringComparison.Ordinal))
            {
                string vendor = cand.CleanActionType["CleanMsiOrphans:".Length..];
                var outcome = CleanVerifiedMsiOrphans(cand, vendor, exclusions, activeBrowserDirs, probe.WindowsUpdateRebootPending, isElevated);
                outcomes.Add(outcome);
                if (outcome.Status == "Deleted") succeeded++;
                else if (outcome.Status == "BlockedSafety") blockedSafety++;
                else failedOrLocked++;
                totalDeletedBytes += outcome.BytesFreed;
                totalDeletedFiles += outcome.FilesDeleted;
                continue;
            }

            if (cand.CleanActionType == "CleanPantherLogs")
            {
                var outcome = CleanPantherSafeLogs(cand, exclusions, activeBrowserDirs, probe.WindowsUpdateRebootPending, isElevated);
                outcomes.Add(outcome);
                if (outcome.Status == "Deleted") succeeded++;
                else if (outcome.Status == "BlockedSafety") blockedSafety++;
                else failedOrLocked++;
                totalDeletedBytes += outcome.BytesFreed;
                totalDeletedFiles += outcome.FilesDeleted;
                continue;
            }

            // Standard path deletion or ClearChildren
            bool childrenOnly = cand.CleanActionType == "ClearChildren";
            var validation = SafetyGuard.ValidateDeletionTarget(
                cand.Path,
                childrenOnly,
                exclusions,
                activeBrowserDirs,
                allowVerifiedInstallerFile: false,
                allowCoreSweepPantherCleanup: false,
                rebootPending: probe.WindowsUpdateRebootPending);

            if (validation.IsAllowed && Directory.Exists(cand.Path))
                validation = SafetyGuard.CheckContents(cand.Path, exclusions);
            if (!validation.IsAllowed)
            {
                blockedSafety++;
                outcomes.Add(new CleanItemOutcome
                {
                    CandidateId = cand.Id,
                    Title = cand.Title,
                    Path = cand.Path,
                    Status = "BlockedSafety",
                    Message = validation.BlockReason
                });
                continue;
            }

            // Pause Windows Update or TrustedInstaller briefly if clearing SoftwareDistribution or CBS logs
            var pausedServices = PauseBlockingServicesIfNeeded(cand.Path, isElevated);
            try
            {
                bool skipRecentTemp = cand.Path.EndsWith(@"\Temp", StringComparison.OrdinalIgnoreCase);
                if (!permanentDelete)
                {
                    var (recOk, recErr) = RecycleBin.Move(cand.Path);
                    if (recOk)
                    {
                        succeeded++;
                        totalDeletedBytes += cand.Bytes;
                        totalDeletedFiles += cand.FileCount;
                        outcomes.Add(new CleanItemOutcome
                        {
                            CandidateId = cand.Id,
                            Title = cand.Title,
                            Path = cand.Path,
                            Status = "Deleted",
                            BytesFreed = cand.Bytes,
                            FilesDeleted = cand.FileCount,
                            Message = "Moved to Recycle Bin"
                        });
                        continue;
                    }
                    // If Recycle Bin fails (e.g., long paths or Admin system path), do NOT silently force permanent delete!
                    failedOrLocked++;
                    outcomes.Add(new CleanItemOutcome
                    {
                        CandidateId = cand.Id,
                        Title = cand.Title,
                        Path = cand.Path,
                        Status = "Error",
                        Message = $"Recycle Bin failed ({recErr}). Switch to Permanent Delete for long/system paths."
                    });
                    continue;
                }

                var res = DeleteTargetPermanently(cand.Path, childrenOnly, skipRecentTemp ? 10 : 0);
                totalDeletedBytes += res.DeletedBytes;
                totalDeletedFiles += res.DeletedFiles;

                if (res.FailedItems == 0)
                {
                    succeeded++;
                    outcomes.Add(new CleanItemOutcome
                    {
                        CandidateId = cand.Id,
                        Title = cand.Title,
                        Path = cand.Path,
                        Status = "Deleted",
                        BytesFreed = res.DeletedBytes,
                        FilesDeleted = res.DeletedFiles
                    });
                }
                else if (res.DeletedFiles > 0)
                {
                    succeeded++;
                    outcomes.Add(new CleanItemOutcome
                    {
                        CandidateId = cand.Id,
                        Title = cand.Title,
                        Path = cand.Path,
                        Status = "PartialLocked",
                        BytesFreed = res.DeletedBytes,
                        FilesDeleted = res.DeletedFiles,
                        Message = $"{res.FailedItems} active/in-use items skipped safely (Win32 error {res.FirstErrorCode})."
                    });
                }
                else
                {
                    failedOrLocked++;
                    string msg = res.FirstErrorCode == 5
                        ? "Access denied (requires Administrator privileges or owned by TrustedInstaller)."
                        : $"File(s) locked by a running application (Win32 error {res.FirstErrorCode}).";
                    outcomes.Add(new CleanItemOutcome
                    {
                        CandidateId = cand.Id,
                        Title = cand.Title,
                        Path = cand.Path,
                        Status = "NeedsManual",
                        Message = msg
                    });
                    followUpGuides.Add(BuildLockFollowUpGuide(cand, res.FirstErrorCode, msg));
                }
            }
            finally
            {
                ResumePausedServices(pausedServices);
            }
        }

        long freeAfter = SafeGetDriveFreeBytes(driveRoot);
        long netReclaimed = Math.Max(0, freeAfter - freeBefore);

        onProgress?.Invoke(new CleanProgressEvent
        {
            CompletedItems = selectedCandidates.Count,
            TotalItems = selectedCandidates.Count,
            CurrentTarget = "Complete",
            BytesReclaimedSoFar = totalDeletedBytes,
            FilesRemovedSoFar = totalDeletedFiles
        });

        _auditLog.Append(new AuditLogEntry
        {
            DriveRoot = driveRoot,
            PermanentDelete = permanentDelete,
            NetReclaimedBytes = netReclaimed,
            DeletedFiles = totalDeletedFiles,
            SucceededItems = succeeded,
            BlockedItems = blockedSafety,
            LockedOrFailedItems = failedOrLocked,
            DeletedTitles = outcomes.Where(o => o.Status is "Deleted" or "PartialLocked").Select(o => o.Title).ToList()
        });

        return new CleanExecutionResult
        {
            PermanentDelete = permanentDelete,
            DriveFreeBeforeBytes = freeBefore,
            DriveFreeAfterBytes = freeAfter,
            ReportedDeletedBytes = totalDeletedBytes,
            DeletedFileCount = totalDeletedFiles,
            SucceededItemCount = succeeded,
            BlockedBySafetyCount = blockedSafety,
            FailedOrLockedCount = failedOrLocked,
            ElapsedMs = sw.ElapsedMilliseconds,
            Outcomes = outcomes,
            FollowUpGuides = followUpGuides
        };
    }

    private CleanItemOutcome CleanVerifiedMsiOrphans(
        CleanupCandidate cand,
        string vendor,
        ExclusionConfig exclusions,
        List<string> activeBrowserDirs,
        bool rebootPending,
        bool isElevated)
    {
        if (!isElevated)
        {
            return new CleanItemOutcome
            {
                CandidateId = cand.Id,
                Title = cand.Title,
                Path = cand.Path,
                Status = "NeedsManual",
                Message = "Administrator rights required to clean C:\\Windows\\Installer."
            };
        }

        var unref = SystemProbe.FindUnreferencedWindowsInstallerFiles()
            .Where(f => f.VendorTag.Equals(vendor, StringComparison.OrdinalIgnoreCase))
            .ToList();

        long freed = 0;
        long count = 0;
        int failed = 0;
        foreach (var f in unref)
        {
            var v = SafetyGuard.ValidateDeletionTarget(f.FullPath, false, exclusions, activeBrowserDirs, allowVerifiedInstallerFile: true, rebootPending: rebootPending);
            if (!v.IsAllowed) continue;

            var r = DeleteTargetPermanently(f.FullPath, false, 0);
            freed += r.DeletedBytes;
            count += r.DeletedFiles;
            if (r.FailedItems > 0) failed++;
        }

        return new CleanItemOutcome
        {
            CandidateId = cand.Id,
            Title = cand.Title,
            Path = cand.Path,
            Status = failed == 0 ? "Deleted" : (count > 0 ? "PartialLocked" : "Error"),
            BytesFreed = freed,
            FilesDeleted = count,
            Message = failed > 0 ? $"{failed} installer files locked" : null
        };
    }

    private CleanItemOutcome CleanPantherSafeLogs(
        CleanupCandidate cand,
        ExclusionConfig exclusions,
        List<string> activeBrowserDirs,
        bool rebootPending,
        bool isElevated)
    {
        if (!isElevated)
        {
            return new CleanItemOutcome { CandidateId = cand.Id, Title = cand.Title, Path = cand.Path, Status = "NeedsManual", Message = "Administrator rights required." };
        }

        string pantherRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Panther");
        string[] patterns = ["setupact.log", "setuperr.log", "MigLog.xml", "WinSetupMon.log", "diagerr.xml", "diagwrn.xml", "*APPRAISER*", "monitor", "Journals", "Rollback"];

        long freed = 0;
        long files = 0;
        int fails = 0;

        foreach (string pat in patterns)
        {
            try
            {
                foreach (string entry in Directory.EnumerateFileSystemEntries(pantherRoot, pat))
                {
                    var v = SafetyGuard.ValidateDeletionTarget(entry, false, exclusions, activeBrowserDirs, allowCoreSweepPantherCleanup: true, rebootPending: rebootPending);
                    if (!v.IsAllowed) continue;

                    var r = DeleteTargetPermanently(entry, false, 0);
                    freed += r.DeletedBytes;
                    files += r.DeletedFiles;
                    if (r.FailedItems > 0) fails++;
                }
            }
            catch { }
        }

        return new CleanItemOutcome
        {
            CandidateId = cand.Id,
            Title = cand.Title,
            Path = pantherRoot,
            Status = fails == 0 || files > 0 ? "Deleted" : "Error",
            BytesFreed = freed,
            FilesDeleted = files
        };
    }

    private static (bool Ok, string Message, long FreedEst) RunDismComponentCleanup(bool isElevated, bool rebootPending, long estimatedBytes)
    {
        if (!isElevated) return (false, "Administrator rights required for DISM Component Store cleanup.", 0);
        if (rebootPending) return (false, "Cannot run DISM cleanup while a Windows Update reboot is pending.", 0);

        try
        {
            var psi = new ProcessStartInfo("dism.exe", "/Online /Cleanup-Image /StartComponentCleanup")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p == null) return (false, "Failed to launch dism.exe", 0);
            string stdout = p.StandardOutput.ReadToEnd();
            p.WaitForExit(600_000);
            if (p.ExitCode == 0)
                return (true, "DISM StartComponentCleanup completed successfully.", estimatedBytes);

            return (false, $"DISM exited with code {p.ExitCode}.", 0);
        }
        catch (Exception ex)
        {
            return (false, ex.Message, 0);
        }
    }

    public static bool CanRecycle(CleanupCandidate candidate) =>
        candidate.CleanActionType == "DeletePath" && candidate.Path.Length < 245 &&
        !candidate.Path.EndsWith(@"\Temp", StringComparison.OrdinalIgnoreCase);

    public readonly record struct DeleteStat(long DeletedBytes, long DeletedFiles, long FailedItems, int FirstErrorCode);

    public static DeleteStat DeleteTargetPermanently(string path, bool childrenOnly, int skipNewerThanMinutes)
    {
        long deletedBytes = 0;
        long deletedFiles = 0;
        long failedItems = 0;
        int firstErr = 0;

        string longPath = ToLongPath(path);
        uint attrs = GetFileAttributesW(longPath);
        if (attrs == INVALID_FILE_ATTRIBUTES)
            return new(0, 0, 0, 0);

        if ((attrs & FILE_ATTRIBUTE_DIRECTORY) == 0)
        {
            long sz = 0;
            IntPtr h = FindFirstFileExW(longPath, FindExInfoBasic, out var fd, 0, IntPtr.Zero, 0);
            if (h != INVALID_HANDLE)
            {
                sz = (((long)fd.nFileSizeHigh) << 32) | fd.nFileSizeLow;
                FindClose(h);
            }
            SetFileAttributesW(longPath, FILE_ATTRIBUTE_NORMAL);
            if (DeleteFileW(longPath))
            {
                deletedBytes += sz;
                deletedFiles++;
            }
            else
            {
                failedItems++;
                firstErr = Marshal.GetLastWin32Error();
            }
            return new(deletedBytes, deletedFiles, failedItems, firstErr);
        }

        if ((attrs & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
        {
            if (!childrenOnly)
            {
                SetFileAttributesW(longPath, FILE_ATTRIBUTE_NORMAL);
                if (!RemoveDirectoryW(longPath))
                {
                    failedItems++;
                    firstErr = Marshal.GetLastWin32Error();
                }
            }
            return new(0, 0, failedItems, firstErr);
        }

        DateTime cutoffUtc = skipNewerThanMinutes > 0 ? DateTime.UtcNow.AddMinutes(-skipNewerThanMinutes) : DateTime.MaxValue;
        DeleteDirRecursive(path, 0, childrenOnly, cutoffUtc, ref deletedBytes, ref deletedFiles, ref failedItems, ref firstErr);
        return new(deletedBytes, deletedFiles, failedItems, firstErr);
    }

    private static void DeleteDirRecursive(
        string dirPath,
        int depth,
        bool keepRoot,
        DateTime cutoffUtc,
        ref long deletedBytes,
        ref long deletedFiles,
        ref long failedItems,
        ref int firstErr)
    {
        uint attrs = GetFileAttributesW(ToLongPath(dirPath));
        if (depth > 256 || attrs == INVALID_FILE_ATTRIBUTES || (attrs & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
        {
            failedItems++;
            if (firstErr == 0) firstErr = 5;
            return;
        }
        string longSearch = ToLongPath(dirPath.TrimEnd('\\') + @"\*");
        IntPtr h = FindFirstFileExW(longSearch, FindExInfoBasic, out var fd, 0, IntPtr.Zero, FIND_FIRST_EX_LARGE_FETCH);
        if (h == INVALID_HANDLE)
        {
            failedItems++;
            if (firstErr == 0) firstErr = Marshal.GetLastWin32Error();
            return;
        }

        var subDirs = new List<string>();
        var files = new List<(string Path, long Size)>();

        try
        {
            do
            {
                string name = fd.cFileName;
                if (name is "." or "..") continue;
                string child = dirPath.TrimEnd('\\') + "\\" + name;
                uint a = fd.dwFileAttributes;

                if ((a & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
                {
                    failedItems++;
                    if (firstErr == 0) firstErr = 5;
                }
                else if ((a & FILE_ATTRIBUTE_DIRECTORY) != 0)
                {
                    if (cutoffUtc == DateTime.MaxValue || FileTimeToUtc(fd.ftLastWriteTime) < cutoffUtc)
                    {
                        subDirs.Add(child);
                    }
                }
                else if (cutoffUtc == DateTime.MaxValue || FileTimeToUtc(fd.ftLastWriteTime) < cutoffUtc)
                {
                    long sz = (((long)fd.nFileSizeHigh) << 32) | fd.nFileSizeLow;
                    files.Add((child, sz));
                }
            } while (FindNextFileW(h, out fd));
        }
        finally
        {
            FindClose(h);
        }

        foreach (var f in files)
        {
            string lf = ToLongPath(f.Path);
            SetFileAttributesW(lf, FILE_ATTRIBUTE_NORMAL);
            if (DeleteFileW(lf))
            {
                deletedBytes += f.Size;
                deletedFiles++;
            }
            else
            {
                failedItems++;
                if (firstErr == 0) firstErr = Marshal.GetLastWin32Error();
            }
        }

        foreach (string sd in subDirs)
        {
            DeleteDirRecursive(sd, depth + 1, false, cutoffUtc, ref deletedBytes, ref deletedFiles, ref failedItems, ref firstErr);
        }

        if (!keepRoot)
        {
            string ld = ToLongPath(dirPath);
            SetFileAttributesW(ld, FILE_ATTRIBUTE_NORMAL);
            if (!RemoveDirectoryW(ld))
            {
                failedItems++;
                if (firstErr == 0) firstErr = Marshal.GetLastWin32Error();
            }
        }
    }

    private static List<string> PauseBlockingServicesIfNeeded(string path, bool isElevated)
    {
        var paused = new List<string>();
        if (!isElevated) return paused;

        string[] candidates = [];
        if (path.Contains("SoftwareDistribution", StringComparison.OrdinalIgnoreCase))
            candidates = ["wuauserv", "bits", "dosvc"];
        else if (path.Contains(@"Logs\CBS", StringComparison.OrdinalIgnoreCase))
            candidates = ["TrustedInstaller"];

        foreach (string svcName in candidates)
        {
            try
            {
                using var sc = new ServiceController(svcName);
                if (sc.Status == ServiceControllerStatus.Running && sc.CanStop)
                {
                    sc.Stop();
                    sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(10));
                    paused.Add(svcName);
                }
            }
            catch { }
        }
        return paused;
    }

    private static void ResumePausedServices(List<string> paused)
    {
        foreach (string svcName in paused)
        {
            if (svcName.Equals("TrustedInstaller", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                using var sc = new ServiceController(svcName);
                if (sc.Status == ServiceControllerStatus.Stopped) sc.Start();
            }
            catch { }
        }
    }

    private static RemediationGuide BuildDismManualGuide(string path, long bytes, string reason) => new()
    {
        Id = $"manual-dism-{Guid.NewGuid():N}",
        Title = "Manual Windows Component Cleanup (DISM)",
        WhyManual = reason,
        TargetPath = path,
        EstimatedBytes = bytes,
        Steps =
        [
            "Ensure any pending Windows Update restart has completed.",
            "Click 'Launch Disk Cleanup' below, choose C:, then click 'Clean up system files' and check 'Windows Update Cleanup'.",
            "Or run in an elevated terminal: dism /Online /Cleanup-Image /StartComponentCleanup"
        ],
        Actions =
        [
            new RemediationAction { Label = "Launch Disk Cleanup", ActionKind = "LaunchTool", Target = "cleanmgr.exe" },
            new RemediationAction { Label = "Open Storage Settings", ActionKind = "OpenUri", Target = "ms-settings:storagesense" }
        ]
    };

    private static RemediationGuide BuildLockFollowUpGuide(CleanupCandidate cand, int win32Err, string msg)
    {
        bool isAccess = win32Err == 5;
        return new RemediationGuide
        {
            Id = $"followup-{cand.Id}",
            Title = $"Could Not Remove {cand.Title}",
            WhyManual = msg,
            TargetPath = cand.Path,
            EstimatedBytes = cand.Bytes,
            Steps = isAccess
                ? [
                    "Run CoreSweep as Administrator if you have not already.",
                    "If owned by TrustedInstaller or System, use Windows Disk Cleanup ('Clean up system files') or Windows Storage Settings."
                  ]
                : [
                    "Close the application or background process holding a lock on this folder.",
                    "Re-scan or open the folder in File Explorer to inspect remaining locked files."
                  ],
            Actions =
            [
                new RemediationAction { Label = "Open Folder", ActionKind = "OpenFolder", Target = cand.Path },
                new RemediationAction { Label = isAccess ? "Launch Disk Cleanup" : "Open Task Manager", ActionKind = "LaunchTool", Target = isAccess ? "cleanmgr.exe" : "taskmgr.exe" }
            ]
        };
    }

    private static string ToLongPath(string p)
    {
        if (p.StartsWith(@"\\?\", StringComparison.Ordinal)) return p;
        if (p.StartsWith(@"\\", StringComparison.Ordinal)) return @"\\?\UNC\" + p[2..];
        return @"\\?\" + p;
    }

    private static long SafeGetDriveFreeBytes(string driveRoot)
    {
        try { return new DriveInfo(driveRoot[..1]).AvailableFreeSpace; } catch { return 0; }
    }

    private static DateTime FileTimeToUtc(System.Runtime.InteropServices.ComTypes.FILETIME ft)
    {
        long hft = (((long)ft.dwHighDateTime) << 32) | (uint)ft.dwLowDateTime;
        if (hft <= 0 || hft > 2650467743999999999L) return DateTime.MinValue;
        try { return DateTime.FromFileTimeUtc(hft); } catch { return DateTime.MinValue; }
    }
}
