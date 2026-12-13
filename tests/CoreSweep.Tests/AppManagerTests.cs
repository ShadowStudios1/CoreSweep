using CoreSweep.Core.Apps;
using CoreSweep.Core.Models;

namespace CoreSweep.Tests;

public sealed class AppManagerTests : IDisposable
{
    private readonly DirectoryInfo _base = Directory.CreateTempSubdirectory("CoreSweep-Apps-");
    private readonly InstalledApp _app = new("product", "Studio Mix", "Studio Science", "2", 5000,
        "You", false, @"C:\Programs\Studio Mix", @"C:\Programs\Studio Mix\Studio.exe", null);

    public void Dispose() => _base.Delete(true);

    [Fact]
    public void UserAssistRequiresValidRecordAndDate()
    {
        Assert.Equal(@"C:\Apps\Studio.exe", AppActivity.Decode(@"P:\Nccf\Fghqvb.rkr"));
        var now = DateTimeOffset.UtcNow;
        byte[] data = new byte[72];
        Assert.Null(AppActivity.Timestamp(data, now));
        BitConverter.GetBytes(now.ToFileTime()).CopyTo(data, 60);
        Assert.Equal(now.ToUnixTimeMilliseconds(), AppActivity.Timestamp(data, now));
        Assert.Null(AppActivity.Timestamp(data, now.AddDays(-1)));
        Assert.Null(AppActivity.Timestamp(data[..68], now));
    }

    [Fact]
    public void MatchesLatestObservedLaunchIgnoringUninstallerAndUnrelatedSiblings()
    {
        var history = new Dictionary<string, long>
        {
            [_app.Icon] = 20, [_app.Root + @"\bin\studio.exe"] = 40,
            [_app.Root + @"\unins000.exe"] = 120, [_app.Root + @" Pro\studio.exe"] = 200
        };
        var unknown = _app with { Id = "2", Root = "", Icon = "" };
        var rows = AppActivity.Match([_app, unknown], history, [_app.Icon]);
        Assert.True(rows[0].Running);
        Assert.Equal(40, rows[0].LastLaunch);
        Assert.Null(rows[1].LastLaunch);
        Assert.False(rows[1].Running);
        var ambiguous = AppActivity.Match([_app, _app with { Id = "3" }], history, []);
        Assert.All(ambiguous, app => Assert.Null(app.LastLaunch));
    }

    [Theory]
    [InlineData("cmd.exe /c anything")]
    [InlineData(@"\\server\apps\uninstall.exe")]
    [InlineData(@"C:\Apps\uninstall.exe /S")]
    [InlineData(@"C:\Apps\Update.exe")]
    [InlineData(@"C:\Apps\uninstall.exe && more")]
    [InlineData(@"C:\Program Files\Ambiguous\uninst.exe")]
    [InlineData(@"..\unins000.exe")]
    public void UnsupportedCommandsUseSettings(string raw) =>
        Assert.Null(AppCatalog.Parse(raw, "", false, false));

    [Fact]
    public void ChoosesInteractiveUninstallerOrKnownMsiProduct()
    {
        var path = @"""C:\Program Files\Studio Mix\unins000.exe""";
        Assert.Equal(path.Trim('"'), AppCatalog.Parse(path, "", false, false)?.File);
        Assert.Null(AppCatalog.Parse(path, "", false, true));
        var code = Guid.NewGuid().ToString("B");
        var msi = AppCatalog.Parse("unused", code, true, false)!;
        Assert.Equal("/x " + code, msi.Arguments);
        Assert.Equal(Path.Combine(Environment.SystemDirectory, "msiexec.exe"), msi.File);
    }

    [Fact]
    public void OnlyRemovedAppsAndIssuedUnchangedFoldersCanBeRecycled()
    {
        var product = _base.CreateSubdirectory(_app.Name);
        var file = Path.Combine(product.FullName, "cache.bin");
        File.WriteAllText(file, "sample");
        _base.CreateSubdirectory(_app.Name + " Pro");
        _base.CreateSubdirectory(_app.Publisher);
        List<InstalledApp> installed = [_app];
        HashSet<string> running = [];
        int launches = 0;
        List<CleanupCandidate> recycled = [];
        var manager = new AppManager(() => installed, _ => launches++, () => running,
            () => [_base.FullName], (items, _) => { recycled.AddRange(items); return new(); });
        manager.Inventory();
        Assert.Throws<InvalidOperationException>(() => manager.Start("bad-id"));
        installed = [_app with { Version = "3" }];
        Assert.Throws<InvalidOperationException>(() => manager.Start(_app.Id));
        installed = [_app];
        manager.Start(_app.Id);
        Assert.Equal(1, launches);
        Assert.Throws<InvalidOperationException>(() => manager.Check(new()));
        installed = [];
        running.Add(_app.Icon);
        Assert.Throws<InvalidOperationException>(() => manager.Check(new()));
        running.Clear();
        AppFolder Scan() => Assert.Single(manager.Check(new()).Review!.Folders!);
        var folder = Scan();
        Assert.Equal(product.FullName, folder.Path);
        Assert.Equal(6, folder.Bytes);
        Assert.Throws<InvalidOperationException>(() => manager.Recycle([file], new()));
        File.AppendAllText(file, "change");
        Assert.Throws<InvalidOperationException>(() => manager.Recycle([folder.Id], new()));
        var newer = Scan();
        Assert.Throws<InvalidOperationException>(() => manager.Recycle([newer.Id],
            new() { Rules = [new() { Pattern = file }] }));
        installed = [_app];
        Assert.Throws<InvalidOperationException>(() => manager.Recycle([newer.Id], new()));
        installed = [];
        Assert.Empty(recycled);
        manager.Recycle([newer.Id], new());
        Assert.Equal(product.FullName, Assert.Single(recycled).Path);
        Assert.Throws<InvalidOperationException>(() => manager.Recycle([newer.Id], new()));
        manager.Dismiss();
        Assert.Throws<InvalidOperationException>(() => manager.Check(new()));
    }

    [Fact]
    public void ProtectsGenericNamesSharedLocationsAndMarkers()
    {
        var dir = _base.CreateSubdirectory(_app.Name);
        _base.CreateSubdirectory("Packages");
        List<AppFolder> Find(InstalledApp app, params InstalledApp[] others) =>
            AppResidue.Find(app, [.. others], [], new(), [_base.FullName]);
        Assert.Empty(Find(_app with { Name = "Packages" }));
        Assert.Empty(Find(_app with { Name = @"..\Studio Mix" }));
        Assert.Empty(Find(_app with { Shared = true }));
        Assert.Empty(Find(_app, _app with { Name = "Other", Root = dir.FullName }));
        Assert.Empty(Find(_app, _app with { Name = "Studio Mix (x64)" }));
        var exe = Path.Combine(dir.FullName, "studio.exe");
        File.WriteAllText(exe, "still installed");
        Assert.Empty(Find(_app with { Icon = exe }));
        dir.CreateSubdirectory("_KEEP");
        Assert.Empty(Find(_app));
    }
}
