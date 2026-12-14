using CoreSweep.Core.Cleaning;
using CoreSweep.Core.Models;
using CoreSweep.Core.Safety;

namespace CoreSweep.Core.Apps;

public sealed record AppReview(InstalledApp App, List<AppFolder>? Folders);
public sealed record AppInventory(List<InstalledApp> Apps, AppReview? Review);

// One outstanding review per window. The bridge serializes mutations and accepts only issued IDs.
public sealed class AppManager
{
    private readonly Func<List<InstalledApp>> _load;
    private readonly Action<InstalledApp> _launch;
    private readonly Func<HashSet<string>> _running;
    private readonly Func<IEnumerable<string>> _roots;
    private readonly Func<List<CleanupCandidate>, ExclusionConfig, CleanExecutionResult> _recycle;
    private List<InstalledApp> _apps = [];
    private AppReview? _review;

    public AppManager(CleanupEngine engine) : this(AppActivity.Load, AppCatalog.Start, AppActivity.Running,
        AppResidue.Roots, (items, config) => engine.Execute(items, config, permanentDelete: false)) { }

    internal AppManager(Func<List<InstalledApp>> load, Action<InstalledApp> launch, Func<HashSet<string>> running,
        Func<IEnumerable<string>> roots, Func<List<CleanupCandidate>, ExclusionConfig, CleanExecutionResult> recycle)
    {
        _load = load;
        _launch = launch;
        _running = running;
        _roots = roots;
        _recycle = recycle;
    }

    public AppInventory Inventory() => new(_apps = _load(), _review);

    public IEnumerable<(string Path, int Index)> Icons(string id)
    {
        var app = _apps.FirstOrDefault(a => a.Id == id);
        if (app == null) yield break;
        if (app.Icon.Length > 0) yield return (app.Icon, app.IconIndex);
        foreach (var file in ProductIcons.Find(app.Name, app.Root)) yield return (file, 0);
    }

    public object Measure(string id)
    {
        var app = _apps.Single(a => a.Id == id);
        string name = AppResidue.Product(app.Name);
        long installed = 0, data = 0, cache = 0;
        int visited = 0;
        bool partial = false;
        var roots = new HashSet<string>(AppCatalog.Names);
        bool Local(string p) => Path.IsPathFullyQualified(p) && !p.StartsWith(@"\\") && p.Length > 3;
        bool shared = app.Shared || Local(app.Root) && _apps.Any(a => a.Id != id && Local(a.Root)
            && (SafetyGuard.IsPathOrSubpath(a.Root, app.Root) || SafetyGuard.IsPathOrSubpath(app.Root, a.Root)));
        if (!shared && Local(app.Root)) roots.Add(app.Root);
        if (AppResidue.Specific(name) && !shared)
        foreach (var root in _roots().Where(Local))
        {
            roots.Add(Path.Combine(root, name));
            if (AppResidue.Specific(app.Publisher)) roots.Add(Path.Combine(root, app.Publisher, name));
        }
        var seen = new HashSet<string>(AppCatalog.Names);
        var pending = new Stack<(string path, bool program, bool cached)>();
        foreach (var root in roots.Where(Directory.Exists))
        {
            try { Scanning.FastWin32Scanner.CheckRoot(root); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { partial = true; continue; }
            pending.Push((root, AppCatalog.Names.Equals(root, app.Root), false));
        }
        while (pending.TryPop(out var current))
        {
            if (!seen.Add(current.path)) continue;
            try
            {
                foreach (var f in new DirectoryInfo(current.path).EnumerateFileSystemInfos())
                {
                    if (++visited > 100000) { partial = true; pending.Clear(); break; }
                    if ((f.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0) { partial = true; continue; }
                    if (f is DirectoryInfo) pending.Push((f.FullName, current.program, current.cached ||
                        f.Name.ToLowerInvariant() is "cache" or "gpucache" or "code cache" or "caches" or "shadercache"));
                    else if (f is FileInfo file)
                    {
                        if (current.cached) cache += file.Length;
                        else if (current.program) installed += file.Length;
                        else data += file.Length;
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { partial = true; }
        }
        return new { installed, data, cache, partial, shared, missing = Local(app.Root) && !Directory.Exists(app.Root) };
    }

    public AppReview Start(string id)
    {
        if (_review != null) throw new InvalidOperationException("Finish or dismiss the previous review first.");
        var app = _apps.SingleOrDefault(a => a.Id == id);
        var current = _load().SingleOrDefault(a => a.Id == id);
        if (app == null || current != app)
            throw new InvalidOperationException("App details or activity changed. Refresh the list before continuing.");
        if (app.Running) throw new InvalidOperationException("Close the app and refresh first.");
        _launch(app);
        return _review = new(app, null);
    }

    public bool Dismiss()
    {
        _review = null;
        return true;
    }

    private List<AppFolder> Verify(InstalledApp app, ExclusionConfig config)
    {
        _apps = _load();
        if (AppCatalog.StillRegistered(app) || _apps.Any(a => a.Id == app.Id || AppCatalog.Names.Equals(a.Name, app.Name) ||
            (app.Root != "" && AppCatalog.Names.Equals(a.Root, app.Root))))
            throw new InvalidOperationException("The app or a matching installation is still registered. Finish setup and retry, or dismiss if you cancelled.");
        var running = _running();
        if (running.Any(p => AppCatalog.Names.Equals(p, app.Icon) ||
            (app.Root != "" && SafetyGuard.IsPathOrSubpath(p, app.Root))))
            throw new InvalidOperationException("The app or its uninstaller is still running. Close it and retry.");
        return AppResidue.Find(app, _apps, running, config, _roots());
    }

    public AppInventory Check(ExclusionConfig config)
    {
        var app = _review?.App ?? throw new InvalidOperationException("Start an uninstall first.");
        _review = new(app, null);
        _review = new(app, Verify(app, config));
        return new(_apps, _review);
    }

    public CleanExecutionResult Recycle(string[] ids, ExclusionConfig config)
    {
        if (_review?.Folders is not { } issued || ids.Length == 0)
            throw new InvalidOperationException("Scan and select folders first.");
        var selected = issued.Where(f => ids.Contains(f.Id)).ToList();
        if (selected.Count != ids.Length) throw new InvalidOperationException("Selection expired. Scan again.");
        var fresh = Verify(_review.App, config);
        if (selected.Any(old => !fresh.Any(f => f.Path == old.Path && f.Stamp == old.Stamp)))
            throw new InvalidOperationException("A folder changed or is now protected. Scan again before recycling.");
        _review = new(_review.App, null);
        return _recycle(selected.Select(f => f.Candidate()).ToList(), config);
    }
}
