using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using CoreSweep.Core.Analysis;
using CoreSweep.Core.Cleaning;
using CoreSweep.Core.Models;
using CoreSweep.Core.Safety;
using CoreSweep.Core.Scanning;
using Microsoft.Web.WebView2.Core;

namespace CoreSweep.App;

/// <summary>
/// Bidirectional JSON-RPC message bridge between the React WebView2 UI and CoreSweep.Core.
/// Supports streaming scan/analysis/cleanup progress and background DISM pre-warming.
/// </summary>
public sealed class IpcBridge
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly CoreWebView2 _webView;
    private readonly Dispatcher _dispatcher;
    private readonly ScanService _scanService = new();
    private readonly ExclusionService _exclusionService = new();
    private readonly IntelligentAnalyzer _analyzer = new();
    private readonly CleanupEngine _cleanupEngine = new();
    private readonly AuditLogService _auditLog = new();
    private readonly object _probeLock = new();

    private SystemProbe? _lastProbe;
    private AnalysisReport? _lastReport;
    private Task<DismStoreInfo>? _warmDismTask;
    private Task<VssShadowInfo>? _warmVssTask;
    private DateTime _warmStartedUtc;
    private long _analysisGeneration;

    public IpcBridge(CoreWebView2 webView, Dispatcher dispatcher)
    {
        _webView = webView;
        _dispatcher = dispatcher;
    }

    public void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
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

            object? result = method switch
            {
                "getStatus" => GetStatus(),
                "scanDrive" => await ScanDriveAsync(payload),
                "cancelScan" => CancelScan(),
                "getChildren" => GetChildren(payload),
                "getBreadcrumb" => GetBreadcrumb(payload),
                "getTopFiles" => GetTopFiles(payload),
                "getTopFolders" => GetTopFolders(payload),
                "searchTree" => SearchTree(payload),
                "analyze" => await AnalyzeCurrentTreeAsync(),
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
        catch (Exception ex)
        {
            SendResponse(reqId, false, null, ex.Message);
        }
    }

    private object GetStatus() => new
    {
        isElevated = ScanService.IsProcessElevated(),
        appVersion = "1.0.0",
        drives = _scanService.GetDrives(),
        exclusions = _exclusionService.GetConfig(),
        osVersion = Environment.OSVersion.VersionString
    };

    private void EnsureWarmSlowProbes(bool isElevated, bool forceRefresh = false)
    {
        if (!isElevated) return;

        lock (_probeLock)
        {
            bool stale = (DateTime.UtcNow - _warmStartedUtc) > TimeSpan.FromMinutes(10);
            if (forceRefresh || stale || _warmVssTask == null || _warmDismTask == null)
            {
                _warmStartedUtc = DateTime.UtcNow;
                _warmVssTask = Task.Run(SystemProbe.ProbeVss);
                _warmDismTask = Task.Run(SystemProbe.ProbeDism);
            }
        }
    }

    private Task<DriveScanSummary> ScanDriveAsync(JsonElement payload)
    {
        string targetPath = payload.TryGetProperty("path", out var p) ? p.GetString() ?? @"C:\" : @"C:\";
        bool preferMft = !payload.TryGetProperty("preferMft", out var pm) || pm.GetBoolean();
        string scanId = Guid.NewGuid().ToString("N")[..8];

        string sysDrive = (Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\").TrimEnd('\\');
        if (targetPath.TrimEnd('\\').StartsWith(sysDrive, StringComparison.OrdinalIgnoreCase))
        {
            EnsureWarmSlowProbes(ScanService.IsProcessElevated());
        }

        return Task.Run(() => _scanService.ScanDriveOrFolder(targetPath, scanId, preferMft, prog =>
        {
            SendEvent("scanProgress", prog);
        }));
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
        return tree.Search(query, limit);
    }

    private async Task<AnalysisReport> AnalyzeCurrentTreeAsync()
    {
        var tree = _scanService.CurrentTree ?? throw new InvalidOperationException("Scan a drive first before analyzing.");
        bool isElevated = ScanService.IsProcessElevated();
        long gen = Interlocked.Increment(ref _analysisGeneration);

        string sysDrive = (Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\").TrimEnd('\\');
        bool isSysDrive = tree.RootPath.TrimEnd('\\').Equals(sysDrive, StringComparison.OrdinalIgnoreCase);

        Task<DismStoreInfo>? dismTask = null;
        Task<VssShadowInfo>? vssTask = null;
        if (isElevated && isSysDrive)
        {
            EnsureWarmSlowProbes(isElevated);
            lock (_probeLock)
            {
                dismTask = _warmDismTask;
                vssTask = _warmVssTask;
            }
        }

        // Pre-fill slow telemetry if warm tasks already resolved; run fast OS probes inside streaming timeline
        var probe = new SystemProbe();
        if (vssTask != null)
        {
            await Task.WhenAny(vssTask, Task.Delay(350)).ConfigureAwait(false);
            if (vssTask.IsCompletedSuccessfully)
                probe.VssInfo = vssTask.Result;
        }

        bool dismPending = false;
        if (dismTask != null)
        {
            await Task.WhenAny(dismTask, Task.Delay(120)).ConfigureAwait(false);
            if (dismTask.IsCompletedSuccessfully)
                probe.DismInfo = dismTask.Result;
            else
                dismPending = !dismTask.IsCompleted;
        }

        var report = _analyzer.AnalyzeStreaming(
            tree,
            _exclusionService.GetConfig(),
            isElevated,
            probe,
            prog => SendEvent("analyzeProgress", prog),
            runBlockingSlowProbes: false,
            dismAnalysisPending: dismPending,
            runFastProbe: true);

        _lastProbe = probe;
        _lastReport = report;

        // If DISM /AnalyzeComponentStore is still finalizing in background, stream the merged report the instant it completes
        if (dismPending && dismTask != null)
        {
            _ = dismTask.ContinueWith(t =>
            {
                if (!t.IsCompletedSuccessfully) return;
                if (Interlocked.Read(ref _analysisGeneration) != gen) return;
                var currentTree = _scanService.CurrentTree;
                if (!ReferenceEquals(currentTree, tree)) return;

                probe.DismInfo = t.Result;
                if (vssTask != null && vssTask.IsCompletedSuccessfully)
                    probe.VssInfo = vssTask.Result;

                var updated = _analyzer.AnalyzeStreaming(
                    tree,
                    _exclusionService.GetConfig(),
                    isElevated,
                    probe,
                    onProgress: null,
                    runBlockingSlowProbes: false,
                    dismAnalysisPending: false,
                    runFastProbe: false);

                _lastReport = updated;
                SendEvent("analysisUpdated", updated);
            }, TaskScheduler.Default);
        }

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

        bool permanent = !payload.TryGetProperty("permanentDelete", out var pd) || pd.GetBoolean();
        var ids = payload.GetProperty("candidateIds").EnumerateArray().Select(x => x.GetString() ?? "").ToHashSet(StringComparer.Ordinal);
        var selected = _lastReport.Candidates.Where(c => ids.Contains(c.Id) && !c.IsExcluded && !c.IsProtected).ToList();

        var res = _cleanupEngine.Execute(selected, _exclusionService.GetConfig(), permanent, _lastProbe, prog =>
        {
            SendEvent("cleanProgress", prog);
        });

        // Invalidate warm DISM/VSS cache after any cleanup
        lock (_probeLock)
        {
            _warmDismTask = null;
            _warmVssTask = null;
        }
        return res;
    }

    private CleanExecutionResult DeleteCustomPath(JsonElement payload)
    {
        string path = payload.GetProperty("path").GetString() ?? "";
        bool permanent = !payload.TryGetProperty("permanentDelete", out var pd) || pd.GetBoolean();
        bool isDir = Directory.Exists(path);
        long bytes = 0;
        if (File.Exists(path)) bytes = new FileInfo(path).Length;

        var custom = new CleanupCandidate
        {
            Id = "custom-" + Guid.NewGuid().ToString("N")[..6],
            Title = Path.GetFileName(path),
            Path = path,
            Category = nameof(CleanupCategory.InstallersAndArchives),
            Tier = nameof(CleanupTier.ReviewOptional),
            Bytes = bytes,
            FileCount = 1,
            IsDirectory = isDir,
            CleanActionType = "DeletePath"
        };

        var res = _cleanupEngine.Execute([custom], _exclusionService.GetConfig(), permanent, _lastProbe, prog =>
        {
            SendEvent("cleanProgress", prog);
        });

        lock (_probeLock)
        {
            _warmDismTask = null;
            _warmVssTask = null;
        }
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
