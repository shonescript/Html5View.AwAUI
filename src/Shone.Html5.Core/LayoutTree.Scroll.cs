using AwAUI;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    // The overwhelmingly common case is document-only scrolling. Do not enlarge
    // every layout box just to retain offsets for a few active scroll ports.
    private Dictionary<int, float>? _scrolled;
    private float ScrollOffset(int id) => _scrolled?.GetValueOrDefault(id) ?? 0;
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
        float content = b.Flow?.Total ?? 0;
        if (b.Flow is FragmentFlow f) content = Math.Max(content, f.ScrollBottom);
        return Math.Max(b.Local.Height, content + b.Style.PaddingTop + b.Style.PaddingBottom);
    }

    internal float ScrollMetric(int id, int metric)
    {
        Ensure(true);
        if (!_dom.ComposedConnected(id)) return 0;
        if (id == _html) return metric switch
        {
            0 => ScrollY, 1 => _viewport.Height, _ => Math.Max(_viewport.Height, ContentHeight)
        };
        if (!HasBox(id)) return 0;
        ref readonly var box = ref _boxes[id];
        float border = box.Style.Flow?.Edges is { } edges ? edges.Top + edges.Bottom : 0;
        return metric switch { 0 => ScrollOffset(id), 1 => box.Local.Height - border, _ => ScrollExtent(id) - border };
    }

    private bool HasBox(int id)
    {
        if (!_dom.ComposedConnected(id)) return false;
        for (int n = id; n > 0; n = _dom.FlatParent(n))
            if (_boxes[n].Style.Display == BoxDisplay.None) return false;
        return true;
    }

    private float ClampScroll(int id, float value)
    {
        ref var b = ref _boxes[id];
        if (value <= 0 || !float.IsFinite(value) || b.Style.Overflow < OverflowMode.Hidden || !HasBox(id)) return 0;
        return Math.Min(value, ScrollExtent(id) - b.Local.Height);
    }

    private void ClampScrolled()
    {
        foreach (var (id, current) in _scrolled!)
        {
            float next = ClampScroll(id, current);
            if (current == next) continue;
            if (next == 0) _scrolled.Remove(id); else _scrolled[id] = next;
            _refreshVisible = true;
            ChangedPixels(id);
            Scrolled?.Invoke(id);
        }
    }

    internal bool ScrollElement(int id, float y)
    {
        Ensure(true);
        if (id == _html || id == 0)
        {
            float old = ScrollY;
            Scroll(y);
            return old != ScrollY;
        }
        if (!_dom.ComposedConnected(id)) return false;
        float current = ScrollOffset(id), next = ClampScroll(id, y);
        if (next == current) return false;
        _scrolled ??= [];
        if (current == 0 && _scrolled.Count >= 4096) throw new InvalidOperationException("Active scroll container limit exceeded.");
        if (next != 0) _scrolled[id] = next; else _scrolled.Remove(id);
        ChangedPixels(id);
        RevealViewport();
        Scrolled?.Invoke(id);
        return true;
    }

    internal bool ScrollChain(int hit, float delta)
    {
        Ensure(true);
        if (!_dom.ComposedConnected(hit)) return false;
        for (int id = hit; id > 0 && id != _html; id = _dom.FlatParent(id))
            if (_boxes[id].Style.Overflow == OverflowMode.Scroll && ScrollElement(id, ScrollOffset(id) + delta)) return true;
        return ScrollElement(0, ScrollY + delta);
    }

    internal void RevealElement(int id, bool alignTop)
    {
        Ensure(true);
        if (id <= 0 || !HasBox(id)) return;
        for (int p = id; p > 0;)
        {
            if (_boxes[p].Style.Fixed) return;
            p = _boxes[p].Owner;
            if (p == _html) p = 0;
            if (p > 0 && _boxes[p].Style.Overflow < OverflowMode.Hidden) continue;
            var port = p == 0 ? Screen : ScrollPort(p);
            var target = Bounds(id);
            float delta = alignTop || target.Top < port.Top ? target.Top - port.Top : Math.Max(0, target.Bottom - port.Bottom);
            if (delta != 0) ScrollElement(p, (p == 0 ? ScrollY : ScrollOffset(p)) + delta);
        }
    }
}
