using System.Numerics;

namespace Shone.Html5;

// Grid slots stay in CSS paint order, NOT top order. Index vertical bounds over
// contiguous runs of that sequence. This also handles dense packing, column flow,
// negative offsets and tall items spanning into the viewport from distant rows.
internal sealed class GridFlow : IndexedFlow
{
    internal bool Independent;
    internal bool OnlyPositionedItems;
    internal float[] ColumnSizes = [], RowSizes = [];

    internal void CaptureTracks(GridAxis x, int columns, GridAxis y, int rows)
    {
        if (ColumnSizes.Length != columns) ColumnSizes = new float[columns];
        if (RowSizes.Length != rows) RowSizes = new float[rows];
        for (int i = 0; i < columns; i++) ColumnSizes[i] = x.Size(i, 1);
        for (int i = 0; i < rows; i++) RowSizes[i] = y.Size(i, 1);
    }
}

// Non-monotonic block fragments use the same index, with a separate mapping
// from paint order to logical slots so inline ranges retain their owner.
internal abstract class IndexedFlow : FlowIndex
{
    private const int Run = 8;
    private struct Bounds
    {
        internal float Top, Bottom;
        internal void Include(float top, float bottom)
        {
            Top = Math.Min(Top, top);
            Bottom = Math.Max(Bottom, bottom);
        }
    }

    private Bounds[] _bounds = [];
    private int _base;
    // Layout overflow excludes paint effects, so it cannot reuse the run
    // bounds used for culling. Computed lazily for grid and flex scroll ports.
    internal float? ItemScrollBottom;

    internal void Begin(int count)
    {
        Reset();
        ItemScrollBottom = null;
        Horizontal = true;
        Rows.EnsureCapacity(count);
        BeginIndex(count);
    }

    protected void BeginIndex(int count)
    {
        _base = count <= Run ? 0 : (int)BitOperations.RoundUpToPowerOf2((uint)((count + Run - 1) / Run));
        if (_bounds.Length < _base * 2) _bounds = new Bounds[_base * 2];
        _bounds.AsSpan(_base, _base).Fill(new Bounds { Top = float.PositiveInfinity, Bottom = float.NegativeInfinity });
    }

    internal void AddItem(int node, float top, float bottom)
    {
        Index(Rows.Count, top, bottom);
        Rows.Add(new() { Node = node });
    }

    internal void Index(int order, float top, float bottom)
    {
        if (_base != 0) _bounds[_base + order / Run].Include(top, bottom);
        IncludeOverflow(-top);
    }

    internal void Complete(float height, float bottom)
    {
        Total = float.IsFinite(height) ? Math.Clamp(height, 0, MaxFlowExtent) : 0;
        IncludeOverflow(bottom - height);
        for (int i = _base - 1; i > 0; --i)
        {
            _bounds[i] = _bounds[2 * i];
            ref readonly var right = ref _bounds[2 * i + 1];
            _bounds[i].Include(right.Top, right.Bottom);
        }
    }

    // A transform or clip mutation changes only one run. Recalculate its bounds
    // rather than retaining the union of an unbounded animation history.
    internal void UpdateRun(int slot, float top, float bottom)
    {
        ItemScrollBottom = null;
        IncludeOverflow(Math.Max(-top, bottom - Total));
        if (_base == 0) return;
        int i = _base + slot / Run;
        _bounds[i] = new Bounds { Top = top, Bottom = bottom };
        while ((i >>= 1) > 0)
        {
            ref readonly var a = ref _bounds[i * 2];
            ref readonly var b = ref _bounds[i * 2 + 1];
            float lo = Math.Min(a.Top, b.Top), hi = Math.Max(a.Bottom, b.Bottom);
            if (_bounds[i].Top == lo && _bounds[i].Bottom == hi) break;
            _bounds[i] = new Bounds { Top = lo, Bottom = hi };
        }
    }

    internal int RunStart(int slot) => slot / Run * Run;
    internal int RunEnd(int slot) => Math.Min(RunStart(slot) + Run, Rows.Count);

    internal int Next(int slot, float top, float bottom)
    {
        if (slot >= Rows.Count || _base == 0 || slot % Run != 0) return slot;
        return Find(1, 0, _base, slot / Run, top, bottom) * Run;
    }

    private int Find(int node, int lo, int hi, int from, float top, float bottom)
    {
        ref readonly var b = ref _bounds[node];
        if (hi <= from || b.Top > bottom || b.Bottom < top) return _base;
        if (hi - lo == 1) return lo;
        int mid = (lo + hi) >> 1;
        int left = Find(2 * node, lo, mid, from, top, bottom);
        return left != _base ? left : Find(2 * node + 1, mid, hi, from, top, bottom);
    }
}
