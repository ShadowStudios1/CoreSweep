using System.Diagnostics;
using System.Runtime.CompilerServices;
using CoreSweep.Core.Analysis;
using CoreSweep.Core.Models;
using CoreSweep.Core.Scanning;

if (args is ["--profile", var target])
{
    using var service = new ScanService();
    long before = GC.GetTotalAllocatedBytes(true);
    var summary = service.ScanDriveOrFolder(target, "profile");
    var report = new IntelligentAnalyzer().Analyze(service.CurrentTree!, new(), summary.IsElevated);
    Console.WriteLine($"{summary.EngineUsed}: {summary.TotalFiles:N0} files / {summary.TotalDirectories:N0} folders / {summary.ElapsedMs:N0} ms");
    Console.WriteLine($"Analysis: {report.Candidates.Count} candidates / {report.ElapsedMs} ms");
    Console.WriteLine($"Managed allocated: {(GC.GetTotalAllocatedBytes(true) - before) / 1048576d:F1} MiB. Live: {GC.GetTotalMemory(true) / 1048576d:F1} MiB.");
    if (summary.TotalFiles != summary.FileTypes.Sum(g => g.Files) ||
        summary.TotalAllocatedBytes != summary.AgeBands.Sum(g => g.Bytes))
        throw new InvalidDataException("Totals differ from profile.");
    if (summary.Tracking)
    {
        for (int pass = 1; pass <= 3; pass++)
        {
            var refreshed = service.ScanDriveOrFolder(target, $"refresh-{pass}", false, refresh: true);
            Console.WriteLine($"{refreshed.RefreshMode}: {refreshed.ElapsedMs} ms, {refreshed.FoldersRead:N0} read / {refreshed.FoldersReused:N0} reused, {refreshed.TotalFiles:N0} files");
        }
    }
    GC.KeepAlive(service);
    return;
}

// Run in Release from the repository root. All synthetic records live only in memory.
Console.WriteLine($"Node size: {Unsafe.SizeOf<CompactTreeNode>()} bytes");
var folder = Path.GetFullPath(args.FirstOrDefault() ?? @"src\CoreSweep.UI\node_modules");
if (!Directory.Exists(folder)) throw new DirectoryNotFoundException(folder);
var scanner = new FastWin32Scanner();
var sample = scanner.ScanDirectory(folder, "warmup", false, null, default);
Console.WriteLine($"Real scan: {sample.TotalFiles:N0} files, {sample.TotalDirectories:N0} folders");
Measure("Folder scan", () => scanner.ScanDirectory(folder, "bench", false, null, default).NodeCount);

const int count = 1_000_000;
var tree = CreateTree();
Console.WriteLine($"Synthetic tree: {tree.TotalFiles:N0} files in {tree.TotalDirectories:N0} folders");
Measure("Search 'asset' (100 hits returned)", () => tree.Search("asset", 100).Count);
Measure("Search 'asset-54321.'", () => tree.Search("asset-54321.", 100).Count);
int next = 1;
Measure("First page (different folder each time)", () => tree.GetChildren(next++ % 10 + 1, limit: 100).Count);
Measure("Page 1 of 100,000 siblings", () => tree.GetChildren(1, limit: 100).Count);
GC.KeepAlive(tree);

static ScannedVolumeTree CreateTree()
{
    var nodes = new CompactTreeNode[count + 11];
    nodes[0] = new() { Name = "Bench", Flags = 1, ParentIndex = -1 };
    for (int i = 1; i <= 10; i++)
        nodes[i] = new() { Name = $"batch-{i}", Flags = 1, ParentIndex = 0 };
    for (int i = 0; i < count; i++)
    {
        long bytes = (long)i * 7919 % 10_000_019;
        nodes[11 + i] = new() { Name = $"asset-{i}.bin", ParentIndex = i % 10 + 1,
            AllocatedBytes = bytes, LogicalBytes = bytes, FileCount = 1 };
    }
    return ScannedVolumeTree.BuildFromLinkedNodes(@"C:\Bench", "Benchmark", false, nodes, 0, 0, 0, 0);
}

static void Measure(string label, Func<int> operation)
{
    int expected = operation();
    var times = new double[7];
    var allocations = new long[times.Length];
    for (int i = 0; i < times.Length; i++)
    {
        long before = GC.GetTotalAllocatedBytes(true);
        long start = Stopwatch.GetTimestamp();
        int actual = operation();
        times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        allocations[i] = GC.GetTotalAllocatedBytes(true) - before;
        if (actual != expected) throw new InvalidOperationException($"Inconsistent {label} count: {actual} != {expected}");
    }
    Array.Sort(times);
    Array.Sort(allocations);
    Console.WriteLine($"{label}: {times[3]:F2} ms, {allocations[3]:N0} managed bytes allocated (median of 7, n={expected})");
}
