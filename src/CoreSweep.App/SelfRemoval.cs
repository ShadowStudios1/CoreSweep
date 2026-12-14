using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace CoreSweep.App;

internal static class SelfRemoval
{
    private static readonly string Exe = Path.Combine(AppContext.BaseDirectory, "CoreSweep-Uninstall.exe");
    internal static bool Available
    {
        get
        {
            try
            {
                if (Core.Workspace.Portable || !File.Exists(Exe)) return false;
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\CoreSweep");
                if (key?.GetValue("InstallLocation") is not string installed ||
                    !string.Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),
                        Path.TrimEndingDirectorySeparator(installed),StringComparison.OrdinalIgnoreCase)) return false;
                if ((File.GetAttributes(Exe) & FileAttributes.ReparsePoint) != 0) return false;
                var info = FileVersionInfo.GetVersionInfo(Exe);
                return info is { ProductName: "CoreSweep Setup", CompanyName: "Shadow Studios", OriginalFilename: "CoreSweep-Setup.dll" };
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            { return false; }
        }
    }

    internal static bool Open()
    {
        if (!Available) throw new IOException("The installed uninstaller is unavailable. Run Setup to repair this installation.");
        using var child = Process.Start(new ProcessStartInfo(Exe,"--uninstall")
            { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory });
        return child != null;
    }
}
