using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using CoreSweep.Core.Models;
using CoreSweep.Core.Safety;
using static System.Environment;

namespace CoreSweep.Core.Apps;

public sealed record AppFolder(string Id, string Path, long Bytes, long Files, string Source,
    [property: JsonIgnore] string Stamp)
{
    internal CleanupCandidate Candidate() => new()
    {
        Id = Id, Title = "App leftovers · " + System.IO.Path.GetFileName(Path), Path = Path,
        Bytes = Bytes, FileCount = Files, IsDirectory = true, CleanActionType = "DeletePath",
        Category = nameof(CleanupCategory.UninstalledAppLeftovers), Tier = nameof(CleanupTier.ReviewOptional)
    };
}

internal static class AppResidue
{
    private static readonly HashSet<string> Common = new(StringComparer.OrdinalIgnoreCase)
    {
        "Programs", "Program Files", "Program Files (x86)", "AppData", "ProgramData", "Local", "LocalLow",
        "Roaming", "Windows", "Microsoft", "Microsoft Shared", "Packages", "Temp", "Cache", "Logs",
        "Google", "Apple", "Adobe", "Mozilla", "NVIDIA", "Intel", "Common", "Common Files", "Data",
        "Apps", "Shared", "Package Cache", "System32", "System", "Users", "Documents", "Downloads",
        "Application Data", "CrashDumps", "Start Menu", "Application", "Update", "Backup", "Installer",
        "Default", "Public", "Desktop", "Games", "Profiles", "Settings", "Drivers", "Tools", "Code Cache"
    };

    internal static bool Specific(string part) => part.Length is >= 3 and <= 120 &&
        !part.EndsWith('.') && part == part.Trim() && part.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
        !part.Contains('~') && !Common.Contains(part);

    internal static string Product(string name) =>
        Regex.Replace(name, @"\s+\((?:x64|x86|32-bit|64-bit)\)$", "", RegexOptions.IgnoreCase);

    internal static IEnumerable<string> Roots()
    {
        var local = GetFolderPath(SpecialFolder.LocalApplicationData);
        var profile = GetFolderPath(SpecialFolder.UserProfile);
        if (local.Length > 0) { yield return local; yield return Path.Combine(local, "Programs"); }
        if (profile.Length > 0) yield return Path.Combine(profile, @"AppData\LocalLow");
        yield return GetFolderPath(SpecialFolder.ApplicationData);
        yield return GetFolderPath(SpecialFolder.CommonApplicationData);
        yield return GetFolderPath(SpecialFolder.ProgramFiles);
        yield return GetFolderPath(SpecialFolder.ProgramFilesX86);
    }

    // Search only exact product folders in known locations. Never return the publisher folder.
    internal static List<AppFolder> Find(InstalledApp app, List<InstalledApp> others, HashSet<string> running,
        ExclusionConfig exclusions, IEnumerable<string> roots)
    {
        string name = Product(app.Name);
        if (app.Shared || !Specific(name) || AppCatalog.Names.Equals(name, app.Publisher) ||
            others.Any(a => AppCatalog.Names.Equals(Product(a.Name), name) || AppCatalog.Names.Equals(a.Publisher, name)))
            return [];
        HashSet<string> paths = new(AppCatalog.Names);
        foreach (var root in roots.Where(r => Path.IsPathFullyQualified(r) && !r.StartsWith(@"\\")))
        {
            bool programs = AppCatalog.Names.Equals(root, GetFolderPath(SpecialFolder.ProgramFiles)) ||
                AppCatalog.Names.Equals(root, GetFolderPath(SpecialFolder.ProgramFilesX86));
            if (!programs)
            {
                paths.Add(Path.Combine(root, name));
                if (Specific(app.Publisher)) paths.Add(Path.Combine(root, app.Publisher, name));
            }
            // Installation trees need evidence from the original registry entry as well as a name match.
            if (app.Root != "" && AppCatalog.Names.Equals(Path.GetFileName(app.Root), name) &&
                (AppCatalog.Names.Equals(Path.GetDirectoryName(app.Root), root) ||
                 AppCatalog.Names.Equals(Path.GetDirectoryName(Path.GetDirectoryName(app.Root)), root)))
                paths.Add(app.Root);
        }
        List<AppFolder> results = [];
        foreach (var path in paths.OrderBy(p => p.Length))
        {
            bool Contains(string p) => p != "" && SafetyGuard.IsPathOrSubpath(p, path);
            if (path.Length >= 245 || !Directory.Exists(path) || running.Any(Contains) ||
                (Contains(app.Icon) && app.Icon.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(app.Icon)) ||
                results.Any(r => SafetyGuard.IsPathOrSubpath(path, r.Path)) ||
                others.Any(a => Contains(a.Root) || Contains(a.Icon) ||
                    (a.Root != "" && SafetyGuard.IsPathOrSubpath(path, a.Root)))) continue;
            var source = AppCatalog.Names.Equals(path, app.Root) ? "Former install folder" : "Exact product name";
            if (Measure(path, source, exclusions) is { } item) results.Add(item);
        }
        return results;
    }

    internal static AppFolder? Measure(string path, string source, ExclusionConfig exclusions)
    {
        if (!SafetyGuard.ValidateDeletionTarget(path, false, exclusions).IsAllowed ||
            SafetyGuard.InspectProtectionStatus(path).IsProtected) return null;

        // Stream directory metadata into a change detector. Never read the contents of personal files.
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long files = 0, bytes = 0;
        Stack<DirectoryInfo> pending = new();
        pending.Push(new(path));
        try
        {
            while (pending.TryPop(out var dir))
            {
                if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) return null;
                hash.AppendData(BitConverter.GetBytes(dir.LastWriteTimeUtc.Ticks));
                foreach (var entry in dir.EnumerateFileSystemInfos())
                {
                    if ((entry.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0 ||
                        SafetyGuard.InspectProtectionStatus(entry.FullName).IsProtected ||
                        SafetyGuard.IsExcludedByUserRules(entry.FullName, exclusions)) return null;
                    hash.AppendData(Encoding.Unicode.GetBytes(entry.FullName));
                    hash.AppendData(BitConverter.GetBytes(entry.LastWriteTimeUtc.Ticks));
                    if (entry is DirectoryInfo child) pending.Push(child);
                    else if (entry is FileInfo file)
                    {
                        hash.AppendData(BitConverter.GetBytes(file.Length));
                        files++;
                        bytes += file.Length;
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        return new(Guid.NewGuid().ToString("N"), path, bytes, files, source, Convert.ToHexString(hash.GetHashAndReset()));
    }
}
