using CoreSweep.Core.Analysis;
using CoreSweep.Core.Cleaning;
using CoreSweep.Core.Models;
using CoreSweep.Core.Safety;
using CoreSweep.Core.Scanning;
using CoreSweep.Setup;
using System.IO.Compression;

namespace CoreSweep.Tests;

public class SafetyGuardTests
{
    [Theory]
    [InlineData(@"C:\Windows\System32")]
    [InlineData(@"C:\Windows\System32\drivers")]
    [InlineData(@"C:\Windows\WinSxS")]
    [InlineData(@"C:\Windows\WinSxS\amd64_test")]
    [InlineData(@"C:\hiberfil.sys")]
    [InlineData(@"C:\pagefile.sys")]
    [InlineData(@"C:\Users")]
    [InlineData(@"C:\")]
    [InlineData(@"relative\path")]
    [InlineData(@"C:\Temp\*")]
    public void BlocksCriticalSystemAndInvalidPaths(string path)
    {
        var result = SafetyGuard.ValidateDeletionTarget(path, false, new ExclusionConfig());
        Assert.False(result.IsAllowed);
        Assert.NotNull(result.BlockReason);
    }

    [Fact]
    public void BlocksDirectWindowsInstallerUnlessVerified()
    {
        string patch = @"C:\Windows\Installer\12345.msp";
        var denied = SafetyGuard.ValidateDeletionTarget(patch, false, new ExclusionConfig(), allowVerifiedInstallerFile: false);
        Assert.False(denied.IsAllowed);

        var allowed = SafetyGuard.ValidateDeletionTarget(patch, false, new ExclusionConfig(), allowVerifiedInstallerFile: true);
        Assert.True(allowed.IsAllowed);

        // Even with allowVerifiedInstallerFile=true, deleting the folder itself is always blocked
        var folderDenied = SafetyGuard.ValidateDeletionTarget(@"C:\Windows\Installer", false, new ExclusionConfig(), allowVerifiedInstallerFile: true);
        Assert.False(folderDenied.IsAllowed);
    }

    [Fact]
    public void BlocksUpdateStagingWhenRebootPending()
    {
        string dl = @"C:\Windows\SoftwareDistribution\Download";
        var blocked = SafetyGuard.ValidateDeletionTarget(dl, true, new ExclusionConfig(), rebootPending: true);
        Assert.False(blocked.IsAllowed);

        var allowed = SafetyGuard.ValidateDeletionTarget(dl, true, new ExclusionConfig(), rebootPending: false);
        Assert.True(allowed.IsAllowed);
    }

    [Fact]
    public void BlocksKeepMarkersAndActiveBrowsers()
    {
        var keepRes = SafetyGuard.ValidateDeletionTarget(@"C:\Users\demo\Downloads\_KEEP\project\node_modules", false, new ExclusionConfig());
        Assert.False(keepRes.IsAllowed);

        var activeBrowsers = new[] { @"C:\Users\demo\AppData\Roaming\Opera Software\Opera GX Stable" };
        var browserRes = SafetyGuard.ValidateDeletionTarget(
            @"C:\Users\demo\AppData\Roaming\Opera Software\Opera GX Stable\Default\IndexedDB",
            false,
            new ExclusionConfig { ProtectActiveBrowsers = true },
            activeBrowsers);
        Assert.False(browserRes.IsAllowed);
    }

    [Fact]
    public void RespectsUserExclusionRules()
    {
        var cfg = new ExclusionConfig
        {
            Rules =
            [
                new ExclusionRule { Pattern = @"C:\Work\Important", MatchType = "PathPrefix" },
                new ExclusionRule { Pattern = @"C:\Temp\*.keep", MatchType = "Glob" }
            ]
        };

        Assert.False(SafetyGuard.ValidateDeletionTarget(@"C:\Work\Important\node_modules", false, cfg).IsAllowed);
        Assert.False(SafetyGuard.ValidateDeletionTarget(@"C:\Temp\data.keep", false, cfg).IsAllowed);
        Assert.True(SafetyGuard.ValidateDeletionTarget(@"C:\Temp\stale.tmp", false, cfg).IsAllowed);
    }
}

public class NtfsAndAnalyzerTests
{
    [Fact]
    public void DecodesNtfsDataRunsCorrectly()
    {
        // Run 1: header 0x21 (len=1 byte, off=2 bytes), len=0x10 (16 clusters), off=0x0100 (256)
        // Run 2: header 0x11 (len=1 byte, off=1 byte), len=0x08 (8 clusters), off=-16 (0xF0 signed) -> LCN = 240
        byte[] bytes = [0x21, 0x10, 0x00, 0x01, 0x11, 0x08, 0xF0, 0x00];
        var runs = NtfsMftScanner.DecodeDataRuns(bytes);

        Assert.Equal(2, runs.Count);
        Assert.Equal((256L, 16L), runs[0]);
        Assert.Equal((240L, 8L), runs[1]);
    }

    [Fact]
    public void VerifiesProjectBuildArtifactsOnlyWithManifest()
    {
        Assert.True(IntelligentAnalyzer.IsVerifiedBuildArtifact("node_modules", @"C:\proj\node_modules", ["package.json", "src"]));
        Assert.False(IntelligentAnalyzer.IsVerifiedBuildArtifact("node_modules", @"C:\random\node_modules", ["notes.txt"]));

        Assert.True(IntelligentAnalyzer.IsVerifiedBuildArtifact("bin", @"C:\app\bin", ["MyApp.csproj", "Program.cs"]));
        Assert.False(IntelligentAnalyzer.IsVerifiedBuildArtifact("bin", @"C:\Videos\bin", ["clip.mp4"]));

        Assert.True(IntelligentAnalyzer.IsVerifiedBuildArtifact("target", @"C:\rustapp\target", ["Cargo.toml", "src"]));
        Assert.False(IntelligentAnalyzer.IsVerifiedBuildArtifact("dist", @"C:\photos\dist", ["vacation.jpg"]));
    }

    [Fact]
    public void ParsesVsCodeExtensionSemVerFolders()
    {
        Assert.True(IntelligentAnalyzer.TryParseExtensionFolder("ms-vscode.cpptools-1.35.3-win32-x64", out string id, out var ver, out string arch));
        Assert.Equal("ms-vscode.cpptools", id);
        Assert.Equal(new Version(1, 35, 3), ver);
        Assert.Equal("win32-x64", arch);
    }

    [Fact]
    public void ExclusionServicePersistsRules()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"coresweep-test-{Guid.NewGuid():N}.json");
        try
        {
            var svc = new ExclusionService(tmp);
            svc.AddRule(@"C:\MyStuff", "PathPrefix", "Test");
            var reloaded = new ExclusionService(tmp).GetConfig();
            Assert.Single(reloaded.Rules);
            Assert.Equal(@"C:\MyStuff", reloaded.Rules[0].Pattern);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [Fact]
    public void PermanentDeleteRemovesReadOnlyNestedTree()
    {
        string root = Path.Combine(Path.GetTempPath(), $"coresweep-del-{Guid.NewGuid():N}");
        string sub = Path.Combine(root, "nested");
        Directory.CreateDirectory(sub);
        string file = Path.Combine(sub, "ro.txt");
        File.WriteAllText(file, "hello");
        File.SetAttributes(file, FileAttributes.ReadOnly);

        var stat = CleanupEngine.DeleteTargetPermanently(root, childrenOnly: false, skipNewerThanMinutes: 0);
        Assert.False(Directory.Exists(root));
        Assert.Equal(1, stat.DeletedFiles);
        Assert.Equal(0, stat.FailedItems);
    }

    [Fact]
    public void ComputesLargestFoldersSubtreeAndDirectModes()
    {
        // Root (0) -> Projects (1) -> Alpha (2) -> cache (3), file_a (4); direct big_root_file (5)
        var nodes = new CompactTreeNode[]
        {
            new() { Name = "C:", Flags = 1, ParentIndex = -1 },
            new() { Name = "Projects", Flags = 1, ParentIndex = 0, LastModifiedUtcTicks = DateTime.UtcNow.Ticks },
            new() { Name = "Alpha", Flags = 1, ParentIndex = 1, LastModifiedUtcTicks = DateTime.UtcNow.Ticks },
            new() { Name = "node_modules", Flags = 1, ParentIndex = 2, LastModifiedUtcTicks = DateTime.UtcNow.Ticks },
            new() { Name = "bundle.js", Flags = 0, ParentIndex = 3, AllocatedBytes = 80_000_000, LogicalBytes = 80_000_000, FileCount = 1 },
            new() { Name = "package.json", Flags = 0, ParentIndex = 2, AllocatedBytes = 2_000, LogicalBytes = 2_000, FileCount = 1 },
            new() { Name = "game.rar", Flags = 0, ParentIndex = 1, AllocatedBytes = 150_000_000, LogicalBytes = 150_000_000, FileCount = 1 }
        };

        var tree = ScannedVolumeTree.BuildFromLinkedNodes(@"C:\TestRoot", "Win32", false, nodes, 0, 0, 0, 5);

        var subtreeTop = tree.GetTopLargestFolders(10, "subtree", minDepth: 1);
        Assert.NotEmpty(subtreeTop);
        Assert.Equal("Projects", subtreeTop[0].Name);
        Assert.Equal(230_002_000, subtreeTop[0].AllocatedBytes);

        // Direct mode should distinguish Projects' own 150MB direct file vs Alpha's 2KB vs node_modules' 80MB direct file
        var directTop = tree.GetTopLargestFolders(10, "direct", minDepth: 1);
        Assert.Equal("Projects", directTop[0].Name);
        Assert.Equal(150_000_000, directTop[0].AllocatedBytes);
        Assert.Equal("node_modules", directTop[1].Name);
        Assert.Equal(80_000_000, directTop[1].AllocatedBytes);
    }

    [Fact]
    public void StreamsParallelAnalysisProgressStages()
    {
        var nodes = new CompactTreeNode[]
        {
            new() { Name = "Workspace", Flags = 1, ParentIndex = -1 },
            new() { Name = "MyWebApp", Flags = 1, ParentIndex = 0 },
            new() { Name = "package.json", Flags = 0, ParentIndex = 1, AllocatedBytes = 1024, FileCount = 1 },
            new() { Name = "node_modules", Flags = 1, ParentIndex = 1 },
            new() { Name = "dep.js", Flags = 0, ParentIndex = 3, AllocatedBytes = 8 * 1024 * 1024, FileCount = 1 }
        };

        var tree = ScannedVolumeTree.BuildFromLinkedNodes(@"C:\FakeScanScope", "Win32", false, nodes, 0, 0, 0, 2);
        var events = new List<AnalysisProgressEvent>();
        var report = new IntelligentAnalyzer().AnalyzeStreaming(
            tree,
            new ExclusionConfig(),
            isElevated: false,
            existingProbe: new SystemProbe(),
            onProgress: ev => { lock (events) events.Add(ev); });

        Assert.NotEmpty(events);
        Assert.True(events[^1].IsComplete);
        Assert.Equal(100, events[^1].PercentComplete);
        Assert.Contains(report.Candidates, c => c.Path.EndsWith("node_modules", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void NativeMsiAndFastProbesCompleteRapidlyWithoutHanging()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var probe = new SystemProbe();
        probe.ProbeAllFast(tree: null);
        var orphans = SystemProbe.FindUnreferencedWindowsInstallerFiles(tree: null);
        sw.Stop();

        Assert.NotNull(orphans);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"Probes took {sw.Elapsed.TotalMilliseconds}ms");
    }

    [Fact]
    public void InstallerExtractsBackslashAndForwardSlashZipEntriesSafely()
    {
        string targetDir = Path.Combine(Path.GetTempPath(), $"coresweep-inst-test-{Guid.NewGuid():N}");
        try
        {
            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                // Backslash directory entry like Windows Compress-Archive creates
                zip.CreateEntry(@"runtimes\win-x64\");
                // Unix-style directory entry
                zip.CreateEntry("wwwroot/assets/");

                var nativeDll = zip.CreateEntry(@"runtimes\win-x64\native\WebView2Loader.dll");
                using (var s = new StreamWriter(nativeDll.Open())) s.Write("dll-bytes");

                var uiHtml = zip.CreateEntry("wwwroot/index.html");
                using (var s = new StreamWriter(uiHtml.Open())) s.Write("<html></html>");

                // Zip Slip attempt that must be ignored
                var evil = zip.CreateEntry("../../outside.txt");
                using (var s = new StreamWriter(evil.Open())) s.Write("evil");
            }

            ms.Position = 0;
            long bytes = InstallerEngine.ExtractPayloadArchive(ms, targetDir);

            Assert.True(bytes > 0);
            Assert.True(Directory.Exists(Path.Combine(targetDir, "runtimes", "win-x64")));
            Assert.True(File.Exists(Path.Combine(targetDir, "runtimes", "win-x64", "native", "WebView2Loader.dll")));
            Assert.True(File.Exists(Path.Combine(targetDir, "wwwroot", "index.html")));
            Assert.False(File.Exists(Path.GetFullPath(Path.Combine(targetDir, "..", "..", "outside.txt"))));
        }
        finally
        {
            if (Directory.Exists(targetDir)) Directory.Delete(targetDir, recursive: true);
        }
    }
}
