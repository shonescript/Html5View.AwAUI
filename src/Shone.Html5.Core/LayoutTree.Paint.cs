using AwAUI;
using AwAUI.Graphics;
using AwAUI.Text;
using AwAUI.Graphics.Text;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    private readonly Rect[] _rectangles = new Rect[1024];
    private int _rectCount;
    private Color _ink, _backdrop;
    private float _paintedBottom;
    private int CanvasBackground => _html >= 0 && (!_boxes[_html].Style.Background.IsTransparent || _boxes[_html].Style.Image != null) ? _html : _body;

    private bool FixedVisible(int id)
    {
        if (!_dom.ComposedConnected(id) || !_boxes[id].Measured) return false;
        for (int i = id; i > 0; i = _dom.FlatParent(i))
            if (_boxes[i].Style.Display == BoxDisplay.None) return false;
        return true;
    }

    internal Rect Geometry(int id)
    {
        Ensure(true);
        var bounds = Bounds(id);
        if (bounds != default && Slices(id) is { } slices)
        {
            Rect union = default;
            foreach (var part in slices) union = union.Union(part);
            return union.Offset(bounds.X, bounds.Y);
        }
        // CSSOM View includes the caption boxes, while the table background covers only the grid.
        return bounds != default && _boxes[id].Flow is TableFlow table
            ? new Rect(bounds.X, bounds.Y - table.CaptionAbove, bounds.Width, bounds.Height + table.CaptionHeight)
            : bounds;
    }

    private Rect[]? Slices(int id)
    {
        ref var box = ref _boxes[id];
        return !box.Inline && !box.Style.Fixed && id != 0 && _boxes[box.Owner].Flow is FragmentFlow f ? f.Slices(box.Slot) : null;
    }

    private Rect Bounds(int id)
    {
        if (!_dom.InComposition(id) || id >= _boxes.Length || _boxes[id].Style.Display == BoxDisplay.None) return default;
        Rect result = _boxes[id].Local;
        while (true)
        {
            ref var box = ref _boxes[id];
            result = result.Offset(box.Style.TranslateX + box.Style.TranslateXFraction * box.Local.Width,
                box.Style.TranslateY + box.Style.TranslateYFraction * box.Local.Height);
            if (box.Style.Fixed) return FixedVisible(id) ? result : default;
            if (id == 0) return result.Offset(-ScrollX, -ScrollY);
            id = box.Owner;
            ref var parent = ref _boxes[id];
            if (parent.Style.Display == BoxDisplay.None || parent.Flow is not { } flow || box.Slot >= flow.Rows.Count) return default;
            float top = flow.Top(box.Slot);
            if (flow is FragmentFlow or FlexFlow && Position(box.Style) == BoxPosition.Sticky)
            {
                var containing = Bounds(id);
                float origin = containing.Y + parent.Style.PaddingTop + flow.ContentOffset - ScrollOffset(id);
                return result.Offset(containing.X + parent.Style.PaddingLeft + flow.Left(box.Slot) - ScrollLeft(id),
                    origin + top + StickyShift(flow.Rows[box.Slot].Node, flow, top, origin));
            }
            result = result.Offset(parent.Local.X + parent.Style.PaddingLeft + flow.Left(box.Slot) - ScrollLeft(id),
                parent.Local.Y + parent.Style.PaddingTop + flow.ContentOffset + top - ScrollOffset(id));
        }
    }

    internal List<Rect> ClientRects(int id)
    {
        var bounds = Geometry(id);
        List<Rect> result = [];
        if (bounds == default) return result;
        ref readonly var box = ref _boxes[id];
        if (Slices(id) is { } slices)
        {
            var origin = Bounds(id);
            foreach (var part in slices) result.Add(part.Offset(origin.X, origin.Y));
        }
        else if (box.Inline && _boxes[box.Owner].Flow is { } flow && box.Slot < flow.Rows.Count &&
            flow.Rows[box.Slot].Inline is { } text)
        {
            foreach (var part in text.Fragments)
                if (part.Node == id) result.Add(part.Bounds.Offset(bounds.X - box.Local.X, bounds.Y - box.Local.Y));
        }
        if (result.Count == 0) result.Add(bounds);
        return result;
    }

    internal List<int> ElementsAt(Point point)
    {
        Ensure(true);
        List<int> hits = [];
        if (!Screen.Contains(point)) return hits;
        // Traverse in paint order, including underlying boxes and fixed overlays.
        int top = HitBox(0, point, hits);
        foreach (int id in _fixed)
            if (FixedVisible(id) && HitBox(id, point, hits) is >= 0 and var hit) top = hit;
        // A spanning table cell can cover a later row's background.
        if (top > 0 && (hits.Count == 0 || hits[^1] != top)) hits.Add(top);
        hits.Reverse();
        if (ActiveModal > 0)
        {
            hits.RemoveAll(id => !_dom.FlatContains(ActiveModal, id));
            if (hits.Count == 0) hits.Add(ActiveModal);
        }
        else if (_dom.DocumentElement > 0) hits.Add(_dom.DocumentElement);
        return hits;
    }

    private bool AcceptsPointer(int id) => !_boxes[id].Style.Invisible && !_boxes[id].Style.IgnorePointer;

    internal int HitTest(Point point)
    {
        Ensure(true);
        if (!Screen.Contains(point)) return -1;
        int top = -1;
        foreach (int fixedId in _fixed)
        {
            if (!FixedVisible(fixedId)) continue;
            int hit = HitBox(fixedId, point);
            if (hit >= 0) top = hit;
        }
        if (top < 0) top = HitBox(0, point);
        if (ActiveModal > 0 && !_dom.FlatContains(ActiveModal, top)) return ElementsAt(point)[0];
        return top;
    }

    private int HitBox(int id, Point p, List<int>? hits = null)
    {
        ref var box = ref _boxes[id];
        var rect = Bounds(id);
        if (Slices(id) is { } slices)
        {
            if (!AcceptsPointer(id)) return -1;
            foreach (var part in slices)
                if (part.Offset(rect.X, rect.Y).Contains(p)) { hits?.Add(id); return id; }
            return -1;
        }
        bool inside = rect.Contains(p);
        if (box.Style.Display == BoxDisplay.None || (!inside && box.Style.Clip)) return -1;
        if (box.Style.Display is BoxDisplay.Column or BoxDisplay.ColumnGroup) return -1;
        int result = inside && AcceptsPointer(id) ? (_dom.Tag(id) == "#text" ? _dom.FlatParent(id) : id) : -1;
        if (result > 0) hits?.Add(result);
        if (box.Flow is not { } flow || box.Style.Clip && box.Style.Flow?.Edges != null && !ScrollPort(id).Contains(p)) return result;
        float local = p.Y - rect.Y - box.Style.PaddingTop - flow.ContentOffset + ScrollOffset(id);
        foreach (var (i, top) in flow.Visible(local, local))
        {
            var row = flow.Rows[i];
            if (row.Inline is { } text)
            {
                if (local >= top && local < top + row.Height)
                {
                    if (flow is FragmentFlow && text.TextIds.Length == 1 && text.Fragments.Length == 0)
                    {
                        // A text node can own several line bands or columns; test this
                        // fragment, not the box of the final shaped segment.
                        float x = p.X - rect.X - box.Style.PaddingLeft - flow.Left(i) + ScrollLeft(id);
                        for (int line = 0; line < text.Layout.LineCount; line++)
                        {
                            var part = text.Layout.GetLine(line);
                            if (local - top < part.Top || local - top >= part.Top + part.Height) continue;
                            if (AcceptsPointer(text.TextIds[0]) && x >= part.Left && x < part.Left + part.Width)
                            {
                                result = _dom.FlatParent(text.TextIds[0]);
                                hits?.Add(result);
                            }
                            break;
                        }
                    }
                    else if (text.Fragments.Length != 0)
                    {
                        // A wrapped inline link is not clickable in the blank part of its last line.
                        var point = new Point(p.X - rect.X - box.Style.PaddingLeft - flow.Left(i) + ScrollLeft(id), local - top);
                        foreach (ref readonly var part in text.Fragments.AsSpan())
                            if (AcceptsPointer(part.Node) && part.Bounds.Contains(point))
                            {
                                result = part.Node;
                                hits?.Add(result);
                            }
                    }
                    else foreach (int leaf in text.TextIds)
                        if (AcceptsPointer(leaf) && Bounds(leaf).Contains(p))
                        {
                            result = _dom.FlatParent(leaf);
                            hits?.Add(result);
                        }
                }
                foreach (int obj in text.Objects)
                {
                    int h = HitBox(obj, p, hits);
                    if (h >= 0) result = h;
                }
            }
            else
            {
                int h = HitBox(row.Node, p, hits);
                // A cell extending from an earlier row is above this row's background.
                if (h >= 0 && !(h == row.Node && _boxes[h].Style.Display == BoxDisplay.Row && result != id && result >= 0)) result = h;
            }
        }
        return result;
    }

    internal void Paint(DrawingContext dc, Rect clip)
    {
        // All mutation, geometry barriers and Canvas commits precede this callback.
        _paints++;
        SvgVisible = SvgMissing = SvgPainted = 0;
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
            if (background >= 0 && _boxes[background].Style.Display != BoxDisplay.None &&
                _boxes[background].Style.Image is { } canvasImage && !Screen.IsEmpty)
            {
                Flush(dc);
                dc.FillRect(Screen, new Paint(canvasImage.BrushFor(Screen)));
                _paintedBottom = Screen.Bottom;
            }
            PaintBox(dc, 0, -ScrollX, -ScrollY, clip);
            foreach (int id in _fixed)
                if (FixedVisible(id)) PaintBox(dc, id, 0, 0, clip);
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
        if (_dom.Selected is { Collapsed: false } || !_backdrop.IsOpaque || rect.Y < _paintedBottom || !style.Background.IsOpaque || style.Clip || style.Flow?.Edges != null ||
            id == CanvasBackground || style.Image != null || style.Fixed || b.Inline || b.Flow is IndexedFlow || style.Decoration != 0 || rect.IsEmpty) return false;
        int leaf = _dom.FlatFirst(id);
        if (leaf < 0 || _dom.FlatNext(leaf) >= 0 || _dom.Tag(leaf) != "#text" ||
            b.Flow is not { Rows.Count: 1 } flow || flow.Rows[0].Inline is not { } paragraph ||
            !style.Foreground.IsOpaque || style.Shadow.Enabled || !System.Text.Ascii.IsValid(_dom.TextContent(leaf))) return false;
        Fill(dc, rect, Color.Lerp(_backdrop, style.Background, style.Opacity));
        Flush(dc);
        paragraph.Layout.Paint(dc, new Point(rect.X + style.PaddingLeft, rect.Y + style.PaddingTop),
            new Paint(Color.Lerp(_backdrop, style.Foreground, style.Opacity)));
        _paintedBottom = float.PositiveInfinity;
        _visited++;
        return true;
    }

    // In the separated model row and column layers are painted only underneath
    // originating cells. A later row cannot cover a cell spanning down from above.
    private void CellBackdrop(DrawingContext dc, in Box cell, Rect rect)
    {
        if (cell.Style.Background.IsOpaque && cell.Style.Opacity == 1) return;
        int column = cell.Ordinal;
        if (column > 0)
        {
            int group = _dom.FlatParent(column);
            if (group > 0 && _boxes[group].Style.Display == BoxDisplay.ColumnGroup) Fill(dc, rect, _boxes[group].Style.Background);
            Fill(dc, rect, _boxes[column].Style.Background);
        }
        ref var row = ref _boxes[cell.Owner];
        ref var section = ref _boxes[row.Owner];
        if (section.Style.Display is BoxDisplay.HeaderGroup or BoxDisplay.RowGroup or BoxDisplay.FooterGroup)
            Fill(dc, rect, section.Style.Background);
        Fill(dc, rect, row.Style.Background);
    }

    private void PaintBox(DrawingContext dc, int id, float originX, float originY, Rect clip)
    {
        ref var box = ref _boxes[id];
        ref readonly var s = ref box.Style;
        if (s.Display is BoxDisplay.None or BoxDisplay.Column or BoxDisplay.ColumnGroup) return;
        var rect = box.Local.Offset(originX + s.TranslateX + s.TranslateXFraction * box.Local.Width,
            originY + s.TranslateY + s.TranslateYFraction * box.Local.Height);
        var paintBounds = s.Shadow.Enabled
            ? rect.Union(new Rect(rect.X + s.Shadow.X, rect.Y + s.Shadow.Y, rect.Width, rect.Height)) : rect;
        if (s.Filter != null) paintBounds = s.Filter.Inflate(paintBounds);
        if (!paintBounds.Intersects(clip) && (s.Clip || box.Flow == null)) return;
        if (s.Filter != null) clip = s.Filter.Inflate(clip);
        if (s.Invisible && box.Flow == null) return;
        if (!s.Invisible && s.Display == BoxDisplay.Cell && _boxes[box.Owner].Flow is { Horizontal: true }) CellBackdrop(dc, box, rect);
        if (s.Opacity <= 0) return;
        bool mask = s.Mask != null && !rect.IsEmpty;
        bool layer = s.Opacity < 1 || mask || s.Filter != null;
        if (layer)
        {
            if (!s.Invisible && !mask && s.Filter == null && PaintFlatOpacity(dc, id, rect)) return;
            _paintedBottom = float.PositiveInfinity;
            Flush(dc);
            dc.PushLayer(new LayerOptions(s.Opacity, BlendMode.SrcOver, mask ? rect : null, mask ? null : s.Filter));
            if (mask && s.Filter != null) dc.PushLayer(new LayerOptions(1, BlendMode.SrcOver, null, s.Filter));
        }
        if (!s.Invisible)
        {
            if (s.Shadow.Enabled && s.Display is not (BoxDisplay.Row or BoxDisplay.RowGroup or BoxDisplay.HeaderGroup or BoxDisplay.FooterGroup))
                Fill(dc, new Rect(rect.X + s.Shadow.X, rect.Y + s.Shadow.Y, rect.Width, rect.Height), s.Shadow.Color);
            if (id != CanvasBackground && !s.Background.IsTransparent && s.Display is not (BoxDisplay.Row or BoxDisplay.RowGroup or BoxDisplay.HeaderGroup or BoxDisplay.FooterGroup))
            {
                _paintedBottom = Math.Max(_paintedBottom, rect.Bottom);
                Fill(dc, rect, s.Background);
            }
            if (id != CanvasBackground && s.Image is { } image && !rect.IsEmpty)
            {
                Flush(dc);
                dc.FillRect(rect, new Paint(image.BrushFor(rect)));
                _paintedBottom = Math.Max(_paintedBottom, rect.Bottom);
            }
            if (s.Flow?.Edges is { } edges) PaintBorder(dc, rect, edges);
            if (s.Marker != MarkerType.None && _dom.Tag(id) == "li") PaintMarker(dc, id, rect, s);
        }
        if (s.Clip)
        {
            Flush(dc);
            var port = s.Flow?.Edges is { } border ? new Rect(rect.Left + border.Left, rect.Top + border.Top,
                Math.Max(0, rect.Width - border.Left - border.Right), Math.Max(0, rect.Height - border.Top - border.Bottom)) : rect;
            clip = clip.Intersect(port);
            dc.Save();
            dc.ClipRect(port);
        }
        float x = rect.X + s.PaddingLeft, y = rect.Y + s.PaddingTop;
        if (!s.Invisible && _dom.Tag(id) == "details") PaintDisclosure(dc, id, new Point(x, y - s.LineHeight), s);
        if (box.Flow is { } flow)
        {
            x -= ScrollLeft(id);
            y += flow.ContentOffset - ScrollOffset(id);
            foreach (var (slot, offset) in flow.Visible(clip.Top - y, clip.Bottom - y))
            {
                var row = flow.Rows[slot];
                float top = y + offset;
                _visited++;
                float left = x + flow.Left(slot);
                if (row.Inline is { } paragraph) PaintInline(dc, paragraph, s, left, top, clip);
                else if (flow is FragmentFlow f && f.Slices(slot) is { } slices)
                {
                    ref var child = ref _boxes[row.Node];
                    if (child.Style.Invisible) continue;
                    foreach (var part in slices)
                    {
                        var bounds = part.Offset(left + child.Local.X + child.Style.TranslateX + child.Style.TranslateXFraction * child.Local.Width,
                            top + child.Style.TranslateY + child.Style.TranslateYFraction * child.Local.Height);
                        if (!bounds.Intersects(clip)) continue;
                        _paintedBottom = Math.Max(_paintedBottom, bounds.Bottom);
                        var color = child.Style.Background;
                        Fill(dc, bounds, color.WithAlpha(color.A * child.Style.Opacity));
                    }
                }
                else PaintBox(dc, row.Node, left, top + StickyShift(row.Node, flow, offset, y), clip);
            }
        }
        else if (_dom.Tag(id) is "input" or "textarea" or "select" or "progress")
        {
            if (!s.Invisible) PaintFormControl(dc, id, x, y, clip);
        }
        else if (_dom.Tag(id) is "canvas" or "img" or "svg" or "iframe" or "video")
        {
            _paintedBottom = Math.Max(_paintedBottom, rect.Bottom);
            var inner = new Rect(x, y, rect.Width - s.PaddingLeft - s.PaddingRight, rect.Height - s.PaddingTop - s.PaddingBottom);
            Flush(dc);
            if (_dom.Tag(id) == "canvas") _canvas.Paint(id, dc, inner);
            else PaintImage(id, dc, inner, s.Foreground);
        }
        if (!s.Invisible && _focus == id && Focused == id) FocusRing(dc, rect);
        if (s.Clip) { Flush(dc); dc.Restore(); }
        if (layer)
        {
            Flush(dc);
            if (mask)
            {
                if (s.Filter != null) dc.PopLayer();
                dc.FillRect(rect, new Paint(s.Mask!.BrushFor(rect), BlendMode.DstIn));
            }
            dc.PopLayer();
        }
    }

    private void PaintFormControl(DrawingContext dc, int id, float x, float y, Rect clip)
    {
        var style = _boxes[id].Style;
        var inner = new Rect(x, y,
            Math.Max(0, _boxes[id].Local.Width - style.PaddingLeft - style.PaddingRight),
            Math.Max(0, _boxes[id].Local.Height - style.PaddingTop - style.PaddingBottom));
        if (!inner.Intersects(clip)) return;
        Flush(dc);
        dc.Save();
        dc.ClipRect(inner);
        if (PaintChoice(dc,id,inner,style))
        {
            Flush(dc);
            dc.Restore();
            _paintedBottom = Math.Max(_paintedBottom, inner.Bottom);
            return;
        }
        if (!_controlText.TryGetValue(id, out var control)) control = CreateControlText(id);
        _selection.Clear();
        var selected = _dom.FormSelection(id);
        if (selected.Start != selected.End)
        {
            control.Layout.GetSelectionRects(new TextRange(selected.Start, selected.End), _selection);
            foreach (var range in _selection) Fill(dc, range.Offset(inner.X, inner.Y), SelectionColor);
        }
        Flush(dc);
        bool placeholder = _dom.FormValue(id).Length == 0;
        control.Layout.Paint(dc, new Point(inner.X, inner.Y), new Paint(placeholder ? style.Foreground.WithAlpha(style.Foreground.A * .55f) : style.Foreground));
        if (selected.Start == selected.End && Focused == id && _dom.IsEditable(id))
        {
            var caret = control.Layout.GetCaretRect(new TextPosition(selected.End));
            Fill(dc, new Rect(inner.X + caret.X, inner.Y + caret.Y, 1, Math.Max(1, caret.Height)), Color.Black);
            Flush(dc);
        }
        dc.Restore();
        _paintedBottom = float.PositiveInfinity;
    }

    private void PaintInline(DrawingContext dc, Paragraph paragraph, in BoxStyle root, float x, float y, Rect clip)
    {
        var ids = paragraph.TextIds;
        if (ids.Length > 0)
        {
            // Fonts can overhang their line box. Conservatively disable backdrop folding below this run.
            _paintedBottom = float.PositiveInfinity;
            var origin = new Point(x, y);
            var decorations = root.Decoration;
            foreach (ref readonly var part in paragraph.Fragments.AsSpan())
            {
                ref readonly var span = ref _boxes[part.Node].Style;
                if (span.Invisible) continue;
                var bounds = part.Bounds.Offset(x, y);
                Fill(dc, bounds, span.Background);
                if (span.Image is { } image && !bounds.IsEmpty)
                {
                    Flush(dc);
                    dc.FillRect(bounds, new Paint(image.BrushFor(bounds)));
                }
                decorations |= span.Decoration;
            }
            if (_dom.Selected is { Collapsed: false } range) Highlight(dc, paragraph, x, y, range);
            if (_focus > 0 && Focused == _focus)
                foreach (ref readonly var part in paragraph.Fragments.AsSpan())
                    if (part.Node == _focus) FocusRing(dc, part.Bounds.Offset(x, y));
            if ((decorations & (TextDecorationLine.Underline | TextDecorationLine.Overline)) != 0)
                Decorate(dc, paragraph, root, x, y, TextDecorationLine.Underline | TextDecorationLine.Overline);
            Flush(dc);
            (Color Ink, bool Hidden) RunColor(int index)
            {
                if (paragraph.Generated != null && paragraph.Generated.TryGetValue(index, out var generated)) return generated;
                ref readonly var style = ref _boxes[ids[index]].Style;
                return (style.Foreground, style.Invisible);
            }
            var (ink, hidden) = RunColor(0);
            int same = 1;
            while (same < ids.Length && RunColor(same) == (ink, hidden)) same++;
            if (same == ids.Length)
            {
                if (!hidden) paragraph.Layout.Paint(dc, origin, new Paint(ink));
            }
            else
                for (int i = 0; i < ids.Length; i++)
                {
                    var color = RunColor(i);
                    if (!color.Hidden) paragraph.Layout.Paint(dc, origin, paragraph.Breaks, paragraph.Labels, i, new Paint(color.Ink));
                }
            if ((decorations & TextDecorationLine.LineThrough) != 0)
                Decorate(dc, paragraph, root, x, y, TextDecorationLine.LineThrough);
        }
        foreach (int obj in paragraph.Objects) PaintBox(dc, obj, x, y, clip);
    }

    // Paint the decorating element's fragments, not the leaf's union bounds. The line therefore
    // keeps its own currentColor across nested spans and survives text-decoration:none on a child.
    private void Decorate(DrawingContext dc, Paragraph paragraph, in BoxStyle root, float x, float y, TextDecorationLine phase)
    {
        if ((root.Decoration & phase) != 0)
            for (int i = 0; i < paragraph.Layout.LineCount; i++)
            {
                var line = paragraph.Layout.GetLine(i);
                Draw(root, line.Left, line.Width, line.Baseline);
            }
        foreach (ref readonly var part in paragraph.Fragments.AsSpan())
        {
            ref readonly var span = ref _boxes[part.Node].Style;
            if ((span.Decoration & phase) != 0) Draw(span, part.Bounds.X, part.Bounds.Width, part.Baseline);
        }

        void Draw(in BoxStyle style, float left, float width, float baseline)
        {
            if (style.Invisible) return;
            float size = style.FontSize, thickness = Math.Max(1, size / 16);
            var lines = style.Decoration & phase;
            if ((lines & TextDecorationLine.Underline) != 0)
                Fill(dc, new Rect(left + x, y + baseline + size * .1f, width, thickness), style.Foreground);
            if ((lines & TextDecorationLine.Overline) != 0)
                Fill(dc, new Rect(left + x, y + baseline - size * .8f, width, thickness), style.Foreground);
            if ((lines & TextDecorationLine.LineThrough) != 0)
                Fill(dc, new Rect(left + x, y + baseline - size * .3f, width, thickness), style.Foreground);
        }
    }
}
