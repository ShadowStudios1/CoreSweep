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
