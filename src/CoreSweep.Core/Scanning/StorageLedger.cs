using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using CoreSweep.Core.Models;
using Microsoft.Data.Sqlite;

namespace CoreSweep.Core.Scanning;

public sealed record ScanPoint(string Id, string Root, string Engine, long At, long Bytes, long Files, long Directories,
    long Denied, bool CompleteBreakdown, List<SpaceBucket> Types, List<SpaceBucket> Children);
public sealed record SavedIndex(List<ScanPoint> Points, long Indexed, long DiskBytes);
public sealed record SavedMatch(string Path, long Bytes, bool Directory);

// This store never supplies a live scan or a deletion target. A snapshot search is display-only.
public sealed class StorageLedger(string directory)
{
    private readonly string _database = Path.Combine(directory, "scans-v1.sqlite");
    private const int MaxSnapshots = 90;
    private const long IndexBudget = 256L << 20;

    private SqliteConnection Open()
    {
        Directory.CreateDirectory(directory);
        for (var parent = new DirectoryInfo(directory); parent != null; parent = parent.Parent)
            if ((parent.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked index folder.");
        if (File.Exists(_database) && (File.GetAttributes(_database) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Linked scan index.");
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _database, Pooling = false, DefaultTimeout = 3
        }.ToString());
        try
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                PRAGMA trusted_schema=OFF;
                PRAGMA mmap_size=33554432;
                PRAGMA cache_size=-4096;
                PRAGMA secure_delete=ON;
                CREATE TABLE IF NOT EXISTS snapshots(id INTEGER PRIMARY KEY, point TEXT NOT NULL, indexed INTEGER NOT NULL);
                CREATE TABLE IF NOT EXISTS pages(data BLOB NOT NULL);
                """;
            cmd.ExecuteNonQuery();
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    internal void Save(ScannedVolumeTree tree, DriveScanSummary scan, bool unchanged, CancellationToken ct)
    {
        using var db = Open();
        using var transaction = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "SELECT point, indexed FROM snapshots ORDER BY id DESC LIMIT 1";
        long indexed = -1;
        using (var reader = cmd.ExecuteReader())
        {
            if (unchanged && _lastTree?.TryGetTarget(out var prior) == true && ReferenceEquals(prior, tree) && reader.Read() && JsonSerializer.Deserialize<ScanPoint>(reader.GetString(0))?.Id == _previousId)
                indexed = reader.GetInt64(1);
        }
        if (indexed < 0)
        {
            cmd.CommandText = "DELETE FROM pages";
            cmd.ExecuteNonQuery();
            cmd.CommandText = "INSERT INTO pages(data) VALUES ($data)";
            var data = cmd.Parameters.Add("$data", SqliteType.Blob);
            indexed = tree.WritePages(IndexBudget, ct, bytes =>
            {
                data.Value = bytes;
                cmd.ExecuteNonQuery();
            });
            cmd.Parameters.Clear();
        }
        var point = new ScanPoint(Guid.NewGuid().ToString("N"), scan.RootPath, scan.EngineUsed,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), scan.TotalAllocatedBytes, scan.TotalFiles, scan.TotalDirectories,
            scan.AccessDeniedCount, scan.TopChildren.Count < 120 || tree.RootChildCount <= 120,
            scan.FileTypes, scan.TopChildren.Select(n => new SpaceBucket(n.Name, n.AllocatedBytes,
                (int)Math.Min(int.MaxValue, n.FileCount))).ToList());
        cmd.CommandText = """
            INSERT INTO snapshots(point, indexed) VALUES ($point,$count);
            DELETE FROM snapshots WHERE id NOT IN (SELECT id FROM snapshots ORDER BY id DESC LIMIT $max);
            """;
        cmd.Parameters.AddWithValue("$point", JsonSerializer.Serialize(point));
        cmd.Parameters.AddWithValue("$count", indexed);
        cmd.Parameters.AddWithValue("$max", MaxSnapshots);
        cmd.ExecuteNonQuery();
        ct.ThrowIfCancellationRequested();
        transaction.Commit();
        _previousId = point.Id;
        _lastTree = new(tree);
    }

    private string? _previousId;
    private WeakReference<ScannedVolumeTree>? _lastTree;

    public SavedIndex Read()
    {
        if (!File.Exists(_database)) return new([], 0, 0);
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT point, indexed FROM snapshots ORDER BY id DESC LIMIT $max";
        cmd.Parameters.AddWithValue("$max", MaxSnapshots);
        using var rows = cmd.ExecuteReader();
        List<ScanPoint> points = [];
        long indexed = 0;
        while (rows.Read())
        {
            if (points.Count == 0) indexed = rows.GetInt64(1);
            points.Add(JsonSerializer.Deserialize<ScanPoint>(rows.GetString(0)) ?? throw new InvalidDataException());
        }
        return new(points, indexed, new FileInfo(_database).Length);
    }

    public List<SavedMatch> Search(string id, string query)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > 255) throw new ArgumentException("Enter a file or folder name.");
        using var db = Open();
        using var tx = db.BeginTransaction(deferred: true);
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT point FROM snapshots ORDER BY id DESC LIMIT 1";
        if (cmd.ExecuteScalar() is not string raw || JsonSerializer.Deserialize<ScanPoint>(raw)?.Id != id)
            throw new InvalidOperationException("The saved scan changed. Reopen Saved scans and try again.");
        cmd.CommandText = "SELECT data FROM pages ORDER BY rowid";
        using var rows = cmd.ExecuteReader();
        var results = new List<SavedMatch>();
        while (rows.Read())
        {
            var page = (byte[])rows[0];
            using var buffer = new MemoryStream(page, writable: false);
            using var input = new BinaryReader(buffer);
            string parent = "";
            while (buffer.Position < buffer.Length)
            {
                byte type = input.ReadByte();
                if (type == 0) { parent = input.ReadString(); continue; }
                long size = input.ReadInt64();
                int bytes = input.ReadUInt16() * 2;
                var name = MemoryMarshal.Cast<byte, char>(page.AsSpan((int)buffer.Position, bytes));
                buffer.Position += bytes;
                if (!name.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                results.Add(new(Path.Join(parent, name.ToString()), size, type == 2));
                if (results.Count == 100) return results;
            }
        }
        return results;
    }

    public SavedIndex Clear()
    {
        if (File.Exists(_database))
        {
            using var db = Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "BEGIN IMMEDIATE; DELETE FROM pages; DELETE FROM snapshots; COMMIT; VACUUM;";
            cmd.ExecuteNonQuery();
        }
        _previousId = null;
        return Read();
    }
}

public sealed partial class ScannedVolumeTree
{
    internal int RootChildCount
    {
        get
        {
            int count = 0;
            for (int i = _nodes[_rootIndex].FirstChildIndex; i >= 0; i = _nodes[i].NextSiblingIndex) count++;
            return count;
        }
    }

    // Each page is self-contained. Store the parent once per group and scan UTF-16 spans in place.
    internal long WritePages(long budget, CancellationToken ct, Action<byte[]> emit)
    {
        using var buffer = new MemoryStream(96 * 1024);
        using var output = new BinaryWriter(buffer, Encoding.UTF8);
        long count = 0, committed = 0;
        bool Flush()
        {
            if (buffer.Length > budget) return false;
            if (buffer.Length > 0) emit(buffer.ToArray());
            budget -= buffer.Length;
            buffer.SetLength(0);
            committed = count;
            return true;
        }
        for (int i = 0; i < _nodes.Length; i++)
        {
            if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
            ref readonly var dir = ref _nodes[i];
            if (!dir.IsReachable || !dir.IsDirectory || dir.FirstChildIndex < 0) continue;
            string parent = ReconstructPath(i);
            bool header = true;
            for (int child = dir.FirstChildIndex; child >= 0; child = _nodes[child].NextSiblingIndex)
            {
                if (buffer.Length >= 65536)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!Flush()) return committed;
                    header = true;
                }
                if (header) { output.Write((byte)0); output.Write(parent); header = false; }
                ref readonly var n = ref _nodes[child];
                output.Write((byte)(n.IsDirectory ? 2 : 1));
                output.Write(n.AllocatedBytes);
                output.Write(checked((ushort)n.Name.Length));
                output.Write(MemoryMarshal.AsBytes(n.Name.AsSpan()));
                count++;
            }
        }
        Flush();
        return committed;
    }
}
