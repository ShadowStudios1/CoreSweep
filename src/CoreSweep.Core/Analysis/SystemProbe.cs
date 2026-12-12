using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using CoreSweep.Core.Scanning;
using Microsoft.Win32;

namespace CoreSweep.Core.Analysis;

public sealed record InstalledAppRecord(string Name, string Publisher, string InstallLocation, string UninstallString);

public sealed record BrowserProfileInfo(
    string BrowserName,
    string ProfilePath,
    string LocalOrRoamingRoot,
    bool IsInstalled,
    bool IsDefaultOrActive,
    DateTime LastActivityUtc,
    List<(string Origin, long Bytes)> LargeIndexedDbOrigins);

public sealed record UnreferencedInstallerFile(string FullPath, long Bytes, DateTime LastModifiedUtc, string VendorTag);

public sealed record DismStoreInfo(
    bool Available,
    long ReportedBytes,
    long ActualBytes,
    long ReclaimableBackupsBytes,
    int ReclaimablePackages,
    bool CleanupRecommended);

public sealed record VssShadowInfo(
    bool Available,
    long UsedBytes,
    long AllocatedBytes,
    long MaxBytes,
    int RestorePointCount,
    List<string> RestorePointDates);

/// <summary>
/// High-speed parallel probe that inspects Registry hives, Store AppX packages,
/// Steam/Epic/Xbox libraries, browser IndexedDB (via RAM MFT tree), MSI packages (via msi.dll P/Invoke),
/// DISM, and VSS without slow synchronous disk crawls.
/// </summary>
public sealed class SystemProbe
{
    public List<InstalledAppRecord> InstalledApps { get; private set; } = [];
    public HashSet<string> InstalledAppNamesNormalized { get; private set; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> StorePackageNames { get; private set; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> InstalledGamesNormalized { get; private set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<BrowserProfileInfo> Browsers { get; private set; } = [];
    public HashSet<string> RunningProcessNames { get; private set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool WindowsUpdateRebootPending { get; private set; }
    public DismStoreInfo DismInfo { get; set; } = new(false, 0, 0, 0, 0, false);
    public VssShadowInfo VssInfo { get; set; } = new(false, 0, 0, 0, 0, []);

    public void ProbeAll(bool isElevated, bool runSlowSystemProbes = true, ScannedVolumeTree? tree = null)
    {
        ProbeAllFast(tree);

        if (isElevated && runSlowSystemProbes)
        {
            Parallel.Invoke(
                () => DismInfo = ProbeDism(),
                () => VssInfo = ProbeVss()
            );
        }
    }

    /// <summary>
    /// Executes all non-blocking Registry, Game, Store, Process, Reboot, and Browser probes concurrently
    /// across worker threads, utilizing the in-memory ScannedVolumeTree to eliminate disk walks.
    /// </summary>
    public void ProbeAllFast(ScannedVolumeTree? tree = null)
    {
        Parallel.Invoke(
            ProbeRunningProcesses,
            () => ProbeInstalledApps(tree),
            ProbeStorePackages,
            () => ProbeInstalledGames(tree),
            () => WindowsUpdateRebootPending = CheckRebootPending()
        );

        // Browsers depend on InstalledAppNamesNormalized/StorePackageNames from above
        ProbeBrowsers(tree);
    }

    private void ProbeRunningProcesses()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            try { set.Add(p.ProcessName); } catch { }
            finally { p.Dispose(); }
        }
        RunningProcessNames = set;
    }

    private void ProbeInstalledApps(ScannedVolumeTree? tree)
    {
        var appBag = new ConcurrentBag<InstalledAppRecord>();
        var nameBag = new ConcurrentBag<string>();
        string? treeRoot = tree?.RootPath.TrimEnd('\\');

        bool PathExistsFast(string loc)
        {
            if (tree != null && !string.IsNullOrEmpty(treeRoot) &&
                loc.StartsWith(treeRoot + "\\", StringComparison.OrdinalIgnoreCase))
            {
                return tree.FindNodeIdByPath(loc).HasValue;
            }
            return Directory.Exists(loc);
        }

        void ReadKey(RegistryKey root, string subPath)
        {
            try
            {
                using var key = root.OpenSubKey(subPath);
                if (key == null) return;
                string[] subNames = key.GetSubKeyNames();
                Parallel.ForEach(subNames, sub =>
                {
                    try
                    {
                        using var appKey = key.OpenSubKey(sub);
                        if (appKey == null) return;
                        string? dn = appKey.GetValue("DisplayName") as string;
                        if (string.IsNullOrWhiteSpace(dn)) return;

                        string pub = appKey.GetValue("Publisher") as string ?? "";
                        string loc = (appKey.GetValue("InstallLocation") as string ?? "").Trim('"');
                        string uninst = appKey.GetValue("UninstallString") as string ?? "";

                        bool ghostInstallLoc = !string.IsNullOrWhiteSpace(loc) &&
                            loc.Length > 3 &&
                            !PathExistsFast(loc);

                        if (!ghostInstallLoc)
                        {
                            appBag.Add(new InstalledAppRecord(dn, pub, loc, uninst));
                            nameBag.Add(dn);
                        }
                    }
                    catch { }
                });
            }
            catch { }
        }

        Parallel.Invoke(
            () => ReadKey(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            () => ReadKey(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
            () => ReadKey(Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall")
        );

        InstalledApps = appBag.ToList();
        InstalledAppNamesNormalized = new HashSet<string>(nameBag, StringComparer.OrdinalIgnoreCase);
    }

    private void ProbeStorePackages()
    {
        var pkgs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
            if (key != null)
            {
                foreach (string k in key.GetSubKeyNames())
                {
                    pkgs.Add(k);
                }
            }
        }
        catch { }
        StorePackageNames = pkgs;
    }

    private void ProbeInstalledGames(ScannedVolumeTree? tree)
    {
        var games = new ConcurrentBag<string>();

        void ProbeSteam()
        {
            var steamLibraries = new List<string> { @"C:\Program Files (x86)\Steam" };
            try
            {
                string vdf = @"C:\Program Files (x86)\Steam\steamapps\libraryfolders.vdf";
                if (File.Exists(vdf))
                {
                    string txt = File.ReadAllText(vdf);
                    foreach (Match m in Regex.Matches(txt, @"""path""\s+""([^""]+)"""))
                    {
                        steamLibraries.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
                    }
                }
                foreach (string lib in steamLibraries.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    string appsDir = Path.Combine(lib, "steamapps");
                    if (!Directory.Exists(appsDir)) continue;
                    foreach (string acf in Directory.EnumerateFiles(appsDir, "appmanifest_*.acf"))
                    {
                        string content = File.ReadAllText(acf);
                        var m = Regex.Match(content, @"""name""\s+""([^""]+)""");
                        if (m.Success) games.Add(NormalizeToken(m.Groups[1].Value));
                    }
                }
            }
            catch { }
        }

        void ProbeEpic()
        {
            try
            {
                string epicManifests = @"C:\ProgramData\Epic\EpicGamesLauncher\Data\Manifests";
                if (Directory.Exists(epicManifests))
                {
                    foreach (string item in Directory.EnumerateFiles(epicManifests, "*.item"))
                    {
                        string json = File.ReadAllText(item);
                        var m = Regex.Match(json, @"""DisplayName""\s*:\s*""([^""]+)""");
                        if (m.Success) games.Add(NormalizeToken(m.Groups[1].Value));
                    }
                }
            }
            catch { }
        }

        void ProbeLocalFolders()
        {
            foreach (string gRoot in new[] { @"C:\XboxGames", @"C:\Games" })
            {
                try
                {
                    if (tree != null)
                    {
                        var children = tree.GetLightweightChildren(gRoot);
                        foreach (var c in children)
                        {
                            if (c.IsDirectory && (c.FileCount > 0 || c.AllocatedBytes > 0))
                                games.Add(NormalizeToken(c.Name));
                        }
                        if (children.Count > 0) continue;
                    }

                    if (!Directory.Exists(gRoot)) continue;
                    foreach (string dir in Directory.EnumerateDirectories(gRoot))
                    {
                        if (Directory.EnumerateFileSystemEntries(dir).Any())
                        {
                            games.Add(NormalizeToken(Path.GetFileName(dir)));
                        }
                    }
                }
                catch { }
            }
        }

        Parallel.Invoke(ProbeSteam, ProbeEpic, ProbeLocalFolders);
        InstalledGamesNormalized = new HashSet<string>(games, StringComparer.OrdinalIgnoreCase);
    }

    private void ProbeBrowsers(ScannedVolumeTree? tree)
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        string defaultProgId = "";
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice");
            defaultProgId = k?.GetValue("ProgId") as string ?? "";
        }
        catch { }

        bool chromeInstalled = IsAppInstalled("Google Chrome") || File.Exists(@"C:\Program Files\Google\Chrome\Application\chrome.exe");
        bool operaInstalled = IsAppInstalled("Opera") || Directory.Exists(Path.Combine(local, @"Programs\Opera GX"));
        bool braveInstalled = IsAppInstalled("Brave") || File.Exists(@"C:\Program Files\BraveSoftware\Brave-Browser\Application\brave.exe");
        bool edgeInstalled = File.Exists(@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe");
        bool ffInstalled = IsAppInstalled("Firefox") || File.Exists(@"C:\Program Files\Mozilla Firefox\firefox.exe");

        BrowserProfileInfo? InspectChromium(string name, string rootDir, string profileSubDir, bool installedCheck, string progHint)
        {
            if (!Directory.Exists(rootDir)) return null;
            string defDir = Path.Combine(rootDir, profileSubDir);
            string historyFile = Path.Combine(defDir, "History");
            string bookmarksFile = Path.Combine(defDir, "Bookmarks");

            DateTime lastAct = DateTime.MinValue;
            if (File.Exists(historyFile)) lastAct = MaxTime(lastAct, File.GetLastWriteTimeUtc(historyFile));
            if (File.Exists(bookmarksFile)) lastAct = MaxTime(lastAct, File.GetLastWriteTimeUtc(bookmarksFile));

            bool hasBookmarks = File.Exists(bookmarksFile) && new FileInfo(bookmarksFile).Length > 600;
            bool recentlyUsed = lastAct > DateTime.UtcNow.AddDays(-21);
            bool isDefault = !string.IsNullOrEmpty(progHint) && defaultProgId.Contains(progHint, StringComparison.OrdinalIgnoreCase);
            bool isActive = installedCheck && (isDefault || recentlyUsed || hasBookmarks);

            var largeIndexed = new List<(string Origin, long Bytes)>();
            string idbDir = Path.Combine(defDir, "IndexedDB");
            if (tree != null)
            {
                // Instant O(children) RAM lookup — eliminates thousands of FileInfo stat syscalls!
                foreach (var child in tree.GetLightweightChildren(idbDir))
                {
                    if (child.IsDirectory && child.AllocatedBytes >= 200L * 1024 * 1024)
                    {
                        largeIndexed.Add((child.Name, child.AllocatedBytes));
                    }
                }
            }
            else if (Directory.Exists(idbDir))
            {
                try
                {
                    foreach (string d in Directory.EnumerateDirectories(idbDir))
                    {
                        long bytes = SumDirSafe(d);
                        if (bytes >= 200L * 1024 * 1024)
                            largeIndexed.Add((Path.GetFileName(d), bytes));
                    }
                }
                catch { }
            }

            return new BrowserProfileInfo(
                name,
                defDir,
                rootDir,
                installedCheck,
                isActive,
                lastAct,
                largeIndexed.OrderByDescending(x => x.Bytes).ToList());
        }

        var bag = new ConcurrentBag<BrowserProfileInfo>();
        Parallel.Invoke(
            () => { var b = InspectChromium("Opera GX", Path.Combine(roaming, @"Opera Software\Opera GX Stable"), "Default", operaInstalled, "Opera"); if (b != null) bag.Add(b); },
            () => { var b = InspectChromium("Google Chrome", Path.Combine(local, @"Google\Chrome\User Data"), "Default", chromeInstalled, "Chrome"); if (b != null) bag.Add(b); },
            () => { var b = InspectChromium("Brave", Path.Combine(local, @"BraveSoftware\Brave-Browser\User Data"), "Default", braveInstalled, "Brave"); if (b != null) bag.Add(b); },
            () => { var b = InspectChromium("Microsoft Edge", Path.Combine(local, @"Microsoft\Edge\User Data"), "Default", edgeInstalled, "MSEdge"); if (b != null) bag.Add(b); },
            () =>
            {
                string ffRoaming = Path.Combine(roaming, "Mozilla");
                if (Directory.Exists(ffRoaming))
                {
                    DateTime ffMod = Directory.GetLastWriteTimeUtc(ffRoaming);
                    bag.Add(new BrowserProfileInfo("Mozilla Firefox", ffRoaming, ffRoaming, ffInstalled, ffInstalled && ffMod > DateTime.UtcNow.AddDays(-21), ffMod, []));
                }
            }
        );

        Browsers = bag.ToList();
    }

    public bool IsAppInstalled(string keyword) =>
        InstalledAppNamesNormalized.Any(n => n.Contains(keyword, StringComparison.OrdinalIgnoreCase)) ||
        StorePackageNames.Any(p => p.Contains(keyword, StringComparison.OrdinalIgnoreCase));

    public bool IsGameInstalled(string folderName)
    {
        string norm = NormalizeToken(folderName);
        if (string.IsNullOrEmpty(norm)) return false;
        return InstalledGamesNormalized.Any(g => g.Contains(norm, StringComparison.OrdinalIgnoreCase) || norm.Contains(g, StringComparison.OrdinalIgnoreCase))
            || InstalledAppNamesNormalized.Any(a => NormalizeToken(a).Contains(norm, StringComparison.OrdinalIgnoreCase));
    }

    public static bool CheckRebootPending()
    {
        try
        {
            using var wu = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
            if (wu != null) return true;
            using var cbs = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
            if (cbs != null) return true;
        }
        catch { }
        return false;
    }

    /// <summary>
    /// Uses native Win32 msi.dll P/Invoke (with COM fallback) + MFT RAM file listing to locate
    /// genuinely unreferenced .msi/.msp files in C:\Windows\Installer in milliseconds.
    /// </summary>
    public static List<UnreferencedInstallerFile> FindUnreferencedWindowsInstallerFiles(ScannedVolumeTree? tree = null)
    {
        string installerDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Installer");
        if (!Directory.Exists(installerDir)) return [];

        HashSet<string>? referenced = TryEnumerateReferencedPackagesNative();
        if (referenced == null)
            referenced = TryEnumerateReferencedPackagesCom();
        if (referenced == null)
            return [];

        var orphans = new ConcurrentBag<UnreferencedInstallerFile>();

        var ramChildren = tree?.GetLightweightChildren(installerDir);
        if (ramChildren != null && ramChildren.Count > 0)
        {
            Parallel.ForEach(ramChildren, c =>
            {
                if (c.IsDirectory) return;
                if (!c.Name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase) &&
                    !c.Name.EndsWith(".msp", StringComparison.OrdinalIgnoreCase))
                    return;
                if (referenced.Contains(c.FullPath)) return;

                var modUtc = c.LastModifiedUtcTicks > 0
                    ? new DateTime(c.LastModifiedUtcTicks, DateTimeKind.Utc)
                    : DateTime.UtcNow;
                string vendor = DetectMsiVendorTag(c.FullPath);
                orphans.Add(new UnreferencedInstallerFile(c.FullPath, c.AllocatedBytes, modUtc, vendor));
            });
        }
        else
        {
            try
            {
                var files = Directory.EnumerateFiles(installerDir)
                    .Where(f =>
                    {
                        string ext = Path.GetExtension(f);
                        return (ext.Equals(".msi", StringComparison.OrdinalIgnoreCase) ||
                                ext.Equals(".msp", StringComparison.OrdinalIgnoreCase)) &&
                               !referenced.Contains(f);
                    })
                    .ToList();

                Parallel.ForEach(files, file =>
                {
                    try
                    {
                        var fi = new FileInfo(file);
                        string vendor = DetectMsiVendorTag(file);
                        orphans.Add(new UnreferencedInstallerFile(file, fi.Length, fi.LastWriteTimeUtc, vendor));
                    }
                    catch { }
                });
            }
            catch { }
        }

        return orphans.OrderByDescending(x => x.Bytes).ToList();
    }

    private static HashSet<string>? TryEnumerateReferencedPackagesNative()
    {
        try
        {
            var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var prodCode = new char[39];
            var patchCode = new char[39];
            var targetProdCode = new char[39];
            var sidBuf = new char[256];
            var valBuf = new char[1024];

            // "s-1-1-0" enumerates all users when elevated, but returns ERROR_ACCESS_DENIED (5)
            // when running non-elevated; probe once and fall back cleanly to null (current user + machine).
            string? effectiveSid = "s-1-1-0";
            uint probeSidLen = (uint)sidBuf.Length;
            uint firstRc = MsiEnumProductsExW(null, effectiveSid, 7, 0, prodCode, out _, sidBuf, ref probeSidLen);
            if (firstRc == 5 || firstRc == 87) // ERROR_ACCESS_DENIED or ERROR_INVALID_PARAMETER
            {
                effectiveSid = null;
            }
            else if (firstRc != 0 && firstRc != 259)
            {
                return null;
            }

            // 1. Products (all user & machine contexts = 7)
            for (uint idx = 0; idx < 100_000; idx++)
            {
                uint sidLen = (uint)sidBuf.Length;
                uint rc = MsiEnumProductsExW(null, effectiveSid, 7, idx, prodCode, out uint ctx, sidBuf, ref sidLen);
                if (rc == 259) break; // ERROR_NO_MORE_ITEMS
                if (rc != 0) return null;

                string prodStr = TrimNull(prodCode);
                string? sidStr = ctx == 4 ? null : TrimNull(sidBuf, (int)sidLen);

                uint valLen = (uint)valBuf.Length;
                if (MsiGetProductInfoExW(prodStr, sidStr, ctx, "LocalPackage", valBuf, ref valLen) == 0 && valLen > 0)
                {
                    referenced.Add(TrimNull(valBuf, (int)valLen));
                }
            }

            // 2. Patches (all states = 15)
            for (uint idx = 0; idx < 100_000; idx++)
            {
                uint sidLen = (uint)sidBuf.Length;
                uint rc = MsiEnumPatchesExW(null, effectiveSid, 7, 15, idx, patchCode, targetProdCode, out uint ctx, sidBuf, ref sidLen);
                if (rc == 259) break; // ERROR_NO_MORE_ITEMS
                if (rc != 0) return null;

                string patchStr = TrimNull(patchCode);
                string targetProdStr = TrimNull(targetProdCode);
                string? sidStr = ctx == 4 ? null : TrimNull(sidBuf, (int)sidLen);

                uint valLen = (uint)valBuf.Length;
                if (MsiGetPatchInfoExW(patchStr, targetProdStr, sidStr, ctx, "LocalPackage", valBuf, ref valLen) == 0 && valLen > 0)
                {
                    referenced.Add(TrimNull(valBuf, (int)valLen));
                }
            }

            return referenced;
        }
        catch
        {
            return null;
        }
    }

    private static string TrimNull(char[] buf, int maxLen = -1)
    {
        int len = maxLen >= 0 && maxLen <= buf.Length ? maxLen : buf.Length;
        for (int i = 0; i < len; i++)
        {
            if (buf[i] == '\0') return new string(buf, 0, i);
        }
        return new string(buf, 0, len);
    }

    private static HashSet<string>? TryEnumerateReferencedPackagesCom()
    {
        try
        {
            Type? wiType = Type.GetTypeFromProgID("WindowsInstaller.Installer");
            if (wiType == null) return null;
            object? wi = Activator.CreateInstance(wiType);
            if (wi == null) return null;

            var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            object? productsObj = wiType.InvokeMember("ProductsEx", BindingFlags.InvokeMethod, null, wi, ["", "", 7]);
            if (productsObj is System.Collections.IEnumerable products)
            {
                foreach (object prod in products)
                {
                    try
                    {
                        string? lp = prod.GetType().InvokeMember("InstallProperty", BindingFlags.InvokeMethod, null, prod, ["LocalPackage"]) as string;
                        if (!string.IsNullOrWhiteSpace(lp)) referenced.Add(lp);
                    }
                    catch { }
                }
            }

            object? patchesObj = wiType.InvokeMember("PatchesEx", BindingFlags.InvokeMethod, null, wi, ["", "", 7, 15]);
            if (patchesObj is System.Collections.IEnumerable patches)
            {
                foreach (object patch in patches)
                {
                    try
                    {
                        string? lp = patch.GetType().InvokeMember("PatchProperty", BindingFlags.InvokeMethod, null, patch, ["LocalPackage"]) as string;
                        if (!string.IsNullOrWhiteSpace(lp)) referenced.Add(lp);
                    }
                    catch { }
                }
            }

            return referenced;
        }
        catch
        {
            return null;
        }
    }

    private static string DetectMsiVendorTag(string path)
    {
        try
        {
            byte[] buf = new byte[65_536];
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65_536, FileOptions.SequentialScan);
            int read = fs.Read(buf, 0, buf.Length);
            string ascii = Encoding.ASCII.GetString(buf, 0, read);
            if (ascii.Contains("Adobe", StringComparison.OrdinalIgnoreCase) || ascii.Contains("Acrobat", StringComparison.OrdinalIgnoreCase))
                return "Adobe Acrobat DC";
            if (ascii.Contains("Electronic Arts", StringComparison.OrdinalIgnoreCase) || ascii.Contains("EA app", StringComparison.OrdinalIgnoreCase))
                return "Electronic Arts";
            if (ascii.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
                return "NVIDIA";
            if (ascii.Contains("Microsoft", StringComparison.OrdinalIgnoreCase))
                return "Microsoft";
        }
        catch { }
        return "Other Unreferenced Package";
    }

    public static DismStoreInfo ProbeDism()
    {
        try
        {
            var psi = new ProcessStartInfo("dism.exe", "/Online /Cleanup-Image /AnalyzeComponentStore")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p == null) return new(false, 0, 0, 0, 0, false);
            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(90_000);
            if (p.ExitCode != 0) return new(false, 0, 0, 0, 0, false);

            long ParseSizeLine(string prefix)
            {
                var m = Regex.Match(output, $@"{Regex.Escape(prefix)}\s*:\s*([\d\.]+)\s*(GB|MB|KB|bytes)", RegexOptions.IgnoreCase);
                if (!m.Success) return 0;
                double val = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                return m.Groups[2].Value.ToUpperInvariant() switch
                {
                    "GB" => (long)(val * 1024 * 1024 * 1024),
                    "MB" => (long)(val * 1024 * 1024),
                    "KB" => (long)(val * 1024),
                    _ => (long)val
                };
            }

            long reported = ParseSizeLine("Windows Explorer Reported Size of Component Store");
            long actual = ParseSizeLine("Actual Size of Component Store");
            long backups = ParseSizeLine("Backups and Disabled Features");
            int pkgCount = 0;
            var pm = Regex.Match(output, @"Number of Reclaimable Packages\s*:\s*(\d+)", RegexOptions.IgnoreCase);
            if (pm.Success) int.TryParse(pm.Groups[1].Value, out pkgCount);
            bool rec = Regex.IsMatch(output, @"Component Store Cleanup Recommended\s*:\s*Yes", RegexOptions.IgnoreCase);

            return new(true, reported, actual, backups, pkgCount, rec);
        }
        catch
        {
            return new(false, 0, 0, 0, 0, false);
        }
    }

    public static VssShadowInfo ProbeVss()
    {
        try
        {
            string out1 = "";
            string out2 = "";

            Parallel.Invoke(
                () =>
                {
                    using var p1 = Process.Start(new ProcessStartInfo("vssadmin.exe", "list shadowstorage")
                    {
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        CreateNoWindow = true
                    });
                    if (p1 != null)
                    {
                        out1 = p1.StandardOutput.ReadToEnd();
                        p1.WaitForExit(10_000);
                    }
                },
                () =>
                {
                    using var p2 = Process.Start(new ProcessStartInfo("vssadmin.exe", "list shadows")
                    {
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        CreateNoWindow = true
                    });
                    if (p2 != null)
                    {
                        out2 = p2.StandardOutput.ReadToEnd();
                        p2.WaitForExit(10_000);
                    }
                }
            );

            long ParseVss(string label)
            {
                var m = Regex.Match(out1, $@"{Regex.Escape(label)}:\s*([\d\.]+)\s*(GB|MB|KB)", RegexOptions.IgnoreCase);
                if (!m.Success) return 0;
                double val = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                return m.Groups[2].Value.ToUpperInvariant() switch
                {
                    "GB" => (long)(val * 1024 * 1024 * 1024),
                    "MB" => (long)(val * 1024 * 1024),
                    "KB" => (long)(val * 1024),
                    _ => 0
                };
            }

            long used = ParseVss("Used Shadow Copy Storage space");
            long alloc = ParseVss("Allocated Shadow Copy Storage space");
            long max = ParseVss("Maximum Shadow Copy Storage space");
            var dates = Regex.Matches(out2, @"creation time:\s*(.+)")
                .Select(m => m.Groups[1].Value.Trim())
                .ToList();

            return new(true, used, alloc, max, dates.Count, dates);
        }
        catch
        {
            return new(false, 0, 0, 0, 0, []);
        }
    }

    private static string NormalizeToken(string s) =>
        new(s.Where(char.IsLetterOrDigit).ToArray());

    private static DateTime MaxTime(DateTime a, DateTime b) => a > b ? a : b;

    private static long SumDirSafe(string dir)
    {
        long sum = 0;
        try
        {
            foreach (string f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                try { sum += new FileInfo(f).Length; } catch { }
            }
        }
        catch { }
        return sum;
    }

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiEnumProductsExW(
        string? szProductCode,
        string? szUserSid,
        uint dwContext,
        uint dwIndex,
        [Out] char[] szInstalledProductCode,
        out uint pdwInstalledContext,
        [Out] char[]? szSid,
        ref uint pcchSid);

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiGetProductInfoExW(
        string szProductCode,
        string? szUserSid,
        uint dwContext,
        string szProperty,
        [Out] char[]? lpValueBuf,
        ref uint pcchValueBuf);

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiEnumPatchesExW(
        string? szProductCode,
        string? szUserSid,
        uint dwContext,
        uint dwFilter,
        uint dwIndex,
        [Out] char[] szPatchCode,
        [Out] char[] szTargetProductCode,
        out uint pdwTargetProductContext,
        [Out] char[]? szTargetUserSid,
        ref uint pcchTargetUserSid);

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiGetPatchInfoExW(
        string szPatchCode,
        string szProductCode,
        string? szUserSid,
        uint dwContext,
        string szProperty,
        [Out] char[]? lpValueBuf,
        ref uint pcchValueBuf);
}
