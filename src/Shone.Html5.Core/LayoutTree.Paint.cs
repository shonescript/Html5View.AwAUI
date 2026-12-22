using AwAUI;
using AwAUI.Graphics;
using AwAUI.Text;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    private readonly Rect[] _rectangles = new Rect[1024];
    private int _rectCount;
    private Color _ink, _backdrop;
    private float _paintedBottom;
    private int CanvasBackground => _html >= 0 && !_boxes[_html].Style.Background.IsTransparent ? _html : _body;

    internal Rect Geometry(int id)
    {
        Ensure(true);
        return Bounds(id);
    }

    private Rect Bounds(int id)
    {
        if (!_dom.Connected(id) || id >= _boxes.Length || _boxes[id].Style.Display == BoxDisplay.None) return default;
        Rect result = _boxes[id].Local;
        while (true)
        {
            ref var box = ref _boxes[id];
            result = result.Offset(box.Style.TranslateX, box.Style.TranslateY);
            if (box.Style.Fixed) return result;
            if (id == 0) return result.Offset(0, -ScrollY);
            id = box.Owner;
            ref var parent = ref _boxes[id];
            if (parent.Style.Display == BoxDisplay.None || parent.Flow is not { } flow || box.Slot >= flow.Rows.Count) return default;
            result = result.Offset(parent.Local.X + parent.Style.PaddingLeft, parent.Local.Y + parent.Style.PaddingTop + flow.Top(box.Slot));
        }
    }

    internal int HitTest(Point point)
    {
        Ensure(true);
        if (!Screen.Contains(point)) return -1;
        int top = -1;
        foreach (int fixedId in _fixed)
        {
            if (!_dom.Connected(fixedId)) continue;
            int hit = HitBox(fixedId, point);
            if (hit >= 0) top = hit;
        }
        return top >= 0 ? top : HitBox(0, point);
    }

    private int HitBox(int id, Point p)
    {
        ref var box = ref _boxes[id];
        var rect = Bounds(id);
        bool inside = rect.Contains(p);
        if (box.Style.Display == BoxDisplay.None || (!inside && box.Style.Clip)) return -1;
        int result = inside ? id : -1;
        if (box.Flow is not { } flow) return result;
        float local = p.Y - rect.Y - box.Style.PaddingTop;
        int start = flow.FirstVisible(local - flow.Overhang);
        float top = flow.Top(start);
        for (int i = start; i < flow.Rows.Count && top <= local + flow.Overhang; i++)
        {
            var row = flow.Rows[i];
            if (row.Inline is { } text)
            {
                foreach (int obj in text.Objects)
                {
                    int h = HitBox(obj, p);
                    if (h >= 0) result = h;
                }
                if (local >= top && local < top + row.Height)
                    foreach (int leaf in text.TextIds)
                        if (Bounds(leaf).Contains(p)) result = _dom.Parent(leaf);
            }
            else
            {
                int h = HitBox(row.Node, p);
                if (h >= 0) result = h;
            }
            top += row.Height;
        }
        return result;
    }

    internal void Paint(DrawingContext dc, Rect clip)
    {
        // All mutation, geometry barriers and Canvas commits precede this callback.
        _paints++;
        _rectCount = 0;
        dc.Save();
        try
        {
            dc.ClipRect(clip, false);
            // The root background (or body when the root is transparent) covers the entire viewport.
            int background = CanvasBackground;
            _backdrop = background >= 0 && _boxes[background].Style.Display != BoxDisplay.None
                ? _boxes[background].Style.Background : Color.Transparent;
            Fill(dc, Screen, _backdrop);
            _paintedBottom = float.NegativeInfinity;
            PaintBox(dc, 0, 0, -ScrollY, clip);
            foreach (int id in _fixed)
                if (_dom.Connected(id) && _boxes[id].Measured) PaintBox(dc, id, 0, 0, clip);
            Flush(dc);
        }
        finally { dc.Restore(); }
    }

    private void Fill(DrawingContext dc, Rect rect, Color color)
    {
        if (rect.IsEmpty || color.IsTransparent) return;
        if (_rectCount != 0 && (_ink != color || _rectCount == _rectangles.Length)) Flush(dc);
        _ink = color;
        _rectangles[_rectCount++] = rect;
    }

    private void Flush(DrawingContext dc)
    {
        if (_rectCount == 0) return;
        if (_rectCount == 1) dc.FillRect(_rectangles[0], _ink);
        else dc.FillRects(_rectangles.AsSpan(0, _rectCount), new Paint(_ink));
        _batches++;
        _rectCount = 0;
    }

    // On a known opaque background B, a solid block D with a single foreground F
    // and glyph coverage k can be painted without an intermediate 8-bit opacity layer:
    // lerp(B, lerp(D,F,k), a) == lerp(lerp(B,D,a), lerp(B,F,a), k).
    // Reject overlapping content, nested layers, images, colored glyphs and mixed spans.
    private bool PaintFlatOpacity(DrawingContext dc, int id, Rect rect)
    {
        ref var b = ref _boxes[id];
        ref readonly var style = ref b.Style;
        if (!_backdrop.IsOpaque || rect.Y < _paintedBottom || !style.Background.IsOpaque || style.Clip ||
            id == CanvasBackground || style.Fixed || b.Inline || rect.IsEmpty) return false;
        int leaf = _dom.FirstChild(id);
        if (leaf < 0 || _dom.NextSibling(leaf) >= 0 || _dom.Tag(leaf) != "#text" ||
            b.Flow is not { Rows.Count: 1 } flow || flow.Rows[0].Inline is not { } paragraph ||
            !style.Foreground.IsOpaque || !System.Text.Ascii.IsValid(_dom.TextContent(leaf))) return false;
        Fill(dc, rect, Color.Lerp(_backdrop, style.Background, style.Opacity));
        Flush(dc);
        paragraph.Layout.Paint(dc, new Point(rect.X + style.PaddingLeft, rect.Y + style.PaddingTop),
            new Paint(Color.Lerp(_backdrop, style.Foreground, style.Opacity)));
        _paintedBottom = float.PositiveInfinity;
        _visited++;
        return true;
    }

    private void PaintBox(DrawingContext dc, int id, float originX, float originY, Rect clip)
    {
        ref var box = ref _boxes[id];
        ref readonly var s = ref box.Style;
        if (s.Display == BoxDisplay.None || s.Opacity <= 0) return;
        var rect = box.Local.Offset(originX + s.TranslateX, originY + s.TranslateY);
        if (!rect.Intersects(clip) && (s.Clip || box.Flow == null)) return;
        bool layer = s.Opacity < 1;
        if (layer)
        {
            if (PaintFlatOpacity(dc, id, rect)) return;
            _paintedBottom = float.PositiveInfinity;
            Flush(dc);
            dc.PushLayer(new LayerOptions(s.Opacity));
        }
        if (id != CanvasBackground && !s.Background.IsTransparent)
        {
            _paintedBottom = Math.Max(_paintedBottom, rect.Bottom);
            Fill(dc, rect, s.Background);
        }
        if (s.Clip)
        {
            Flush(dc);
            clip = clip.Intersect(rect);
            dc.Save();
            dc.ClipRect(rect);
        }
        float x = rect.X + s.PaddingLeft, y = rect.Y + s.PaddingTop;
        if (box.Flow is { } flow)
        {
            int start = flow.FirstVisible(clip.Top - y - flow.Overhang);
            float top = y + flow.Top(start);
            for (int slot = start; slot < flow.Rows.Count && top < clip.Bottom + flow.Overhang; slot++)
            {
                var row = flow.Rows[slot];
                _visited++;
                if (row.Inline is { } paragraph) PaintInline(dc, paragraph, x, top, clip);
                else PaintBox(dc, row.Node, x, top, clip);
                top += row.Height;
            }
        }
        else if (_dom.Tag(id) is "canvas" or "img")
        {
            _paintedBottom = Math.Max(_paintedBottom, rect.Bottom);
            var inner = new Rect(x, y, rect.Width - s.PaddingLeft - s.PaddingRight, rect.Height - s.PaddingTop - s.PaddingBottom);
            Flush(dc);
            if (_dom.Tag(id) == "canvas") _canvas.Paint(id, dc, inner);
            else if (_images.TryGetValue(id, out var image)) dc.DrawImage(image, inner);
        }
        if (s.Clip) { Flush(dc); dc.Restore(); }
        if (layer) { Flush(dc); dc.PopLayer(); }
    }

    private void PaintInline(DrawingContext dc, Paragraph paragraph, float x, float y, Rect clip)
    {
        var ids = paragraph.TextIds;
        if (ids.Length > 0)
        {
            // Fonts can overhang their line box. Conservatively disable backdrop folding below this run.
            _paintedBottom = float.PositiveInfinity;
            var origin = new Point(x, y);
            for (int i = 0; i < ids.Length; i++)
            {
                int node = ids[i];
                int parent = _dom.Parent(node);
                if (parent != _boxes[node].Owner && parent >= 0)
                    Fill(dc, _boxes[node].Local.Offset(x, y), _boxes[parent].Style.Background);
            }
            Flush(dc);
            if (ids.Length == 1)
                paragraph.Layout.Paint(dc, origin, new Paint(_boxes[ids[0]].Style.Foreground));
            else
                for (int i = 0; i < ids.Length; i++)
                    paragraph.Layout.Paint(dc, origin, paragraph.Breaks, paragraph.Labels, i, new Paint(_boxes[ids[i]].Style.Foreground));
        }
        foreach (int obj in paragraph.Objects) PaintBox(dc, obj, x, y, clip);
    }
}
