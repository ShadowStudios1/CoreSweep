using CoreSweep.Core.Models;
using CoreSweep.Core.Scanning;

namespace CoreSweep.Tests;

public sealed class SnapshotTests : IDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("CoreSweep-Snapshot-");
    private readonly ScanService _scan = new();
    private readonly StorageLedger _ledger;
    private string Root => Path.Combine(_temp.FullName, "project");
    private string Database => Path.Combine(_temp.FullName, "history");

    public SnapshotTests()
    {
        _ledger = new(Database);
        Directory.CreateDirectory(Path.Combine(Root, "Media"));
        Directory.CreateDirectory(Path.Combine(Root, "Unchanged", "nested"));
        Write("Media/old.txt", 23);
        Write("Unchanged/nested/photo.png", 345);
    }

    private void Write(string name, int count) => File.WriteAllBytes(Path.Combine(Root, name), new byte[count]);
    private DriveScanSummary Scan(bool refresh = false, bool save = true) =>
        _scan.ScanDriveOrFolder(Root, Guid.NewGuid().ToString(), false, refresh: refresh, saveTo: save ? _ledger : null);
    public void Dispose()
    {
        _scan.Dispose();
        _temp.Delete(true);
    }

    [Fact]
    public void ReusesCleanBranchesAndMatchesFullScan()
    {
        var first = Scan();
        Assert.True(first.Tracking);
        Assert.True(first.Saved);
        // A newly created fixture can still deliver directory writes during the first scan.
        var settled = Scan(true);
        Assert.Equal(first.TotalAllocatedBytes, settled.TotalAllocatedBytes);
        Assert.True(settled.FoldersReused > 0);
        var idle = Scan(true);
        Assert.Equal("No changes detected", idle.RefreshMode);
        Assert.Equal(0, idle.FoldersRead);
        Write("Media/old.txt", 456);
        Write("Media/new.txt", 11);
        var updated = Scan(true);
        Assert.Equal("Incremental refresh", updated.RefreshMode);
        Assert.True(updated.FoldersReused >= 2);
        Assert.Equal(812, updated.TotalAllocatedBytes);
        Assert.Equal(3, updated.TotalFiles);
        Assert.Equal(updated.TotalAllocatedBytes, Scan().TotalAllocatedBytes);
        Assert.Equal(5, _ledger.Read().Points.Count);
    }

    [Fact]
    public void HandlesRenameDeletionAndDirectoryReplacement()
    {
        Scan();
        Directory.Move(Path.Combine(Root, "Media"), Path.Combine(Root, "Archive"));
        Directory.CreateDirectory(Path.Combine(Root, "Media"));
        Write("Media/new.txt", 33);
        File.Delete(Path.Combine(Root, "Unchanged/nested/photo.png"));
        var updated = Scan(true);
        Assert.Equal(56, updated.TotalAllocatedBytes);
        Assert.Equal(2, updated.TotalFiles);
        Assert.True(_scan.CurrentTree!.GetNodeStats(Path.Combine(Root, "Archive/old.txt").Replace('/', '\\')).Found);
        Assert.Equal(Scan().TotalAllocatedBytes, updated.TotalAllocatedBytes);
    }

    [Fact]
    public void LostEventsAndDifferentRootsRequireFreshEnumeration()
    {
        Scan();
        _scan.InvalidateTracking();
        Assert.Equal("Full scan", Scan(true).RefreshMode);
        var other = _scan.ScanDriveOrFolder(Path.Combine(Root, "Media"), "other", false, refresh: true);
        Assert.Equal("Full scan", other.RefreshMode);
        Assert.Equal(23, other.TotalAllocatedBytes);
    }

    [Fact]
    public void ReopenedIndexSearchesOfflineAndClearRemovesPaths()
    {
        Write("Media/Über 漫画.pdf", 15);
        Scan();
        _scan.Dispose();
        Directory.Delete(Root, true);
        var reopened = new StorageLedger(Database);
        var index = reopened.Read();
        var point = Assert.Single(index.Points);
        Assert.Equal(6, index.Indexed);
        var found = Assert.Single(reopened.Search(point.Id, "über 漫"));
        Assert.EndsWith("Über 漫画.pdf", found.Path);
        Assert.Equal(15, found.Bytes);
        Assert.True(Assert.Single(reopened.Search(point.Id, "unchanged")).Directory);
        Assert.Throws<InvalidOperationException>(() => reopened.Search("stale", "photo"));
        Assert.Empty(reopened.Clear().Points);
        Assert.Empty(_ledger.Read().Points);
    }

    [Fact]
    public void UnsavedScansNeverOverwriteSnapshotAndHistoryDoesNotReviveStalePages()
    {
        Scan(save: false);
        Assert.False(Directory.Exists(Database));
        Scan();
        var first = _ledger.Read().Points[0];
        Write("Media/added.jpg", 21);
        Scan(true, false);
        Assert.Empty(_ledger.Search(first.Id, "added"));
        Scan(true);
        var last = _ledger.Read().Points[0];
        Assert.Single(_ledger.Search(last.Id, "added"));
        Assert.Throws<InvalidOperationException>(() => _ledger.Search(first.Id, "added"));
        Assert.Equal(first.Bytes + 21, last.Bytes);
    }

    [Fact]
    public void CancelledWriteKeepsPreviousIndexAndResultsAreBounded()
    {
        for (int i = 0; i < 1600; i++) Write($"Media/large-record-{i:0000}.txt", 2);
        var result = Scan();
        var id = _ledger.Read().Points[0].Id;
        Assert.Equal(100, _ledger.Search(id, "large-record").Count);
        Assert.Single(_ledger.Search(id, "record-0000"));
        Assert.Single(_ledger.Search(id, "record-1599"));
        Assert.Throws<OperationCanceledException>(() =>
            _ledger.Save(_scan.CurrentTree!, result, false, new CancellationToken(true)));
        Assert.Single(_ledger.Search(id, "record-1599"));
        Assert.Single(_ledger.Read().Points);
    }

    [Fact]
    public void BoundedRetentionAndLatestCounts()
    {
        var result = Scan();
        for (int i = 0; i < 92; i++) _ledger.Save(_scan.CurrentTree!, result, true, default);
        var history = _ledger.Read();
        Assert.Equal(90, history.Points.Count);
        Assert.Equal(result.TotalFiles + result.TotalDirectories, history.Indexed);
        Assert.Single(_ledger.Search(history.Points[0].Id, "photo"));
    }

    [Fact]
    public void StorageFailureStillReturnsLiveScan()
    {
        File.WriteAllText(Database, "blocked");
        var scan = Scan();
        Assert.False(scan.Saved);
        Assert.NotNull(scan.StorageWarning);
        Assert.Equal(368, scan.TotalAllocatedBytes);
        Assert.NotNull(_scan.CurrentTree);
    }
}
