using System.IO.Compression;
using System.Runtime.CompilerServices;
using CoreSweep.Core.Analysis;
using CoreSweep.Core.Cleaning;
using CoreSweep.Core.Models;
using CoreSweep.Core.Safety;
using CoreSweep.Core.Scanning;
using CoreSweep.Setup;

namespace CoreSweep.Tests;

public sealed class EngineTests : IDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("CoreSweep-Test-");
    public void Dispose() => _temp.Delete(true);

    private static ScannedVolumeTree Tree(params CompactTreeNode[] nodes) =>
        ScannedVolumeTree.BuildFromLinkedNodes(@"C:\Sample", "fixture", false, nodes, 0, 0, 0, 0);

    private static CompactTreeNode Dir(string name, int parent = -1) =>
        new() { Name = name, ParentIndex = parent, Flags = 1 };

    private static CompactTreeNode Entry(string name, int parent, int size, int age = 0) =>
        new()
        {
            Name = name,
            ParentIndex = parent,
            FileCount = 1,
            AllocatedBytes = size,
            LogicalBytes = size,
            LastModifiedUtcTicks = DateTime.UtcNow.AddDays(-age).Ticks
        };

    [Fact]
    public void CompactTreeExcludesDisconnectedCyclesAndLinkChildren()
    {
        Assert.True(Unsafe.SizeOf<CompactTreeNode>() <= 56);
        var tree = Tree(Dir("Sample"), Dir("loop1", 2), Dir("loop2", 1), Entry("orphan", 1, 12),
            new() { Name = "link", ParentIndex = 0, Flags = 3 }, Entry("hidden", 4, 130), Entry("real", 0, 13));
        Assert.Equal(13, tree.TotalAllocatedBytes);
        Assert.Single(tree.GetTopLargestFiles());
        Assert.Empty(tree.Search("hidden"));
        Assert.Empty(tree.Search("orphan"));
        Assert.True(tree.GetChildren(0).Single(n => n.Name == "link").IsProtected);
        Assert.Throws<ArgumentOutOfRangeException>(() => tree.ReconstructPath(1));
    }

    [Fact]
    public void SearchFilterPreservesOrdinalMatchingAndOrderingAcrossPages()
    {
        var nodes = new List<CompactTreeNode> { Dir("Sample") };
        for (int i = 1; i < 20000; i++) nodes.Add(Entry($"asset-{i}.ZIP", 0, i, i % 80));
        nodes.Add(Entry("Résumé-文档.xyz", 0, 20));
        var tree = Tree(nodes.ToArray());
        Assert.Equal("Résumé-文档.xyz", Assert.Single(tree.Search("SuMé-文")).Name);
        Assert.Equal("asset-19999.ZIP", tree.Search("aSsEt", 5).First().Name);
        Assert.Equal(2, tree.Search("", 10, 19998, 0, "files", "Archives").Count);
        Assert.Empty(tree.Search("asset", 50, olderDays: 90));
        Assert.Empty(tree.Search("asset", 50, kind: "folders"));
        Assert.Equal(19899, tree.GetChildren(0, offset: 100, limit: 3).First().AllocatedBytes);
        Assert.Equal(1, tree.GetChildren(0, descending: false, limit: 1).Single().AllocatedBytes);
        Assert.Equal(500, tree.Search("asset", int.MaxValue).Count);
        foreach (var query in new[] { "9", "zip", "SET-123", "XYZ", ".zi", "18.ZIP", "É", "文档", "NOPE" })
        {
            var expected = nodes.Skip(1).Where(n => n.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(n => n.AllocatedBytes).Take(33).Select(n => n.Name);
            Assert.Equal(expected, tree.Search(query, 33).Select(n => n.Name));
        }
    }

    [Fact]
    public void TraversalSupportsDeepPathsWithoutTruncation()
    {
        var nodes = new List<CompactTreeNode> { Dir("Sample") };
        for (int i = 0; i < 300; i++) nodes.Add(Dir("D", i));
        nodes.Add(Entry("bottom", 300, 50));
        var tree = Tree(nodes.ToArray());
        Assert.Equal(302, tree.GetBreadcrumb(301).Count);
        Assert.Equal(301, tree.FindNodeIdByPath(tree.ReconstructPath(301)));
        Assert.Equal(50, tree.TotalAllocatedBytes);
    }

    [Fact]
    public void RealScanCountsEveryBatchAndSeparatesReviewLeadsFromCleanup()
    {
        void WriteSample(string name, int mb, int age)
        {
            string path = Path.Combine(_temp.FullName, name);
            using (var file = File.Create(path)) file.SetLength(mb * 1048576L);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-age));
        }
        WriteSample("Pack.zip", 11, 42);
        WriteSample("Pack (1).zip", 11, 120);
        WriteSample("old.part", 9, 28);
        WriteSample("new.part", 9, 1);
        for (int i = 0; i < 270; i++)
        {
            var dir = _temp.CreateSubdirectory("folder" + i);
            File.WriteAllText(Path.Combine(dir.FullName, "one.txt"), "ok");
        }
        var service = new ScanService();
        var summary = service.ScanDriveOrFolder(_temp.FullName, "real");
        Assert.Equal(274, summary.TotalFiles);
        Assert.Equal(270, summary.TotalDirectories);
        Assert.Equal(summary.TotalAllocatedBytes, summary.FileTypes.Sum(b => b.Bytes));
        Assert.Equal(summary.TotalFiles, summary.AgeBands.Sum(b => b.Files));
        Assert.Equal(2, summary.Insights.Count);
        var pair = summary.Insights.FindIndex(i => i.CanCompare);
        Assert.True(service.CompareCopies("real", pair));
        using (var changed = File.OpenWrite(Path.Combine(_temp.FullName, "Pack.zip")))
        {
            changed.Seek(-1, SeekOrigin.End);
            changed.WriteByte(1);
        }
        Assert.False(service.CompareCopies("real", pair));
        Assert.Throws<InvalidOperationException>(() => service.CompareCopies("stale", pair));
        Assert.Equal(2, summary.Insights.First(x => x.Title == "Possible copies").Items.Count);
        Assert.Equal("old.part", summary.Insights.First(x => x.Title == "Unfinished downloads").Items.Single().Name);
        var report = new IntelligentAnalyzer().Analyze(service.CurrentTree!, new ExclusionConfig(), false);
        Assert.Equal(0, report.TotalReclaimableBytes);
        Assert.Equal(0, report.SystemSnapshot.InstalledAppCount);
    }

    [Fact]
    public void CancelDuringCompletionCannotPublishStaleTree()
    {
        var service = new ScanService();
        Assert.ThrowsAny<OperationCanceledException>(() => service.ScanDriveOrFolder(_temp.FullName, "cancel",
            onProgress: progress => { if (progress.IsComplete) service.CancelActiveScan(); }));
        Assert.Null(service.CurrentTree);
    }

    [Fact]
    public void RecyclingNeverFallsThroughToClearChildren()
    {
        string path = Path.Combine(_temp.FullName, "keep.txt");
        File.WriteAllText(path, "keep");
        var candidate = new CleanupCandidate { Id = "test", Path = _temp.FullName, IsDirectory = true, CleanActionType = "ClearChildren" };
        var engine = new CleanupEngine(new AuditLogService(Path.Combine(_temp.FullName, "audit.json")));
        var result = engine.Execute([candidate], new ExclusionConfig(), false);
        Assert.Equal(1, result.BlockedBySafetyCount);
        Assert.Equal("keep", File.ReadAllText(path));
        Assert.False(CleanupEngine.CanRecycle(new() { CleanActionType = "DeletePath", Path = new string('x', 260) }));
    }

    [Fact]
    public void ParentSelectionCannotRemoveExcludedChildren()
    {
        var dir = _temp.CreateSubdirectory("cache");
        File.WriteAllText(Path.Combine(dir.FullName, "data.keep"), "keep");
        var cfg = new ExclusionConfig { Rules = [new() { Pattern = dir.FullName + @"\*.keep", MatchType = "Glob" }] };
        Assert.False(SafetyGuard.CheckContents(_temp.FullName, cfg).IsAllowed);
        cfg.Rules = [new() { Pattern = dir.FullName, MatchType = "PathPrefix" }];
        Assert.False(SafetyGuard.ValidateDeletionTarget(_temp.FullName, false, cfg).IsAllowed);
    }

    [Fact]
    public void RejectsIncompleteFixupTables()
    {
        var record = new byte[1024];
        record[4] = 48;
        record[6] = 2;
        Assert.False(NtfsMftScanner.ApplyUsaFixup(record, 512));
        Assert.Empty(NtfsMftScanner.DecodeDataRuns(new byte[20] { 0x19, 1, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0 }));
    }

    [Fact]
    public void UpdaterStagesAndRollsBackWithoutTouchingUnmanagedFiles()
    {
        string destination = Path.Combine(_temp.FullName, "CoreSweep");
        string setup = Path.Combine(_temp.FullName, "setup.exe");
        File.WriteAllText(setup, "setup");
        void Update(string name, bool fail = false)
        {
            using var memory = new MemoryStream();
            using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var rel in new[] { "CoreSweep.exe", "CoreSweep.dll", "wwwroot/index.html", $"wwwroot/assets/index-{name}.js" })
                {
                    using var writer = new StreamWriter(archive.CreateEntry(rel).Open());
                    writer.Write($"assets/index-{name}.js");
                }
            }
            memory.Position = 0;
            PayloadUpdate.Apply(memory, destination, setup, _ => { if (fail) throw new IOException("Simulated commit failure"); });
        }

        Update("aaaaaaaa");
        string keep = Path.Combine(destination, "notes.txt");
        File.WriteAllText(keep, "keep");
        string exe = Path.Combine(destination, "CoreSweep.exe");
        string oldAsset = Path.Combine(destination, "wwwroot/assets/index-aaaaaaaa.js");
        Assert.Throws<IOException>(() => Update("bbbbbbbb", true));
        Assert.True(File.Exists(oldAsset));
        Assert.Contains("aaaaaaaa", File.ReadAllText(exe));
        Update("cccccccc");
        Assert.Contains("cccccccc", File.ReadAllText(exe));
        Assert.False(File.Exists(oldAsset));
        Assert.Equal("keep", File.ReadAllText(keep));
        Assert.Empty(Directory.EnumerateDirectories(destination, ".update-*"));
        Assert.Throws<IOException>(() => PayloadUpdate.ValidateLocation(_temp.FullName));
        Assert.Throws<IOException>(() => PayloadUpdate.ValidateLocation(@"C:\"));
    }
}
