using AwAUI;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    // The overwhelmingly common case is document-only scrolling. Do not enlarge
    // every layout box just to retain offsets for a few active scroll ports.
    private Dictionary<int, Point>? _scrolled;
    private float ScrollOffset(int id) => _scrolled?.GetValueOrDefault(id).Y ?? 0;
    private float ScrollLeft(int id) => _scrolled?.GetValueOrDefault(id).X ?? 0;
    internal event Action<int>? Scrolled;

    // Optional browser chrome for a viewport-sized app shell that hides its
    // own scrollbar. Keep CSS layout, hit testing and DOM scroll metrics intact.
    private bool _hasHiddenWheelPort;
    private (int Node, Rect Port, float Range)? _primaryScrollPort;

    internal (int Node, Rect Port, float Range, float Offset) PrimaryScrollbar()
    {
        if (!_hasHiddenWheelPort || ActiveModal > 0 || _viewport.Width <= 8 || _viewport.Height <= 0) return default;
        var (id, port, range) = _primaryScrollPort ??= FindPrimaryScrollPort();
        return (id, port, range, ScrollOffset(id));
    }

    private (int Node, Rect Port, float Range) FindPrimaryScrollPort()
    {
        // Probe the track position only after a style/layout change. A modal
        // mask may be a DOM descendant of the scroller but fixed to the screen.
        int hit = HitTest(new Point(_viewport.Width - 6, _viewport.Height * .5f));
        for (int id = hit; id > 0 && id != _html; id = _dom.FlatParent(id))
        {
            ref readonly var box = ref _boxes[id];
            ref readonly var style = ref box.Style;
            if (style.OverflowY >= OverflowMode.Auto && ScrollBarWidth(style) == 0 &&
                style.Opacity > 0 && AcceptsPointer(id) && !_visibleOptions.ContainsKey(id))
            {
                var port = ScrollPort(id);
                if (port.Height >= _viewport.Height * .75f && port.Top >= -1 &&
                    Math.Abs(port.Left) <= 1 && Math.Abs(port.Right - _viewport.Width) <= 1 &&
                    Math.Abs(port.Bottom - _viewport.Height) <= 1 && VisualMatrix(id).IsIdentity)
                {
                    float range = MeasuredScrollExtent(box) - box.Local.Height;
                    if (range > 0 && float.IsFinite(range)) return (id, port, range);
                }
            }
            if (style.Fixed) break;
        }
        return default;
    }

    private Rect ScrollPort(int id)
    {
        var bounds = Bounds(id);
        if (_boxes[id].Style.Flow?.Edges is not { } edges) return bounds;
        return new Rect(bounds.Left + edges.Left, bounds.Top + edges.Top,
            Math.Max(0, bounds.Width - edges.Left - edges.Right), Math.Max(0, bounds.Height - edges.Top - edges.Bottom));
    }

    private float ScrollExtent(int id)
    {
        ref var b = ref _boxes[id];
        if (b.DeferredExtent > 0 && b.Flow == null) RealizeContent(id);
        return MeasuredScrollExtent(b);
    }

    private float MeasuredScrollExtent(in Box b)
    {
        float content = b.Flow?.Total ?? 0;
        if (b.Flow is FragmentFlow f) content = Math.Max(content, f.ScrollBottom);
        else if (b.Flow is IndexedFlow items)
            content = Math.Max(content, items.ItemScrollBottom ??= ItemScrollBottom(items));
        return Math.Max(b.Local.Height, content + b.Style.PaddingTop + b.Style.PaddingBottom);
    }

    private float ItemScrollBottom(IndexedFlow flow)
    {
        // A constrained flex container's Total is the used main/cross size,
        // even when an item's minimum size makes it extend past the last line.
        // Grid tracks can likewise be smaller than their contents.
        float bottom = 0;
        foreach (var item in flow.Rows)
        {
            ref readonly var child = ref _boxes[item.Node];
            ref readonly var style = ref child.Style;
            if (style.Fixed || style.Display == BoxDisplay.None) continue;
            float height = child.Local.Height;
            float extent = style.OverflowY == OverflowMode.Visible ? MeasuredScrollExtent(child) : height;
            if (Position(style) != BoxPosition.Absolute)
                extent = Math.Max(extent, height + style.MarginBottom);
            float translate = style.TranslateY + style.TranslateYFraction * height;
            bottom = Math.Max(bottom, child.Local.Top + extent * style.CssZoom + Math.Max(0, translate));
        }
        return bottom;
    }

    internal float ScrollMetric(int id, int metric)
    {
        Ensure(true);
        if (!InViewportTree(id)) return 0;
        RealizeAncestors(id);
        if (id == _html) return metric switch
        {
            0 => ScrollY, 1 => _viewport.Height, 3 => ScrollX, 4 => _viewport.Width,
            5 => Math.Max(_viewport.Width, _horizontalExtent ??= RightEdge(_documentRoot, 0)), _ => Math.Max(_viewport.Height, ContentHeight)
        };
        if (!HasBox(id)) return 0;
        ref readonly var box = ref _boxes[id];
        // HTMLImageElement.width/height expose the untransformed content
        // dimensions. Padding in the layout box includes the border edges.
        if (metric == 6) return Math.Max(0, box.Local.Width - box.Style.PaddingLeft - box.Style.PaddingRight);
        if (metric == 7) return Math.Max(0, box.Local.Height - box.Style.PaddingTop - box.Style.PaddingBottom);
        if (metric == 3) return ScrollLeft(id);
        if (metric is 4 or 5)
        {
            float edgesX = box.Style.Flow?.Edges is { } e ? e.Left + e.Right : 0;
            return (metric == 4 ? box.Local.Width : RightEdge(id, 0, true)) - edgesX;
        }
        float border = box.Style.Flow?.Edges is { } edges ? edges.Top + edges.Bottom : 0;
        if (_visibleOptions.TryGetValue(id, out var options) && SelectRows(id) is var rows && IsListBox(id, rows))
        {
            float line = SelectRowHeight(box.Style);
            return metric switch
            {
                0 => _selectStart.GetValueOrDefault(id) * line,
                1 => box.Local.Height - border,
                _ => box.Local.Height - border + Math.Max(0, options.Count - rows) * line
            };
        }
        return metric switch { 0 => ScrollOffset(id), 1 => box.Local.Height - border, _ => ScrollExtent(id) - border };
    }

    private bool HasBox(int id)
    {
        if (!InViewportTree(id)) return false;
        RealizeAncestors(id);
        for (int n = id; n > 0 && n != _documentRoot; n = _dom.FlatParent(n))
            if (_boxes[n].Style.Display == BoxDisplay.None) return false;
        return true;
    }

    private float ClampScroll(int id, float value)
    {
        ref var b = ref _boxes[id];
        if (value <= 0 || !float.IsFinite(value) || b.Style.Overflow < OverflowMode.Hidden || !HasBox(id)) return 0;
        return Math.Min(value, ScrollExtent(id) - b.Local.Height);
    }

    private Point ClampScroll(int id, Point offset)
    {
        float x = 0;
        if (offset.X > 0 && float.IsFinite(offset.X) && HasBox(id) && _boxes[id].Style.Overflow >= OverflowMode.Hidden)
            x = Math.Min(offset.X, Math.Max(0, RightEdge(id, 0, true) - _boxes[id].Local.Width));
        return new Point(x, ClampScroll(id, offset.Y));
    }

    private void ClampScrolled()
    {
        foreach (var (id, current) in _scrolled!)
        {
            var next = ClampScroll(id, current);
            if (current == next) continue;
            if (next == default) _scrolled.Remove(id); else _scrolled[id] = next;
            _refreshVisible = true;
            ChangedPixels(id);
            Scrolled?.Invoke(id);
        }
    }

    internal bool ScrollElement(int id, float y) =>
        ScrollElement(id, id == _html || id == _documentRoot ? ScrollX : ScrollLeft(id), y);

    internal bool ScrollElement(int id, float x, float y, bool snap = true, bool directional = false)
    {
        Ensure(true);
        if (id == _html || id == _documentRoot)
        {
            float oldX = ScrollX, oldY = ScrollY;
            Scroll(x, y, snap, directional);
            return oldX != ScrollX || oldY != ScrollY;
        }
        if (!InViewportTree(id)) return false;
        if (_visibleOptions.TryGetValue(id, out var options) && SelectRows(id) is var rows && IsListBox(id, rows))
        {
            float row = float.IsFinite(y) ? y / SelectRowHeight(_boxes[id].Style) : 0;
            return SetChoiceStart(id, (int)Math.Clamp(MathF.Round(row), 0, Math.Max(0, options.Count - rows)));
        }
        Point current = _scrolled?.GetValueOrDefault(id) ?? default;
        var next = ClampScroll(id, new Point(x,y));
        if (snap && next != current && _boxes[id].Style.Options?.Get("scroll-snap-type") is { } type and not "none")
            next = ClampScroll(id, SnapPoint(id, current, next, type, directional));
        if (next == current) return false;
        _scrolled ??= [];
        if (current == default && _scrolled.Count >= 4096) throw new InvalidOperationException("Active scroll container limit exceeded.");
        if (next != default) _scrolled[id] = next; else _scrolled.Remove(id);
        if (_primaryScrollPort?.Node != id) _primaryScrollPort = null;
        ChangedPixels(id);
        RevealViewport();
        RefreshScrollQueries();
        Scrolled?.Invoke(id);
        return true;
    }

    internal bool ScrollChain(int hit, float delta, float horizontal = 0, bool pages = false)
    {
        Ensure(true);
        if (!InViewportTree(hit)) return false;
        for (int id = hit; id > 0 && id != _documentRoot && id != _html; id = _dom.FlatParent(id))
        {
            if (_visibleOptions.ContainsKey(id) && IsListBox(id, SelectRows(id)))
            {
                if (ScrollChoices(id, delta, pages)) return true;
                continue;
            }
            if (id == ActiveModal) return false;
            ref readonly var style = ref _boxes[id].Style;
            if (style.Overflow < OverflowMode.Auto) continue;
            var port = pages ? ScrollPort(id) : default;
            float dx = style.OverflowX < OverflowMode.Auto ? 0 : pages ? horizontal * port.Width * .875f : horizontal;
            float dy = style.OverflowY < OverflowMode.Auto ? 0 : pages ? delta * port.Height * .875f : delta;
            if (ScrollElement(id, ScrollLeft(id) + dx, ScrollOffset(id) + dy, directional: true)) return true;
            if (style.Options?.Get("overscroll-behavior") is { } behavior)
            {
                var (x, y) = AxisTokens(behavior);
                if (dx != 0 && x != "auto") horizontal = 0;
                if (dy != 0 && y != "auto") delta = 0;
                if (horizontal == 0 && delta == 0) return true;
            }
        }
        return ScrollElement(_documentRoot, ScrollX + (pages ? horizontal * _viewport.Width * .875f : horizontal),
            ScrollY + (pages ? delta * _viewport.Height * .875f : delta), directional: true);
    }

    internal (int Target, bool X, bool Y) TouchPan(Point point)
    {
        int hit = HitTest(point);
        bool x = hit >= 0, y = x;
        // The permitted gesture is fixed at pointerdown, through the nearest scroll port.
        for (int id = hit; id > 0 && id != _documentRoot; id = _dom.FlatParent(id))
        {
            ref readonly var style = ref _boxes[id].Style;
            switch (style.Options?.Get("touch-action"))
            {
                case "none" or "pinch-zoom": return (hit, false, false);
                case "pan-x": y = false; break;
                case "pan-y": x = false; break;
            }
            if (style.Overflow >= OverflowMode.Auto) break;
        }
        return (hit, x, y);
    }

    private static (string First, string Second) AxisTokens(string token)
    {
        int split = token.IndexOfAny([' ', '\t', '\r', '\n', '\f']);
        return split < 0 ? (token, token) : (token[..split], token[split..].Trim());
    }

    private Rect SnapPort(int id)
    {
        var port = id == _html ? Screen : ScrollPort(id);
        var inset = _boxes[id].Style.Options?.Sides("scroll-padding", port.Width, port.Height) ?? default;
        return new Rect(port.Left + inset.Left, port.Top + inset.Top,
            Math.Max(0, port.Width - inset.Left - inset.Right), Math.Max(0, port.Height - inset.Top - inset.Bottom));
    }

    private Rect SnapArea(int id)
    {
        var target = Bounds(id);
        if (target == default) return target;
        var margin = _boxes[id].Style.Options?.Sides("scroll-margin") ?? default;
        return new Rect(target.Left - margin.Left, target.Top - margin.Top,
            Math.Max(0, target.Width + margin.Left + margin.Right), Math.Max(0, target.Height + margin.Top + margin.Bottom));
    }

    private Point SnapPoint(int id, Point current, Point next, string type, bool directional)
    {
        var port = SnapPort(id);
        var (axis, behavior) = AxisTokens(type);
        bool vertical = _boxes[id].Style.Visual?.Get("writing-mode")?.StartsWith("vertical", StringComparison.Ordinal) == true;
        bool x = axis is "both" or "x" || axis == (vertical ? "block" : "inline");
        bool y = axis is "both" or "y" || axis == (vertical ? "inline" : "block");
        float bestX = behavior == "mandatory" ? float.MaxValue : port.Width * .25f;
        float bestY = behavior == "mandatory" ? float.MaxValue : port.Height * .25f;
        float left = next.X, top = next.Y;
        // Descend through wrappers, but not into another scroll container.
        int budget = 8192;
        for (int child = _dom.FlatFirst(id); child > 0 && budget-- > 0;)
        {
            ref readonly var style = ref _boxes[child].Style;
            if (style.Display != BoxDisplay.None && !style.Fixed)
            {
                if (style.Options?.Get("scroll-snap-align") is { } align && align != "none" && _dom.IsElement(child))
                {
                    var area = SnapArea(child);
                    if (area != default)
                    {
                        var (block, inline) = AxisTokens(align);
                        if (x) Choose(vertical ? block : inline, area.Left - port.Left, area.Right - port.Right,
                            current.X, next.X, ref left, ref bestX);
                        if (y) Choose(vertical ? inline : block, area.Top - port.Top, area.Bottom - port.Bottom,
                            current.Y, next.Y, ref top, ref bestY);
                    }
                }
                if (style.Overflow < OverflowMode.Hidden && _dom.FlatFirst(child) is > 0 and var inner)
                {
                    child = inner;
                    continue;
                }
            }
            while (child > 0 && child != id && _dom.FlatNext(child) <= 0) child = _dom.FlatParent(child);
            if (child <= 0 || child == id) break;
            child = _dom.FlatNext(child);
        }
        return new Point(left, top);

        void Choose(string align, float start, float end, float from, float to, ref float result, ref float best)
        {
            if (align == "none" || to == from) return;
            float delta = end > start ? Math.Clamp(to - from, start, end) :
                align == "start" ? start : align == "end" ? end : (start + end) / 2;
            if (directional && delta * (to - from) <= 0) return;
            float distance = Math.Abs(from + delta - to);
            if (distance > best) return;
            best = distance;
            result = from + delta;
        }
    }

    internal void RevealElement(int id, bool alignTop)
    {
        foreach (var (port, x, y) in RevealOffsets(id, alignTop ? "start" : "nearest", "nearest", false))
            ScrollElement(port, x, y);
    }

    internal List<(int Port, float Left, float Top)> RevealOffsets(int id, string block, string inline, bool nearest)
    {
        Ensure(true);
        List<(int, float, float)> offsets = [];
        if (id <= 0 || !HasBox(id)) return offsets;
        RealizeAncestors(id);
        var target = SnapArea(id);
        if (target == default) return offsets;
        int budget = 256;
        for (int p = id; p > 0 && p != _documentRoot && budget-- > 0;)
        {
            if (_boxes[p].Style.Fixed) break;
            int owner = _boxes[p].Owner;
            if (owner == p || owner < 0) break;
            p = owner == _html ? _documentRoot : owner;
            bool document = p == _documentRoot;
            if (!document && _boxes[p].Style.Overflow < OverflowMode.Hidden) continue;
            int container = document && _html > 0 ? _html : p;
            var port = document && _html <= 0 ? Screen : SnapPort(container);
            var style = _boxes[container].Style;
            bool rtl = style.Options?.Get("direction") == "rtl";
            string? writing = style.Visual?.Get("writing-mode");
            bool vertical = writing is "vertical-rl" or "vertical-lr";
            float dx = Distance(target.Left - port.Left, target.Right - port.Right, vertical ? block : inline,
                vertical ? writing == "vertical-rl" : rtl);
            float dy = Distance(target.Top - port.Top, target.Bottom - port.Bottom, vertical ? inline : block, vertical && rtl);
            var current = document ? new Point(ScrollX, ScrollY) : new Point(ScrollLeft(p), ScrollOffset(p));
            var desired = new Point(current.X + dx, current.Y + dy);
            var next = document ? new Point(ClampX(desired.X),
                Math.Clamp(desired.Y, 0, Math.Max(0, ContentHeight - _viewport.Height))) : ClampScroll(p, desired);
            if (next != current)
            {
                offsets.Add((container, next.X, next.Y));
                target = target.Offset(current.X - next.X, current.Y - next.Y);
            }
            if (nearest) break;
        }
        return offsets;

        static float Distance(float start, float end, string align, bool reverse) => align switch
        {
            "center" => (start + end) / 2,
            "start" => reverse ? end : start,
            "end" => reverse ? start : end,
            _ when start < 0 && end < 0 || start > 0 && end > 0 => Math.Abs(start) < Math.Abs(end) ? start : end,
            _ => 0
        };
    }
}
