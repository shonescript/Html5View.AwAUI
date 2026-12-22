using System.Globalization;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Text;
using AwAUI.Graphics.Text;

namespace Shone.Html5;

/// <summary>Cumulative counters for one document. CPU recording is not a GPU draw or a present.</summary>
public readonly record struct DocumentMetrics(long Styles, long Layouts, long Paragraphs, long GeometryFlushes,
    long Paints, long VisibleRows, long RectangleBatches, long Frames);

internal sealed partial class LayoutTree
{
    private struct Box
    {
        public BoxStyle Style;
        public Rect Local;
        public FlowIndex? Flow;
        public int Owner, Slot;
        public float Available, AvailableHeight, DeferredExtent;
        public bool Measured, Dirty, Inline;
    }

    private readonly DomTree _dom;
    private readonly TextEngine _text;
    private readonly PageCanvas _canvas;
    private readonly Dictionary<int, Bitmap> _images = [];
    private readonly HashSet<int> _style = [], _subtrees = [], _layout = [], _fixed = [];
    private CssCascade _css;
    private Box[] _boxes;
    private bool _all = true, _newSheet, _hasDeferred, _refreshVisible;
    private int _body, _html;
    private Size _viewport;
    private long _styles, _layouts, _paragraphs, _barriers, _paints, _visited, _batches;
    private Rect _damage;
    private bool _fullDamage = true;
    internal float ScrollY { get; private set; }
    internal float ContentHeight => _boxes[0].Local.Height;
    internal DocumentMetrics Metrics(long frames) => new(_styles, _layouts, _paragraphs, _barriers, _paints, _visited, _batches, frames);
    internal Size Viewport => _viewport;
    private Rect Screen => new(0, 0, _viewport.Width, _viewport.Height);

    internal LayoutTree(DomTree dom, TextEngine text, PageCanvas canvas, Size viewport)
    {
        _dom = dom;
        _text = text;
        _canvas = canvas;
        _viewport = viewport;
        _css = new(dom);
        _boxes = new Box[dom.Count];
        dom.Attached += id =>
        {
            _subtrees.Add(id);
            _style.Add(id);
            // Detached nodes may have changed without invalidating an active formatting context.
            MarkMoved(id);
        };
        dom.StyleSheetsChanged += () => _newSheet = _all = true;
        dom.Changed += Changed;
    }

    private void MarkMoved(int id)
    {
        if (id >= _boxes.Length) return;
        _boxes[id].Dirty = true;
        for (int child = _dom.FirstChild(id); child >= 0; child = _dom.NextSibling(child)) MarkMoved(child);
    }

    internal void Resize(Size size)
    {
        if (_viewport == size) return;
        _viewport = size;
        _fullDamage = true;
        Invalidate(0);
        foreach (int id in _fixed) Invalidate(id);
    }

    private void Changed(int id, DomChange kind, string? name)
    {
        if (_boxes.Length < _dom.Count) Array.Resize(ref _boxes, Math.Max(_boxes.Length * 2, _dom.Count));
        if (!_dom.Connected(id)) return;
        if (kind == DomChange.Attribute)
        {
            _style.Add(id);
            if (_css.AffectsDescendants(name!)) _subtrees.Add(id);
            if (name is "width" or "height" && _dom.Tag(id) is "canvas" or "img") Invalidate(id);
        }
        else
        {
            int parent = kind == DomChange.Text ? _dom.Parent(id) : id;
            if (_dom.Tag(parent) == "style") _newSheet = _all = true;
            Invalidate(parent);
        }
    }

    internal void ChangedPixels(int id)
    {
        if (id == _html || id == _body) _fullDamage = true;
        if (!_fullDamage && (uint)id < _boxes.Length) Damage(Bounds(id).Inflate(1));
    }

    internal void Image(int id, Bitmap? image)
    {
        if (image == null) _images.Remove(id);
        else _images[id] = image;
        var s = _boxes[id].Style;
        if ((s.Width ?? s.WidthFraction ?? Dimension(id, "width")) is null ||
            (s.Height ?? s.HeightFraction ?? Dimension(id, "height")) is null) Invalidate(id);
        else ChangedPixels(id);
    }

