using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using CoreSweep.Core.Analysis;
using CoreSweep.Core.Apps;
using CoreSweep.Core.Cleaning;
using CoreSweep.Core.Models;
using CoreSweep.Core.Safety;
using CoreSweep.Core.Scanning;
using CoreSweep.Core.Updates;
using Microsoft.Web.WebView2.Core;

namespace CoreSweep.App;

/// <summary>
/// Bidirectional JSON-RPC message bridge between the React WebView2 UI and CoreSweep.Core.
/// Supports streaming scan/analysis/cleanup progress and explicit Windows audit requests.
/// </summary>
public sealed class IpcBridge : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly CoreWebView2 _webView;
    private readonly Dispatcher _dispatcher;
    private readonly ScanService _scanService = new();
    private readonly StorageLedger _ledger;
    private readonly ExclusionService _exclusionService = new();
    private readonly IntelligentAnalyzer _analyzer = new();
    private readonly CleanupEngine _cleanupEngine = new();
    private readonly AppManager _apps;
    private readonly AuditLogService _auditLog = new();
    private readonly SemaphoreSlim _mutation = new(1, 1);
    private readonly UpdateService _updates;
    private SystemProbe? _lastProbe;
    private AnalysisReport? _lastReport;

    public IpcBridge(CoreWebView2 webView, Dispatcher dispatcher, bool scheduleUpdates, string snapshotFolder)
    {
        _ledger = new StorageLedger(snapshotFolder);
        _apps = new AppManager(_cleanupEngine);
        _webView = webView;
        _dispatcher = dispatcher;
        _updates = new UpdateService(_mutation);
        _updates.Changed += status => SendEvent("updateStatus", status);
        if (scheduleUpdates) _ = Task.Run(_updates.RunAsync);
    }

    public void Dispose()
    {
        _updates.Dispose();
        _scanService.Dispose();
    }

    private async Task<UpdateStatus> CheckUpdates()
    {
        await _updates.CheckAsync().ConfigureAwait(false);
        return _updates.Status;
    }

    public void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (e.Source != "https://coresweep.local/index.html") return;
        string raw = e.WebMessageAsJson;
        _ = Task.Run(() => HandleMessageAsync(raw));
    }

    private async Task HandleMessageAsync(string rawJson)
    {
        string reqId = "";
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            var root = doc.RootElement;
            reqId = root.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
            string method = root.TryGetProperty("method", out var mEl) ? mEl.GetString() ?? "" : "";
            JsonElement payload = root.TryGetProperty("payload", out var pEl) ? pEl : default;

            bool exclusive = method is "getSnapshots" or "clearSnapshots" or "searchSnapshot"
                or "scanDrive" or "analyze" or "executeClean" or "deleteCustomPath"
                or "addExclusion" or "removeExclusion" or "updateShields"
                or "getApps" or "startUninstall" or "scanLeftovers" or "recycleLeftovers" or "dismissReview";
            if (exclusive) await _mutation.WaitAsync().ConfigureAwait(false);
            try
            {
                object? result = method switch
                {
                    "getStatus" => GetStatus(),
                    "getUpdateStatus" => _updates.Status,
                    "checkUpdates" => await CheckUpdates().ConfigureAwait(false),
                    "setAutomaticUpdates" => _updates.SetEnabled(payload.GetProperty("enabled").GetBoolean()),
                    "getApps" => _apps.Inventory(),
                    "startUninstall" => _apps.Start(payload.GetProperty("id").GetString() ?? ""),
                    "scanLeftovers" => _apps.Check(_exclusionService.GetConfig()),
                    "recycleLeftovers" => _apps.Recycle(payload.GetProperty("ids").Deserialize<string[]>() ?? [],
                        _exclusionService.GetConfig()),
                    "dismissReview" => _apps.Dismiss(),
                    "scanDrive" => ScanDrive(payload),
                    "getSnapshots" => _ledger.Read(),
                    "clearSnapshots" => _ledger.Clear(),
                    "searchSnapshot" => _ledger.Search(payload.GetProperty("id").GetString() ?? "",
                        payload.GetProperty("query").GetString() ?? ""),
                    "chooseFolder" => _dispatcher.Invoke(() =>
                    {
                        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a local folder to scan" };
                        return dialog.ShowDialog() == true ? dialog.FolderName : "";
                    }),
                    "cancelScan" => CancelScan(),
                    "compareCopies" => _scanService.CompareCopies(payload.GetProperty("scanId").GetString() ?? "",
                        payload.GetProperty("index").GetInt32()),
                    "cancelCompare" => CancelComparison(),
                    "getChildren" => GetChildren(payload),
                    "getBreadcrumb" => GetBreadcrumb(payload),
                    "getTopFiles" => GetTopFiles(payload),
                    "getTopFolders" => GetTopFolders(payload),
                    "searchTree" => SearchTree(payload),
                    "analyze" => AnalyzeCurrentTree(payload),
                    "getExclusions" => _exclusionService.GetConfig(),
                    "addExclusion" => AddExclusion(payload),
                    "removeExclusion" => RemoveExclusion(payload),
                    "updateShields" => UpdateShields(payload),
                    "executeClean" => ExecuteClean(payload),
                    "deleteCustomPath" => DeleteCustomPath(payload),
                    "executeRemediation" => ExecuteRemediation(payload),
                    "getAuditLog" => _auditLog.GetHistory(),
                    _ => throw new InvalidOperationException($"Unknown IPC method: {method}")
                };

                SendResponse(reqId, true, result, null);
            }
            finally
            {
                if (exclusive) _mutation.Release();
            }
        }
        catch (Exception ex)
        {
            SendResponse(reqId, false, null, ex.Message);
        }
    }

    private object GetStatus() => new
    {
        isElevated = ScanService.IsProcessElevated(),
        appVersion = typeof(IpcBridge).Assembly.GetName().Version?.ToString(3),
        drives = _scanService.GetDrives(),
        exclusions = _exclusionService.GetConfig(),
        osVersion = Environment.OSVersion.VersionString
    };

    private DriveScanSummary ScanDrive(JsonElement payload)
    {
        _lastProbe = null;
        _lastReport = null;
        string targetPath = payload.TryGetProperty("path", out var p) ? p.GetString() ?? @"C:\" : @"C:\";
        bool preferMft = !payload.TryGetProperty("preferMft", out var pm) || pm.GetBoolean();
        string scanId = Guid.NewGuid().ToString("N")[..8];

        return _scanService.ScanDriveOrFolder(targetPath, scanId, preferMft,
            prog => SendEvent("scanProgress", prog),
            refresh: payload.TryGetProperty("refresh", out var refresh) && refresh.GetBoolean(),
            saveTo: payload.TryGetProperty("save", out var save) && save.GetBoolean() ? _ledger : null);
    }

    private bool CancelComparison()
    {
        _scanService.CancelComparison();
        return true;
    }

    private object CancelScan()
    {
        _scanService.CancelActiveScan();
        return new { cancelled = true };
    }

    private List<StorageNodeDto> GetChildren(JsonElement payload)
    {
        var tree = _scanService.CurrentTree ?? throw new InvalidOperationException("No drive scanned yet.");
        int nodeId = payload.GetProperty("nodeId").GetInt32();
        string sortBy = payload.TryGetProperty("sortBy", out var sb) ? sb.GetString() ?? "allocated" : "allocated";
        bool desc = !payload.TryGetProperty("descending", out var d) || d.GetBoolean();
        int offset = payload.TryGetProperty("offset", out var o) ? o.GetInt32() : 0;
        int limit = payload.TryGetProperty("limit", out var l) ? l.GetInt32() : 250;
        return tree.GetChildren(nodeId, sortBy, desc, offset, limit);
    }

    private List<StorageNodeDto> GetBreadcrumb(JsonElement payload)
    {
        var tree = _scanService.CurrentTree ?? throw new InvalidOperationException("No drive scanned yet.");
        int nodeId = payload.GetProperty("nodeId").GetInt32();
        return tree.GetBreadcrumb(nodeId);
    }

    private List<StorageNodeDto> GetTopFiles(JsonElement payload)
    {
        var tree = _scanService.CurrentTree ?? throw new InvalidOperationException("No drive scanned yet.");
        int limit = payload.TryGetProperty("limit", out var l) ? l.GetInt32() : 150;
        string? pathFilter = payload.TryGetProperty("pathFilter", out var pf) ? pf.GetString() : null;
        string? extFilter = payload.TryGetProperty("extensionFilter", out var ef) ? ef.GetString() : null;
        return tree.GetTopLargestFiles(limit, pathFilter, extFilter);
    }

    private List<StorageNodeDto> GetTopFolders(JsonElement payload)
    {
        var tree = _scanService.CurrentTree ?? throw new InvalidOperationException("No drive scanned yet.");
        int limit = payload.TryGetProperty("limit", out var l) ? l.GetInt32() : 150;
        string mode = payload.TryGetProperty("mode", out var m) ? m.GetString() ?? "subtree" : "subtree";
        string? pathFilter = payload.TryGetProperty("pathFilter", out var pf) ? pf.GetString() : null;
        int minDepth = payload.TryGetProperty("minDepth", out var md) ? md.GetInt32() : (mode == "direct" ? 1 : 2);
        return tree.GetTopLargestFolders(limit, mode, pathFilter, minDepth);
    }

    private List<StorageNodeDto> SearchTree(JsonElement payload)
    {
        var tree = _scanService.CurrentTree ?? throw new InvalidOperationException("No drive scanned yet.");
        string query = payload.TryGetProperty("query", out var q) ? q.GetString() ?? "" : "";
        int limit = payload.TryGetProperty("limit", out var l) ? l.GetInt32() : 120;
        return tree.Search(query, limit,
            payload.TryGetProperty("minBytes", out var min) ? min.GetInt64() : 0,
            payload.TryGetProperty("olderDays", out var days) ? days.GetInt32() : 0,
            payload.TryGetProperty("kind", out var kind) ? kind.GetString() ?? "all" : "all",
            payload.TryGetProperty("fileType", out var type) ? type.GetString() : null);
    }

    private AnalysisReport AnalyzeCurrentTree(JsonElement payload)
    {
        var tree = _scanService.CurrentTree ?? throw new InvalidOperationException("Scan a drive first.");
        bool audit = payload.TryGetProperty("systemAudit", out var requested) && requested.GetBoolean();
        var probe = new SystemProbe();
        _lastReport = null;
        var report = _analyzer.AnalyzeStreaming(tree, _exclusionService.GetConfig(), tree.IsElevated, probe,
            prog => SendEvent("analyzeProgress", prog), runBlockingSlowProbes: audit, runFastProbe: audit,
            includeSystemAudit: audit);
        _lastProbe = probe;
        _lastReport = report;
        return report;
    }

    private ExclusionConfig AddExclusion(JsonElement payload)
    {
        string pattern = payload.GetProperty("pattern").GetString() ?? "";
        string matchType = payload.TryGetProperty("matchType", out var mt) ? mt.GetString() ?? "PathPrefix" : "PathPrefix";
        string? note = payload.TryGetProperty("note", out var n) ? n.GetString() : null;
        return _exclusionService.AddRule(pattern, matchType, note);
    }

    private ExclusionConfig RemoveExclusion(JsonElement payload)
    {
        string id = payload.GetProperty("id").GetString() ?? "";
        return _exclusionService.RemoveRule(id);
    }

    private ExclusionConfig UpdateShields(JsonElement payload)
    {
        bool b = payload.GetProperty("protectActiveBrowsers").GetBoolean();
        bool p = payload.GetProperty("protectPersonalLibraries").GetBoolean();
        bool g = payload.GetProperty("protectGameSaves").GetBoolean();
        bool h = payload.GetProperty("protectHibernation").GetBoolean();
        return _exclusionService.UpdateShields(b, p, g, h);
    }

    private CleanExecutionResult ExecuteClean(JsonElement payload)
    {
        if (_lastReport == null)
            throw new InvalidOperationException("Run intelligent analysis first.");

        bool permanent = payload.TryGetProperty("permanentDelete", out var pd) && pd.GetBoolean();
        var ids = payload.GetProperty("candidateIds").EnumerateArray().Select(x => x.GetString() ?? "").ToHashSet(StringComparer.Ordinal);
        var selected = _lastReport.Candidates.Where(c => ids.Contains(c.Id) && !c.IsExcluded && !c.IsProtected && c.CanDeleteDirectly).ToList();
        if (selected.Count == 0 || selected.Count != ids.Count)
            throw new InvalidOperationException("Selection has changed. Review cleanup again.");
        _lastReport = null;

        var res = _cleanupEngine.Execute(selected, _exclusionService.GetConfig(), permanent, _lastProbe, prog =>
        {
            SendEvent("cleanProgress", prog);
        });

        return res;
    }

    private CleanExecutionResult DeleteCustomPath(JsonElement payload)
    {
        string path = payload.GetProperty("path").GetString() ?? "";
        bool permanent = payload.TryGetProperty("permanentDelete", out var pd) && pd.GetBoolean();
        var tree = _scanService.CurrentTree ?? throw new InvalidOperationException("Scan this path first.");
        var stats = tree.GetNodeStats(path);
        bool isDir = Directory.Exists(path);
        if (!stats.Found || tree.RootPath.TrimEnd('\\').Equals(path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
            || isDir != stats.IsDir || !Path.Exists(path))
            throw new InvalidOperationException("Target is outside the current scan or has changed.");
        _lastReport = null;
        long bytes = stats.AllocatedBytes;

        var custom = new CleanupCandidate
        {
            Id = "custom-" + Guid.NewGuid().ToString("N")[..6],
            Title = Path.GetFileName(path),
            Path = path,
            Category = nameof(CleanupCategory.InstallersAndArchives),
            Tier = nameof(CleanupTier.ReviewOptional),
            Bytes = bytes,
            FileCount = stats.FileCount,
            IsDirectory = isDir,
            CleanActionType = "DeletePath"
        };

        var res = _cleanupEngine.Execute([custom], _exclusionService.GetConfig(), permanent, _lastProbe, prog =>
        {
            SendEvent("cleanProgress", prog);
        });

        return res;
    }

    private object ExecuteRemediation(JsonElement payload)
    {
        string kind = payload.GetProperty("actionKind").GetString() ?? "";
        string target = payload.GetProperty("target").GetString() ?? "";
        var (ok, msg) = RemediationExecutor.ExecuteAction(kind, target);
        return new { ok, message = msg };
    }

    private void SendResponse(string id, bool ok, object? data, string? error)
    {
        string json = JsonSerializer.Serialize(new { type = "response", id, ok, data, error }, JsonOpts);
        _dispatcher.BeginInvoke(() =>
        {
            try { _webView.PostWebMessageAsJson(json); } catch { }
        });
    }

    private void SendEvent(string eventName, object data)
    {
        string json = JsonSerializer.Serialize(new { type = "event", @event = eventName, data }, JsonOpts);
        _dispatcher.BeginInvoke(() =>
        {
            try { _webView.PostWebMessageAsJson(json); } catch { }
        });
    }
}
