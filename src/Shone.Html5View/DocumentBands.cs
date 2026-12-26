using AwAUI;
using AwAUI.Graphics;

namespace Shone.Html5;

/// <summary>Full-width strips in document coordinates. Each display list is immutable
/// and can outlive its cache slot while an older frame is still being presented.</summary>
internal sealed class DocumentBands : IDisposable
{
    private struct Slot
    {
        internal int Index;
        internal DisplayList? List;
    }

    // One slot per band, plus a separate ordered fixed overlay. The viewport
    // spans at most seven bands. Modulo indexing retains both scroll directions.
    private readonly Slot[] _slots = new Slot[16];
    private readonly DrawingContext _recorder = new();
    private DisplayList? _overlay;
    private LayoutTree? _tree;
    private Size _size;
    private float _dpr, _step, _left, _top;
    private int _first, _last = -1;
    private bool _native;

    internal int Recorded { get; private set; }
    internal int Commands { get; private set; }
    internal bool FullInvalidation { get; private set; }

    internal static bool Supported(LayoutTree tree, Size viewport) =>
        viewport.Width > 0 && viewport.Height > 0 && tree.ContentHeight > viewport.Height &&
        tree.ContentHeight < 16_777_216 && tree.CanRetainBands;

    internal void Clear()
    {
        Array.Clear(_slots);
        _overlay = null;
        _tree = null;
        _last = -1;
    }

    public void Dispose()
    {
        Clear();
        _recorder.Dispose();
    }

    // Consume every edit, including those outside the visible window. The
    // return value tells the host whether its retained surface needs replacing.
    internal bool Prepare(LayoutTree tree, Size viewport, bool native)
    {
        Recorded = Commands = 0;
        var edits = tree.ConsumeChanges(out bool all, out bool moved, out var overlay);
        FullInvalidation = all || _tree != tree || _size != viewport || _dpr != tree.Dpr ||
            _left != tree.ScrollX || native != _native;
        if (FullInvalidation)
        {
            Clear();
            _tree = tree;
            _size = viewport;
            _dpr = tree.Dpr;
            _native = native;
            _left = tree.ScrollX;
            _step = MathF.Ceiling(Math.Max(384, viewport.Height / 6) * _dpr) / _dpr;
        }

        bool redraw = FullInvalidation || moved && !native || !overlay.IsEmpty;
        if (!overlay.IsEmpty || !tree.HasFixedContent) _overlay = null;
        if (!FullInvalidation && !edits.IsEmpty)
        {
            foreach (var rect in edits)
            {
                if (rect.Right <= _left || rect.Left >= _left + viewport.Width) continue;
                int start = Index(rect.Top);
                int end = Index(rect.Bottom);
                if (start <= _last && end >= _first) redraw = true;
                foreach (ref var slot in _slots.AsSpan())
                    if (slot.Index >= start && slot.Index <= end) slot.List = null;
            }
        }

        float y = tree.ScrollY;
        int first = Index(y);
        int last = Index(y + viewport.Height);
        // The native surface is retained in document coordinates. Keep an
        // extra strip ahead so most scroll events only change its translation.
        if (first < _first || last > _last || redraw)
        {
            if (native)
            {
                if (y < _top) first = Math.Max(0, first - 1);
                else last = Math.Min(Index(tree.ContentHeight), last + 1);
            }
            _first = first;
            _last = last;
            redraw = true;
        }
        _top = y;
        if (redraw)
        {
            // A covered scroll within the current band needs no extra layout.
            ref readonly var firstSlot = ref _slots[_first % _slots.Length];
            ref readonly var lastSlot = ref _slots[_last % _slots.Length];
            tree.PrepareBandEdges(firstSlot.Index == _first && firstSlot.List != null ? y : _first * _step,
                lastSlot.Index == _last && lastSlot.List != null ? y + viewport.Height : (_last + 1) * _step);
        }
        return redraw;
    }

    private int Index(float y) => Math.Max(0, (int)MathF.Floor(y / _step));

    internal void Paint(DrawingContext dc)
    {
        if (_tree is not { } tree) return;
        for (int i = _first; i <= _last; i++)
        {
            ref var slot = ref _slots[i % _slots.Length];
            float top = i * _step;
            var list = slot.Index == i ? slot.List : null;
            if (list == null)
            {
                list = Record(tree, new Rect(0, top - tree.ScrollY, _size.Width, (i + 1) * _step - top), false);
                slot = new Slot { Index = i, List = Retain(list) };
            }
            dc.Save();
            dc.Translate(0, _native ? top : top - tree.ScrollY);
            dc.DrawDisplayList(list);
            dc.Restore();
        }
        if (!tree.HasFixedContent) return;
        if (_overlay != null) dc.DrawDisplayList(_overlay);
        else
        {
            var list = Record(tree, new Rect(0, 0, _size.Width, _size.Height), true);
            _overlay = Retain(list);
            dc.DrawDisplayList(list);
        }
    }

    private DisplayList Record(LayoutTree tree, Rect clip, bool overlay)
    {
        _recorder.Reset();
        try
        {
            if (overlay) tree.PaintFixedOverlay(_recorder);
            else
            {
                _recorder.Translate(0, -clip.Y);
                tree.PaintDocumentBand(_recorder, clip);
            }
            var list = _recorder.FinishKeepingBuffer(65536);
            Recorded++;
            Commands += list.CommandCount;
            return list;
        }
        finally { _recorder.ResetForPool(65536); }
    }

    // Oversized bands still paint in the current frame. Do not retain them
    // or an unbounded graph of nested lists from canvas, SVG or subframes.
    private static DisplayList? Retain(DisplayList list)
    {
        int bytes = 1024 * 1024, commands = 16_384, resources = 4096;
        return Fits(list, 0, ref bytes, ref commands, ref resources) ? list : null;
    }

    private static bool Fits(DisplayList list, int depth, ref int bytes, ref int commands, ref int resources)
    {
        if (depth > 32 || (bytes -= list.CommandBytes.Length) < 0 ||
            (commands -= list.CommandCount) < 0 || (resources -= list.Resources.Count) < 0) return false;
        foreach (var item in list.Resources)
            if (item is DisplayList nested && !Fits(nested, depth + 1, ref bytes, ref commands, ref resources)) return false;
        return true;
    }
}
