using System.Text.RegularExpressions;
using CoreSweep.Core.Models;

namespace CoreSweep.Core.Safety;

public readonly record struct SafetyValidationResult(bool IsAllowed, string? BlockReason);

/// <summary>
/// Multi-layer defense-in-depth safety engine that blocks accidental or harmful
/// deletion of critical OS files, active system components, personal libraries,
/// browser data, and user-excluded paths.
/// </summary>
public static class SafetyGuard
{
    private static readonly string SystemRoot = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.Windows)).TrimEnd('\\');
    private static readonly string SystemDriveRoot = (Path.GetPathRoot(SystemRoot) ?? @"C:\").TrimEnd('\\');
    private static readonly string UserProfileRoot = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)).TrimEnd('\\');
    private static readonly string AppBaseDir = AppContext.BaseDirectory.TrimEnd('\\');
    private static readonly string CoreSweepDataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CoreSweep").TrimEnd('\\');

    // Layer 2: Immutable OS directories that must NEVER be deleted directly
    private static readonly string[] ImmutableSystemDirs =
    [
        SystemRoot,
        $@"{SystemRoot}\System32",
        $@"{SystemRoot}\SysWOW64",
        $@"{SystemRoot}\WinSxS",
        $@"{SystemRoot}\Boot",
        $@"{SystemRoot}\servicing",
        $@"{SystemRoot}\SystemApps",
        $@"{SystemRoot}\SystemResources",
        $@"{SystemRoot}\Fonts",
        $@"{SystemRoot}\Globalization",
        $@"{SystemRoot}\INF",
        $@"{SystemRoot}\assembly",
        $@"{SystemRoot}\Microsoft.NET",
        $@"{SystemRoot}\Installer",
        $@"{SystemRoot}\SoftwareDistribution",
        $@"{SystemDriveRoot}\Program Files",
        $@"{SystemDriveRoot}\Program Files (x86)",
        $@"{SystemDriveRoot}\ProgramData",
        $@"{SystemDriveRoot}\Users",
        $@"{SystemDriveRoot}\Recovery",
        $@"{SystemDriveRoot}\System Volume Information",
        $@"{SystemDriveRoot}\$Recycle.Bin",
        $@"{SystemDriveRoot}\Program Files\WindowsApps",
        $@"{SystemDriveRoot}\ProgramData\Microsoft\Windows Defender",
        $@"{SystemDriveRoot}\Program Files (x86)\Microsoft\EdgeWebView",
        $@"{SystemDriveRoot}\Program Files (x86)\Microsoft\EdgeCore",
        $@"{SystemDriveRoot}\Program Files (x86)\Microsoft\Edge",
        UserProfileRoot,
        $@"{UserProfileRoot}\AppData",
        $@"{UserProfileRoot}\AppData\Local",
        $@"{UserProfileRoot}\AppData\Roaming",
        $@"{UserProfileRoot}\AppData\LocalLow",
        $@"{UserProfileRoot}\Desktop",
        $@"{UserProfileRoot}\Documents",
        $@"{UserProfileRoot}\Downloads",
        $@"{UserProfileRoot}\Pictures",
        $@"{UserProfileRoot}\Videos",
        $@"{UserProfileRoot}\Music",
        $@"{UserProfileRoot}\OneDrive",
        $@"{UserProfileRoot}\Saved Games"
    ];

    // Protected subdirectories (entire subtree blocked from direct file deletion)
    private static readonly string[] ImmutableSubtreePrefixes =
    [
        $@"{SystemRoot}\System32",
        $@"{SystemRoot}\SysWOW64",
        $@"{SystemRoot}\WinSxS",
        $@"{SystemRoot}\Boot",
        $@"{SystemRoot}\servicing",
        $@"{SystemRoot}\SystemApps",
        $@"{SystemRoot}\SystemResources",
        $@"{SystemRoot}\Fonts",
        $@"{SystemRoot}\assembly",
        $@"{SystemRoot}\Microsoft.NET",
        $@"{SystemDriveRoot}\System Volume Information",
        $@"{SystemDriveRoot}\Recovery",
        $@"{SystemDriveRoot}\Program Files\WindowsApps",
        $@"{SystemDriveRoot}\ProgramData\Microsoft\Windows Defender",
        $@"{SystemDriveRoot}\Program Files (x86)\Microsoft\EdgeWebView",
        $@"{SystemDriveRoot}\Program Files (x86)\Microsoft\EdgeCore",
        CoreSweepDataDir
    ];

    private static readonly HashSet<string> CriticalFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "hiberfil.sys", "pagefile.sys", "swapfile.sys", "bootmgr", "bootnxt",
        "ntuser.dat", "ntuser.dat.log1", "ntuser.dat.log2", "usrclass.dat",
        "desktop.ini", "$mft", "$logfile", "$bitmap", "$boot", "$volume"
    };

    private static readonly HashSet<string> PersonalExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".heic", ".webp", ".raw", ".cr2", ".nef", ".dng",
        ".mp4", ".mkv", ".mov", ".avi", ".wmv", ".mp3", ".flac", ".wav", ".aac",
        ".docx", ".xlsx", ".pptx", ".pdf", ".psd", ".ai", ".prproj", ".aep"
    };

    private static readonly string[] SafeUserProtectTokens =
    [
        "DO NOT DELETE", "_KEEP", "PRIORITY HIGH"
    ];

    /// <summary>
    /// Quick protection badge inspection for the Storage Explorer tree UI.
    /// </summary>
    public static (bool IsProtected, string? Reason) InspectProtectionStatus(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return (true, "Empty path");

        string norm = fullPath.TrimEnd('\\');
        if (norm.Length <= 2 && norm.EndsWith(':'))
            return (true, "Volume root");

        string fileName = Path.GetFileName(norm);
        if (CriticalFileNames.Contains(fileName))
            return (true, "Critical Windows kernel/system file");

        foreach (string imm in ImmutableSystemDirs)
        {
            if (norm.Equals(imm, StringComparison.OrdinalIgnoreCase))
                return (true, "Core Windows / User Profile directory");
        }

        foreach (string sub in ImmutableSubtreePrefixes)
        {
            if (IsPathOrSubpath(norm, sub))
                return (true, "Protected Windows OS subsystem");
        }

        foreach (string tok in SafeUserProtectTokens)
        {
            if (norm.Contains(tok, StringComparison.OrdinalIgnoreCase))
                return (true, $"User-protected marker ({tok})");
        }

        return (false, null);
    }

    /// <summary>
    /// Full 4-layer validation executed before ANY deletion or recommendation action.
    /// </summary>
    public static SafetyValidationResult ValidateDeletionTarget(
        string rawPath,
        bool childrenOnly,
        ExclusionConfig? exclusions,
        IReadOnlyCollection<string>? activeBrowserDataDirs = null,
        bool allowVerifiedInstallerFile = false,
        bool allowCoreSweepPantherCleanup = false,
        bool rebootPending = false)
    {
        // Layer 1: Canonicalization & format validation
        if (string.IsNullOrWhiteSpace(rawPath))
            return new(false, "Layer 1: Target path is empty.");

        if (rawPath.Contains('*') || rawPath.Contains('?') || rawPath.StartsWith(@"\\.", StringComparison.Ordinal))
            return new(false, "Layer 1: Wildcards and raw device paths are blocked.");

        if (!Path.IsPathFullyQualified(rawPath) || rawPath.AsSpan(2).Contains(':'))
            return new(false, "Layer 1: Relative paths are not permitted.");

        string norm;
        try
        {
            norm = Path.GetFullPath(rawPath).TrimEnd('\\');
        }
        catch (Exception ex)
        {
            return new(false, $"Layer 1: Invalid path ({ex.Message}).");
        }

        if (norm.Length <= 2 || norm.StartsWith(@"\\", StringComparison.Ordinal))
            return new(false, "Layer 1: Drive roots and UNC shares cannot be deleted.");

        if (IsPathOrSubpath(norm, AppBaseDir))
            return new(false, "Layer 1: CoreSweep cannot delete its own application directory.");

        if (IsPathOrSubpath(AppBaseDir, norm) || IsPathOrSubpath(CoreSweepDataDir, norm))
            return new(false, "This folder contains CoreSweep or its data.");
        try
        {
            for (string? p = norm; p != null; p = Path.GetDirectoryName(p))
            {
                try
                {
                    if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                        return new(false, "Links, junctions and their descendants cannot be cleaned.");
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            return new(false, "Unable to verify the target path.");
        }

        // Layer 2: Immutable Windows OS Denylist
        string name = Path.GetFileName(norm);
        if (CriticalFileNames.Contains(name))
            return new(false, $"Layer 2: '{name}' is a protected Windows system/hive file.");

        foreach (string imm in ImmutableSystemDirs)
        {
            if (norm.Equals(imm, StringComparison.OrdinalIgnoreCase))
                return new(false, $"Layer 2: '{norm}' is an immutable root/system directory.");
        }

        // Special controlled subtrees
        string installerDir = $@"{SystemRoot}\Installer";
        if (IsPathOrSubpath(norm, installerDir))
        {
            if (!allowVerifiedInstallerFile || norm.Equals(installerDir, StringComparison.OrdinalIgnoreCase))
                return new(false, "Layer 2: Direct deletion inside Windows\\Installer is blocked unless verified unreferenced by Windows Installer COM.");
        }

        string pantherDir = $@"{SystemRoot}\Panther";
        if (IsPathOrSubpath(norm, pantherDir) && !allowCoreSweepPantherCleanup)
            return new(false, "Layer 2: Windows\\Panther is protected unless clearing verified setup log files.");

        foreach (string sub in ImmutableSubtreePrefixes)
        {
            if (IsPathOrSubpath(norm, sub))
                return new(false, $"Layer 2: '{sub}' is an immutable Windows OS subtree (use official DISM/VSS tools only).");
        }

        // Layer 3: Live Context & Personal Shields
        if (rebootPending)
        {
            if (IsPathOrSubpath(norm, $@"{SystemRoot}\SoftwareDistribution") ||
                IsPathOrSubpath(norm, $@"{SystemDriveRoot}\$WinREAgent"))
            {
                return new(false, "Layer 3: Windows Update reboot is currently pending — restart before cleaning update caches.");
            }
        }

        foreach (string tok in SafeUserProtectTokens)
        {
            if (norm.Contains(tok, StringComparison.OrdinalIgnoreCase))
                return new(false, $"Layer 3: Protected folder marker '{tok}' detected in path.");
        }

        if (exclusions?.ProtectHibernation != false &&
            name.Equals("hiberfil.sys", StringComparison.OrdinalIgnoreCase))
        {
            return new(false, "Layer 3: Hibernation protection is enabled.");
        }

        if (exclusions?.ProtectActiveBrowsers != false && activeBrowserDataDirs != null)
        {
            foreach (string browserDir in activeBrowserDataDirs)
            {
                if (string.IsNullOrWhiteSpace(browserDir)) continue;
                string bNorm = browserDir.TrimEnd('\\');
                if (IsPathOrSubpath(norm, bNorm) || IsPathOrSubpath(bNorm, norm))
                    return new(false, $"Layer 3: Active browser profile/data is protected ({Path.GetFileName(bNorm)}).");
            }
        }

        if (exclusions?.ProtectGameSaves != false)
        {
            if (IsPathOrSubpath(norm, $@"{UserProfileRoot}\Saved Games") ||
                IsPathOrSubpath(norm, $@"{UserProfileRoot}\AppData\Roaming\GSE Saves") ||
                IsPathOrSubpath(norm, $@"{UserProfileRoot}\Documents\My Games"))
            {
                return new(false, "Layer 3: Game saves protection is enabled.");
            }
        }

        if (exclusions?.ProtectPersonalLibraries != false)
        {
            string ext = Path.GetExtension(norm);
            if (!string.IsNullOrEmpty(ext) && PersonalExtensions.Contains(ext) &&
                (IsPathOrSubpath(norm, $@"{UserProfileRoot}\Pictures") ||
                 IsPathOrSubpath(norm, $@"{UserProfileRoot}\Videos") ||
                 IsPathOrSubpath(norm, $@"{UserProfileRoot}\Music") ||
                 IsPathOrSubpath(norm, $@"{UserProfileRoot}\OneDrive")))
            {
                return new(false, "Layer 3: Personal media/document protection is enabled.");
            }
        }

        if (exclusions?.Rules.Any(rule => rule.MatchType is "PathPrefix" or "ExactPath" &&
            IsPathOrSubpath(rule.Pattern, norm)) == true)
            return new(false, "Contains a protected path.");

        // Layer 4: User Exclusions
        if (exclusions != null && IsExcludedByUserRules(norm, exclusions))
        {
            return new(false, "Layer 4: Excluded by user exclusion rule.");
        }

        return new(true, null);
    }

    // A single shell move can otherwise sweep up exclusions, links and keep
    // markers below an apparently harmless parent. Fail closed on unreadable paths.
    public static SafetyValidationResult CheckContents(string root, ExclusionConfig config)
    {
        var stack = new Stack<string>();
        stack.Push(root);
        try
        {
            while (stack.TryPop(out string? current))
            {
                foreach (var entry in new DirectoryInfo(current).EnumerateFileSystemInfos())
                {
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0 ||
                        InspectProtectionStatus(entry.FullName).IsProtected || IsExcludedByUserRules(entry.FullName, config))
                        return new(false, $"Contains protected content ({entry.Name}).");
                    if ((entry.Attributes & FileAttributes.Directory) != 0) stack.Push(entry.FullName);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(false, "Cannot verify all contents of this folder.");
        }
        return new(true, null);
    }

    public static bool IsExcludedByUserRules(string fullPath, ExclusionConfig exclusions)
    {
        string norm = fullPath.TrimEnd('\\');
        foreach (var rule in exclusions.Rules)
        {
            if (string.IsNullOrWhiteSpace(rule.Pattern)) continue;
            string pat = rule.Pattern.Trim().TrimEnd('\\');

            switch (rule.MatchType)
            {
                case "ExactPath":
                    if (norm.Equals(pat, StringComparison.OrdinalIgnoreCase))
                        return true;
                    break;
                case "PathPrefix":
                    if (IsPathOrSubpath(norm, pat))
                        return true;
                    break;
                case "Glob":
                    if (MatchesGlob(norm, pat))
                        return true;
                    break;
            }
        }
        return false;
    }

    public static bool IsPathOrSubpath(string candidate, string parent)
    {
        string c = candidate.TrimEnd('\\');
        string p = parent.TrimEnd('\\');
        return c.Equals(p, StringComparison.OrdinalIgnoreCase) ||
               c.Length > p.Length && c[p.Length] == '\\' && c.StartsWith(p, StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesGlob(string path, string globPattern)
    {
        string regex = "^" + Regex.Escape(globPattern)
            .Replace(@"\*\*", ".*")
            .Replace(@"\*", @"[^\\]*")
            .Replace(@"\?", ".") + "$";
        return Regex.IsMatch(path, regex, RegexOptions.IgnoreCase);
    }
}
