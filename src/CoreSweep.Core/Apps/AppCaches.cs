using System.Diagnostics;
using System.Text.Json.Serialization;
using CoreSweep.Core.Analysis;
using CoreSweep.Core.Cleaning;
using CoreSweep.Core.Models;
using CoreSweep.Core.Safety;

namespace CoreSweep.Core.Apps;

public sealed record AppCache(string Name, string Category, string? Blocked, AppFolder[] Folders,
    [property: JsonIgnore] string ProcessName, [property: JsonIgnore] InstalledApp? Registration);
public sealed record CacheInventory(List<AppCache> Apps, int Skipped);

public sealed class AppCaches
{
    private readonly string _local, _roaming;
    private readonly Func<HashSet<string>> _running;
    private readonly Func<IEnumerable<string>> _protected;
    private readonly Func<List<InstalledApp>> _catalog;
    private List<AppCache> _issued = [];

    public AppCaches() : this(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Running, Protected, AppCatalog.Read) { }

    internal AppCaches(string local, string roaming, Func<HashSet<string>> running,
        Func<IEnumerable<string>> protectedPaths, Func<List<InstalledApp>> catalog)
        => (_local, _roaming, _running, _protected, _catalog) = (local, roaming, running, protectedPaths, catalog);

    private static HashSet<string> Running()
    {
        var names = new HashSet<string>(AppCatalog.Names);
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try { names.Add(process.ProcessName); }
                catch (InvalidOperationException) { }
            }
        }
        return names;
    }

    private static IEnumerable<string> Protected()
    {
        var probe = new SystemProbe();
        probe.RefreshSafety();
        return probe.Browsers.Where(b => b.IsInstalled && b.IsDefaultOrActive).Select(b => b.LocalOrRoamingRoot);
    }

    private sealed record Rule(string Name, string Process, string Category, string Root, string[] Leaves, bool Profiles = false);

    // Fixed subdirectories only. Never select cookies, IndexedDB, sessions, offline media or an entire profile.
    private IEnumerable<Rule> Rules()
    {
        string[] web = ["Cache", "Code Cache", "GPUCache"];
        string Local(string path) => Path.Combine(_local, path);
        string Roaming(string path) => Path.Combine(_roaming, path);
        yield return new("Google Chrome", "chrome", "Browser", Local(@"Google\Chrome\User Data"), web, true);
        yield return new("Microsoft Edge", "msedge", "Browser", Local(@"Microsoft\Edge\User Data"), web, true);
        yield return new("Brave", "brave", "Browser", Local(@"BraveSoftware\Brave-Browser\User Data"), web, true);
        yield return new("Vivaldi", "vivaldi", "Browser", Local(@"Vivaldi\User Data"), web, true);
        yield return new("Mozilla Firefox", "firefox", "Browser", Local(@"Mozilla\Firefox\Profiles"), ["cache2"], true);
        yield return new("Opera GX", "opera", "Browser", Local(@"Opera Software\Opera GX Stable"), web);
        yield return new("Discord", "Discord", "Messaging", Roaming("discord"), web);
        yield return new("Slack", "slack", "Messaging", Roaming("Slack"), web);
        yield return new("Microsoft Teams", "Teams", "Messaging", Roaming(@"Microsoft\Teams"), web);
        yield return new("Microsoft Teams", "ms-teams", "Messaging",
            Local(@"Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView\Default"), web);
        yield return new("Microsoft Visual Studio Code", "Code", "Development", Roaming("Code"), web);
        yield return new("Cursor", "Cursor", "Development", Roaming("Cursor"), web);
        yield return new("Obsidian", "Obsidian", "Productivity", Roaming("obsidian"), web);
        yield return new("Notion", "Notion", "Productivity", Roaming("Notion"), web);
        yield return new("Figma", "Figma", "Design", Roaming("Figma"), web);
        yield return new("Steam", "steam", "Games", Local(@"Steam\htmlcache"), web);
        yield return new("Epic Games Launcher", "EpicGamesLauncher", "Games", Local(@"EpicGamesLauncher\Saved\webcache"), web);
        yield return new("Spotify", "Spotify", "Music", Local(@"Spotify\Browser"), web);
    }

    private static IEnumerable<string> Profiles(Rule rule)
    {
        if (!rule.Profiles) return [rule.Root];
        return Directory.EnumerateDirectories(rule.Root).Where(path =>
        {
            string name = Path.GetFileName(path);
            if (rule.Process == "firefox") return name.Contains(".default", StringComparison.OrdinalIgnoreCase);
            return name == "Default" || (name.StartsWith("Profile ", StringComparison.Ordinal)
                && int.TryParse(name.AsSpan(8), out _));
        }).Take(64).ToArray();
    }

    public CacheInventory Scan(ExclusionConfig config)
    {
        _issued = [];
        var running = _running();
        var browserRoots = config.ProtectActiveBrowsers ? _protected().ToList() : [];
        var catalog = _catalog();
        int skipped = 0;
        foreach (var rule in Rules())
        {
            if (!Path.IsPathFullyQualified(rule.Root) || !Directory.Exists(rule.Root)) continue;
            var folders = new List<AppFolder>();
            try
            {
                Scanning.FastWin32Scanner.CheckRoot(rule.Root);
                foreach (string profile in Profiles(rule))
                foreach (string leaf in rule.Leaves)
                {
                    string path = Path.Combine(profile, leaf);
                    if (!Directory.Exists(path)) continue;
                    var item = AppResidue.Measure(path, leaf, config);
                    if (item == null || path.Length >= 245) { skipped++; continue; }
                    if (item.Bytes > 0) folders.Add(item);
                }
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException) { skipped++; }
            if (folders.Count == 0) continue;
            var app = catalog.FirstOrDefault(a => AppCatalog.Names.Equals(Path.GetFileNameWithoutExtension(a.Icon),rule.Process))
                ?? catalog.FirstOrDefault(a => AppCatalog.Names.Equals(a.Name, rule.Name) ||
                    a.Name.StartsWith(rule.Name + " (",StringComparison.OrdinalIgnoreCase));
            string? reason = running.Contains(rule.Process) ? "Close this app and refresh." :
                folders.Any(f => !SafetyGuard.ValidateDeletionTarget(f.Path,false,config,browserRoots).IsAllowed)
                    ? "Protected browser. Use its own Clear browsing data menu." : null;
            _issued.Add(new(rule.Name, rule.Category, reason, folders.ToArray(), rule.Process, app));
        }
        return new(_issued.OrderByDescending(a => a.Folders.Sum(f => f.Bytes)).ToList(), skipped);
    }

    public IEnumerable<(string Path, int Index)> Icons(string id)
    {
        var app = _issued.FirstOrDefault(a => a.Folders[0].Id == id);
        if (app == null) yield break;
        if (app.Registration is { Icon.Length: > 0 } registered) yield return (registered.Icon, registered.IconIndex);
        foreach (var file in ProductIcons.Find(app.Name, app.Registration?.Root, app.ProcessName)) yield return (file, 0);
    }

    internal List<CleanupCandidate> Validate(string[] ids, ExclusionConfig config)
    {
        var selected = ids.ToHashSet(StringComparer.Ordinal);
        var previous = _issued;
        _issued = [];
        var targets = new List<CleanupCandidate>();
        if (ids.Length == 0 || selected.Count != ids.Length) throw new InvalidOperationException("Select cache folders again.");
        var browsers = config.ProtectActiveBrowsers ? _protected().ToList() : [];
        foreach (var app in previous)
        foreach (var folder in app.Folders.Where(f => selected.Contains(f.Id)))
        {
            if (app.Blocked != null || !SafetyGuard.ValidateDeletionTarget(folder.Path,false,config,browsers).IsAllowed
                || AppResidue.Measure(folder.Path,folder.Source,config)?.Stamp != folder.Stamp)
                throw new InvalidOperationException("A cache changed or is protected. Refresh and review your selection.");
            targets.Add(new CleanupCandidate {
                Id = folder.Id, Title = app.Name + " · " + folder.Source, Path = folder.Path, IsDirectory = true,
                FileCount = folder.Files, Bytes = folder.Bytes, CleanActionType = "DeletePath",
                Category = nameof(CleanupCategory.PackageAndIdeCaches), Tier = nameof(CleanupTier.ReviewOptional)
            });
        }
        if (targets.Count != ids.Length) throw new InvalidOperationException("Cache selection expired. Refresh and try again.");
        var running = _running();
        if (previous.Any(a => running.Contains(a.ProcessName) && a.Folders.Any(f => selected.Contains(f.Id))))
            throw new InvalidOperationException("A selected app is open. Close it and refresh first.");
        return targets;
    }

    public CleanExecutionResult Clean(string[] ids, bool permanent, ExclusionConfig config, CleanupEngine engine,
        Action<CleanProgressEvent> progress) => engine.Execute(Validate(ids,config),config,permanent,onProgress:progress);
}
