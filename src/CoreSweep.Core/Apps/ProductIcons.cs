using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace CoreSweep.Core.Apps;

internal static class ProductIcons
{
    private static readonly Dictionary<string, string> CommonExecutables = new(AppCatalog.Names)
    {
        ["Google Chrome"] = @"Google\Chrome\Application\chrome.exe",
        ["Microsoft Edge"] = @"Microsoft\Edge\Application\msedge.exe",
        ["Mozilla Firefox"] = @"Mozilla Firefox\firefox.exe",
        ["Brave"] = @"BraveSoftware\Brave-Browser\Application\brave.exe",
        ["Vivaldi"] = @"Vivaldi\Application\vivaldi.exe",
        ["Opera GX"] = @"Programs\Opera GX\launcher.exe",
        ["Microsoft Visual Studio Code"] = @"Microsoft VS Code\Code.exe",
        ["Steam"] = @"Steam\steam.exe",
        ["Spotify"] = @"Spotify\Spotify.exe",
        ["Slack"] = @"slack\slack.exe",
        ["Cursor"] = @"Programs\Cursor\Cursor.exe",
        ["Obsidian"] = @"Obsidian\Obsidian.exe",
        ["Notion"] = @"Programs\Notion\Notion.exe",
    };

    internal static IEnumerable<string> Find(string label, string? installed, string? process = null)
    {
        var product = Regex.Replace(AppResidue.Product(label), @"\s+\((?:User|System)\)$", "", RegexOptions.IgnoreCase);
        if (product.StartsWith("Mozilla Firefox ", StringComparison.OrdinalIgnoreCase)) product = "Mozilla Firefox";
        CommonExecutables.TryGetValue(product, out var relative);
        var names = new[] { Path.GetFileNameWithoutExtension(relative), process, product, product.Replace(" ", ""),
            Path.GetFileName(installed) };
        foreach (var name in names.Distinct(AppCatalog.Names))
        {
            if (name is not { Length: > 0 and < 120 } || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) continue;
            var executable = name + ".exe";
            if (!string.IsNullOrEmpty(installed)) yield return Path.Combine(installed, executable);
            foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                var registered = RegisteredPath(hive, executable);
                if (registered.Length > 0) yield return registered;
            }
        }

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (relative != null)
        {
            foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), local, Path.Combine(local, "Programs"), roaming })
                if (root.Length > 0) yield return Path.Combine(root, relative);
        }
        if (AppCatalog.Names.Equals(product, "Discord"))
        {
            if (roaming.Length > 0) yield return Path.Combine(roaming, "discord", "app.ico");
            if (local.Length > 0)
                foreach (var file in DiscordExecutables(Path.Combine(local, "Discord"))) yield return file;
        }
    }

    private static string RegisteredPath(RegistryKey hive, string exe)
    {
        try
        {
            using var key = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exe);
            return AppCatalog.LocalPath(key?.GetValue(null) as string ?? "");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { return ""; }
    }

    private static string[] DiscordExecutables(string root)
    {
        try
        {
            Scanning.FastWin32Scanner.CheckRoot(root);
            return Directory.EnumerateDirectories(root, "app-*").Take(32)
                .Select(path => (Path: path, Version: Version.TryParse(Path.GetFileName(path).AsSpan(4), out var version) ? version : null))
                .Where(entry => entry.Version != null).OrderByDescending(entry => entry.Version)
                .Select(entry => Path.Combine(entry.Path, "Discord.exe")).ToArray();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }
}