    private void Damage(Rect r) => _damage = _damage.Union(r);
    internal Rect ConsumeDamage()
    {
        var damage = _fullDamage ? Screen : _damage.Intersect(Screen);
        _fullDamage = false;
        _damage = default;
        return damage;
    }

    private void Invalidate(int id)
    {
        while (id > 0 && _boxes[id].Style.Display is BoxDisplay.Inline or BoxDisplay.InlineBlock && !_boxes[id].Style.Fixed)
            id = _dom.Parent(id);
        if (id < 0) return;
        ref var box = ref _boxes[id];
        box.Dirty = true;
        _layout.Add(id);
        _refreshVisible = true;
        // An explicit clipped box cannot move later rows when only its contents change.
        if (box.Measured && box.Style.Clip && box.Style.Height.HasValue) ChangedPixels(id);
        else _fullDamage = true;
    }

    private static BoxStyle GeometryKey(BoxStyle style) => style with
    {
        Foreground = default, Background = default, Opacity = 1, TranslateX = 0, TranslateY = 0, Clip = false
    };

    private void Resolve(int id, bool descend)
    {
        int parent = _dom.Parent(id);
        ref var box = ref _boxes[id];
        var before = box.Style;
        var after = _css.Compute(id, parent >= 0 ? _boxes[parent].Style : new BoxStyle());
        _styles++;
        if (!_all && before != after)
        {
            if (before.Display != after.Display || before.Fixed != after.Fixed)
            {
                box.Measured = false;
                Invalidate(parent);
            }
            else if (GeometryKey(before) != GeometryKey(after))
            {
                _fullDamage = true;
                Invalidate(id);
            }
            else ChangedPixels(id);
        }
        box.Style = after;
        if (after.Fixed) _fixed.Add(id); else _fixed.Remove(id);
        if (!_all && before != after)
        {
            if (before.TranslateX != after.TranslateX || before.TranslateY != after.TranslateY || before.Clip != after.Clip)
            {
                PropagateOverflow(id);
                _refreshVisible = true;
                if (before.Clip && after.Clip) ChangedPixels(id);
                else _fullDamage = true;
            }
            else ChangedPixels(id);
        }
        bool cascade = descend || before.Foreground != after.Foreground || before.FontSize != after.FontSize ||
            before.LineHeight != after.LineHeight || before.Bold != after.Bold;
        if (cascade)
            for (int child = _dom.FirstChild(id); child >= 0; child = _dom.NextSibling(child)) Resolve(child, true);
    }

    // A geometry getter drains dirty dependencies, but never executes tasks or submits a frame.
    internal void Ensure(bool synchronous = false)
    {
        if (!_all && _style.Count == 0 && _layout.Count == 0) return;
        if (synchronous) _barriers++;
        if (_boxes.Length < _dom.Count) Array.Resize(ref _boxes, _dom.Count);
        if (_all)
        {
            if (_newSheet) { _dom.CollectStyleSheets(); _css = new(_dom); _newSheet = false; }
            _fixed.Clear();
            _html = _dom.Query("html");
            _body = _dom.Query("body");
            _refreshVisible = true;
            Resolve(0, true);
            Measure(0, _viewport.Width, _viewport.Height);
            _all = false;
            _fullDamage = true;
        }
        else
        {
            foreach (int id in _style)
                if (_dom.Connected(id)) Resolve(id, _subtrees.Contains(id));
            foreach (int id in _layout)
            {
                ref var box = ref _boxes[id];
                if (!box.Dirty || !_dom.Connected(id)) continue;
                if (id == 0 || box.Style.Fixed) Measure(id, _viewport.Width, _viewport.Height);
                else if (box.Measured && !box.Inline && box.Style.Display != BoxDisplay.None)
                {
                    Measure(id, box.Available, box.AvailableHeight);
                    PropagateHeight(id);
                }
            }
        }
        _style.Clear();
        _subtrees.Clear();
        _layout.Clear();
        ScrollY = Math.Clamp(ScrollY, 0, Math.Max(0, ContentHeight - _viewport.Height));
        if (_refreshVisible) RevealViewport();
    }

