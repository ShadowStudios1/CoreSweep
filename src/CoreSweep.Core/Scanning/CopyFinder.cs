using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using CoreSweep.Core.Cleaning;
using CoreSweep.Core.Models;
using CoreSweep.Core.Safety;
using Microsoft.Win32.SafeHandles;

namespace CoreSweep.Core.Scanning;

public sealed record CopyItem(int Id, string Path, long Bytes, long Modified);
public sealed record CopySet(bool Exact, CopyItem[] Items);
public sealed record CopyResult(List<CopySet> Groups, int Considered, int Skipped, bool Limited);
public sealed record HeldCopy(Guid Id, string Path, long Bytes, string Hash, long Review);

public sealed partial class ScannedVolumeTree
{
    internal IEnumerable<int> FileIds(long minimum, CancellationToken token)
    {
        for (int i = 0; i < _nodes.Length; ++i)
        {
            if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
            if (_nodes[i].IsReachable && !_nodes[i].IsDirectory && !_nodes[i].IsReparsePoint &&
                _nodes[i].LogicalBytes >= minimum) yield return i;
        }
    }
}

public sealed class CopyFinder(string workspace)
{
    private string Vault => Path.Combine(workspace, "Recovery");
    private readonly Dictionary<int, (CopyItem Item, string Hash)> _issued = [];
    private static readonly HashSet<string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg",".jpeg",".png",".bmp",".webp",".gif",".heic",".mp4",".mov",".mkv",".avi",".webm",
        ".mp3",".wav",".m4a",".flac",".ogg",".pdf",".docx",".xlsx",".pptx",".odt",".txt",".csv",
        ".zip",".rar",".7z",".tar",".gz",".iso",".psd",".raw",".tiff",".bin"
    };

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, [Out] uint[] data);

    private static bool Eligible(string path, ExclusionConfig config) =>
        Types.Contains(Path.GetExtension(path)) && (!path.Contains(@"\AppData\", StringComparison.OrdinalIgnoreCase)
            || SafetyGuard.IsPathOrSubpath(path, Path.GetTempPath()))
        && !path.Contains(@"\Windows\", StringComparison.OrdinalIgnoreCase)
        && !path.Contains(@"\Program Files", StringComparison.OrdinalIgnoreCase)
        && !path.Contains(@"\ProgramData\", StringComparison.OrdinalIgnoreCase)
        && SafetyGuard.ValidateDeletionTarget(path, false, config).IsAllowed;

    private static FileStream Open(string path, long size, bool moving = false)
    {
        if ((File.GetAttributes(path) & (FileAttributes.Offline | FileAttributes.ReparsePoint | FileAttributes.System |
            FileAttributes.Hidden | (FileAttributes)0x440000)) != 0) throw new IOException("Unavailable file.");
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            moving ? FileShare.Read | FileShare.Delete : FileShare.Read, 4096, FileOptions.SequentialScan);
        try
        {
            uint[] info = new uint[13];
            if (stream.Length != size || !GetFileInformationByHandle(stream.SafeFileHandle, info) || info[10] != 1)
                throw new IOException("File changed or has additional hard links.");
            return stream;
        }
        catch { stream.Dispose(); throw; }
    }

    private static string Digest(Stream stream, bool prefix, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            do
            {
                token.ThrowIfCancellationRequested();
                int n = stream.ReadAtLeast(buffer.AsSpan(0, 65536), 65536, false);
                hash.AppendData(buffer, 0, n);
                if (n < 65536) break;
            } while (!prefix);
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
    }

    private static string Stem(string path) => Regex.Replace(Path.GetFileNameWithoutExtension(path).ToLowerInvariant(),
        @"(?:[\s_.-]*(?:\(\d+\)|copy|final|edited|v\d+|\d{3,4}p|\d{2,5}x\d{2,5}))+$", "", RegexOptions.NonBacktracking);

    public CopyResult Find(ScannedVolumeTree tree, long minimum, bool variants, ExclusionConfig config, CancellationToken token,
        Func<Stream,ulong>? imageHash = null)
    {
        _issued.Clear();
        int skipped = 0;
        var files = new List<CopyItem>();
        bool limited = false;
        foreach (var id in tree.FileIds(Math.Max(1, minimum), token))
        {
            var path = tree.ReconstructPath(id);
            if (!Types.Contains(Path.GetExtension(path))) continue;
            if (imageHash != null && Path.GetExtension(path).ToLowerInvariant() is not (".jpg" or ".jpeg" or ".png" or ".bmp")) continue;
            if (files.Count == (imageHash != null ? 2000 : 50000)) { limited = true; break; }
            try
            {
                if (!Eligible(path, config)) { skipped++; continue; }
                var info = new FileInfo(path);
                files.Add(new(id, path, info.Length, new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeMilliseconds()));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { skipped++; }
        }
        var groups = new List<CopySet>();
        string Fingerprint(CopyItem file, bool prefix)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var s = Open(file.Path, file.Bytes);
                return Digest(s, prefix, token);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { skipped++; return ""; }
        }
        void Add(IEnumerable<CopyItem> matches, string? hash)
        {
            var items = matches.OrderBy(m => Path.GetFileName(m.Path).Length).ThenBy(m => m.Modified).Take(25).ToArray();
            if (items.Length < 2) return;
            if (matches.Count() > items.Length) limited = true;
            groups.Add(new(hash != null, items));
            foreach (var item in items) _issued[item.Id] = (item, hash ?? "");
        }
        if (imageHash != null)
        {
            // Bound work and memory. Each image joins at most one cluster, compared to its first member.
            var clusters = new List<(ulong Key, List<CopyItem> Members)>();
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                if (file.Bytes > 24000000) { skipped++; continue; }
                try
                {
                    using var input = Open(file.Path,file.Bytes);
                    ulong key = imageHash(input);
                    var cluster = clusters.Find(c => System.Numerics.BitOperations.PopCount(key ^ c.Key) <= 5);
                    if (cluster.Members == null) clusters.Add((key,[file]));
                    else cluster.Members.Add(file);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException
                    or ArgumentException or InvalidOperationException or FormatException or COMException) { skipped++; }
            }
            foreach (var cluster in clusters.Where(c => c.Members.Count > 1).OrderByDescending(c => c.Members.Count))
            {
                if (groups.Count >= 100) { limited = true; break; }
                Add(cluster.Members,null);
            }
        }
        else if (variants)
        {
            foreach (var group in files.GroupBy(f => Stem(f.Path)).Where(g => g.Key.Length >= 3 && g.Count() > 1)
                .OrderByDescending(g => g.Sum(f => f.Bytes)))
            {
                if (groups.Count >= 100) { limited = true; break; }
                Add(group, null);
            }
        }
        else
        {
            foreach (var size in files.GroupBy(f => f.Bytes).Where(g => g.Count() > 1).OrderByDescending(g => g.Key))
            foreach (var first in size.GroupBy(f => Fingerprint(f, true)).Where(g => g.Key != "" && g.Count() > 1))
            foreach (var full in first.GroupBy(f => size.Key <= 65536 ? first.Key : Fingerprint(f, false)))
            {
                if (full.Key != "") Add(full, full.Key);
                if (groups.Count >= 100) return new(groups, files.Count, skipped, true);
            }
        }
        return new(groups, files.Count, skipped, limited);
    }

    public Stream Preview(int id, ExclusionConfig config)
    {
        var file = _issued[id].Item;
        if (!Eligible(file.Path, config) || file.Bytes > 24000000 ||
            Path.GetExtension(file.Path).ToLowerInvariant() is not (".jpg" or ".jpeg" or ".png" or ".bmp"))
            throw new IOException("Preview unavailable.");
        return Open(file.Path, file.Bytes);
    }

    private string Data(Guid id) => Path.Combine(Vault, id.ToString("N") + ".held");
    private string Meta(Guid id) => Data(id) + ".json";
    private void CheckVault()
    {
        Directory.CreateDirectory(Vault);
        FastWin32Scanner.CheckRoot(Vault);
    }

    public HeldCopy Hold(int id, int keep, int days, ExclusionConfig config)
    {
        var source = _issued[id];
        var keeper = _issued[keep];
        var file = source.Item;
        if (id == keep || keeper.Hash == "" || source.Hash != keeper.Hash ||
            !Eligible(file.Path, config) || !Eligible(keeper.Item.Path, config) ||
            !StringComparer.OrdinalIgnoreCase.Equals(Path.GetPathRoot(file.Path), Path.GetPathRoot(Vault)))
            throw new IOException("Select two verified copies. Recovery requires a file on the same drive as CoreSweep data.");
        CheckVault();
        using var original = Open(keeper.Item.Path, keeper.Item.Bytes);
        using var copy = Open(file.Path, file.Bytes, true);
        if (Digest(original, false, default) != source.Hash || Digest(copy, false, default) != source.Hash)
            throw new IOException("The files have changed. Search again.");
        var record = new HeldCopy(Guid.NewGuid(), file.Path, file.Bytes, source.Hash,
            DateTimeOffset.UtcNow.AddDays(Math.Clamp(days, 1, 365)).ToUnixTimeMilliseconds());
        Workspace.Write(Meta(record.Id), JsonSerializer.Serialize(record));
        try { File.Move(file.Path, Data(record.Id)); }
        catch { File.Delete(Meta(record.Id)); throw; }
        _issued.Remove(id);
        return record;
    }

    public List<HeldCopy> List()
    {
        CheckVault();
        var results = new List<HeldCopy>();
        foreach (string path in Directory.EnumerateFiles(Vault, "*.held.json"))
        {
            try
            {
                var record = JsonSerializer.Deserialize<HeldCopy>(File.ReadAllText(path));
                if (record != null && Meta(record.Id) == path && File.Exists(Data(record.Id))) results.Add(record);
            }
            catch (JsonException) { }
        }
        return results;
    }

    public List<HeldCopy> Release(Guid id, bool recycle, ExclusionConfig config)
    {
        var held = List().Single(h => h.Id == id);
        using (var s = Open(Data(id), held.Bytes))
            if (Digest(s, false, default) != held.Hash) throw new IOException("Recovery file changed.");
        if (recycle)
        {
            var result = RecycleBin.Move(Data(id));
            if (!result.Ok) throw new IOException(result.Error);
        }
        else
        {
            if (!Eligible(held.Path, config)) throw new IOException("Restore location is protected.");
            File.Move(Data(id), held.Path);
        }
        File.Delete(Meta(id));
        return List();
    }
}
