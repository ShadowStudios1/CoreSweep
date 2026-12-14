using CoreSweep.Core.Apps;
using CoreSweep.Core.Cleaning;
using CoreSweep.Core.Models;
using CoreSweep.Setup;

namespace CoreSweep.Tests;

public sealed class CacheAndRemovalTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("CoreSweep-SafeReview-");
    private readonly HashSet<string> _running = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _protected = [];
    private string Local => Path.Combine(_root.FullName,"Local");
    private string Roaming => Path.Combine(_root.FullName,"Roaming");
    private AppCaches Finder() => new(Local,Roaming,()=>_running,()=>_protected,()=>[]);
    public void Dispose() => _root.Delete(true);

    private string Place(string relative)
    {
        string path = Path.Combine(_root.FullName,relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path,"sample");
        return path;
    }

    [Fact]
    public void CacheCleaningLimitsScopeAndDoesNotTouchPersonalData()
    {
        string cache = Place(@"Roaming\discord\Cache\Cache_Data\file");
        string session = Place(@"Roaming\discord\Local Storage\index");
        string unknown = Place(@"Roaming\Unrelated\Cache\notes.txt");
        string other = Place(@"Roaming\discord\GPUCache\another");
        // Stabilize timestamps on freshly-created nested NTFS directories before sampling metadata.
        var written = DateTime.UtcNow.AddDays(-1);
        File.SetLastWriteTimeUtc(cache,written);
        var leaf = Path.GetDirectoryName(cache)!;
        Directory.SetLastWriteTimeUtc(leaf,written);
        Directory.SetLastWriteTimeUtc(Path.GetDirectoryName(leaf)!,written);
        var finder = Finder();
        var app = Assert.Single(finder.Scan(new()).Apps);
        Assert.Equal(2,app.Folders.Length);
        var id = app.Folders.Single(f => f.Source=="Cache").Id;
        var result = finder.Clean([id],true,new(),new CleanupEngine(new AuditLogService(
            Path.Combine(_root.FullName,"testlog.json"))),_=>{});
        Assert.Equal(1,result.SucceededItemCount);
        Assert.False(File.Exists(cache));
        Assert.True(File.Exists(session) && File.Exists(unknown) && File.Exists(other));
        Assert.Throws<InvalidOperationException>(()=>finder.Validate([id],new()));
    }

    [Fact]
    public void MatchesNumberedProfilesAndBlocksShieldedBrowsers()
    {
        string path = Place(@"Local\Google\Chrome\User Data\Profile 2\Code Cache\file");
        Place(@"Local\Google\Chrome\User Data\Profile 2\Cookies");
        Place(@"Local\Google\Chrome\User Data\Unknown\Cache\work");
        _protected.Add(Path.Combine(Local,@"Google\Chrome\User Data"));
        var finder = Finder();
        var app = Assert.Single(finder.Scan(new()).Apps);
        Assert.NotNull(app.Blocked);
        var item = Assert.Single(app.Folders);
        Assert.Equal(Path.GetDirectoryName(path),item.Path);
        Assert.Throws<InvalidOperationException>(()=>finder.Validate([item.Id],new()));
    }

    [Fact]
    public void RejectsStaleFakeOrExcludedCacheAndAnAppThatJustOpened()
    {
        string file = Place(@"Roaming\Code\Cache\file");
        var finder = Finder();
        string Scan() => Assert.Single(finder.Scan(new()).Apps).Folders[0].Id;
        var id = Scan();
        File.AppendAllText(file,"new data");
        Assert.Throws<InvalidOperationException>(()=>finder.Validate([id],new()));
        id = Scan();
        _running.Add("Code");
        Assert.Throws<InvalidOperationException>(()=>finder.Validate([id],new()));
        Assert.NotNull(Assert.Single(finder.Scan(new()).Apps).Blocked);
        _running.Clear();
        id = Scan();
        Assert.Throws<InvalidOperationException>(()=>finder.Validate([file],new()));
        var exclusions = new ExclusionConfig { Rules = [new() { Pattern=file,MatchType="ExactPath" }] };
        Assert.Empty(finder.Scan(exclusions).Apps);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void SnapshotRemovalIsIndependentAndPreservesHeldData()
    {
        var files = new[] {Place(@"Local\Snapshots\scans-v1.sqlite"),Place(@"Local\Snapshots\scans-v1.sqlite-wal"),
            Place(@"Local\Snapshots\scans-v1.sqlite-shm"),Place(@"Local\Snapshots\scans-v1.sqlite-journal")};
        string saved = Place(@"Local\Recovery\copy.held"), personal = Place(@"Local\Snapshots\notes.txt"),
            preferences=Place(@"Roaming\exclusions.json"), history=Place(@"Local\activity.json"),
            log=Place(@"Roaming\logs\history.json"), web=Place(@"Local\WebView2\profile\cache"),
            installer=Place(@"Downloads\CoreSweep-Setup.exe"), other=Place(@"Downloads\readme.md");
        void Run(RemovalOptions options) => ProfileRemoval.RemoveFiles(options,Local,Roaming,[Path.Combine(_root.FullName,"Downloads")]);
        Run(new(false,false,false,false));
        Assert.All(files,p=>Assert.True(File.Exists(p)));
        Run(new(true,false,false,false));
        Assert.All(files,p=>Assert.False(File.Exists(p)));
        Assert.All(new[]{saved,personal,preferences,history,log,web,installer,other},p=>Assert.True(File.Exists(p)));
        Run(new(false,true,false,false));
        Assert.False(File.Exists(preferences) || File.Exists(web));
        Assert.True(File.Exists(history) && File.Exists(log) && File.Exists(installer));
        Run(new(true,true,true,true));
        Assert.False(File.Exists(history) || File.Exists(log) || File.Exists(installer));
        Assert.True(File.Exists(saved) && File.Exists(personal) && File.Exists(other));
    }
}