    internal void Recalculate()
    {
        _newSheet = _all = _forceEager = true;
        try { Ensure(); }
        finally { _forceEager = false; }
    }

    internal void Scroll(float y)
    {
        Ensure(true);
        float next = Math.Clamp(float.IsFinite(y) ? y : 0, 0, Math.Max(0, ContentHeight - _viewport.Height));
        if (next == ScrollY) return;
        ScrollY = next;
        _fullDamage = true;
        RevealViewport();
    }

    private static float OuterHeight(in Box b) => Math.Max(0, b.Local.Height + b.Style.MarginTop + b.Style.MarginBottom);
    private static float Overflow(in Box b) => Math.Abs(b.Style.TranslateY) + Math.Abs(Math.Min(0, b.Style.MarginTop)) +
        Math.Abs(Math.Min(0, b.Style.MarginBottom)) + (b.Style.Clip ? 0 : b.Flow is null ? b.DeferredExtent :
            b.Flow.Overhang + Math.Max(0, b.Flow.Total - b.Local.Height + b.Style.PaddingTop));

    private void PropagateOverflow(int id)
    {
        for (; id > 0 && _boxes[id].Measured && !_boxes[id].Style.Fixed; id = _boxes[id].Owner)
        {
            ref var b = ref _boxes[id];
            var flow = _boxes[b.Owner].Flow;
            float value = Overflow(b);
            if (flow == null || flow.Overhang >= value) return;
            flow.IncludeOverflow(value);
        }
    }

    private void PropagateHeight(int id)
    {
        while (id > 0)
        {
            ref var box = ref _boxes[id];
            if (box.Style.Fixed || box.Inline) return;
            ref var parent = ref _boxes[box.Owner];
            var flow = parent.Flow;
            if (parent.Dirty || flow == null || box.Slot >= flow.Rows.Count || flow.Rows[box.Slot].Node != id) return;
            flow.SetHeight(box.Slot, OuterHeight(box));
            PropagateOverflow(id);
            if (parent.Style.Height != null || parent.Style.HeightFraction != null) return;
            var bounds = parent.Local;
            float height = flow.Total + parent.Style.PaddingTop + parent.Style.PaddingBottom;
            if (bounds.Height == height) return;
            parent.Local = new Rect(bounds.X, bounds.Y, bounds.Width, height);
            id = box.Owner;
        }
    }

    private float? Dimension(int id, string key) => int.TryParse(_dom.Attribute(id, key), NumberStyles.None,
        CultureInfo.InvariantCulture, out int n) && n <= 1_000_000 ? n : null;

    private void Measure(int id, float available, float availableHeight)
    {
        ref var box = ref _boxes[id];
        if (!_all && box.Measured && !box.Dirty && box.Available == available && box.AvailableHeight == availableHeight) return;
        _layouts++;
        var s = box.Style;
        box.Measured = true;
        box.Dirty = false;
        box.Available = available;
        box.AvailableHeight = availableHeight;
        float px = s.PaddingLeft + s.PaddingRight, py = s.PaddingTop + s.PaddingBottom;
        float? width = s.Width ?? s.WidthFraction * available, height = s.Height ?? s.HeightFraction * availableHeight;
        string tag = _dom.Tag(id);
        bool replaced = tag is "canvas" or "img";
        if (replaced)
        {
            width ??= Dimension(id, "width");
            height ??= Dimension(id, "height");
            if (_images.TryGetValue(id, out var bitmap))
            {
                width ??= height * bitmap.Width / bitmap.Height ?? bitmap.Width;
                height ??= width * bitmap.Height / bitmap.Width;
            }
            width ??= tag == "canvas" ? 300 : 0;
            height ??= tag == "canvas" ? 150 : 0;
        }
        float inner = Math.Max(0, width.HasValue ? width.Value - (s.BorderBox ? px : 0) : available - px - s.MarginLeft - s.MarginRight);
        float childHeight = Math.Max(0, height.HasValue ? height.Value - (s.BorderBox ? py : 0) : availableHeight);
        box.DeferredExtent = 0;
        int leaf = _dom.FirstChild(id);
        // A definite-height block with exactly one text node has no element descendants
        // whose geometry depends on shaping. Account for potential overflow even when offscreen.
        if (!replaced && !_forceEager && height.HasValue && leaf >= 0 && _dom.NextSibling(leaf) < 0 &&
            _dom.Tag(leaf) == "#text" && _dom.TextContent(leaf).Length <= 128)
        {
            _hasDeferred = _refreshVisible = true;
            box.Flow = null;
            box.DeferredExtent = 1 + s.PaddingTop + (1 + _dom.TextContent(leaf).Length) * Math.Max(s.LineHeight, s.FontSize * 2);
        }
        else if (!replaced && leaf >= 0) BuildRows(id, inner, childHeight);
        else box.Flow = null;
        float h = height.HasValue ? childHeight : box.Flow?.Total ?? 0;
        box.Local = new Rect(s.MarginLeft + (s.Fixed ? s.Left : 0), s.MarginTop + (s.Fixed ? s.Top : 0), inner + px, h + py);
    }

