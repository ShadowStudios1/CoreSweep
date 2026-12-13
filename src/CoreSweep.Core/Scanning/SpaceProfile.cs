using CoreSweep.Core.Models;

namespace CoreSweep.Core.Scanning;

internal sealed class SpaceProfile
{
    private static readonly string[] Labels = ["Media", "Archives", "Apps & setup", "Documents", "Code", "Disk images", "Other"];
    private static readonly string[] Ages = ["Under 7 days", "7–30 days", "30–90 days", "90–365 days", "Over a year", "Unknown"];
    private static readonly Dictionary<string, int> Types = BuildTypes();

    private static Dictionary<string, int> BuildTypes()
    {
        string[] extensions = [
            "mov mp4 mkv mp3 wav avi webm m4a flac png jpg jpeg heic webp tif gif psd raw",
            "zip 7z rar tar gz bz2 tgz xz cab zst",
            "exe msi msp msix appx nupkg apk",
            "pdf doc docx xlsx txt pptx csv epub odt rtf md",
            "js ts tsx jsx css html json cpp h java py rs go cs xml vue map c sql php rb",
            "iso vhd vhdx vmdk vdi img wim esd"
        ];
        var table = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < extensions.Length; i++)
            foreach (var ext in extensions[i].Split(' ')) table["." + ext] = i;
        return table;
    }

    private static int Index(string name) =>
        Types.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(Path.GetExtension(name.AsSpan()), out int type)
            ? type : Labels.Length - 1;
    internal static string Classify(string name) => Labels[Index(name)];

    private readonly long _now = DateTime.UtcNow.Ticks;
    private readonly (long Bytes, int Files)[] _types = new (long, int)[Labels.Length];
    private readonly (long Bytes, int Files)[] _ages = new (long, int)[Ages.Length];
    public List<SpaceBucket> FileTypes => Buckets(Labels, _types).Where(b => b.Files > 0).OrderByDescending(b => b.Bytes).ToList();
    public List<SpaceBucket> AgeBands => Buckets(Ages, _ages);
    public List<StorageNodeDto> Largest { get; } = [];
    public List<SpaceInsight> Insights { get; } = [];

    private static List<SpaceBucket> Buckets(string[] labels, (long Bytes, int Files)[] values) =>
        labels.Select((label, i) => new SpaceBucket(label, values[i].Bytes, values[i].Files)).ToList();

    public void Count(in CompactTreeNode file)
    {
        ref var type = ref _types[Index(file.Name)];
        type.Bytes += file.AllocatedBytes;
        type.Files++;
        long days = (_now - file.LastModifiedUtcTicks) / TimeSpan.TicksPerDay;
        int band = file.LastModifiedUtcTicks <= 0 ? 5 : days switch { < 7 => 0, < 30 => 1, < 90 => 2, < 365 => 3, _ => 4 };
        ref var age = ref _ages[band];
        age.Bytes += file.AllocatedBytes;
        age.Files++;
    }
}

public sealed partial class ScannedVolumeTree
{
    // One sequential pass, bounded candidate window. No file contents or hashes
    // are read. A matching name/size is a lead for inspection only.
    internal SpaceProfile Profile(CancellationToken ct)
    {
        var profile = new SpaceProfile();
        const int window = 2048;
        var top = new PriorityQueue<int, long>(window);
        var partials = new PriorityQueue<int, long>(6);
        var archives = new PriorityQueue<int, long>(6);
        long now = DateTime.UtcNow.Ticks;
        for (int i = 0; i < _nodes.Length; i++)
        {
            if ((i & 8191) == 0) ct.ThrowIfCancellationRequested();
            ref readonly var n = ref _nodes[i];
            if (!n.IsReachable || n.IsDirectory) continue;
            profile.Count(n);
            if (n.AllocatedBytes <= 0 || n.IsReparsePoint) continue;
            EnqueueTop(top, i, n.AllocatedBytes, window);
            if (n.AllocatedBytes < 8L << 20 || n.LastModifiedUtcTicks <= 0) continue;
            long age = (now - n.LastModifiedUtcTicks) / TimeSpan.TicksPerDay;
            if (age >= 14 && (n.Name.EndsWith(".crdownload", StringComparison.OrdinalIgnoreCase) ||
                n.Name.EndsWith(".part", StringComparison.OrdinalIgnoreCase) || n.Name.EndsWith(".download", StringComparison.OrdinalIgnoreCase)))
                EnqueueTop(partials, i, n.AllocatedBytes, 6);
            if (age >= 180 && n.AllocatedBytes >= 100L << 20 && SpaceProfile.Classify(n.Name) is "Archives" or "Disk images")
                EnqueueTop(archives, i, n.AllocatedBytes, 6);
        }
        var ordered = new int[top.Count];
        while (top.Count > 0) ordered[top.Count - 1] = top.Dequeue();
        var peers = new Dictionary<(long Size, string Name), int>();
        int pairs = 0;
        for (int k = 0; k < ordered.Length; k++)
        {
            int id = ordered[k];
            ref readonly var n = ref _nodes[id];
            if (k < 120) profile.Largest.Add(Describe(id));
            if (pairs >= 4 || n.AllocatedBytes < 8L << 20 || n.LogicalBytes <= 0) continue;
            string stem = Path.GetFileNameWithoutExtension(n.Name);
            int paren = stem.LastIndexOf(" (", StringComparison.Ordinal);
            if (paren > 0 && stem.EndsWith(')') && int.TryParse(stem.AsSpan(paren + 2, stem.Length - paren - 3), out _))
                stem = stem[..paren];
            var key = (n.LogicalBytes, (stem + Path.GetExtension(n.Name)).ToUpperInvariant());
            if (peers.TryAdd(key, id) || peers[key] < 0) continue;
            var first = Describe(peers[key]);
            var second = Describe(id);
            if (first.IsProtected || second.IsProtected) continue;
            profile.Insights.Add(new("Possible copies", "Names and lengths match. Compare contents before removing either file.",
                Math.Min(first.AllocatedBytes, second.AllocatedBytes), [first, second], CanCompare: true));
            peers[key] = -1;
            pairs++;
        }

        void AddGroup(PriorityQueue<int, long> q, string title, string detail)
        {
            var items = new List<StorageNodeDto>();
            while (q.Count > 0)
            {
                var item = Describe(q.Dequeue());
                if (!item.IsProtected) items.Add(item);
            }
            items.Reverse();
            if (items.Count > 0) profile.Insights.Add(new(title, detail, items.Sum(x => x.AllocatedBytes), items));
        }
        AddGroup(partials, "Unfinished downloads", "No changes for 14 days. Check whether you plan to resume these downloads.");
        AddGroup(archives, "Older archives and disk images", "Over 100 MB and unchanged for 180 days. Check for backups you still need.");
        return profile;
    }
}
