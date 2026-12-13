using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;

namespace CoreSweep.Core.Apps;

// This account's Explorer launch records are hints. Missing records never imply inactivity.
internal static class AppActivity
{
    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(in Guid id, uint flags, IntPtr token, out IntPtr path);

    internal static string Decode(string name) => string.Create(name.Length, name, (outChars, input) =>
    {
        for (int i = 0; i < input.Length; i++)
            outChars[i] = input[i] switch
            {
                >= 'a' and <= 'm' or >= 'A' and <= 'M' => (char)(input[i] + 13),
                >= 'n' and <= 'z' or >= 'N' and <= 'Z' => (char)(input[i] - 13),
                _ => input[i]
            };
    });

    internal static long? Timestamp(byte[]? data, DateTimeOffset now)
    {
        if (data is not { Length: 72 }) return null;
        long ticks = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(60));
        if (ticks < DateTimeOffset.UnixEpoch.ToFileTime() || ticks > now.ToFileTime()) return null;
        return DateTimeOffset.FromFileTime(ticks).ToUnixTimeMilliseconds();
    }

    private static Dictionary<string, long> ReadHistory()
    {
        Dictionary<string, long> history = new(AppCatalog.Names);
        Dictionary<Guid, string> folders = [];
        try
        {
            using var keys = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist");
            if (keys == null) return history;
            foreach (string group in keys.GetSubKeyNames())
            {
                using var count = keys.OpenSubKey(group + @"\Count");
                if (count == null) continue;
                foreach (string value in count.GetValueNames())
                {
                    if (!value.EndsWith(".rkr", StringComparison.OrdinalIgnoreCase)) continue; // ROT13 .exe
                    var time = Timestamp(count.GetValue(value) as byte[], DateTimeOffset.UtcNow);
                    if (!time.HasValue) continue;
                    string path = Decode(value);
                    if (path.Length > 39 && path[38] == '\\' && Guid.TryParseExact(path[..38], "B", out var id))
                    {
                        if (!folders.TryGetValue(id, out var folder))
                        {
                            var hr = SHGetKnownFolderPath(in id, 0x4000, IntPtr.Zero, out var ptr);
                            try { folders[id] = folder = hr == 0 ? Marshal.PtrToStringUni(ptr) ?? "" : ""; }
                            finally { Marshal.FreeCoTaskMem(ptr); }
                        }
                        path = folder + path[38..];
                    }
                    path = AppCatalog.LocalPath(path);
                    if (path != "") history[path] = Math.Max(history.GetValueOrDefault(path), time.Value);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException)
        {
            history.Clear();
        }
        return history;
    }

    public static HashSet<string> Running()
    {
        HashSet<string> live = new(AppCatalog.Names);
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            try
            {
                using var module = process.MainModule;
                if (module != null) live.Add(module.FileName);
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { }
        }
        return live;
    }

    public static List<InstalledApp> Load() => Match(AppCatalog.Read(), ReadHistory(), Running());

    internal static List<InstalledApp> Match(List<InstalledApp> apps, Dictionary<string, long> history, HashSet<string> live)
    {
        var roots = apps.Where(a => a.Root != "").ToLookup(a => a.Root, AppCatalog.Names);
        var icons = apps.Where(a => a.Icon != "").ToLookup(a => a.Icon, AppCatalog.Names);
        Dictionary<string, long> last = [];
        HashSet<string> running = [];
        foreach (var path in history.Keys.Concat(live).Distinct(AppCatalog.Names))
        {
            bool active = live.Contains(path);
            bool helper = Path.GetFileName(path).StartsWith("unins", StringComparison.OrdinalIgnoreCase)
                || AppCatalog.Names.Equals(Path.GetFileName(path), "Update.exe");
            var owners = icons[path];
            for (var dir = Path.GetDirectoryName(path); dir != null && !owners.Any(); dir = Path.GetDirectoryName(dir))
                owners = roots[dir];
            foreach (var app in owners)
            {
                if (active) running.Add(app.Id);
                if (!helper && owners.Count() == 1 && history.TryGetValue(path, out long time))
                    last[app.Id] = Math.Max(last.GetValueOrDefault(app.Id), time);
            }
        }
        return apps.Select(a => a with
        {
            LastLaunch = last.TryGetValue(a.Id, out var date) ? date : null,
            Running = running.Contains(a.Id)
        }).ToList();
    }
}