    private bool _forceEager;
    private readonly HashSet<int> _realized = [];
    private readonly List<int> _evicted = [];

    private void RevealViewport()
    {
        _refreshVisible = false;
        if (!_hasDeferred) return;
        // Keep recently visible fixed-height text for reverse scrolling, but don't grow
        // the retained list to the size of the document as the user scrolls to the end.
        if (_realized.Count > 256)
        {
            _evicted.Clear();
            foreach (int id in _realized)
            {
                ref var box = ref _boxes[id];
                if (box.DeferredExtent <= 0 || !_dom.Connected(id)) { _evicted.Add(id); continue; }
                var bounds = Bounds(id);
                if (bounds.Y < _viewport.Height * 3 && bounds.Bottom + box.DeferredExtent > -2 * _viewport.Height) continue;
                box.Flow = null;
                _evicted.Add(id);
            }
            foreach (int id in _evicted) _realized.Remove(id);
        }
        Reveal(0, -ScrollY);
        foreach (int id in _fixed)
            if (_dom.Connected(id)) Reveal(id, 0);
    }

    private void Reveal(int id, float y)
    {
        ref var box = ref _boxes[id];
        ref readonly var s = ref box.Style;
        y += box.Local.Y + s.TranslateY;
        if (s.Display == BoxDisplay.None || (s.Clip && (y > _viewport.Height || y + box.Local.Height < 0))) return;
        if (box.DeferredExtent > 0)
        {
            if (y > _viewport.Height + s.FontSize || y + Math.Max(box.Local.Height, box.DeferredExtent) < 0) return;
            if (box.Flow != null) return;
            BuildRows(id, Math.Max(0, box.Local.Width - s.PaddingLeft - s.PaddingRight), box.Local.Height);
            _realized.Add(id);
            return;
        }
        if (box.Flow is not { } flow) return;
        y += s.PaddingTop;
        int start = flow.FirstVisible(-y - flow.Overhang);
        float top = y + flow.Top(start);
        for (int i = start; i < flow.Rows.Count && top <= _viewport.Height + flow.Overhang; i++)
        {
            var row = flow.Rows[i];
            if (row.Inline == null) Reveal(row.Node, top);
            else foreach (int obj in row.Inline.Objects) Reveal(obj, top);
            top += row.Height;
        }
    }

