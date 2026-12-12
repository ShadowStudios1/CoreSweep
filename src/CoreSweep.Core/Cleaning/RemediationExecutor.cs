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
