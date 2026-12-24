using System.Runtime.InteropServices;
using AwAUI;

namespace Shone.Html5;

// Visual offsets are independent of the block advance: floats and absolute boxes
// consume no space, relative offsets don't move siblings, and columns restart at y=0.
internal sealed class FragmentFlow : IndexedFlow, IComparer<int>
{
    internal struct Offset
    {
        internal float X, Y;
        internal long Layer;
        internal int Order;
    }

    internal readonly List<Offset> Offsets = [];
    internal float ContentHeight, ContentWidth, ScrollBottom;
    internal bool AtomicColumns;
    private Dictionary<int, Rect[]>? _slices;
    internal Rect[]? Slices(int slot) => _slices?.GetValueOrDefault(slot);
    internal void Slice(int slot, Rect[] pieces) => (_slices ??= [])[slot] = pieces;
    private int[] _order = [];
    private bool _sort;

    internal void Start()
    {
        Reset();
        AtomicColumns = false;
        Horizontal = true;
        Offsets.Clear();
        _slices?.Clear();
        _sort = false;
    }

    internal void Add(Row row, float x, float y, long layer)
    {
        _sort |= Rows.Count > 0 && Offsets[^1].Layer > layer;
        Offsets.Add(new Offset { X = x, Y = y, Layer = layer, Order = Rows.Count });
        Rows.Add(row);
    }

    public int Compare(int a, int b)
    {
        int layer = Offsets[a].Layer.CompareTo(Offsets[b].Layer);
        return layer == 0 ? a.CompareTo(b) : layer;
    }

    internal int PaintSlot(int order) => _sort ? _order[order] : order;

    internal void OrderFragments()
    {
        int count = Rows.Count;
        BeginIndex(count);
        if (!_sort) return;
        if (_order.Length < count) _order = new int[count];
        var order = _order.AsSpan(0, count);
        for (int i = 0; i < count; i++) order[i] = i;
        order.Sort(this);
        var offsets = CollectionsMarshal.AsSpan(Offsets);
        for (int i = 0; i < count; i++) offsets[order[i]].Order = i;
    }
}
