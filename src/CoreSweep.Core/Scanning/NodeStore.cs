using CoreSweep.Core.Models;

namespace CoreSweep.Core.Scanning;

// Stable integer IDs over fixed blocks. One writer at a time during collection,
// then read-only after linking. Neither growth nor sealing copies the whole scan.
internal sealed class NodeStore
{
    private const int Shift = 13;
    private const int Size = 1 << Shift;
    private readonly List<CompactTreeNode[]> _pages = [];
    public int Length { get; private set; }

    public ref CompactTreeNode this[int index] => ref _pages[index >> Shift][index & (Size - 1)];

    public void Add(in CompactTreeNode node)
    {
        if ((Length & (Size - 1)) == 0) _pages.Add(new CompactTreeNode[Size]);
        this[Length++] = node;
    }

    public void Append(ReadOnlySpan<CompactTreeNode> batch)
    {
        while (!batch.IsEmpty)
        {
            int offset = Length & (Size - 1);
            if (offset == 0) _pages.Add(new CompactTreeNode[Size]);
            int take = Math.Min(Size - offset, batch.Length);
            batch[..take].CopyTo(_pages[^1].AsSpan(offset));
            Length += take;
            batch = batch[take..];
        }
    }
}

// Direct-mapped, worker-local interning. Bounded even on drives with unique
// names and released with the worker, unlike process-wide string.Intern.
internal sealed class NameCache
{
    private readonly string?[] _slots = new string[4096];
    public string Get(ReadOnlySpan<char> name)
    {
        ref string? slot = ref _slots[string.GetHashCode(name) & (_slots.Length - 1)];
        if (slot != null && name.SequenceEqual(slot)) return slot;
        return slot = name.ToString();
    }
}
