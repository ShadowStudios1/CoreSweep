using CoreSweep.Core;
using CoreSweep.Core.Apps;
using CoreSweep.Core.Models;
using CoreSweep.Core.Safety;
using CoreSweep.Core.Scanning;

namespace CoreSweep.Tests;

public sealed class LibraryTests : IDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("CoreSweep-Copies-");
    private readonly ScanService _scanner = new();
    private readonly ExclusionConfig _config = new();
    private readonly CopyFinder _finder;
    private readonly string _saved, _other;

    public LibraryTests()
    {
        _finder = new CopyFinder(_temp.FullName);
        string root = _temp.CreateSubdirectory("Sample").FullName;
        _saved = Path.Combine(root,"Photo.jpg");
        _other = Path.Combine(root,"Photo (1).jpg");
        var bytes = new byte[70000];
        File.WriteAllBytes(_saved, bytes);
        File.WriteAllBytes(_other, bytes);
        bytes[^1] = 1;
        File.WriteAllBytes(Path.Combine(root,"Photo v2.jpg"), bytes);
        _scanner.ScanDriveOrFolder(root,"fixture",false);
    }

    public void Dispose()
    {
        _scanner.Dispose();
        _temp.Delete(true);
    }

    private CopyItem[] Find(bool variants = false) =>
        Assert.Single(_finder.Find(_scanner.CurrentTree!,1,variants,_config,default).Groups).Items;

    [Fact]
    public void SamePrefixDoesNotQualifyAndRestoreNeverOverwrites()
    {
        var pair = Find();
        Assert.Equal(2, pair.Length);
        Assert.Equal(_saved, pair[0].Path);
        var held = _finder.Hold(pair[1].Id,pair[0].Id,30,_config);
        Assert.False(File.Exists(_other));
        Assert.True(File.Exists(_saved));
        Assert.Single(_finder.List());
        File.WriteAllText(_other,"new work");
        Assert.Throws<IOException>(() => _finder.Release(held.Id,false,_config));
        Assert.Equal("new work", File.ReadAllText(_other));
        File.Delete(_other);
        Assert.Empty(new CopyFinder(_temp.FullName).Release(held.Id,false,_config));
        Assert.Equal(File.ReadAllBytes(_saved), File.ReadAllBytes(_other));
    }

    [Fact]
    public void RejectsStaleKeeperAndNameOnlyMatches()
    {
        var pair = Find();
        using (var f = File.OpenWrite(_saved)) f.WriteByte(1);
        Assert.Throws<IOException>(() => _finder.Hold(pair[1].Id,pair[0].Id,7,_config));
        var variants = Find(true);
        Assert.Equal(3, variants.Length);
        Assert.Throws<IOException>(() => _finder.Hold(variants[1].Id,variants[0].Id,7,_config));
        Assert.True(File.Exists(_other));
    }

    [Fact]
    public void CancellationAndExclusionsAreEnforced()
    {
        Assert.Throws<OperationCanceledException>(() =>
            _finder.Find(_scanner.CurrentTree!,1,false,_config,new CancellationToken(true)));
        _config.Rules.Add(new() { MatchType = "ExactPath", Pattern = _other });
        Assert.Empty(_finder.Find(_scanner.CurrentTree!,1,false,_config,default).Groups);
        Assert.False(SafetyGuard.ValidateDeletionTarget(Path.Combine(Workspace.Local,"Recovery","a.held"),false,_config).IsAllowed);
    }

    [Fact]
    public void SimilarImagesAreNeverEligibleForRecovery()
    {
        ulong[] hashes = [0x8001, 0x8011, ulong.MaxValue];
        int i = 0;
        var group = Assert.Single(_finder.Find(_scanner.CurrentTree!,1,false,_config,default,_ => hashes[i++]).Groups);
        Assert.False(group.Exact);
        Assert.Equal(2,group.Items.Length);
        Assert.Throws<IOException>(() => _finder.Hold(group.Items[0].Id, group.Items[1].Id, 7, _config));
    }

    [Fact]
    public void CacheRulesMatchOnlyIndexedNames()
    {
        var folder = _temp.CreateSubdirectory("CreativeCache");
        File.WriteAllBytes(Path.Combine(folder.FullName,"index.bin"),new byte[2000000]);
        _scanner.ScanDriveOrFolder(_temp.FullName,"cache",false);
        var tree = _scanner.CurrentTree!;
        Assert.Throws<ArgumentException>(() => tree.InspectCaches([@"..\CreativeCache"],_config));
        Assert.Equal(folder.FullName,Assert.Single(tree.InspectCaches(["creativecache"],_config)).Path);
        Assert.Empty(tree.InspectCaches([],_config));
    }

    [Fact]
    public void MonitorDefaultsToUsageAndResetPreservesOptOutAndUnrelatedFiles()
    {
        var monitor = new ActivityMonitor(_temp.FullName);
        Assert.False(monitor.State().Running);
        Assert.True(monitor.State().Options.Usage);
        File.WriteAllText(Path.Combine(_temp.FullName,"catalog.json"),"[]");
        var reset = monitor.Configure(false,null,1,true);
        Assert.Equal(5,reset.Options.Minutes);
        Assert.False(new ActivityMonitor(_temp.FullName).State().Options.Usage);
        Assert.False(File.Exists(Path.Combine(_temp.FullName,"catalog.json")));
        Assert.True(File.Exists(_other));
    }
}
