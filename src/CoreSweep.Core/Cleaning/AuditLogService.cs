using System.Text.Json;

namespace CoreSweep.Core.Cleaning;

public sealed class AuditLogEntry
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..8];
    public long TimestampUnixMs { get; init; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public string DriveRoot { get; init; } = string.Empty;
    public bool PermanentDelete { get; init; }
    public long NetReclaimedBytes { get; init; }
    public long DeletedFiles { get; init; }
    public int SucceededItems { get; init; }
    public int BlockedItems { get; init; }
    public int LockedOrFailedItems { get; init; }
    public List<string> DeletedTitles { get; init; } = [];
}

/// <summary>
/// Persists a clean audit trail of cleanup executions under %AppData%\CoreSweep\logs\history.json.
/// </summary>
public sealed class AuditLogService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _logPath;
    private readonly object _lock = new();

    public AuditLogService(string? customPath = null)
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CoreSweep", "logs");
        _logPath = customPath ?? Path.Combine(dir, "history.json");
    }

    public List<AuditLogEntry> GetHistory()
    {
        lock (_lock)
        {
            try
            {
                if (File.Exists(_logPath))
                {
                    return JsonSerializer.Deserialize<List<AuditLogEntry>>(File.ReadAllText(_logPath), JsonOpts) ?? [];
                }
            }
            catch { }
            return [];
        }
    }

    public void Append(AuditLogEntry entry)
    {
        lock (_lock)
        {
            var list = GetHistory();
            list.Insert(0, entry);
            if (list.Count > 100) list = list.Take(100).ToList();
            try
            {
                string? dir = Path.GetDirectoryName(_logPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(_logPath, JsonSerializer.Serialize(list, JsonOpts));
            }
            catch { }
        }
    }
}
