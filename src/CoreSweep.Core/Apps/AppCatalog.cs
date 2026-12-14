using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using CoreSweep.Core.Scanning;
using Microsoft.Win32;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("CoreSweep.Tests")]
namespace CoreSweep.Core.Apps;

public sealed record InstalledApp(string Id, string Name, string Publisher, string Version, long Bytes,
    string Scope, bool Shared, [property: JsonIgnore] string Root, [property: JsonIgnore] string Icon,
    [property: JsonIgnore] LaunchTarget? Target)
{
    [JsonIgnore] public int IconIndex { get; init; }
    internal string? Registration { get; init; }
    public string? Uninstaller => Target?.File;
    public long? LastLaunch { get; init; }
    public bool Running { get; init; }
}

public sealed record LaunchTarget(string File, string Arguments);

internal static class AppCatalog
{
    private const string Key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private static readonly Regex Shared = new(
        @"\b(driver[s]?|runtime|sdk|redistributable|framework|hotfix|service|plug-?in|extension|component|add-?in|library|language pack|support|installer|update|webview2|security|antivirus|vpn|tools for|\.net|visual c\+\+)\b|^Microsoft \.NET",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    internal static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    public static List<InstalledApp> Read()
    {
        List<InstalledApp> list = [];
        var elevated = ScanService.IsProcessElevated();
        foreach (var (hive, scope) in new[] { (Registry.CurrentUser, "You"), (Registry.LocalMachine, "All users") })
        foreach (string path in new[] { Key, Key.Replace(@"SOFTWARE\", @"SOFTWARE\WOW6432Node\") })
        {
            using var parent = hive.OpenSubKey(path);
            if (parent == null) continue;
            foreach (string product in parent.GetSubKeyNames())
            {
                using var key = parent.OpenSubKey(product);
                if (key == null) continue;
                string Get(string field) => (key.GetValue(field, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "").Trim();
                string name = Get("DisplayName");
                if (name.Length == 0 || key.GetValue("SystemComponent") is 1 || Get("ParentKeyName") != "" ||
                    Get("ReleaseType") is "Update" or "Security Update" or "Hotfix" ||
                    name.StartsWith("CoreSweep", StringComparison.OrdinalIgnoreCase)) continue;

                string raw = Get("UninstallString");
                bool msi = key.GetValue("WindowsInstaller") is 1;
                if (key.GetValue("NoRemove") is 1 || (!msi && raw.Length == 0)) continue;
                var target = Parse(raw, product, msi, elevated);
                if (target != null && (!IsFixedDisk(target.File) || !File.Exists(target.File))) target = null;
                var displayIcon = Get("DisplayIcon").TrimStart('@');
                var suffix = Regex.Match(displayIcon, @",\s*(-?\d+)$");
                int.TryParse(suffix.Groups[1].Value, out int index);
                string icon = LocalPath(suffix.Success ? displayIcon[..suffix.Index] : displayIcon);
                string root = LocalPath(Get("InstallLocation"));
                if (root == "" && icon.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    root = Path.GetDirectoryName(icon) ?? "";
                if (root == "" && target != null && !msi) root = Path.GetDirectoryName(target.File) ?? "";
                // Avoid assigning activity in common system or installation directories to one product.
                if (root.Split('\\').Length < 3 || Names.Equals(root, Environment.SystemDirectory) ||
                    !AppResidue.Specific(Path.GetFileName(root))) root = "";
                var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key.Name.ToUpperInvariant())));
                long bytes = key.GetValue("EstimatedSize") is int kb && kb > 0 ? kb * 1024L : 0;
                list.Add(new(id, name, Get("Publisher"), Get("DisplayVersion"), bytes, scope,
                    Shared.IsMatch(name), root, icon, target) { IconIndex = index, Registration = path + @"\" + product });
            }
        }
        return list.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    // A partial uninstall can remove DisplayName or UninstallString while leaving the key.
    internal static bool StillRegistered(InstalledApp app)
    {
        if (app.Registration == null) return false;
        var hive = app.Scope == "You" ? Registry.CurrentUser : Registry.LocalMachine;
        using var key = hive.OpenSubKey(app.Registration);
        return key != null;
    }

    private static bool IsFixedDisk(string path)
    {
        try { return new DriveInfo(Path.GetPathRoot(path)!).DriveType == DriveType.Fixed; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    internal static string LocalPath(string raw)
    {
        var path = Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"'));
        if (path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\' ||
            path.AsSpan(2).Contains(':') || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return "";
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception e) when (e is IOException or ArgumentException or NotSupportedException) { return ""; }
    }

    // Do not pass arbitrary registry command lines to a shell. Unsupported entries go to Settings.
    internal static LaunchTarget? Parse(string raw, string product, bool msi, bool elevated)
    {
        if (msi && Guid.TryParseExact(product, "B", out var code))
            return new(Path.Combine(Environment.SystemDirectory, "msiexec.exe"), $"/x {code:B}");
        if (elevated || raw.Length > 4096 || raw.Any(char.IsControl)) return null;
        var match = Regex.Match(raw, @"^(?:""([^""]+\.exe)""|([^\s""]+\.exe))(?:\s+(--?uninstall|/uninstall))?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success) return null;
        string file = LocalPath(match.Groups[1].Value + match.Groups[2].Value);
        string arg = match.Groups[3].Value;
        var leaf = Path.GetFileName(file);
        if (!Regex.IsMatch(leaf, @"^(unins\d+|uninstall(er)?([ -].*)?|uninst)\.exe$", RegexOptions.IgnoreCase)
            && !(Names.Equals(leaf, "Update.exe") && arg.Length > 0)) return null;
        return new(file, arg);
    }

    public static void Start(InstalledApp app)
    {
        var target = app.Target;
        using var launched = Process.Start(new ProcessStartInfo
        {
            FileName = target?.File ?? "ms-settings:appsfeatures",
            Arguments = target?.Arguments ?? "",
            UseShellExecute = true
        });
    }
}
