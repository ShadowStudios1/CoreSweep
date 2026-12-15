using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using CoreSweep.Core;

namespace CoreSweep.App;

internal static class TrayIntegration
{
    internal static bool IsRunning()
    {
        using var identity = WindowsIdentity.GetCurrent();
        try
        {
            if (!Mutex.TryOpenExisting(@"Local\CoreSweep.Tray." + identity.User!.Value, out var mutex)) return false;
            mutex.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException) { return true; }
    }

    internal static void Stop()
    {
        var exe = Path.Combine(AppContext.BaseDirectory, StartupOptions.TrayExecutable);
        foreach (var process in Process.GetProcessesByName("CoreSweep.Tray"))
        using (process)
        {
            try
            {
                if (!string.Equals(process.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase)) continue;
                if (EventWaitHandle.TryOpenExisting($@"Local\CoreSweep.TrayStop.{process.Id}", out var stop))
                    using (stop) stop.Set();
            }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException) { }
        }
    }

    internal static bool TryStart()
    {
        if (Workspace.Portable) return false;
        if (IsRunning()) return true;
        string file = Path.Combine(AppContext.BaseDirectory, StartupOptions.TrayExecutable);
        if (!File.Exists(file)) return false;
        try
        {
            using var tray = Process.Start(new ProcessStartInfo(file)
            {
                UseShellExecute = false,
                WorkingDirectory = AppContext.BaseDirectory
            });
            return tray != null;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }
}
