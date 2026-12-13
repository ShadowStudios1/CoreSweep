using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;

namespace CoreSweep.Setup;

/// <summary>Prepare files on the destination volume, back up replaced files,
/// then commit. Unrelated files in the install folder are left alone.</summary>
public static class PayloadUpdate
{
    public const string Uninstaller = "CoreSweep-Uninstall.exe";

    public static string ValidateLocation(string path, bool requireInstalled = false)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || path.AsSpan(2).Contains(':'))
            throw new IOException("Choose a local application directory.");
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (Path.GetPathRoot(root) == root) throw new IOException("A drive root is not an installation directory.");
        CheckParents(root);
        bool existing = File.Exists(Path.Combine(root, "CoreSweep.exe")) &&
            File.Exists(Path.Combine(root, Uninstaller)) && File.Exists(Path.Combine(root, "wwwroot", "index.html"));
        if (!existing && (requireInstalled || Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any()))
            throw new IOException("Choose an empty directory or an existing CoreSweep installation.");
        return root;
    }

    internal static void CheckParents(string path)
    {
        for (var p = new DirectoryInfo(path); p != null; p = p.Parent)
        {
            try
            {
                if ((File.GetAttributes(p.FullName) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Setup cannot write through a link or junction.");
            }
            catch (DirectoryNotFoundException) { }
            catch (FileNotFoundException) { }
        }
    }

    // The ZIP and local uninstaller are supplied by Setup, never downloaded.
    public static long Apply(Stream zip, string location, string setup, Action<long> commit,
        IProgress<(int Pct, string Status)>? progress = null, CancellationToken ct = default)
    {
        string root = ValidateLocation(location);
        string work = Path.Combine(root, ".update-" + Guid.NewGuid().ToString("N"));
        string stage = Path.Combine(work, "new");
        string backup = Path.Combine(work, "previous");
        var undo = new Stack<(string Destination, string? Backup)>();
        bool retainBackup = false;
        try
        {
            long bytes = InstallerEngine.ExtractPayloadArchive(zip, stage, progress, ct);
            foreach (var required in new[] { "CoreSweep.exe", "CoreSweep.dll", @"wwwroot\index.html" })
                if (!File.Exists(Path.Combine(stage, required))) throw new IOException("Incomplete installer payload.");
            File.Copy(setup, Path.Combine(stage, Uninstaller));
            bytes += new FileInfo(setup).Length;
            progress?.Report((84, "Applying verified files..."));

            void Replace(string relative, string? source)
            {
                ct.ThrowIfCancellationRequested();
                string dest = Path.Combine(root, relative);
                CheckParents(dest);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                string? previous = null;
                if (File.Exists(dest))
                {
                    previous = Path.Combine(backup, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(previous)!);
                    File.Move(dest, previous);
                }
                undo.Push((dest, previous));
                if (source != null) File.Move(source, dest);
            }

            foreach (string file in Directory.EnumerateFiles(stage, "*", SearchOption.AllDirectories))
                Replace(Path.GetRelativePath(stage, file), file);

            // Vite changes the entry filenames on each release. Retire only
            // generated bundles referenced by the old application's index.
            string oldIndex = Path.Combine(backup, @"wwwroot\index.html");
            if (File.Exists(oldIndex))
            {
                foreach (Match match in Regex.Matches(File.ReadAllText(oldIndex), @"assets/(index-[\w-]{8}\.(?:js|css))\b"))
                {
                    string rel = Path.Combine(@"wwwroot\assets", match.Groups[1].Value);
                    string dest = Path.Combine(root, rel);
                    if (File.Exists(dest) && !undo.Any(x => x.Destination.Equals(dest, StringComparison.OrdinalIgnoreCase)))
                        Replace(rel, null);
                }
            }
            commit(bytes);
            return bytes;
        }
        catch (Exception failure)
        {
            var errors = new List<Exception>();
            while (undo.TryPop(out var item))
            {
                try
                {
                    File.Delete(item.Destination);
                    if (item.Backup != null) File.Move(item.Backup, item.Destination);
                }
                catch (Exception error) { errors.Add(error); }
            }
            if (errors.Count > 0)
            {
                retainBackup = true;
                throw new AggregateException($"Could not fully roll back. Backups remain at {backup}.", [failure, .. errors]);
            }
            throw;
        }
        finally
        {
            if (!retainBackup && Directory.Exists(work))
            {
                try { Directory.Delete(work, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    public static IEnumerable<string> OwnedPaths(ZipArchive archive, string root)
    {
        foreach (var entry in archive.Entries)
        {
            if (entry.Name.Length == 0 || entry.FullName.EndsWith('\\')) continue;
            string path = Path.GetFullPath(Path.Combine(root, entry.FullName.Replace('/', '\\')));
            if (path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase) && !path.AsSpan(2).Contains(':'))
            {
                CheckParents(path);
                yield return path;
            }
        }
    }
}
