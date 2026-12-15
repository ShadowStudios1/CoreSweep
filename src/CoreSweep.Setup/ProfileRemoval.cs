using System.IO;
using Microsoft.Win32;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("CoreSweep.Tests")]

namespace CoreSweep.Setup;

public sealed record RemovalOptions(bool Snapshots, bool Preferences, bool History, bool Downloads);

internal static class ProfileRemoval
{
    internal static void Apply(RemovalOptions options)
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        RemoveFiles(options, Path.Combine(local,"CoreSweep"), Path.Combine(roaming,"CoreSweep"),
            [Path.Combine(local,"CoreSweep Updates"),Path.Combine(programs,"CoreSweep Updates")]);
        if (options.Preferences)
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Shadow Studios\CoreSweep", writable:true);
            key?.DeleteValue("AutomaticUpdates", throwOnMissingValue:false);
            key?.DeleteValue("KeepInTray", throwOnMissingValue:false);
            key?.DeleteValue("StartWithWindows", throwOnMissingValue:false);
        }
    }

    // Use an explicit list, even when all switches are checked. Recovery holds original user files.
    internal static void RemoveFiles(RemovalOptions options, string local, string roaming, string[] downloadFolders)
    {
        static void Remove(string folder, params string[] names)
        {
            if (!Path.IsPathFullyQualified(folder) || folder.StartsWith(@"\\"))
                throw new IOException("Cannot safely identify the local profile directory.");
            PayloadUpdate.CheckParents(folder);
            foreach (var name in names)
            {
                string path = Path.Combine(folder,name);
                PayloadUpdate.CheckParents(path);
                if (File.Exists(path)) File.Delete(path);
            }
            if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        }

        if (options.Snapshots)
        {
            Remove(Path.Combine(local,"Snapshots"), "scans-v1.sqlite-wal", "scans-v1.sqlite-shm",
                "scans-v1.sqlite-journal", "scans-v1.sqlite");
            Remove(local, "journal.json");
        }
        if (options.History)
        {
            Remove(Path.Combine(roaming,"logs"), "history.json");
            Remove(local, "activity.json", "monitor.json", "observer.pid", "observer.pid.lock", "journal.json", "catalog.json");
        }
        if (options.Preferences)
        {
            Remove(roaming, "exclusions.json");
            string web = Path.Combine(local, "WebView2");
            if (!Path.IsPathFullyQualified(web) || web.StartsWith(@"\\"))
                throw new IOException("Cannot safely identify the local browser profile.");
            // The separate WebView2 process releases profile files shortly after the window closes.
            for (int retry = 0; ; retry++)
            {
                PayloadUpdate.CheckParents(web);
                try
                {
                    if (Directory.Exists(web)) Directory.Delete(web, recursive:true);
                    break;
                }
                catch (IOException) when (retry < 30) { Thread.Sleep(200); }
            }
        }
        if (options.Downloads)
            foreach (var folder in downloadFolders)
                Remove(folder, "CoreSweep-Setup.exe", "CoreSweep-Setup.exe.part", "download.lock");
    }
}
