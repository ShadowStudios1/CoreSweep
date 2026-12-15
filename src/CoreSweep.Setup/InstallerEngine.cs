using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using CoreSweep.Core;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("CoreSweep.PackageCheck")]

namespace CoreSweep.Setup;

public sealed record InstallOptions(
    string InstallDir,
    bool CreateDesktopShortcut,
    bool CreateStartMenuShortcut);

public sealed class InstallerEngine
{
    public static string AppVersion => typeof(InstallerEngine).Assembly.GetName().Version!.ToString(3);
    private const string UninstallRegPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\CoreSweep";
    internal const string WindowsIconFile = "CoreSweep-3.2.ico";
    private const uint ShellItemCreated = 0x00000002;
    private const uint ShellItemUpdated = 0x00002000;
    private const uint ShellUnicodePath = 0x0005;
    private const string PayloadResourceName = "CoreSweep.Payload.zip";

    public static bool HasEmbeddedPayload()
    {
        var asm = Assembly.GetExecutingAssembly();
        return asm.GetManifestResourceInfo(PayloadResourceName) != null;
    }

    public static bool IsWebView2Available()
    {
        try
        {
            string[] keys =
            [
                @"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}",
                @"SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}"
            ];
            foreach (string kp in keys)
            {
                using var k = Registry.LocalMachine.OpenSubKey(kp);
                if (Version.TryParse(k?.GetValue("pv") as string, out var version) && version.Major > 0) return true;
            }
            using var uk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}");
            return Version.TryParse(uk?.GetValue("pv") as string, out var userVersion) && userVersion.Major > 0;
        }
        catch
        {
            return false;
        }
    }

    public static string? DetectExistingInstallDir()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(UninstallRegPath);
            string? loc = key?.GetValue("InstallLocation") as string;
            if (!string.IsNullOrWhiteSpace(loc) && Directory.Exists(loc))
                return loc;
        }
        catch { }

        string exeDir = AppContext.BaseDirectory.TrimEnd('\\');
        if (File.Exists(Path.Combine(exeDir, "CoreSweep.exe")) && File.Exists(Path.Combine(exeDir, PayloadUpdate.Uninstaller)))
            return exeDir;

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "CoreSweep");
    }

    public async Task InstallAsync(InstallOptions opts, IProgress<(int Pct, string Status)> progress, CancellationToken ct = default)
    {
        await Task.Run(() =>
        {
            string installDir = PayloadUpdate.ValidateLocation(opts.InstallDir);
            string mainExe = Path.Combine(installDir, "CoreSweep.exe");
            string uninstallerPath = Path.Combine(installDir, PayloadUpdate.Uninstaller);
            string iconPath = Path.Combine(installDir, WindowsIconFile);
            string self = Environment.ProcessPath ?? throw new IOException("Cannot locate Setup.");
            if (self.StartsWith(installDir + "\\", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Start Setup from outside the installation directory.");

            using Stream payload = Assembly.GetExecutingAssembly().GetManifestResourceStream(PayloadResourceName)
                ?? throw new InvalidOperationException("Installation payload not found.");
            progress.Report((5, "Checking the current installation..."));
            StopRunningApp(installDir);
            PayloadUpdate.Apply(payload, installDir, self, totalBytes =>
            {
                progress.Report((91, "Updating shortcuts..."));
                if (opts.CreateStartMenuShortcut)
                {
                    string programs = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
                    CreateShortcut(Path.Combine(programs, "CoreSweep.lnk"), mainExe, installDir, "CoreSweep", iconPath);
                    CreateShortcut(Path.Combine(programs, "Uninstall CoreSweep.lnk"), uninstallerPath, installDir, "Uninstall CoreSweep", iconPath);
                }
                if (opts.CreateDesktopShortcut)
                    CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
                        "CoreSweep.lnk"), mainExe, installDir, "CoreSweep", iconPath);

                progress.Report((98, "Registering CoreSweep..."));
                RegisterUninstallEntry(installDir, iconPath, uninstallerPath, Math.Max(1024, (int)(totalBytes / 1024)));
            }, progress, ct);
            // Existing taskbar shortcuts may still refer to the executable for their icon.
            SHChangeNotify(ShellItemUpdated, ShellUnicodePath, mainExe, IntPtr.Zero);
            SHChangeNotify(ShellItemUpdated, ShellUnicodePath, uninstallerPath, IntPtr.Zero);
            StartupOptions.RegisterDefault(installDir);
            progress.Report((100, "Installation complete"));
        }, ct);
    }

    /// <summary>
    /// Safely extracts an installation ZipArchive handling both '/' and '\' directory entry
    /// conventions (e.g., PowerShell Compress-Archive vs .NET ZipFile) and rejecting Zip Slip paths.
    /// </summary>
    public static long ExtractPayloadArchive(
        Stream payloadStream,
        string installDir,
        IProgress<(int Pct, string Status)>? progress = null,
        CancellationToken ct = default)
    {
        string cleanRoot = Path.GetFullPath(installDir.TrimEnd('\\'));
        string rootPrefix = cleanRoot + "\\";
        Directory.CreateDirectory(cleanRoot);

        using var archive = new ZipArchive(payloadStream, ZipArchiveMode.Read, leaveOpen: true);
        int totalEntries = Math.Max(1, archive.Entries.Count);
        int done = 0;
        long totalBytes = 0;

        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            bool isDirEntry = string.IsNullOrEmpty(entry.Name)
                || entry.FullName.EndsWith('/')
                || entry.FullName.EndsWith('\\');

            string normalizedRel = entry.FullName.Replace('/', '\\');
            if (Path.IsPathRooted(normalizedRel) || normalizedRel.Contains(':')) continue;
            if (string.IsNullOrWhiteSpace(normalizedRel))
            {
                done++;
                continue;
            }

            string destPath = Path.GetFullPath(Path.Combine(cleanRoot, normalizedRel));
            if (!destPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            {
                done++;
                continue; // Reject Zip Slip path traversal
            }

            PayloadUpdate.CheckParents(destPath);
            if (isDirEntry)
            {
                Directory.CreateDirectory(destPath.TrimEnd('\\'));
            }
            else
            {
                string? parentDir = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrEmpty(parentDir))
                    Directory.CreateDirectory(parentDir);

                using var src = entry.Open();
                using var dst = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 65_536);
                src.CopyTo(dst);
                totalBytes += entry.Length;
            }

            done++;
            if (done == totalEntries || done % 3 == 0)
            {
                int pct = 10 + (int)Math.Round(done * 72.0 / totalEntries);
                progress?.Report((pct, $"Extracting {normalizedRel.TrimEnd('\\')}"));
            }
        }

        return totalBytes;
    }

    public async Task UninstallAsync(string installDir, RemovalOptions options, IProgress<(int Pct, string Status)> progress)
    {
        await Task.Run(() =>
        {
            progress.Report((10, "Closing running CoreSweep processes..."));
            string fullDir = PayloadUpdate.ValidateLocation(installDir, requireInstalled: true);
            using Stream payload = Assembly.GetExecutingAssembly().GetManifestResourceStream(PayloadResourceName)
                ?? throw new InvalidOperationException("Missing installed file list.");
            using var archive = new ZipArchive(payload);
            var installed = PayloadUpdate.OwnedPaths(archive, fullDir).ToList();
            StopRunningApp(fullDir);

            progress.Report((20, "Removing the saved data you selected..."));
            ProfileRemoval.Apply(options);
            StartupOptions.Register(fullDir, false);
            progress.Report((30, "Removing Windows shortcuts..."));
            TryDeleteFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs", "Uninstall CoreSweep.lnk"));
            TryDeleteFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs", "CoreSweep.lnk"));
            TryDeleteFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "CoreSweep.lnk"));
            TryDeleteFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", "CoreSweep.lnk"));
            TryDeleteFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "CoreSweep.lnk"));

            progress.Report((55, "Removing Apps & Features registration..."));
            try { Registry.LocalMachine.DeleteSubKeyTree(UninstallRegPath, throwOnMissingSubKey: false); } catch { }

            progress.Report((75, "Removing installed program files..."));
            foreach (string file in installed) TryDeleteFile(file);
            string uninstaller = Path.Combine(fullDir, PayloadUpdate.Uninstaller);
            if (string.Equals(Environment.ProcessPath, uninstaller, StringComparison.OrdinalIgnoreCase))
                MoveFileExW(uninstaller, null, 4); // Delete only the running executable at reboot.
            else TryDeleteFile(uninstaller);
            var dirs = installed.Select(f => Path.GetDirectoryName(f)!).Distinct().OrderByDescending(d => d.Length);
            foreach (var dir in dirs)
            {
                try { if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); }
                catch (IOException) { }
            }

            progress.Report((100, "CoreSweep has been uninstalled."));
        });
    }

    private static void RegisterUninstallEntry(string installDir, string iconPath, string uninstallerPath, int estimatedKb)
    {
        using var key = Registry.LocalMachine.CreateSubKey(UninstallRegPath);
        key.SetValue("DisplayName", "CoreSweep");
        key.SetValue("DisplayVersion", AppVersion);
        key.SetValue("Publisher", "Shadow Studios");
        key.SetValue("DisplayIcon", $"\"{iconPath}\",0");
        key.SetValue("InstallLocation", installDir);
        key.SetValue("UninstallString", $"\"{uninstallerPath}\" --uninstall");
        key.SetValue("QuietUninstallString", $"\"{uninstallerPath}\" --uninstall");
        key.SetValue("URLInfoAbout", "https://github.com/ShadowStudios1/CoreSweep");
        key.SetValue("EstimatedSize", estimatedKb, RegistryValueKind.DWord);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileExW(string source, string? destination, int flags);

    public static void StopRunningApp(string installDir)
    {
        foreach (var p in Process.GetProcessesByName("CoreSweep").Concat(Process.GetProcessesByName("CoreSweep.Tray")))
        {
            using (p)
            {
                try
                {
                    if (p.HasExited || !string.Equals(p.MainModule?.FileName, Path.Combine(installDir,
                        p.ProcessName == "CoreSweep" ? "CoreSweep.exe" : StartupOptions.TrayExecutable),
                        StringComparison.OrdinalIgnoreCase)) continue;
                    if (EventWaitHandle.TryOpenExisting($@"Local\CoreSweep.TrayStop.{p.Id}", out var tray))
                    {
                        using (tray) tray.Set();
                        if (!p.WaitForExit(20000)) throw new IOException("CoreSweep is still closing. Please try again.");
                        continue;
                    }
                    // Request a normal WPF shutdown. Never kill a process or target a different installation.
                    if (EventWaitHandle.TryOpenExisting($@"Local\CoreSweep.DesktopStop.{p.Id}", out var desktop))
                    {
                        using (desktop) desktop.Set();
                    }
                    else if (EventWaitHandle.TryOpenExisting($@"Local\CoreSweep.Stop.{p.Id}", out var observer))
                    {
                        using (observer) observer.Set();
                    }
                    else if (p.MainWindowHandle != IntPtr.Zero) p.CloseMainWindow();
                    if (!p.WaitForExit(20000))
                        throw new IOException("CoreSweep is finishing an operation. Wait for it to finish and retry.");
                }
                catch (InvalidOperationException) { }
            }
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
        }
        catch { }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern void SHChangeNotify(uint change, uint flags, string path, IntPtr unused);

    internal static void CreateShortcut(string shortcutPath, string targetPath, string workDir, string description, string iconPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(shortcutPath)!);
        bool existed = File.Exists(shortcutPath);
        var link = (IShellLinkW)new ShellLink();
        try
        {
            link.SetPath(targetPath);
            link.SetWorkingDirectory(workDir);
            link.SetDescription(description);
            link.SetIconLocation(iconPath, 0);
            ((IPersistFile)link).Save(shortcutPath, false);
        }
        finally
        {
            Marshal.ReleaseComObject(link);
        }
        SHChangeNotify(existed ? ShellItemUpdated : ShellItemCreated, ShellUnicodePath, shortcutPath, IntPtr.Zero);
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink;

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("0000010b-0000-0000-C000-000000000046")]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }
}
