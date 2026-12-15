using System.IO;
using Microsoft.Win32;

namespace CoreSweep.Core;

public sealed record StartupOptions(bool StartWithWindows, bool KeepInTray, bool TrayAvailable)
{
    public const string TrayExecutable = "CoreSweep.Tray.exe";
    private const string Settings = @"Software\Shadow Studios\CoreSweep";
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Entry = "CoreSweep";

    public static StartupOptions Read(string installDir)
    {
        var tray = Path.Combine(installDir, TrayExecutable);
        bool available = File.Exists(tray);
        using var settings = Registry.CurrentUser.OpenSubKey(Settings);
        using var startup = Registry.CurrentUser.OpenSubKey(Run);
        return new(available && string.Equals(startup?.GetValue(Entry) as string, $"\"{tray}\"", StringComparison.OrdinalIgnoreCase),
            settings?.GetValue(nameof(KeepInTray)) is not 0, available);
    }

    public static void RegisterDefault(string installDir)
    {
        using var settings = Registry.CurrentUser.OpenSubKey(Settings);
        Register(installDir, settings?.GetValue(nameof(StartWithWindows)) is not 0);
    }

    public static void Register(string installDir, bool enabled)
    {
        var tray = Path.Combine(installDir, TrayExecutable);
        using var startup = Registry.CurrentUser.CreateSubKey(Run);
        if (enabled && File.Exists(tray)) startup.SetValue(Entry, $"\"{tray}\"");
        else if (string.Equals(startup.GetValue(Entry) as string, $"\"{tray}\"", StringComparison.OrdinalIgnoreCase))
            startup.DeleteValue(Entry, false);
    }

    public static StartupOptions Save(string installDir, bool start, bool keep)
    {
        Register(installDir, start);
        using var settings = Registry.CurrentUser.CreateSubKey(Settings);
        settings.SetValue(nameof(StartWithWindows), start ? 1 : 0);
        settings.SetValue(nameof(KeepInTray), keep ? 1 : 0);
        return Read(installDir);
    }
}
