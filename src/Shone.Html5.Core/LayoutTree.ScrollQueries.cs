namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    // Match against the previous layout snapshot. A query may itself change
    // overflow, so allow at most one dependent style pass per update.
    private Dictionary<int, ScrollState>? _scrollQueries;
    private bool _updatingScrollQueries;

    private ScrollState QueryScrollState(int id)
    {
        _scrollQueries ??= [];
        if (_scrollQueries.TryGetValue(id, out var state)) return state;
        if (_scrollQueries.Count < 1024) _scrollQueries.Add(id, ScrollState.None);
        return ScrollState.None;
    }

    private void RefreshScrollQueries()
    {
        if (_updatingScrollQueries || _scrollQueries is not { Count: > 0 }) return;
        bool changed = false;
        foreach (var (id, previous) in _scrollQueries)
        {
            if ((uint)id >= _boxes.Length || !_boxes[id].Style.ContainerScroll || !InViewportTree(id))
            {
                _scrollQueries.Remove(id);
                continue;
            }
            var state = MeasuredScrollState(id);
            if (state == previous) continue;
            _scrollQueries[id] = state;
            _style.Add(id);
            _subtrees.Add(id);
            changed = true;
        }
        if (!changed) return;
        _updatingScrollQueries = true;
        try { Ensure(); }
        finally { _updatingScrollQueries = false; }
    }

    private ScrollState MeasuredScrollState(int id)
    {
        ref readonly var box = ref _boxes[id];
        if (!box.Measured || box.Style.Display == BoxDisplay.None) return ScrollState.None;
        ScrollState state = ScrollState.None;
        bool root = id == _html;
        if (root || box.Style.OverflowY >= OverflowMode.Auto)
        {
            float y = root ? ScrollY : ScrollOffset(id);
            if (y > 0) state |= ScrollState.Top;
            float remaining = root ? ContentHeight - _viewport.Height :
                Math.Max(box.DeferredExtent, MeasuredScrollExtent(box)) - box.Local.Height;
            if (y < remaining) state |= ScrollState.Bottom;
        }
        if (root || box.Style.OverflowX >= OverflowMode.Auto)
        {
            float x = root ? ScrollX : ScrollLeft(id);
            if (x > 0) state |= ScrollState.Left;
            float remaining = root ? (_horizontalExtent ??= RightEdge(_documentRoot, 0)) - _viewport.Width :
                RightEdge(id, 0, true) - box.Local.Width;
            if (x < remaining) state |= ScrollState.Right;
        }
        if (root || (uint)box.Owner >= _boxes.Length) return state;
        if (Position(box.Style) == BoxPosition.Sticky && _boxes[box.Owner].Flow is { } flow)
        {
            var parent = Bounds(box.Owner);
            var style = _boxes[box.Owner].Style;
            var shift = StickyShift(id, flow, parent.Left + style.PaddingLeft - ScrollLeft(box.Owner),
                parent.Top + style.PaddingTop + flow.ContentOffset - ScrollOffset(box.Owner));
            if (shift.X > 0) state |= ScrollState.StuckLeft;
            if (shift.X < 0) state |= ScrollState.StuckRight;
            if (shift.Y > 0) state |= ScrollState.StuckTop;
            if (shift.Y < 0) state |= ScrollState.StuckBottom;
        }
        if (box.Style.Options?.Get("scroll-snap-align") is not { } align || align == "none") return state;
        int port = _dom.FlatParent(id);
        while (port > 0 && port != _html && _boxes[port].Style.Overflow < OverflowMode.Hidden)
            port = _dom.FlatParent(port);
        if (port <= 0 || _boxes[port].Style.Options?.Get("scroll-snap-type") is not { } type || type == "none")
            return state;
        var area = SnapArea(id);
        var viewport = SnapPort(port);
        var (axis, _) = AxisTokens(type);
        var (block, inline) = AxisTokens(align);
        if (axis is "x" or "inline" or "both" && Aligned(inline, area.Left - viewport.Left, area.Right - viewport.Right))
            state |= ScrollState.SnappedX;
        if (axis is "y" or "block" or "both" && Aligned(block, area.Top - viewport.Top, area.Bottom - viewport.Bottom))
            state |= ScrollState.SnappedY;
        return state;

        static bool Aligned(string token, float start, float end) => token != "none" &&
            Math.Abs(token == "center" ? (start + end) / 2 : token == "end" ? end : start) < .5f;
    }
}