    private void BuildRows(int id, float width, float height)
    {
        var flow = _boxes[id].Flow ??= new FlowIndex();
        flow.Reset();
        for (int child = _dom.FirstChild(id); child >= 0;)
        {
            ref var b = ref _boxes[child];
            var next = _dom.NextSibling(child);
            if (b.Style.Display == BoxDisplay.None) { child = next; continue; }
            b.Owner = id;
            b.Slot = flow.Rows.Count;
            if (b.Style.Fixed)
            {
                b.Inline = false;
                Measure(child, _viewport.Width, _viewport.Height);
            }
            else if (b.Style.Display == BoxDisplay.Block)
            {
                b.Inline = false;
                Measure(child, width, height);
                flow.IncludeOverflow(Overflow(b));
                flow.Rows.Add(new() { Node = child, Height = OuterHeight(b) });
            }
            else
            {
                int end = next;
                while (end >= 0 && !_boxes[end].Style.Fixed && _boxes[end].Style.Display is BoxDisplay.Inline or BoxDisplay.InlineBlock)
                    end = _dom.NextSibling(end);
                if (next == end && _dom.Tag(child) == "#text" && _dom.TextContent(child).AsSpan().Trim(" \t\r\n\f").IsEmpty)
                {
                    child = next;
                    continue;
                }
                var paragraph = BuildInline(id, child, end, width, height, flow.Rows.Count);
                flow.Rows.Add(new() { Node = child, Height = paragraph.Layout.Height, Inline = paragraph });
                next = end;
            }
            child = next;
        }
        flow.Seal();
    }

    private static TextStyle Font(BoxStyle s) => new()
    {
        FontSize = s.FontSize, LineHeight = LineHeight.Pixels(s.LineHeight),
        FontWeight = s.Bold ? FontWeight.Bold : FontWeight.Normal
    };

    private readonly List<Rect> _selection = [];
    private Paragraph BuildInline(int owner, int first, int end, float width, float height, int slot)
    {
        _paragraphs++;
        var rootStyle = _boxes[owner].Style;
        var formatting = new ParagraphStyle { TextStyle = Font(rootStyle), LineHeight = LineHeight.Pixels(rootStyle.LineHeight) };
        if (_dom.NextSibling(first) == end && _dom.Tag(first) == "#text")
        {
            var line = _text.CreateLayout(_dom.TextContent(first), formatting, width);
            ref var leaf = ref _boxes[first];
            leaf.Owner = owner;
            leaf.Slot = slot;
            leaf.Inline = true;
            leaf.Local = new Rect(0, 0, line.Width, line.Height);
            return new Paragraph(line, [first], [], [], []);
        }
        var builder = _text.CreateParagraphBuilder(formatting);
        List<int> owners = [], breaks = [], labels = [], objects = [];
        List<(int Node, int Start, int End)> ranges = [];
        int offset = 0;
        for (int i = first; i != end; i = _dom.NextSibling(i)) AppendInline(i);
        var layout = builder.Build();
        layout.Layout(width);
        foreach (var (node, start, finish) in ranges)
        {
            _selection.Clear();
            layout.GetSelectionRects(new TextRange(start, finish), _selection);
            Rect r = default;
            foreach (var line in _selection) r = r.Union(line);
            _boxes[node].Local = r;
        }
        for (int i = 0; i < objects.Count; ++i) _boxes[objects[i]].Local = layout.GetPlaceholderRect(i);
        return new(layout, owners.ToArray(), breaks.ToArray(), labels.ToArray(), objects.ToArray());

        void AppendInline(int node)
        {
            ref var b = ref _boxes[node];
            if (b.Style.Display == BoxDisplay.None) return;
            b.Owner = owner;
            b.Slot = slot;
            b.Inline = true;
            int start = offset;
            var tag = _dom.Tag(node);
            if (tag is "img" or "canvas" || b.Style.Display == BoxDisplay.InlineBlock)
            {
                Measure(node, width, height);
                builder.AddPlaceholder(new PlaceholderStyle(b.Local.Width, b.Local.Height));
                objects.Add(node);
                offset++;
                return;
            }
            if (tag is "#text" or "br")
            {
                string value = tag == "br" ? "\u2028" : _dom.TextContent(node);
                if (value.Length != 0)
                {
                    if (owners.Count != 0) breaks.Add(offset);
                    labels.Add(owners.Count);
                    owners.Add(node);
                    builder.PushStyle(Font(b.Style));
                    builder.AddText(value);
                    builder.Pop();
                    offset += value.Length;
                }
            }
            else for (int c = _dom.FirstChild(node); c >= 0; c = _dom.NextSibling(c)) AppendInline(c);
            ranges.Add((node, start, offset));
        }
    }
}
