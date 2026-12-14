using System.Diagnostics;

namespace CoreSweep.Core.Cleaning;

/// <summary>
/// Executes strictly allowlisted OS deep-link actions from Guided Remediation cards.
/// Never executes arbitrary shell commands from the frontend.
/// </summary>
public static class RemediationExecutor
{
    private static readonly HashSet<string> AllowedTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "cleanmgr.exe",
        "SystemPropertiesProtection.exe",
        "taskmgr.exe"
    };

    public static (bool Ok, string Message) ExecuteAction(string actionKind, string target)
    {
        try
        {
            switch (actionKind)
            {
                case "OpenUri":
                    if (!target.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase))
                        return (false, "Blocked: Only Windows ms-settings URIs are permitted.");
                    Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
                    return (true, $"Opened {target}");

                case "LaunchTool":
                    if (!AllowedTools.Contains(target))
                        return (false, $"Blocked: Tool '{target}' is not in the remediation allowlist.");
                    Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
                    return (true, $"Launched {target}");

                case "OpenContainingFolder":
                    if (!Path.IsPathFullyQualified(target) || target.StartsWith(@"\\"))
                        return (false, "This saved location is unavailable in File Explorer.");
                    var item = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
                    var parent = Path.GetDirectoryName(item);
                    if (parent == null || !Directory.Exists(parent))
                        return (false, "The containing folder is unavailable. Reconnect the drive or run a new scan.");
                    if (File.Exists(item) || Directory.Exists(item))
                    {
                        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{item}\"") { UseShellExecute = true });
                        return (true, "Showing the saved item in File Explorer.");
                    }
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{parent}\"") { UseShellExecute = true });
                    return (true, "Opened the containing folder. The saved item may have moved.");

                case "OpenFolder":
                    if (string.IsNullOrWhiteSpace(target))
                        return (false, "Invalid folder path.");
                    string full = Path.GetFullPath(target);
                    if (File.Exists(full))
                    {
                        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{full}\"") { UseShellExecute = true });
                        return (true, $"Highlighted {full} in Explorer");
                    }
                    if (Directory.Exists(full))
                    {
                        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{full}\"") { UseShellExecute = true });
                        return (true, $"Opened {full} in Explorer");
                    }
                    return (false, "Path no longer exists on disk.");

                default:
                    return (false, "Unsupported action kind.");
            }
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}
