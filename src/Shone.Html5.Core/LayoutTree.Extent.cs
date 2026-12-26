using AwAUI;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    // Match the scroll surface limit. A pathological percentage chain must
    // not make later scrolling or image capture allocate document-sized data.
    internal const float MaxDocumentHeight = 1_048_576;
    private float _shortPageBottom;
    private float UnclampedHeight => Math.Max(_boxes[_documentRoot].Local.Height, _shortPageBottom);
    internal float ContentHeight
    {
        get
        {
            float height = UnclampedHeight;
            return float.IsFinite(height) ? Math.Clamp(height, 0, MaxDocumentHeight) : MaxDocumentHeight;
        }
    }

    private void UpdateShortPageOverflow()
    {
        _shortPageBottom = 0;
        // A viewport-height shell can contain absolute children whose own
        // visible descendants extend far beyond the initial containing block.
        IncludeOverflow(_documentRoot);
        if (_boxes[_documentRoot].Local.Height >= _viewport.Height) return;
        // A map or SPA shell can have zero in-flow height but fill the
        // viewport with positioned children. Reuse measured scroll overflow
        // instead of visiting the whole document for every extent query.
        if (_html > 0) IncludeOverflow(_html);
        if (_body > 0) IncludeOverflow(_body);
        foreach (int id in _fixedPaint)
        {
            ref readonly var b = ref _boxes[id];
            if (b.Style.Opacity <= 0 || b.Style.Invisible || b.Local.IsEmpty) continue;
            var visible = Bounds(id).Intersect(Screen);
            if (!visible.IsEmpty) _shortPageBottom = Math.Max(_shortPageBottom, visible.Bottom);
        }

        void IncludeOverflow(int id)
        {
            ref readonly var box = ref _boxes[id];
            if (!box.Measured || box.Style.Display == BoxDisplay.None || box.Style.Fixed) return;
            float height = MeasuredScrollExtent(box);
            if (height <= box.Local.Height) return;
            float top = id == _documentRoot ? 0 : Bounds(id).Y + ScrollY;
            _shortPageBottom = Math.Max(_shortPageBottom, top + height);
        }
    }

    // Tool-only, on demand after layout. Follow the dominant measured child
    // rather than serializing a page-sized tree. A tall row of many short
    // siblings is reported as an aggregate with its row count.
    internal string? DescribeExcessHeight()
    {
        float raw = UnclampedHeight;
        if (float.IsFinite(raw) && raw < 32_000) return null;
        var path = new List<string>();
        int id = _documentRoot, remaining = 65_536;
        for (int depth = 0; depth < 24 && remaining > 0; depth++)
        {
            ref readonly var b = ref _boxes[id];
            string? name = _dom.Attribute(id, "id") ?? _dom.Attribute(id, "class");
            if (name?.Length > 80) name = name[..80];
            path.Add(FormattableString.Invariant($"{_dom.Tag(id)}[{id}] {name} {b.Local.Width:F1}x{b.Local.Height:F1} display={b.Style.Display} cssHeight={b.Style.HeightSize} available={b.AvailableHeight:F1} indefinite={b.IndefiniteHeightBasis} rows={b.Flow?.Rows.Count ?? 0}"));
            if (b.Flow is not { } flow) break;
            float tallest = 0;
            int child = -1;
            foreach (var row in flow.Rows)
            {
                if (--remaining < 0) break;
                if (row.Inline == null) Include(row.Node);
                else foreach (int obj in row.Inline.Objects)
                {
                    if (--remaining < 0) break;
                    Include(obj);
                }
            }
            if (child < 0 || child == id || tallest < _viewport.Height) break;
            id = child;

            void Include(int candidate)
            {
                if ((uint)candidate >= _boxes.Length) return;
                float height = _boxes[candidate].Local.Height;
                if (!float.IsFinite(height)) height = float.PositiveInfinity;
                if (height > tallest) { tallest = height; child = candidate; }
            }
        }
        return FormattableString.Invariant($"height={raw:F1} limit={MaxDocumentHeight} clamped={!float.IsFinite(raw) || raw > MaxDocumentHeight} ") +
            string.Join(" > ", path);
    }
}
