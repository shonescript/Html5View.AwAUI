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
        if (b.DeferredExtent > 0 && b.Flow == null)
        {
            BuildRows(id, Math.Max(0, b.Local.Width - b.Style.PaddingLeft - b.Style.PaddingRight), b.Local.Height);
            _realized.Add(id);
        }
        return MeasuredScrollExtent(b);
    }

    private static float MeasuredScrollExtent(in Box b)
    {
        float content = b.Flow?.Total ?? 0;
        if (b.Flow is FragmentFlow f) content = Math.Max(content, f.ScrollBottom);
        return Math.Max(b.Local.Height, content + b.Style.PaddingTop + b.Style.PaddingBottom);
    }

    internal float ScrollMetric(int id, int metric)
    {
        Ensure(true);
        if (!InViewportTree(id)) return 0;
        if (id == _html) return metric switch
        {
            0 => ScrollY, 1 => _viewport.Height, 3 => ScrollX, 4 => _viewport.Width,
            5 => Math.Max(_viewport.Width, _horizontalExtent ??= RightEdge(_documentRoot, 0)), _ => Math.Max(_viewport.Height, ContentHeight)
        };
        if (!HasBox(id)) return 0;
        ref readonly var box = ref _boxes[id];
        if (metric == 3) return ScrollLeft(id);
        if (metric is 4 or 5)
        {
            float edgesX = box.Style.Flow?.Edges is { } e ? e.Left + e.Right : 0;
            return (metric == 4 ? box.Local.Width : RightEdge(id, 0, true)) - edgesX;
        }
        float border = box.Style.Flow?.Edges is { } edges ? edges.Top + edges.Bottom : 0;
        if (_visibleOptions.TryGetValue(id, out var options) && SelectRows(id) is > 1 and var rows)
        {
            float line = Math.Max(16, box.Style.LineHeight);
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

    internal bool ScrollElement(int id, float x, float y)
    {
        Ensure(true);
        if (id == _html || id == _documentRoot)
        {
            float oldX = ScrollX, oldY = ScrollY;
            Scroll(x,y);
            return oldX != ScrollX || oldY != ScrollY;
        }
        if (!InViewportTree(id)) return false;
        if (_visibleOptions.TryGetValue(id, out var options) && SelectRows(id) is > 1 and var rows)
        {
            float row = float.IsFinite(y) ? y / Math.Max(16, _boxes[id].Style.LineHeight) : 0;
            return SetChoiceStart(id, (int)Math.Clamp(MathF.Round(row), 0, Math.Max(0, options.Count - rows)));
        }
        Point current = _scrolled?.GetValueOrDefault(id) ?? default;
        var next = ClampScroll(id, new Point(x,y));
        if (next == current) return false;
        _scrolled ??= [];
        if (current == default && _scrolled.Count >= 4096) throw new InvalidOperationException("Active scroll container limit exceeded.");
        if (next != default) _scrolled[id] = next; else _scrolled.Remove(id);
        ChangedPixels(id);
        RevealViewport();
        Scrolled?.Invoke(id);
        return true;
    }

    internal bool ScrollChain(int hit, float delta, float horizontal = 0, bool pages = false)
    {
        Ensure(true);
        if (!InViewportTree(hit)) return false;
        for (int id = hit; id > 0 && id != _documentRoot && id != _html; id = _dom.FlatParent(id))
        {
            if (_visibleOptions.ContainsKey(id) && SelectRows(id) > 1)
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
            if (ScrollElement(id, ScrollLeft(id) + dx, ScrollOffset(id) + dy)) return true;
        }
        return ScrollElement(_documentRoot, ScrollX + (pages ? horizontal * _viewport.Width * .875f : horizontal),
            ScrollY + (pages ? delta * _viewport.Height * .875f : delta));
    }

    internal void RevealElement(int id, bool alignTop)
    {
        Ensure(true);
        if (id <= 0 || !HasBox(id)) return;
        for (int p = id; p > 0 && p != _documentRoot;)
        {
            if (_boxes[p].Style.Fixed) return;
            int owner = _boxes[p].Owner;
            if (owner == p || owner < 0) return;
            p = owner == _html ? _documentRoot : owner;
            if (p != _documentRoot && _boxes[p].Style.Overflow < OverflowMode.Hidden) continue;
            var port = p == _documentRoot ? Screen : ScrollPort(p);
            var target = Bounds(id);
            float delta = alignTop || target.Top < port.Top ? target.Top - port.Top : Math.Max(0, target.Bottom - port.Bottom);
            if (delta != 0) ScrollElement(p, (p == _documentRoot ? ScrollY : ScrollOffset(p)) + delta);
        }
    }
}
