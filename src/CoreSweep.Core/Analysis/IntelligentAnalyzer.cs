using System.Collections.Concurrent;
using System.Diagnostics;
using CoreSweep.Core.Models;
using CoreSweep.Core.Safety;
using CoreSweep.Core.Scanning;

namespace CoreSweep.Core.Analysis;

/// <summary>
/// High-concurrency, MFT-backed disk analyzer combining multi-core ScannedVolumeTree queries
/// with parallel live OS probes (Registry, native msi.dll, Steam/Epic, Browser RAM, DISM/VSS)
/// and real-time streaming progress telemetry.
/// </summary>
public sealed class IntelligentAnalyzer
{
    private const long MinCandidateBytes = 1024 * 1024; // 1 MB minimum noise floor

    private sealed record UninstalledAppSignature(
        string DisplayName,
        string[] InstalledKeywords,
        string[] RelativePaths,
        bool IsGameCache = false,
        string? ExtraReason = null);

    private static readonly UninstalledAppSignature[] KnownAppSignatures =
    [
        new("Adobe Acrobat Leftover Cache", ["Adobe Acrobat"], [@"Local\Adobe\Acrobat"], ExtraReason: "Adobe Acrobat is not installed"),
        new("Android Studio Cache & Index", ["Android Studio"], [@"Local\Google\AndroidStudio*"], ExtraReason: "Android Studio is not installed"),
        new("Trae / Trae CN IDE Leftovers", ["Trae"], [@"User\.trae", @"User\.trae-cn", @"Local\Programs\Trae", @"Local\Programs\Trae CN"]),
        new("Kiro IDE Leftovers", ["Kiro"], [@"Roaming\Kiro", @"User\.kiro"]),
        new("Cursor IDE Leftovers", ["Cursor"], [@"Roaming\Cursor", @"User\.cursor"]),
        new("Qoder IDE Leftovers", ["Qoder"], [@"User\.qoderwork", @"User\.qoder"]),
        new("Yuzu Emulator Data", ["yuzu"], [@"Roaming\yuzu"], IsGameCache: true),
        new("PowerToys Leftover Updater", ["PowerToys"], [@"Local\Microsoft\PowerToys"]),
        new("UrbanVPN Leftovers", ["UrbanVPN", "Urban Cyber"], [@"Roaming\Urban Cyber Security"]),
        new("Playtorrio Leftovers", ["playtorrio"], [@"Roaming\com.example\playtorrio"]),
        new("Nuvio App Cache", ["Nuvio"], [@"Local\Nuvio"]),
        new("ComicRack Leftovers", ["ComicRack"], [@"Local\cYo"]),
        new("BlueStacks Updater Leftover", ["BlueStacks"], [@"Local\bluestacks-services-updater"]),
        new("EA AntiCheat & Origin Leftovers", ["EA app", "Origin"], [@"Roaming\EA", @"Local\Origin", @"Local\FIFA Editor Tool", @"ProgramFiles\EA"], IsGameCache: true),
        new("EasyAntiCheat Leftovers", ["EasyAntiCheat", "Fortnite", "Apex", "Rust", "Elden Ring"], [@"Roaming\EasyAntiCheat", @"ProgramFilesX86\EasyAntiCheat", @"ProgramFilesX86\EasyAntiCheat_EOS"], IsGameCache: true),
        new("Alan Wake 2 Local Cache", ["Alan Wake 2"], [@"Local\Remedy\AlanWake2"], IsGameCache: true),
        new("Cyberpunk / REDengine Crash Queue", ["Cyberpunk"], [@"Local\REDEngine"], IsGameCache: true),
        new("VALORANT Local Logs/Cache", ["VALORANT"], [@"Local\VALORANT"], IsGameCache: true),
        new("HITMAN 3 Local Cache", ["HITMAN"], [@"Local\IO Interactive\HITMAN3"], IsGameCache: true),
        new("Wondershare Filmora Installer", ["Filmora", "Wondershare"], [@"PublicDocs\Wondershare"])
    ];

    public AnalysisReport Analyze(
        ScannedVolumeTree tree,
        ExclusionConfig exclusions,
        bool isElevated,
        SystemProbe? existingProbe = null) =>
        AnalyzeStreaming(tree, exclusions, isElevated, existingProbe, onProgress: null, runBlockingSlowProbes: false, dismAnalysisPending: false);

