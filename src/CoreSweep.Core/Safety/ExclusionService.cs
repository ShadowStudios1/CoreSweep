using System.Text.Json;
using CoreSweep.Core.Models;

namespace CoreSweep.Core.Safety;

/// <summary>
/// Persists user exclusions and safety shield preferences in %AppData%\CoreSweep\exclusions.json.
/// </summary>
public sealed class ExclusionService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _configPath;
    private readonly object _lock = new();
    private ExclusionConfig _config;

    public ExclusionService(string? customConfigPath = null)
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CoreSweep");
        _configPath = customConfigPath ?? Path.Combine(dir, "exclusions.json");
        _config = LoadInternal();
    }

    public ExclusionConfig GetConfig()
    {
        lock (_lock)
        {
            return new ExclusionConfig
            {
                ProtectActiveBrowsers = _config.ProtectActiveBrowsers,
                ProtectPersonalLibraries = _config.ProtectPersonalLibraries,
                ProtectGameSaves = _config.ProtectGameSaves,
                ProtectHibernation = _config.ProtectHibernation,
                Rules = _config.Rules.Select(r => new ExclusionRule
                {
                    Id = r.Id,
                    Pattern = r.Pattern,
                    MatchType = r.MatchType,
                    Note = r.Note,
                    CreatedUnixMs = r.CreatedUnixMs
                }).ToList()
            };
        }
    }

    public ExclusionConfig AddRule(string pattern, string matchType = "PathPrefix", string? note = null)
    {
        lock (_lock)
        {
            string norm = pattern.Trim().TrimEnd('\\');
            if (!_config.Rules.Any(r => r.Pattern.Equals(norm, StringComparison.OrdinalIgnoreCase) && r.MatchType == matchType))
            {
                _config.Rules.Add(new ExclusionRule
                {
                    Pattern = norm,
                    MatchType = matchType,
                    Note = note
                });
                SaveInternal();
            }
            return GetConfig();
        }
    }

    public ExclusionConfig RemoveRule(string id)
    {
        lock (_lock)
        {
            _config.Rules.RemoveAll(r => r.Id == id);
            SaveInternal();
            return GetConfig();
        }
    }

    public ExclusionConfig UpdateShields(bool protectBrowsers, bool protectPersonal, bool protectGameSaves, bool protectHibernation)
    {
        lock (_lock)
        {
            _config.ProtectActiveBrowsers = protectBrowsers;
            _config.ProtectPersonalLibraries = protectPersonal;
            _config.ProtectGameSaves = protectGameSaves;
            _config.ProtectHibernation = protectHibernation;
            SaveInternal();
            return GetConfig();
        }
    }

    private ExclusionConfig LoadInternal()
    {
        try
        {
            if (File.Exists(_configPath))
            {
                string json = File.ReadAllText(_configPath);
                var parsed = JsonSerializer.Deserialize<ExclusionConfig>(json, JsonOpts);
                if (parsed != null) return parsed;
            }
        }
        catch
        {
            // Fall back to safe defaults if config is corrupted
        }
        return new ExclusionConfig();
    }

    private void SaveInternal()
    {
        try
        {
            string? dir = Path.GetDirectoryName(_configPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(_configPath, JsonSerializer.Serialize(_config, JsonOpts));
        }
        catch
        {
            // Non-fatal
        }
    }
}
