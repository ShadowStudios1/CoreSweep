using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace CoreSweep.Setup;

public sealed record InstallOptions(
    string InstallDir,
    bool CreateDesktopShortcut,
    bool CreateStartMenuShortcut);

public sealed class InstallerEngine
{
    public const string AppVersion = "1.0.0";
    private const string UninstallRegPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\CoreSweep";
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
                if (!string.IsNullOrWhiteSpace(k?.GetValue("pv") as string)) return true;
            }
            using var uk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}");
            return !string.IsNullOrWhiteSpace(uk?.GetValue("pv") as string);
        }
        catch
        {
            return true;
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
        if (File.Exists(Path.Combine(exeDir, "CoreSweep.exe")))
            return exeDir;

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "CoreSweep");
    }

    public async Task InstallAsync(InstallOptions opts, IProgress<(int Pct, string Status)> progress, CancellationToken ct = default)
    {
        await Task.Run(() =>
        {
            progress.Report((5, "Stopping any running CoreSweep instances..."));
            StopRunningApp();

            string installDir = Path.GetFullPath(opts.InstallDir.TrimEnd('\\'));
            Directory.CreateDirectory(installDir);

            using Stream? payloadStream = Assembly.GetExecutingAssembly().GetManifestResourceStream(PayloadResourceName);
            if (payloadStream == null)
            {
                throw new InvalidOperationException(
                    "No installation payload embedded. Build installer using ./scripts/build.ps1 -Installer.");
            }

            long totalBytes = ExtractPayloadArchive(payloadStream, installDir, progress, ct);

            // Copy Setup itself as local uninstaller so Apps & Features uninstall works anytime
            progress.Report((86, "Installing local uninstaller..."));
            string? selfExe = Environment.ProcessPath;
            string uninstallerPath = Path.Combine(installDir, "CoreSweep-Uninstall.exe");
            if (!string.IsNullOrEmpty(selfExe) && File.Exists(selfExe) &&
                !selfExe.Equals(uninstallerPath, StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(selfExe, uninstallerPath, overwrite: true);
            }

            string mainExe = Path.Combine(installDir, "CoreSweep.exe");

            if (opts.CreateStartMenuShortcut)
            {
                progress.Report((91, "Creating Start Menu shortcut..."));
                string startMenu = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
                    "Programs",
                    "CoreSweep.lnk");
                CreateShortcut(startMenu, mainExe, installDir, "CoreSweep — NTFS Storage Analyzer & Cleaner");
            }

            if (opts.CreateDesktopShortcut)
            {
                progress.Report((95, "Creating Desktop shortcut..."));
                string desktop = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
                    "CoreSweep.lnk");
                CreateShortcut(desktop, mainExe, installDir, "CoreSweep — NTFS Storage Analyzer & Cleaner");
            }

            progress.Report((98, "Registering Windows Installed Apps entry..."));
            RegisterUninstallEntry(installDir, mainExe, uninstallerPath, Math.Max(1024, (int)(totalBytes / 1024)));

            progress.Report((100, "Installation complete!"));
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

            string normalizedRel = entry.FullName.Replace('/', '\\').TrimStart('\\');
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

    public async Task UninstallAsync(string installDir, bool removeUserData, IProgress<(int Pct, string Status)> progress)
    {
        await Task.Run(() =>
        {
            progress.Report((10, "Closing running CoreSweep processes..."));
            StopRunningApp();

            progress.Report((30, "Removing Windows shortcuts..."));
            TryDeleteFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs", "CoreSweep.lnk"));
            TryDeleteFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "CoreSweep.lnk"));
            TryDeleteFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", "CoreSweep.lnk"));
            TryDeleteFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "CoreSweep.lnk"));

            progress.Report((55, "Removing Apps & Features registration..."));
            try { Registry.LocalMachine.DeleteSubKeyTree(UninstallRegPath, throwOnMissingSubKey: false); } catch { }

            string fullDir = Path.GetFullPath(installDir.TrimEnd('\\'));
            string? selfExe = Environment.ProcessPath;

            progress.Report((75, "Removing installed program files..."));
            if (Directory.Exists(fullDir))
            {
                foreach (string f in Directory.EnumerateFiles(fullDir, "*", SearchOption.AllDirectories))
                {
                    if (!string.IsNullOrEmpty(selfExe) && f.Equals(selfExe, StringComparison.OrdinalIgnoreCase))
                        continue;
                    TryDeleteFile(f);
                }

                // Delete empty subdirectories
                foreach (string d in Directory.EnumerateDirectories(fullDir, "*", SearchOption.AllDirectories).OrderByDescending(x => x.Length))
                {
                    try { if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); } catch { }
                }
            }

            if (removeUserData)
            {
                progress.Report((90, "Clearing saved exclusions, audit logs & WebView2 cache..."));
                TryDeleteDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CoreSweep"));
                TryDeleteDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CoreSweep"));
            }

            // Schedule cleanup of the running uninstaller binary after this process exits
            if (!string.IsNullOrEmpty(selfExe) &&
                selfExe.StartsWith(fullDir + "\\", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    Process.Start(new ProcessStartInfo("cmd.exe", $"/c timeout /t 2 /nobreak >nul & rmdir /s /q \"{fullDir}\"")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false
                    });
                }
                catch { }
            }

            progress.Report((100, "CoreSweep has been uninstalled."));
        });
    }

    private static void RegisterUninstallEntry(string installDir, string mainExe, string uninstallerPath, int estimatedKb)
    {
        using var key = Registry.LocalMachine.CreateSubKey(UninstallRegPath);
        key.SetValue("DisplayName", "CoreSweep");
        key.SetValue("DisplayVersion", AppVersion);
        key.SetValue("Publisher", "Shadow Studios");
        key.SetValue("DisplayIcon", $"{mainExe},0");
        key.SetValue("InstallLocation", installDir);
        key.SetValue("UninstallString", $"\"{uninstallerPath}\" --uninstall");
        key.SetValue("QuietUninstallString", $"\"{uninstallerPath}\" --uninstall");
        key.SetValue("URLInfoAbout", "https://github.com/ShadowStudios1/CoreSweep");
        key.SetValue("EstimatedSize", estimatedKb, RegistryValueKind.DWord);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
    }

    private static void StopRunningApp()
    {
        foreach (var p in Process.GetProcessesByName("CoreSweep"))
        {
            try
            {
                if (!p.HasExited)
                {
                    p.CloseMainWindow();
                    if (!p.WaitForExit(1500))
                        p.Kill(entireProcessTree: true);
                }
            }
            catch { }
            finally { p.Dispose(); }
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

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch { }
    }

    private static void CreateShortcut(string shortcutPath, string targetPath, string workDir, string description)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(shortcutPath)!);
        var link = (IShellLinkW)new ShellLink();
        link.SetPath(targetPath);
        link.SetWorkingDirectory(workDir);
        link.SetDescription(description);
        link.SetIconLocation(targetPath, 0);
        ((IPersistFile)link).Save(shortcutPath, false);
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