    public AnalysisReport AnalyzeStreaming(
        ScannedVolumeTree tree,
        ExclusionConfig exclusions,
        bool isElevated,
        SystemProbe? existingProbe = null,
        Action<AnalysisProgressEvent>? onProgress = null,
        bool runBlockingSlowProbes = false,
        bool dismAnalysisPending = false,
        bool? runFastProbe = null, bool includeSystemAudit = false)
    {
        var sw = Stopwatch.StartNew();
        string analysisId = Guid.NewGuid().ToString("N")[..8];

        var probe = existingProbe ?? new SystemProbe();
        string winRoot = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\');
        string sysDrive = (Path.GetPathRoot(winRoot) ?? @"C:\").TrimEnd('\\');
        string userRoot = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\');
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData).TrimEnd('\\');
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData).TrimEnd('\\');
        string localLow = Path.Combine(userRoot, "AppData", "LocalLow");
        string progData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData).TrimEnd('\\');
        string progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles).TrimEnd('\\');
        string progFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86).TrimEnd('\\');
        string publicDocs = Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments).TrimEnd('\\');

        bool scanningSystemDrive = tree.RootPath.TrimEnd('\\').Equals(sysDrive, StringComparison.OrdinalIgnoreCase);

        bool audit = scanningSystemDrive && (includeSystemAudit || runBlockingSlowProbes);
        var stageStates = new ConcurrentDictionary<string, AnalysisStageStatus>(StringComparer.Ordinal);
        string[] stageOrder = audit ? ["registry", "msi", "windows", "dev", "servicing"]
            : scanningSystemDrive ? ["windows", "dev"] : ["dev"];
        void SetStage(string id, string label, string status, string detail, long stageMs = 0)
        {
            stageStates[id] = new AnalysisStageStatus
            {
                Id = id,
                Label = label,
                Status = status,
                Detail = detail,
                ElapsedMs = stageMs
            };
        }

        SetStage("registry", "OS Registry, Games & Browsers", "running", "Querying uninstall hives, Steam/Epic, and RAM browser state");
        SetStage("msi", "Native MSI Orphan Audit", scanningSystemDrive ? "pending" : "done", scanningSystemDrive ? "Queued for msi.dll P/Invoke" : "Skipped on non-OS volume");
        SetStage("windows", "System and application caches", scanningSystemDrive ? "pending" : "done", scanningSystemDrive ? "Queued for RAM tree inspection" : "Skipped on non-OS volume");
        SetStage("dev", "Projects and downloads", "pending", "Waiting to inspect project folders");
        SetStage("servicing", "Shadow Copies & Component Store", scanningSystemDrive ? "pending" : "done", scanningSystemDrive ? "Queued for VSS/DISM check" : "Skipped on non-OS volume");

        var stateLock = new object();
        var candidates = new List<CleanupCandidate>(128);
        var manualGuides = new List<RemediationGuide>(16);
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long foundBytesSoFar = 0;
        int foundCountSoFar = 0;
        List<string> activeBrowserDirs = [];

        void EmitProgress(string phase, string detail, bool isComplete = false)
        {
            if (onProgress == null) return;
            var snapshotStages = stageOrder
                .Select(id => stageStates.TryGetValue(id, out var st) ? st : new AnalysisStageStatus { Id = id })
                .ToList();
            int doneCount = snapshotStages.Count(s => s.Status == "done");
            int pct = isComplete ? 100 : Math.Clamp((int)Math.Round(doneCount * 100.0 / snapshotStages.Count), 5, 96);

            onProgress(new AnalysisProgressEvent
            {
                AnalysisId = analysisId,
                Phase = phase,
                ActiveDetail = detail,
                CompletedStages = doneCount,
                TotalStages = snapshotStages.Count,
                PercentComplete = pct,
                CandidatesFound = Volatile.Read(ref foundCountSoFar),
                ReclaimableBytesSoFar = Volatile.Read(ref foundBytesSoFar),
                ElapsedMs = sw.ElapsedMilliseconds,
                DismPending = dismAnalysisPending,
                IsComplete = isComplete,
                Stages = snapshotStages
            });
        }

        void AddCandidate(CleanupCandidate c, bool allowVerifiedInstaller = false, bool allowPanther = false)
        {
            string normPath = c.Path.TrimEnd('\\');
            var safety = SafetyGuard.ValidateDeletionTarget(
                normPath,
                c.CleanActionType == "ClearChildren",
                exclusions,
                activeBrowserDirs,
                allowVerifiedInstaller,
                allowPanther,
                probe.WindowsUpdateRebootPending);

            bool excludedByRule = SafetyGuard.IsExcludedByUserRules(normPath, exclusions);
            c.IsExcluded = excludedByRule;
            c.IsProtected = !safety.IsAllowed && !excludedByRule;
            c.ProtectionReason = safety.BlockReason;

            lock (stateLock)
            {
                if (!seenPaths.Add($"{c.CleanActionType}:{normPath}")) return;
                candidates.Add(c);
            }

            if (!c.IsExcluded && !c.IsProtected && c.CanDeleteDirectly)
            {
                Interlocked.Add(ref foundBytesSoFar, c.Bytes);
            }
            Interlocked.Increment(ref foundCountSoFar);
        }

        void AddGuide(RemediationGuide g)
        {
            lock (stateLock)
            {
                manualGuides.Add(g);
            }
        }

        void CheckStaticFolder(
            string folderPath,
            string id,
            string title,
            CleanupCategory category,
            CleanupTier tier,
            bool requiresAdmin,
            string reason,
            string actionType)
        {
            var st = tree.GetNodeStats(folderPath);
            if (!st.Found || st.AllocatedBytes < MinCandidateBytes) return;
            AddCandidate(new CleanupCandidate
            {
                Id = id,
                Title = title,
                Path = folderPath,
                Category = category.ToString(),
                Tier = tier.ToString(),
                Bytes = st.AllocatedBytes,
                FileCount = st.FileCount,
                LastModifiedUnixMs = st.LastModifiedUnixMs,
                IsDirectory = true,
                DefaultSelected = tier == CleanupTier.SafeRecommended,
                RequiresAdmin = requiresAdmin,
                CanDeleteDirectly = !requiresAdmin || isElevated,
                DetectionReason = reason,
                EvidenceTags = [category.ToString()],
                CleanActionType = actionType
            });
        }

        EmitProgress("Checking cleanup options", audit ? "Checking Windows and installed applications" : "Reading the scan in memory");

        // Stage 1: Fast Parallel OS Probes (zero disk walks)
        long t0 = sw.ElapsedMilliseconds;
        bool shouldRunFast = audit && (runFastProbe ?? (existingProbe == null));
        if (shouldRunFast)
            probe.ProbeAllFast(tree);
        else if (scanningSystemDrive) probe.RefreshRebootStatus();

        activeBrowserDirs = probe.Browsers
            .Where(b => b.IsInstalled && b.IsDefaultOrActive)
            .Select(b => b.LocalOrRoamingRoot)
            .ToList();

        SetStage(
            "registry",
            "OS Registry, Games & Browsers",
            "done",
            $"{probe.InstalledApps.Count} apps · {probe.Browsers.Count(b => b.IsDefaultOrActive)} active browsers",
            sw.ElapsedMilliseconds - t0);

        if (scanningSystemDrive)
        {
            SetStage("msi", "Native MSI Orphan Audit", "running", "Querying msi.dll package tables");
            SetStage("windows", "System and application caches", "running", "Inspecting OS staging, GPU shaders & IDEs in RAM");
            SetStage("servicing", "Shadow Copies & Component Store", "running", dismAnalysisPending ? "Checking VSS (DISM streaming in background)" : "Evaluating VSS & WinSxS telemetry");
        }
        SetStage("dev", "Projects and downloads", "running", "Scanning project trees across all CPU cores");
        EmitProgress("Checking cleanup options", "Matching known caches and project manifests");

        // Stage 2-5 execute in parallel across all cores!
        Parallel.Invoke(
            // Worker A: Native msi.dll Orphan Audit
            () =>
            {
                if (!audit) return;
                if (!isElevated)
                {
                    SetStage("msi", "Installer audit", "done", "Requires administrator access");
                    return;
                }
                long s0 = sw.ElapsedMilliseconds;
                var unrefInstallers = SystemProbe.FindUnreferencedWindowsInstallerFiles(tree);
                int groups = 0;
                foreach (var grp in unrefInstallers.GroupBy(x => x.VendorTag))
                {
                    long grpBytes = grp.Sum(x => x.Bytes);
                    if (grpBytes < MinCandidateBytes) continue;
                    groups++;
                    string sample = string.Join(", ", grp.Take(3).Select(x => Path.GetFileName(x.FullPath)));
                    AddCandidate(new CleanupCandidate
                    {
                        Id = $"msi-{grp.Key.ToLowerInvariant().Replace(' ', '-')}",
                        Title = $"Orphaned {grp.Key} Installer Cache ({grp.Count()} files)",
                        Path = $@"{winRoot}\Installer",
                        Category = nameof(CleanupCategory.WindowsInstallerOrphans),
                        Tier = nameof(CleanupTier.ReviewOptional),
                        Bytes = grpBytes,
                        FileCount = grp.Count(),
                        LastModifiedUnixMs = new DateTimeOffset(grp.Max(x => x.LastModifiedUtc), TimeSpan.Zero).ToUnixTimeMilliseconds(),
                        IsDirectory = false,
                        DefaultSelected = false,
                        RequiresAdmin = true,
                        CanDeleteDirectly = isElevated,
                        DetectionReason = $"Verified unreferenced by Windows Installer (msi.dll Products & Patches). Examples: {sample}",
                        EvidenceTags = ["MSI Native Verified", grp.Key, "Orphaned Patches"],
                        CleanActionType = $"CleanMsiOrphans:{grp.Key}"
                    }, allowVerifiedInstaller: true);
                }
                SetStage("msi", "Native MSI Orphan Audit", "done", $"{groups} orphan vendor groups ({unrefInstallers.Count} files)", sw.ElapsedMilliseconds - s0);
                EmitProgress("Running Parallel Analyzers", "Native MSI orphan audit complete");
            },

            // Worker B: Windows Caches, Uninstalled Apps, Browsers, VS Code, npm
            () =>
            {
                if (!scanningSystemDrive) return;
                long s0 = sw.ElapsedMilliseconds;

                void CheckWinPath(string id, string title, string path, string category, CleanupTier tier, string reason, string actionType, bool isUpdateStaging = false, bool allowPanther = false)
                {
                    var st = tree.GetNodeStats(path);
                    if (!st.Found || st.AllocatedBytes < MinCandidateBytes) return;

                    bool blockedByReboot = isUpdateStaging && probe.WindowsUpdateRebootPending;
                    RemediationGuide? guide = blockedByReboot ? new RemediationGuide
                    {
                        Id = $"guide-{id}",
                        Title = $"Pending Windows Update Reboot Blocks {title}",
                        WhyManual = "Windows has active RebootRequired/RebootPending flags. Cleaning update staging before restarting can break the pending update.",
                        TargetPath = path,
                        EstimatedBytes = st.AllocatedBytes,
                        Steps =
                        [
                            "Restart Windows to finish installing the pending update.",
                            "Re-run CoreSweep scan after reboot — this cache will become safe for 1-click cleanup."
                        ],
                        Actions =
                        [
                            new RemediationAction { Label = "Open Windows Update", ActionKind = "OpenUri", Target = "ms-settings:windowsupdate" }
                        ]
                    } : null;

                    if (guide != null) AddGuide(guide);

                    AddCandidate(new CleanupCandidate
                    {
                        Id = id,
                        Title = title,
                        Path = path,
                        Category = category,
                        Tier = blockedByReboot ? nameof(CleanupTier.ManualGuidedOnly) : tier.ToString(),
                        Bytes = st.AllocatedBytes,
                        FileCount = st.FileCount,
                        LastModifiedUnixMs = st.LastModifiedUnixMs,
                        IsDirectory = true,
                        DefaultSelected = !blockedByReboot && tier == CleanupTier.SafeRecommended,
                        RequiresAdmin = true,
                        CanDeleteDirectly = isElevated && !blockedByReboot,
                        DetectionReason = blockedByReboot ? "Deferred: Windows Update RebootPending is active." : reason,
                        EvidenceTags = blockedByReboot ? ["RebootPending Guard", "Protected"] : ["Windows System Cache"],
                        CleanActionType = actionType,
                        Remediation = guide
                    }, allowPanther: allowPanther);
                }

                CheckWinPath("wu-download", "Windows Update Download Cache", $@"{winRoot}\SoftwareDistribution\Download",
                    nameof(CleanupCategory.WindowsUpdateAndLogs), CleanupTier.ReviewOptional,
                    "Downloaded update packages in SoftwareDistribution\\Download (no reboot pending).", "ClearChildren", isUpdateStaging: true);
                CheckWinPath("winre-agent", "Windows Update Recovery Staging ($WinREAgent)", $@"{sysDrive}\$WinREAgent",
                    nameof(CleanupCategory.WindowsUpdateAndLogs), CleanupTier.ReviewOptional,
                    "Leftover Windows Update staging folder ($WinREAgent) with no pending update reboot.", "DeletePath", isUpdateStaging: true);
                CheckWinPath("win-old", "Previous Windows Installation (Windows.old)", $@"{sysDrive}\Windows.old",
                    nameof(CleanupCategory.WindowsUpdateAndLogs), CleanupTier.ReviewOptional,
                    "Previous Windows upgrade backup folder (removes rollback option to older OS version).", "DeletePath");
                CheckWinPath("win-cbs-logs", "Windows CBS Servicing Logs", $@"{winRoot}\Logs\CBS",
                    nameof(CleanupCategory.TempAndCrashDumps), CleanupTier.SafeRecommended,
                    "Accumulated Component-Based Servicing diagnostic logs.", "ClearChildren");
                CheckWinPath("win-panther", "Windows Setup & Upgrade Logs (Panther)", $@"{winRoot}\Panther",
                    nameof(CleanupCategory.TempAndCrashDumps), CleanupTier.SafeRecommended,
                    "Setup logs (setupact.log, MigLog.xml, Rollback logs) left behind after OS setup/updates.", "CleanPantherLogs", allowPanther: true);
                CheckWinPath("win-minidumps", "Kernel Crash Minidumps", $@"{winRoot}\Minidumps",
                    nameof(CleanupCategory.TempAndCrashDumps), CleanupTier.SafeRecommended,
                    "Old BSOD crash minidump snapshots.", "ClearChildren");
                CheckWinPath("win-wer", "Windows Error Reporting Queue", $@"{progData}\Microsoft\Windows\WER",
                    nameof(CleanupCategory.TempAndCrashDumps), CleanupTier.SafeRecommended,
                    "Queued Windows crash/error diagnostic archives.", "ClearChildren");
                CheckWinPath("win-temp", "Windows System Temp", $@"{winRoot}\Temp",
                    nameof(CleanupCategory.TempAndCrashDumps), CleanupTier.SafeRecommended,
                    "System-wide temporary files.", "ClearChildren");

                CheckStaticFolder($@"{progData}\NVIDIA Corporation\NVIDIA App\UpdateFramework\ota-artifacts",
                    "nvidia-ota", "NVIDIA App OTA Driver & Update Artifacts", CleanupCategory.DriverAndGpuCaches,
                    CleanupTier.SafeRecommended, true, "Stale NVIDIA App / Game Ready Driver OTA installation packages.", "DeletePath");
                CheckStaticFolder($@"{progData}\NVIDIA Corporation\Downloader",
                    "nvidia-dl", "NVIDIA Downloader Cache", CleanupCategory.DriverAndGpuCaches,
                    CleanupTier.SafeRecommended, true, "Legacy NVIDIA driver downloader cache.", "DeletePath");

                // NVIDIA Streamline per-game check straight from RAM tree
                if (audit)
                {
                    foreach (var gameSub in tree.GetLightweightChildren($@"{progData}\NVIDIA\Streamline"))
                    {
                        if (!gameSub.IsDirectory || gameSub.AllocatedBytes < MinCandidateBytes) continue;
                        if (probe.IsGameInstalled(gameSub.Name)) continue;

                        AddCandidate(new CleanupCandidate
                        {
                            Id = $"nv-sl-{gameSub.Name.ToLowerInvariant()}",
                            Title = $"NVIDIA Streamline Cache for Uninstalled Game ({gameSub.Name})",
                            Path = gameSub.FullPath,
                            Category = nameof(CleanupCategory.DriverAndGpuCaches),
                            Tier = nameof(CleanupTier.ReviewOptional),
                            Bytes = gameSub.AllocatedBytes,
                            FileCount = gameSub.FileCount,
                            LastModifiedUnixMs = gameSub.LastModifiedUtcTicks > 0 ? new DateTimeOffset(gameSub.LastModifiedUtcTicks, TimeSpan.Zero).ToUnixTimeMilliseconds() : 0,
                            IsDirectory = true,
                            DefaultSelected = false,
                            RequiresAdmin = true,
                            CanDeleteDirectly = isElevated,
                            DetectionReason = $"'{gameSub.Name}' was not found in Steam, Epic, XboxGames, or installed programs.",
                            EvidenceTags = ["Game Cross-Checked", "NVIDIA Streamline"],
                            CleanActionType = "DeletePath"
                        });
                    }
                }

                // Uninstalled App Leftovers (resolved via RAM tree lookups)
                void EmitUninstalledCandidate(UninstalledAppSignature sig, string fullPath)
                {
                    var st = tree.GetNodeStats(fullPath);
                    if (!st.Found || st.AllocatedBytes < MinCandidateBytes) return;
                    bool needsAdmin = fullPath.StartsWith(progFiles, StringComparison.OrdinalIgnoreCase)
                                   || fullPath.StartsWith(progFilesX86, StringComparison.OrdinalIgnoreCase)
                                   || fullPath.StartsWith(progData, StringComparison.OrdinalIgnoreCase);

                    AddCandidate(new CleanupCandidate
                    {
                        Id = $"uninst-{(uint)fullPath.GetHashCode(StringComparison.OrdinalIgnoreCase):x}",
                        Title = $"{sig.DisplayName} ({Path.GetFileName(fullPath)})",
                        Path = fullPath,
                        Category = nameof(CleanupCategory.UninstalledAppLeftovers),
                        Tier = nameof(CleanupTier.ReviewOptional),
                        Bytes = st.AllocatedBytes,
                        FileCount = st.FileCount,
                        LastModifiedUnixMs = st.LastModifiedUnixMs,
                        IsDirectory = true,
                        DefaultSelected = false,
                        RequiresAdmin = needsAdmin,
                        CanDeleteDirectly = !needsAdmin || isElevated,
                        DetectionReason = sig.ExtraReason ?? "Verified not present in Windows Uninstall registry or Store packages.",
                        EvidenceTags = ["Registry Cross-Checked", "Uninstalled Leftover"],
                        CleanActionType = "DeletePath"
                    });
                }

                if (audit)
                {
                    foreach (var sig in KnownAppSignatures)
                    {
                        bool installed = sig.IsGameCache
                            ? sig.InstalledKeywords.Any(k => probe.IsAppInstalled(k) || probe.IsGameInstalled(k))
                            : sig.InstalledKeywords.Any(probe.IsAppInstalled);
                        if (installed) continue;

                        foreach (string relPat in sig.RelativePaths)
                        {
                            string resolved = ResolveSpecialToken(relPat, userRoot, local, roaming, progFiles, progFilesX86, publicDocs);
                            if (resolved.Contains('*'))
                            {
                                string? parent = Path.GetDirectoryName(resolved);
                                string prefix = Path.GetFileName(resolved).TrimEnd('*');
                                if (!string.IsNullOrEmpty(parent))
                                {
                                    foreach (var kid in tree.GetLightweightChildren(parent))
                                    {
                                        if (kid.IsDirectory && kid.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                                            EmitUninstalledCandidate(sig, kid.FullPath);
                                    }
                                }
                            }
                            else
                            {
                                EmitUninstalledCandidate(sig, resolved);
                            }
                        }
                    }
                }

                // Browsers: inactive profiles vs active browser IndexedDB origin guides
                foreach (var b in probe.Browsers)
                {
                    if (!b.IsDefaultOrActive)
                    {
                        var st = tree.GetNodeStats(b.LocalOrRoamingRoot);
                        if (st.Found && st.AllocatedBytes >= 5 * 1024 * 1024)
                        {
                            AddCandidate(new CleanupCandidate
                            {
                                Id = $"browser-unused-{b.BrowserName.ToLowerInvariant().Replace(' ', '-')}",
                                Title = $"{b.BrowserName} Unused Profile & Cache",
                                Path = b.LocalOrRoamingRoot,
                                Category = nameof(CleanupCategory.UnusedBrowsers),
                                Tier = nameof(CleanupTier.ReviewOptional),
                                Bytes = st.AllocatedBytes,
                                FileCount = st.FileCount,
                                LastModifiedUnixMs = st.LastModifiedUnixMs,
                                IsDirectory = true,
                                DefaultSelected = false,
                                RequiresAdmin = false,
                                CanDeleteDirectly = true,
                                DetectionReason = b.IsInstalled
                                    ? $"{b.BrowserName} is installed but shows no active bookmarks or recent history."
                                    : $"{b.BrowserName} is not installed on this system.",
                                EvidenceTags = ["Browser Probe", b.IsInstalled ? "Inactive Profile" : "Uninstalled Browser"],
                                CleanActionType = "DeletePath"
                            });
                        }
                    }
                    else if (b.LargeIndexedDbOrigins.Count > 0)
                    {
                        foreach (var (origin, originBytes) in b.LargeIndexedDbOrigins.Take(3))
                        {
                            string siteSettingsUri = b.BrowserName.Contains("Opera", StringComparison.OrdinalIgnoreCase)
                                ? "opera://settings/siteData"
                                : "chrome://settings/content/all";
                            AddGuide(new RemediationGuide
                            {
                                Id = $"browser-idb-{b.BrowserName}-{origin}",
                                Title = $"Large Site Cache in Active {b.BrowserName}: {origin}",
                                WhyManual = $"{b.BrowserName} is actively protected so logins and bookmarks stay intact. This single website's IndexedDB cache uses {FormatBytes(originBytes)}.",
                                TargetPath = Path.Combine(b.ProfilePath, "IndexedDB", origin),
                                EstimatedBytes = originBytes,
                                Steps =
                                [
                                    $"Open {b.BrowserName} and navigate to {siteSettingsUri}.",
                                    $"Search for '{ExtractHostHint(origin)}' in site storage.",
                                    "Click the trash icon next to that site to clear only its offline blob cache without affecting your logins or other tabs."
                                ],
                                Actions =
                                [
                                    new RemediationAction { Label = "Copy Browser Settings URL", ActionKind = "CopyCommand", Target = siteSettingsUri },
                                    new RemediationAction { Label = "Open IndexedDB Folder", ActionKind = "OpenFolder", Target = Path.Combine(b.ProfilePath, "IndexedDB") }
                                ]
                            });
                        }
                    }
                }

                InspectVsCodeExtensions(tree, userRoot, AddCandidate);
                InspectBrokenNpmGlobals(tree, roaming, AddCandidate);

                CheckStaticFolder($@"{local}\NVIDIA\DXCache", "dx-nv-cache", "NVIDIA DirectX Shader Cache",
                    CleanupCategory.DriverAndGpuCaches, CleanupTier.RegenerableDevAndCache, false,
                    "Compiled GPU shader cache; games regenerate shaders automatically as needed.", "ClearChildren");
                CheckStaticFolder($@"{local}\D3DSCache", "d3d-cache", "Direct3D Shader Cache",
                    CleanupCategory.DriverAndGpuCaches, CleanupTier.RegenerableDevAndCache, false,
                    "Windows Direct3D shader cache; regenerates on demand.", "ClearChildren");
                CheckStaticFolder($@"{localLow}\Intel\ShaderCache", "intel-shader", "Intel GPU Shader Cache",
                    CleanupCategory.DriverAndGpuCaches, CleanupTier.RegenerableDevAndCache, false,
                    "Intel graphics shader cache; regenerates on demand.", "ClearChildren");
                CheckStaticFolder($@"{local}\Temp", "user-temp", "User Temporary Files",
                    CleanupCategory.TempAndCrashDumps, CleanupTier.SafeRecommended, false,
                    "Temporary user files (files locked or modified in the last 10 minutes are automatically skipped).", "ClearChildren");
                CheckStaticFolder($@"{local}\Steam\htmlcache", "steam-html", "Steam Browser Cache",
                    CleanupCategory.PackageAndIdeCaches, CleanupTier.RegenerableDevAndCache, false,
                    "Steam embedded Chromium web cache (keeps all installed games & saves).", "DeletePath");
                CheckStaticFolder($@"{progFilesX86}\Steam\package", "steam-pkg", "Steam Client Update Package Cache",
                    CleanupCategory.PackageAndIdeCaches, CleanupTier.RegenerableDevAndCache, true,
                    "Cached Steam client update archives.", "DeletePath");
                CheckStaticFolder($@"{userRoot}\.nuget\packages", "nuget-pkgs", "NuGet Global Package Cache",
                    CleanupCategory.PackageAndIdeCaches, CleanupTier.RegenerableDevAndCache, false,
                    "Cached .NET NuGet packages; automatically restored by 'dotnet restore'.", "DeletePath");
                CheckStaticFolder($@"{local}\NuGet\v3-cache", "nuget-v3", "NuGet v3 HTTP Cache",
                    CleanupCategory.PackageAndIdeCaches, CleanupTier.RegenerableDevAndCache, false,
                    "NuGet feed metadata cache.", "DeletePath");
                CheckStaticFolder($@"{userRoot}\.gradle\wrapper\dists", "gradle-dists", "Gradle Wrapper Distributions",
                    CleanupCategory.PackageAndIdeCaches, CleanupTier.RegenerableDevAndCache, false,
                    "Downloaded Gradle SDK distributions; re-downloaded when Gradle runs.", "DeletePath");
                CheckStaticFolder($@"{local}\npm-cache", "npm-cache-local", "npm Local Cache",
                    CleanupCategory.PackageAndIdeCaches, CleanupTier.RegenerableDevAndCache, false,
                    "npm package download cache.", "DeletePath");
                CheckStaticFolder($@"{userRoot}\npm-cache", "npm-cache-legacy", "Legacy Home npm-cache",
                    CleanupCategory.PackageAndIdeCaches, CleanupTier.SafeRecommended, false,
                    "Legacy npm-cache folder inside user profile.", "DeletePath");
                CheckStaticFolder($@"{local}\pip\cache", "pip-cache", "Python pip Wheel Cache",
                    CleanupCategory.PackageAndIdeCaches, CleanupTier.RegenerableDevAndCache, false,
                    "Cached Python wheel downloads.", "DeletePath");
                CheckStaticFolder($@"{local}\electron\Cache", "electron-cache", "Electron Binary Cache",
                    CleanupCategory.PackageAndIdeCaches, CleanupTier.RegenerableDevAndCache, false,
                    "Cached Electron prebuilt runtime zips.", "DeletePath");
                CheckStaticFolder($@"{roaming}\Code\Cache", "vsc-cache", "VS Code Cache",
                    CleanupCategory.PackageAndIdeCaches, CleanupTier.SafeRecommended, false,
                    "VS Code Chromium cache (settings, extensions, and workspaces remain intact).", "DeletePath");
                CheckStaticFolder($@"{roaming}\Code\CachedData", "vsc-cacheddata", "VS Code V8 CachedData",
                    CleanupCategory.PackageAndIdeCaches, CleanupTier.SafeRecommended, false,
                    "Compiled V8 bytecode cache for older VS Code releases.", "DeletePath");
                CheckStaticFolder($@"{roaming}\Code\Crashpad", "vsc-crashpad", "VS Code Crash Reports",
                    CleanupCategory.TempAndCrashDumps, CleanupTier.SafeRecommended, false,
                    "VS Code Crashpad dump reports.", "DeletePath");
                CheckStaticFolder($@"{roaming}\Code\CachedExtensionVSIXs", "vsc-vsix", "VS Code Cached VSIX Installers",
                    CleanupCategory.PackageAndIdeCaches, CleanupTier.SafeRecommended, false,
                    "Already-installed VSIX extension installer copies.", "DeletePath");
                CheckStaticFolder($@"{local}\Spotify\Update", "spotify-upd", "Spotify Stale Update Installer",
                    CleanupCategory.InstallersAndArchives, CleanupTier.SafeRecommended, false,
                    "Downloaded Spotify update installer.", "DeletePath");
                CheckStaticFolder($@"{local}\Discord\packages", "discord-pkg", "Discord Update Packages",
                    CleanupCategory.InstallersAndArchives, CleanupTier.SafeRecommended, false,
                    "Cached Discord .nupkg update packages.", "DeletePath");

                SetStage("windows", "System and application caches", "done", "Inspected Windows staging, GPU shaders & IDE caches", sw.ElapsedMilliseconds - s0);
                EmitProgress("Running Parallel Analyzers", "OS caches, drivers & IDE check complete");
            },

            // Worker C: Multi-Core MFT Tree Dev Artifact Scan + Downloads Installers
            () =>
            {
                long s0 = sw.ElapsedMilliseconds;
                InspectProjectBuildArtifacts(tree, AddCandidate);
                InspectDownloadsInstallers(tree, probe, userRoot, AddCandidate);
                SetStage("dev", "Projects and downloads", "done", $"Scanned {tree.NodeCount:N0} entries in memory", sw.ElapsedMilliseconds - s0);
                EmitProgress("Running Parallel Analyzers", "Dev artifacts & Downloads installer scan complete");
            },

            // Worker D: VSS Shadow Copies & DISM Component Store telemetry
            () =>
            {
                if (!scanningSystemDrive) return;
                long s0 = sw.ElapsedMilliseconds;

                if (audit && isElevated && runBlockingSlowProbes)
                {
                    Parallel.Invoke(
                        () => probe.DismInfo = SystemProbe.ProbeDism(),
                        () => probe.VssInfo = SystemProbe.ProbeVss()
                    );
                }

                if (probe.DismInfo.Available &&
                    (probe.DismInfo.ReclaimablePackages > 0 || probe.DismInfo.CleanupRecommended) &&
                    probe.DismInfo.ReclaimableBackupsBytes >= 50 * 1024 * 1024)
                {
                    AddCandidate(new CleanupCandidate
                    {
                        Id = "dism-winsxs-cleanup",
                        Title = $"Windows Component Store Backups ({probe.DismInfo.ReclaimablePackages} reclaimable packages)",
                        Path = $@"{winRoot}\WinSxS",
                        Category = nameof(CleanupCategory.WindowsUpdateAndLogs),
                        Tier = nameof(CleanupTier.ReviewOptional),
                        Bytes = probe.DismInfo.ReclaimableBackupsBytes,
                        FileCount = probe.DismInfo.ReclaimablePackages,
                        IsDirectory = true,
                        DefaultSelected = false,
                        RequiresAdmin = true,
                        CanDeleteDirectly = isElevated && !probe.WindowsUpdateRebootPending,
                        DetectionReason = $"DISM AnalyzeComponentStore reports {FormatBytes(probe.DismInfo.ReclaimableBackupsBytes)} in superseded WinSxS backups.",
                        EvidenceTags = ["DISM Live Probe", "Official Component Cleanup"],
                        CleanActionType = "DismComponentCleanup"
                    });
                }

                if (probe.VssInfo.Available && probe.VssInfo.UsedBytes >= 4L * 1024 * 1024 * 1024)
                {
                    AddGuide(new RemediationGuide
                    {
                        Id = "vss-shadow-guide",
                        Title = $"System Restore / Shadow Copies ({FormatBytes(probe.VssInfo.UsedBytes)} across {probe.VssInfo.RestorePointCount} snapshots)",
                        WhyManual = "CoreSweep never deletes System Restore points automatically to preserve OS recovery safety.",
                        TargetPath = $@"{sysDrive}\System Volume Information",
                        EstimatedBytes = probe.VssInfo.UsedBytes,
                        Steps =
                        [
                            "Click 'Open System Protection' below.",
                            "Select Drive C: and click 'Configure...'.",
                            "Reduce 'Max Usage' slider (e.g., 1%-2%) or click 'Delete' to purge older restore points, then create one fresh restore point."
                        ],
                        Actions =
                        [
                            new RemediationAction { Label = "Open System Protection", ActionKind = "LaunchTool", Target = "SystemPropertiesProtection.exe" }
                        ]
                    });
                }

                if (!isElevated)
                {
                    AddGuide(new RemediationGuide
                    {
                        Id = "admin-elevation-guide",
                        Title = "Administrator Privileges Needed for System-Level Cleanup",
                        WhyManual = "CoreSweep is currently running without Administrator rights, so Windows blocks direct access to NTFS $MFT, Windows\\Installer, ProgramData, and DISM.",
                        TargetPath = Environment.ProcessPath ?? AppContext.BaseDirectory,
                        EstimatedBytes = 0,
                        Steps =
                        [
                            "Close CoreSweep and relaunch it as Administrator (approve the Windows UAC prompt).",
                            "Scan the NTFS drive again to use direct metadata reads."
                        ],
                        Actions = []
                    });
                }

                string servDetail = dismAnalysisPending
                    ? $"VSS checked ({probe.VssInfo.RestorePointCount} restore points); DISM WinSxS running in background"
                    : probe.DismInfo.Available
                        ? $"DISM: {FormatBytes(probe.DismInfo.ReclaimableBackupsBytes)} · VSS: {FormatBytes(probe.VssInfo.UsedBytes)}"
                        : $"VSS: {FormatBytes(probe.VssInfo.UsedBytes)}";
                SetStage("servicing", "Shadow Copies & Component Store", "done", servDetail, sw.ElapsedMilliseconds - s0);
                EmitProgress("Running Parallel Analyzers", "Shadow copy & OS servicing telemetry complete");
            }
        );

        // Keep estimates and selection disjoint. A child covered by a removable
        // parent stays visible for context, but cannot be counted a second time.
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in candidates.OrderBy(x => x.Path.Length))
        {
            if (!ids.Add(c.Id))
            {
                c.IsProtected = true;
                c.ProtectionReason = "Ambiguous suggestion. Review in Explorer.";
            }
            if (c.IsProtected || c.IsExcluded || !c.CanDeleteDirectly) continue;
            for (string? p = Path.GetDirectoryName(c.Path); p != null; p = Path.GetDirectoryName(p))
            {
                if (!roots.Contains(p)) continue;
                c.IsProtected = true;
                c.ProtectionReason = "Included in another suggestion for " + p;
                break;
            }
            if (!c.IsProtected && c.IsDirectory) roots.Add(c.Path.TrimEnd('\\'));
        }
        var sortedCandidates = candidates
            .OrderBy(c => c.Tier)
            .ThenByDescending(c => c.Bytes)
            .ToList();

        long safeSum = sortedCandidates.Where(c => c.Tier == nameof(CleanupTier.SafeRecommended) && !c.IsExcluded && !c.IsProtected && c.CanDeleteDirectly).Sum(c => c.Bytes);
        long regenSum = sortedCandidates.Where(c => c.Tier == nameof(CleanupTier.RegenerableDevAndCache) && !c.IsExcluded && !c.IsProtected && c.CanDeleteDirectly).Sum(c => c.Bytes);
        long optSum = sortedCandidates.Where(c => c.Tier == nameof(CleanupTier.ReviewOptional) && !c.IsExcluded && !c.IsProtected && c.CanDeleteDirectly).Sum(c => c.Bytes);

        long hiberBytes = 0;
        var hiberSt = tree.GetNodeStats($@"{sysDrive}\hiberfil.sys");
        if (hiberSt.Found) hiberBytes = hiberSt.AllocatedBytes;

        EmitProgress("Analysis Complete", $"Found {sortedCandidates.Count} candidates ({FormatBytes(safeSum + regenSum + optSum)})", isComplete: true);

        return new AnalysisReport
        {
            RootPath = tree.RootPath,
            IsElevated = isElevated,
            WindowsUpdateRebootPending = probe.WindowsUpdateRebootPending,
            DismAnalysisPending = dismAnalysisPending,
            ElapsedMs = sw.ElapsedMilliseconds,
            TotalReclaimableBytes = safeSum + regenSum + optSum,
            SafeRecommendedBytes = safeSum,
            RegenerableBytes = regenSum,
            ReviewOptionalBytes = optSum,
            Candidates = sortedCandidates,
            ManualGuides = manualGuides,
            SystemSnapshot = new SystemHealthSnapshot
            {
                InstalledAppCount = probe.InstalledApps.Count,
                ActiveStoreAppCount = probe.StorePackageNames.Count,
                ActiveBrowsersDetected = probe.Browsers.Where(b => b.IsDefaultOrActive).Select(b => b.BrowserName).ToList(),
                RebootPending = probe.WindowsUpdateRebootPending,
                WinSxSReclaimableBytes = probe.DismInfo.ReclaimableBackupsBytes,
                VssUsedBytes = probe.VssInfo.UsedBytes,
                VssMaxBytes = probe.VssInfo.MaxBytes,
                RestorePointCount = probe.VssInfo.RestorePointCount,
                HibernationBytes = hiberBytes
            }
        };
    }

    private static void InspectVsCodeExtensions(
        ScannedVolumeTree tree,
        string userRoot,
        Action<CleanupCandidate, bool, bool> addCandidate)
    {
        string extRoot = Path.Combine(userRoot, ".vscode", "extensions");
        var children = tree.GetLightweightChildren(extRoot);
        if (children.Count == 0) return;

        foreach (var ud in children.Where(c => c.IsDirectory && c.Name.StartsWith('.') && Guid.TryParse(c.Name.TrimStart('.'), out _)))
        {
            if (ud.AllocatedBytes < 512 * 1024) continue;
            addCandidate(new CleanupCandidate
            {
                Id = $"vsc-uuid-{ud.Name}",
                Title = $"VS Code Dead Temp Extension Dir ({ud.Name[..Math.Min(12, ud.Name.Length)]}...)",
                Path = ud.FullPath,
                Category = nameof(CleanupCategory.UninstalledAppLeftovers),
                Tier = nameof(CleanupTier.SafeRecommended),
                Bytes = ud.AllocatedBytes,
                FileCount = ud.FileCount,
                LastModifiedUnixMs = ud.LastModifiedUtcTicks > 0 ? new DateTimeOffset(ud.LastModifiedUtcTicks, TimeSpan.Zero).ToUnixTimeMilliseconds() : 0,
                IsDirectory = true,
                DefaultSelected = true,
                DetectionReason = "Temporary UUID folder left behind when a VS Code extension updated or uninstalled.",
                EvidenceTags = ["VS Code", "Orphan Temp Dir"],
                CleanActionType = "DeletePath"
            }, false, false);
        }

        var parsedExts = new List<(string Name, string FullPath, long AllocatedBytes, long FileCount, long LastModifiedUtcTicks, string BaseId, Version Ver, string Arch)>();
        foreach (var c in children)
        {
            if (!c.IsDirectory || c.Name.StartsWith('.')) continue;
            if (TryParseExtensionFolder(c.Name, out string baseId, out Version? ver, out string arch) && ver != null)
            {
                parsedExts.Add((c.Name, c.FullPath, c.AllocatedBytes, c.FileCount, c.LastModifiedUtcTicks, baseId, ver, arch));
            }
        }

        foreach (var grp in parsedExts.GroupBy(x => (x.BaseId.ToLowerInvariant(), x.Arch.ToLowerInvariant())))
        {
            var ordered = grp.OrderByDescending(x => x.Ver).ToList();
            if (ordered.Count <= 1) continue;
            var newest = ordered[0];
            foreach (var old in ordered.Skip(1))
            {
                if (old.AllocatedBytes < 512 * 1024) continue;
                addCandidate(new CleanupCandidate
                {
                    Id = $"vsc-old-{old.Name}",
                    Title = $"Superseded VS Code Extension: {old.BaseId} v{old.Ver}",
                    Path = old.FullPath,
                    Category = nameof(CleanupCategory.UninstalledAppLeftovers),
                    Tier = nameof(CleanupTier.SafeRecommended),
                    Bytes = old.AllocatedBytes,
                    FileCount = old.FileCount,
                    LastModifiedUnixMs = old.LastModifiedUtcTicks > 0 ? new DateTimeOffset(old.LastModifiedUtcTicks, TimeSpan.Zero).ToUnixTimeMilliseconds() : 0,
                    IsDirectory = true,
                    DefaultSelected = true,
                    DetectionReason = $"Newer version v{newest.Ver} is already installed alongside this older copy.",
                    EvidenceTags = ["Version Deduplicated", $"Kept v{newest.Ver}"],
                    CleanActionType = "DeletePath"
                }, false, false);
            }
        }
    }

    private static void InspectBrokenNpmGlobals(
        ScannedVolumeTree tree,
        string roaming,
        Action<CleanupCandidate, bool, bool> addCandidate)
    {
        string nmDir = Path.Combine(roaming, "npm", "node_modules");
        var topEntries = tree.GetLightweightChildren(nmDir);
        if (topEntries.Count == 0) return;

        void EmitBrokenNpm(string fullPath, string label, long allocBytes, long fileCount, long modTicks)
        {
            if (allocBytes < MinCandidateBytes) return;
            addCandidate(new CleanupCandidate
            {
                Id = $"npm-broken-{(uint)fullPath.GetHashCode(StringComparison.OrdinalIgnoreCase):x}",
                Title = $"Broken Global npm Temp Package ({label})",
                Path = fullPath,
                Category = nameof(CleanupCategory.PackageAndIdeCaches),
                Tier = nameof(CleanupTier.SafeRecommended),
                Bytes = allocBytes,
                FileCount = fileCount,
                LastModifiedUnixMs = modTicks > 0 ? new DateTimeOffset(modTicks, TimeSpan.Zero).ToUnixTimeMilliseconds() : 0,
                IsDirectory = true,
                DefaultSelected = true,
                DetectionReason = "Hidden dot-prefixed temporary staging folder left behind by a failed/interrupted npm update.",
                EvidenceTags = ["npm Staging Artifact"],
                CleanActionType = "DeletePath"
            }, false, false);
        }

        foreach (var entry in topEntries)
        {
            if (!entry.IsDirectory) continue;
            if (entry.Name.StartsWith('.'))
            {
                EmitBrokenNpm(entry.FullPath, entry.Name, entry.AllocatedBytes, entry.FileCount, entry.LastModifiedUtcTicks);
            }
            else if (entry.Name.StartsWith('@'))
            {
                foreach (var scoped in tree.GetLightweightChildren(entry.FullPath))
                {
                    if (scoped.IsDirectory && scoped.Name.StartsWith('.'))
                        EmitBrokenNpm(scoped.FullPath, $"{entry.Name}/{scoped.Name}", scoped.AllocatedBytes, scoped.FileCount, scoped.LastModifiedUtcTicks);
                }
            }
        }
    }

    private static void InspectProjectBuildArtifacts(
        ScannedVolumeTree tree,
        Action<CleanupCandidate, bool, bool> addCandidate)
    {
        var targetNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "node_modules", ".next", ".venv", "venv", "bin", "obj", "target", "dist", "artifacts", "build"
        };

        var matches = tree.FindDirectoriesByNames(targetNames, 2L * 1024 * 1024);
        foreach (var (fullPath, allocBytes, fileCount, modMs, siblings) in matches)
        {
            if (fullPath.Contains(@"\Windows\", StringComparison.OrdinalIgnoreCase) ||
                fullPath.Contains(@"\Program Files", StringComparison.OrdinalIgnoreCase) ||
                fullPath.Contains(@"\ProgramData\", StringComparison.OrdinalIgnoreCase) ||
                fullPath.Contains(@"\AppData\Local\Programs\", StringComparison.OrdinalIgnoreCase) ||
                fullPath.Contains(@"\AppData\Roaming\npm\", StringComparison.OrdinalIgnoreCase))
                continue;

            string dirName = Path.GetFileName(fullPath);

            bool verifiedProject = IsVerifiedBuildArtifact(dirName, fullPath, siblings, tree);
            if (!verifiedProject) continue;

            string projectName = Path.GetFileName(Path.GetDirectoryName(fullPath) ?? fullPath);
            addCandidate(new CleanupCandidate
            {
                Id = $"dev-{(uint)fullPath.GetHashCode(StringComparison.OrdinalIgnoreCase):x}",
                Title = $"{projectName} \\ {dirName}",
                Path = fullPath,
                Category = nameof(CleanupCategory.DevBuildArtifacts),
                Tier = nameof(CleanupTier.RegenerableDevAndCache),
                Bytes = allocBytes,
                FileCount = fileCount,
                LastModifiedUnixMs = modMs,
                IsDirectory = true,
                DefaultSelected = false,
                DetectionReason = $"A project manifest suggests '{dirName}' is build output. Check for local changes before rebuilding.",
                EvidenceTags = ["Project Manifest Verified", dirName],
                CleanActionType = "DeletePath"
            }, false, false);
        }
    }

    /// <summary>
    /// Verifies that a directory named bin/obj/dist/node_modules/etc. actually sits inside
    /// a recognized software project so user folders named 'dist' or 'build' are never falsely flagged.
    /// Uses in-memory MFT checks when ScannedVolumeTree is supplied to eliminate File.Exists syscalls.
    /// </summary>
    public static bool IsVerifiedBuildArtifact(
        string dirName,
        string fullPath,
        IReadOnlyCollection<string> siblingNames,
        ScannedVolumeTree? tree = null)
    {
        string lower = dirName.ToLowerInvariant();
        bool HasSibling(string exact) => siblingNames.Any(s => s.Equals(exact, StringComparison.OrdinalIgnoreCase));
        bool HasSiblingExt(string ext) => siblingNames.Any(s => s.EndsWith(ext, StringComparison.OrdinalIgnoreCase));

        bool CheckVenvMarkers()
        {
            if (tree != null)
            {
                return tree.HasChild(fullPath, "pyvenv.cfg") ||
                       tree.HasChild(Path.Combine(fullPath, "Scripts"), "python.exe");
            }
            return File.Exists(Path.Combine(fullPath, "pyvenv.cfg")) ||
                   File.Exists(Path.Combine(fullPath, "Scripts", "python.exe"));
        }

        return lower switch
        {
            "node_modules" => HasSibling("package.json") || HasSibling("package-lock.json") || HasSibling("pnpm-lock.yaml") || HasSibling("yarn.lock") || HasSibling("bun.lock"),
            ".next" => HasSibling("package.json") || HasSibling("next.config.js") || HasSibling("next.config.mjs") || HasSibling("next.config.ts"),
            "dist" => HasSibling("package.json") || HasSibling("vite.config.ts") || HasSibling("vite.config.js") || HasSiblingExt(".sln") || HasSibling("tsconfig.json"),
            "artifacts" => HasSiblingExt(".sln") || HasSiblingExt(".csproj") || HasSibling("package.json"),
            "bin" or "obj" => HasSiblingExt(".csproj") || HasSiblingExt(".vbproj") || HasSiblingExt(".fsproj") || HasSibling("Directory.Build.props"),
            "target" => HasSibling("Cargo.toml") || HasSibling("pom.xml"),
            "build" => HasSibling("build.gradle") || HasSibling("build.gradle.kts") || HasSibling("CMakeLists.txt") || HasSibling("package.json"),
            ".venv" or "venv" => CheckVenvMarkers(),
            _ => false
        };
    }

    private static void InspectDownloadsInstallers(
        ScannedVolumeTree tree,
        SystemProbe probe,
        string userRoot,
        Action<CleanupCandidate, bool, bool> addCandidate)
    {
        string downloads = Path.Combine(userRoot, "Downloads");
        if (!tree.FindNodeIdByPath(downloads).HasValue) return;

        var topFiles = tree.GetTopLargestFiles(250, downloads);
        foreach (var f in topFiles)
        {
            if (f.AllocatedBytes < 1024 * 1024 && !f.Extension.Equals(".torrent", StringComparison.OrdinalIgnoreCase))
                continue;

            if (f.FullPath.Contains(@"\node_modules\", StringComparison.OrdinalIgnoreCase) ||
                f.FullPath.Contains(@"\.venv\", StringComparison.OrdinalIgnoreCase) ||
                f.FullPath.Contains(@"\obj\", StringComparison.OrdinalIgnoreCase) ||
                f.FullPath.Contains(@"\bin\", StringComparison.OrdinalIgnoreCase))
                continue;

            bool isInstaller = f.Extension is ".exe" or ".msi" or ".msix" or ".appx" or ".torrent";
            if (!isInstaller) continue;

            bool looksLikeSetup = f.Name.Contains("setup", StringComparison.OrdinalIgnoreCase) ||
                                  f.Name.Contains("install", StringComparison.OrdinalIgnoreCase) ||
                                  f.Extension is ".msi" or ".msix" or ".torrent";

            string? matchedInstalled = probe.InstalledAppNamesNormalized.FirstOrDefault(app =>
            {
                string firstWord = app.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
                return firstWord.Length >= 4 && f.Name.Contains(firstWord, StringComparison.OrdinalIgnoreCase);
            });

            if (!looksLikeSetup && matchedInstalled == null) continue;

            string reason = matchedInstalled != null
                ? $"Downloaded installer for '{matchedInstalled}', which appears to be installed. Check the version before deleting."
                : "Downloaded setup package / torrent file in Downloads.";

            addCandidate(new CleanupCandidate
            {
                Id = $"dl-inst-{(uint)f.FullPath.GetHashCode(StringComparison.OrdinalIgnoreCase):x}",
                Title = $"Installer: {f.Name}",
                Path = f.FullPath,
                Category = nameof(CleanupCategory.InstallersAndArchives),
                Tier = nameof(CleanupTier.ReviewOptional),
                Bytes = f.AllocatedBytes,
                FileCount = 1,
                LastModifiedUnixMs = f.LastModifiedUnixMs,
                IsDirectory = false,
                DefaultSelected = false,
                DetectionReason = reason,
                EvidenceTags = matchedInstalled != null ? ["Already Installed", f.Extension] : ["Downloads Installer", f.Extension],
                CleanActionType = "DeletePath"
            }, false, false);
        }
    }

    public static bool TryParseExtensionFolder(string folderName, out string id, out Version? version, out string arch)
    {
        id = string.Empty;
        version = null;
        arch = string.Empty;

        int dashIdx = folderName.IndexOf('-');
        if (dashIdx <= 0) return false;

        string[] parts = folderName.Split('-');
        for (int i = 1; i < parts.Length; i++)
        {
            if (Version.TryParse(parts[i], out var v))
            {
                id = string.Join('-', parts.Take(i));
                version = v;
                arch = i + 1 < parts.Length ? string.Join('-', parts.Skip(i + 1)) : "";
                return true;
            }
        }
        return false;
    }

    private static string ResolveSpecialToken(
        string pattern,
        string userRoot,
        string local,
        string roaming,
        string progFiles,
        string progFilesX86,
        string publicDocs)
    {
        if (pattern.StartsWith(@"User\", StringComparison.OrdinalIgnoreCase))
            return Path.Combine(userRoot, pattern[5..]);
        if (pattern.StartsWith(@"Local\", StringComparison.OrdinalIgnoreCase))
            return Path.Combine(local, pattern[6..]);
        if (pattern.StartsWith(@"Roaming\", StringComparison.OrdinalIgnoreCase))
            return Path.Combine(roaming, pattern[8..]);
        if (pattern.StartsWith(@"ProgramFiles\", StringComparison.OrdinalIgnoreCase))
            return Path.Combine(progFiles, pattern[13..]);
        if (pattern.StartsWith(@"ProgramFilesX86\", StringComparison.OrdinalIgnoreCase))
            return Path.Combine(progFilesX86, pattern[16..]);
        if (pattern.StartsWith(@"PublicDocs\", StringComparison.OrdinalIgnoreCase))
            return Path.Combine(publicDocs, pattern[11..]);
        return pattern;
    }

    private static string ExtractHostHint(string indexedDbFolderName)
    {
        string s = indexedDbFolderName.Replace("https_", "").Replace("http_", "");
        int idx = s.IndexOf("_0.", StringComparison.OrdinalIgnoreCase);
        return idx > 0 ? s[..idx] : s;
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024 * 1024):N2} GB";
        if (bytes >= 1024L * 1024) return $"{bytes / (1024.0 * 1024):N1} MB";
        if (bytes >= 1024L) return $"{bytes / 1024.0:N1} KB";
        return $"{bytes} B";
    }
}
