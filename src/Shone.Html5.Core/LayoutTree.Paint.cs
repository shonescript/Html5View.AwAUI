using AwAUI;
using AwAUI.Graphics;
using AwAUI.Text;
using AwAUI.Graphics.Text;
using System.Numerics;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    private readonly Rect[] _rectangles = new Rect[1024];
    private int _rectCount;
    private Color _ink, _backdrop;
    private float _paintedBottom;
    private readonly List<int> _fixedPaint = [];
    private void OrderFixed()
    {
        _fixedPaint.Clear();
        foreach (int id in _fixed)
            if (FixedVisible(id)) _fixedPaint.Add(id);
        if (_fixedPaint.Count < 2) return;
        _fixedPaint.Sort((a, b) =>
        {
            int order = Layer(_boxes[a].Style).CompareTo(Layer(_boxes[b].Style));
            if (order != 0) return order;
            int scopeA = _dom.ShadowScope(a), scopeB = _dom.ShadowScope(b);
            return scopeA != scopeB ? scopeA.CompareTo(scopeB) : _dom.Compare(new(a, 0), new(b, 0));
        });
    }
    private int CanvasBackground => _html >= 0 && (!_boxes[_html].Style.Background.IsTransparent || _boxes[_html].Style.Image != null || _boxes[_html].Style.Backdrop!=null) ? _html : _body;

    private bool FixedVisible(int id)
    {
        if (!(_documentRoot == 0 ? _dom.ComposedConnected(id) : InViewportTree(id)) || !_boxes[id].Measured) return false;
        for (int i = id; i > 0; i = _dom.FlatParent(i))
            if (_boxes[i].Style.Display == BoxDisplay.None) return false;
        return true;
    }

    internal Rect Geometry(int id)
    {
        var viewport = ViewFor(id);
        if (viewport != this) return viewport.Geometry(id);
        Ensure(true);
        var bounds = Bounds(id);
        if (bounds != default && Slices(id) is { } slices)
        {
            Rect union = default;
            foreach (var part in slices) union = union.Union(part);
            return VisualBounds(id, union.Offset(bounds.X, bounds.Y));
        }
        // CSSOM View includes the caption boxes, while the table background covers only the grid.
        if (bounds == default) return default;
        if (_boxes[id].Flow is TableFlow table)
            bounds = new Rect(bounds.X, bounds.Y - table.CaptionAbove, bounds.Width, bounds.Height + table.CaptionHeight);
        return VisualBounds(id, bounds);
    }

    // Bounds stays in the same coordinate system as the drawing commands.
    // Translations take the existing fast path. Other transforms are applied
    // around the already translated box and composed before projecting corners.
    private static Matrix3x2 BoxMatrix(in BoxStyle style, Rect rect)
    {
        var m = style.Transform.Resolve(rect);
        m.M31 -= style.TranslateX + style.TranslateXFraction * rect.Width;
        m.M32 -= style.TranslateY + style.TranslateYFraction * rect.Height;
        var origin = style.TransformOrigin;
        var pivot = new Vector2(rect.X + origin.X + rect.Width * origin.Fx, rect.Y + origin.Y + rect.Height * origin.Fy);
        m.Translation += pivot - Vector2.TransformNormal(pivot, m);
        return m;
    }

    private Matrix3x2 LocalMatrix(int id, Rect rect)
    {
        ref readonly var box = ref _boxes[id];
        ref readonly var s = ref box.Style;
        var matrix = BoxMatrix(s, rect);
        if (s.Motion?.Path == null) return matrix;
        bool viewport = box.Owner == _documentRoot || box.Owner == id || s.Fixed;
        var reference = viewport ? Screen : Bounds(box.Owner).Offset(-ScrollLeft(box.Owner), -ScrollOffset(box.Owner));
        return matrix * PathMatrix(s, rect, reference, viewport ? default : _boxes[box.Owner].Style.Radius);
    }

    private static Matrix3x2 PathMatrix(in BoxStyle s, Rect rect, Rect reference, BoxSize radius)
    {
        var origin = rect.Offset(-s.TranslateX - s.TranslateXFraction * rect.Width,
            -s.TranslateY - s.TranslateYFraction * rect.Height);
        return s.Motion!.Path!.Matrix(reference, radius, origin, s.Motion);
    }

    private Matrix3x2 VisualMatrix(int id)
    {
        var m = Matrix3x2.Identity;
        for (int i = 0; i < _boxes.Length && (uint)id < _boxes.Length; i++)
        {
            ref readonly var b = ref _boxes[id];
            if (b.Style.MatrixRequired) m *= LocalMatrix(id, Bounds(id));
            if (id == _documentRoot || b.Style.Fixed || id == b.Owner) return m;
            id = b.Owner;
        }
        return m;
    }

    private Rect VisualBounds(int id, Rect rect)
    {
        var m = VisualMatrix(id);
        return m.IsIdentity ? rect : rect.TransformBounds(m);
    }

    private static bool InversePoint(in Matrix3x2 matrix, ref Point p)
    {
        if (matrix.IsIdentity) return true;
        if (!Matrix3x2.Invert(matrix, out var inverse)) return false;
        var value = Vector2.Transform(new Vector2(p.X, p.Y), inverse);
        p = new Point(value.X, value.Y);
        return float.IsFinite(value.X) && float.IsFinite(value.Y);
    }

    private Rect[]? Slices(int id)
    {
        ref var box = ref _boxes[id];
        return !box.Inline && !box.Style.Fixed && id != _documentRoot && _boxes[box.Owner].Flow is FragmentFlow f ? f.Slices(box.Slot) : null;
    }

    private Rect Bounds(int id)
    {
        if (!InViewportTree(id) || id >= _boxes.Length || _boxes[id].Style.Display == BoxDisplay.None) return default;
        Rect result = _boxes[id].Local;
        while (true)
        {
            ref var box = ref _boxes[id];
            result = result.Offset(box.Style.TranslateX + box.Style.TranslateXFraction * box.Local.Width,
                box.Style.TranslateY + box.Style.TranslateYFraction * box.Local.Height);
            if (box.Style.Fixed) return FixedVisible(id) ? result : default;
            if (id == _documentRoot) return result.Offset(-ScrollX, -ScrollY);
            if (id == box.Owner || (uint)box.Owner >= _boxes.Length) return default;
            id = box.Owner;
            ref var parent = ref _boxes[id];
            if (parent.Style.Display == BoxDisplay.None || parent.Flow is not { } flow || box.Slot >= flow.Rows.Count) return default;
            float top = flow.Top(box.Slot);
            if (flow is IndexedFlow && Position(box.Style) == BoxPosition.Sticky)
            {
                var containing = Bounds(id);
                float origin = containing.Y + parent.Style.PaddingTop + flow.ContentOffset - ScrollOffset(id);
                float x = containing.X + parent.Style.PaddingLeft - ScrollLeft(id);
                var shift = StickyShift(flow.Rows[box.Slot].Node, flow, x, origin);
                return result.Offset(x + flow.Left(box.Slot) + shift.X, origin + top + shift.Y);
            }
            result = result.Offset(parent.Local.X + parent.Style.PaddingLeft + flow.Left(box.Slot) - ScrollLeft(id),
                parent.Local.Y + parent.Style.PaddingTop + flow.ContentOffset + top - ScrollOffset(id));
        }
    }

    internal List<Rect> ClientRects(int id)
    {
        var viewport = ViewFor(id);
        if (viewport != this) return viewport.ClientRects(id);
        var bounds = Geometry(id);
        List<Rect> result = [];
        if (bounds == default) return result;
        ref readonly var box = ref _boxes[id];
        if (Slices(id) is { } slices)
        {
            var origin = Bounds(id);
            foreach (var part in slices) result.Add(VisualBounds(id, part.Offset(origin.X, origin.Y)));
        }
        else if (box.Inline && _boxes[box.Owner].Flow is { } flow && box.Slot < flow.Rows.Count &&
            flow.Rows[box.Slot].Inline is { } text)
        {
            var origin = Bounds(id);
            foreach (var part in text.Fragments)
                if (part.Node == id) result.Add(VisualBounds(id, part.Bounds.Offset(origin.X - box.Local.X, origin.Y - box.Local.Y)));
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
        int top = HitBox(_documentRoot, point, hits);
        foreach (int id in _fixedPaint)
            if (FixedVisible(id) && HitBox(id, point, hits) is >= 0 and var hit) top = hit;
        // A spanning table cell can cover a later row's background.
        if (top > 0 && (hits.Count == 0 || hits[^1] != top)) hits.Add(top);
        hits.Reverse();
        if (ActiveModal > 0)
        {
            hits.RemoveAll(id => !_dom.FlatContains(ActiveModal, id));
            if (hits.Count == 0) hits.Add(ActiveModal);
        }
        else if (_html > 0) hits.Add(_html);
        return hits;
    }

    private bool AcceptsPointer(int id) => !_boxes[id].Style.Invisible && !_boxes[id].Style.IgnorePointer;

    internal int HitTest(Point point)
    {
        Ensure(true);
        if (!Screen.Contains(point)) return -1;
        int top = -1;
        foreach (int fixedId in _fixedPaint)
        {
            if (!FixedVisible(fixedId)) continue;
            int hit = HitBox(fixedId, point);
            if (hit >= 0) top = hit;
        }
        if (top < 0) top = HitBox(_documentRoot, point);
        if (ActiveModal > 0 && !_dom.FlatContains(ActiveModal, top)) return ElementsAt(point)[0];
        return top;
    }

    private int HitBox(int id, Point p, List<int>? hits = null)
    {
        ref var box = ref _boxes[id];
        var rect = Bounds(id);
        if (box.Style.MatrixRequired && !InversePoint(LocalMatrix(id, rect), ref p)) return -1;
        if (box.Style.ClipPath is { } shape && !shape.Contains(rect, p)) return -1;
        if (Slices(id) is { } slices)
        {
            if (!AcceptsPointer(id)) return -1;
            foreach (var part in slices)
                if (part.Offset(rect.X, rect.Y).Contains(p)) { hits?.Add(id); return id; }
            return -1;
        }
        bool inside = rect.Contains(p) && (box.Style.Radius.Unit == SizeUnit.Auto ||
            CssClip.Contains(CssMotion.RoundBox(rect, box.Style.Radius), p));
        if (box.Style.Display == BoxDisplay.None || (!inside && box.Style.Clip)) return -1;
        if (box.Style.Display is BoxDisplay.Column or BoxDisplay.ColumnGroup) return -1;
        int result = inside && AcceptsPointer(id) ? (_dom.Tag(id) == "#text" ? _dom.FlatParent(id) : id) : -1;
        bool hitAfter = _generatedBoxes.Count != 0 && ContainsPseudo(id, false, rect, p);
        if (hitAfter || _generatedBoxes.Count != 0 && ContainsPseudo(id, true, rect, p)) result = id;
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
        if (hitAfter && result != id) { hits?.Add(id); return id; }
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
            if(background>=0 && _boxes[background].Style.Backdrop!=null)PaintBackdrop(dc,background,Screen,clip);
            PaintBox(dc, _documentRoot, -ScrollX, -ScrollY, clip);
            foreach (int id in _fixedPaint)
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
        if (_dom.Selected is { Collapsed: false } || !_backdrop.IsOpaque || rect.Y < _paintedBottom || !style.Background.IsOpaque || style.Clip ||
            style.ClipPath != null || style.Radius.Unit != SizeUnit.Auto || style.Flow?.Edges != null ||
            _generatedBoxes.Count != 0 && (_generatedBoxes.ContainsKey((id,true)) || _generatedBoxes.ContainsKey((id,false))) ||
            id == CanvasBackground || style.Image != null || style.Backdrop!=null || style.Fixed || b.Inline || b.Flow is IndexedFlow || style.Decoration != 0 || rect.IsEmpty) return false;
        int leaf = _dom.FlatFirst(id);
        if (leaf < 0 || _dom.FlatNext(leaf) >= 0 || _dom.Tag(leaf) != "#text" ||
            b.Flow is not { Rows.Count: 1 } flow || flow.Rows[0].Inline is not { } paragraph ||
            style.TextShadow.Enabled || style.OutlineWidth > 0 || !style.Foreground.IsOpaque || style.Shadow.Enabled || !System.Text.Ascii.IsValid(_dom.TextContent(leaf))) return false;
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
        if (s.MatrixRequired)
        {
            var matrix = LocalMatrix(id, rect);
            if (!Matrix3x2.Invert(matrix, out var inverse)) return;
            var localClip = clip.TransformBounds(inverse);
            if (!localClip.IsFinite) return;
            Flush(dc);
            _paintedBottom = float.PositiveInfinity;
            dc.Save();
            try
            {
                dc.Transform(matrix);
                PaintBoxContents(dc, id, rect, localClip);
                Flush(dc);
            }
            finally { dc.Restore(); }
            return;
        }
        PaintBoxContents(dc, id, rect, clip);
    }

    private void PaintBoxContents(DrawingContext dc, int id, Rect rect, Rect clip)
    {
        if (_boxes[id].Style.ClipPath is not { } path)
        {
            PaintBoxLayer(dc, id, rect, clip);
            return;
        }
        var shape = path.Resolve(rect);
        if (!shape.Rect.IsFinite || shape.Rect.IsEmpty || !shape.Rect.Intersects(clip)) return;
        Flush(dc);
        dc.Save();
        try
        {
            if (shape.IsRect) dc.ClipRect(shape.Rect);
            else dc.ClipRoundRect(shape);
            PaintBoxLayer(dc, id, rect, clip.Intersect(shape.Rect));
            Flush(dc);
        }
        finally { dc.Restore(); }
    }

    private void PaintBoxLayer(DrawingContext dc, int id, Rect rect, Rect clip)
    {
        ref var box = ref _boxes[id];
        ref readonly var s = ref box.Style;
        var paintBounds = s.Shadow.Enabled
            ? rect.Union(new Rect(rect.X + s.Shadow.X, rect.Y + s.Shadow.Y, rect.Width, rect.Height)) : rect;
        if (s.OutlineWidth > 0) paintBounds = paintBounds.Inflate(s.OutlineWidth);
        if (s.TextShadow.Enabled) paintBounds = paintBounds.Union(rect.Offset(s.TextShadow.X, s.TextShadow.Y));
        if (s.Filter != null) paintBounds = s.Filter.Inflate(paintBounds);
        if (!paintBounds.Intersects(clip) && (s.Clip || box.Flow == null && (_generatedBoxes.Count == 0 ||
            !_generatedBoxes.ContainsKey((id, true)) && !_generatedBoxes.ContainsKey((id, false))))) return;
        if (s.Filter != null)
        {
            // Reverse the outsets when finding source pixels. A shadow cast
            // to the right requires input from beyond the left clip edge.
            var expanded = s.Filter.Inflate(clip);
            clip = new Rect(clip.X - (expanded.Right - clip.Right), clip.Y - (expanded.Bottom - clip.Bottom),
                expanded.Width, expanded.Height);
        }
        if (s.Invisible && box.Flow == null && _generatedBoxes.Count == 0) return;
        if (!s.Invisible && s.Display == BoxDisplay.Cell && _boxes[box.Owner].Flow is { Horizontal: true }) CellBackdrop(dc, box, rect);
        if (s.Opacity <= 0) return;
        bool mask = s.Mask != null && !rect.IsEmpty;
        if (mask && !rect.Intersects(clip)) return;
        bool layer = s.Opacity < 1 || mask || s.Filter != null;
        if (layer)
        {
            if (!s.Invisible && !mask && s.Filter == null && PaintFlatOpacity(dc, id, rect)) return;
            _paintedBottom = float.PositiveInfinity;
            Flush(dc);
            dc.PushLayer(new LayerOptions(s.Opacity, BlendMode.SrcOver, mask ? rect.Intersect(clip) : clip, mask ? null : s.Filter));
            if (mask && s.Filter != null) dc.PushLayer(new LayerOptions(1, BlendMode.SrcOver, clip, s.Filter));
        }
        if (!s.Invisible)
        {
            if (s.Shadow.Enabled && s.Display is not (BoxDisplay.Row or BoxDisplay.RowGroup or BoxDisplay.HeaderGroup or BoxDisplay.FooterGroup))
                Fill(dc, new Rect(rect.X + s.Shadow.X, rect.Y + s.Shadow.Y, rect.Width, rect.Height), s.Shadow.Color);
            if (id != CanvasBackground && !s.Background.IsTransparent && s.Display is not (BoxDisplay.Row or BoxDisplay.RowGroup or BoxDisplay.HeaderGroup or BoxDisplay.FooterGroup))
            {
                _paintedBottom = Math.Max(_paintedBottom, rect.Bottom);
                if (s.Radius.Unit == SizeUnit.Auto) Fill(dc, rect, s.Background);
                else { Flush(dc); dc.FillRoundRect(CssMotion.RoundBox(rect, s.Radius), s.Background); }
            }
            if (id != CanvasBackground && s.Image is { } image && !rect.IsEmpty)
            {
                Flush(dc);
                if (s.Radius.Unit == SizeUnit.Auto) dc.FillRect(rect, new Paint(image.BrushFor(rect)));
                else dc.FillRoundRect(CssMotion.RoundBox(rect, s.Radius), new Paint(image.BrushFor(rect)));
                _paintedBottom = Math.Max(_paintedBottom, rect.Bottom);
            }
            if (s.Backdrop!=null && id!=CanvasBackground)PaintBackdrop(dc,id,rect,clip);
            if (s.Flow?.Edges is { } edges && !CollapsedPart(id)) PaintStyledBorder(dc, rect, s, edges);
            if (s.OutlineWidth > 0)
            {
                float w = s.OutlineWidth;
                Rect outer = rect.Inflate(w);
                Fill(dc, new Rect(outer.Left, outer.Top, outer.Width, w), s.OutlineColor);
                Fill(dc, new Rect(outer.Left, rect.Bottom, outer.Width, w), s.OutlineColor);
                Fill(dc, new Rect(outer.Left, rect.Top, w, rect.Height), s.OutlineColor);
                Fill(dc, new Rect(rect.Right, rect.Top, w, rect.Height), s.OutlineColor);
            }
            if (s.Marker != MarkerType.None && _dom.Tag(id) == "li") PaintMarker(dc, id, rect, s);
        }
        if (s.Clip)
        {
            Flush(dc);
            var port = s.Flow?.Edges is { } border ? new Rect(rect.Left + border.Left, rect.Top + border.Top,
                Math.Max(0, rect.Width - border.Left - border.Right), Math.Max(0, rect.Height - border.Top - border.Bottom)) : rect;
            clip = clip.Intersect(port);
            dc.Save();
            if (s.Radius.Unit == SizeUnit.Auto) dc.ClipRect(port);
            else dc.ClipRoundRect(CssMotion.RoundBox(port, s.Radius));
        }
        PaintPseudoBox(dc, id, true, rect, clip);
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
                else
                {
                    var shift = StickyShift(row.Node, flow, x, y);
                    PaintBox(dc, row.Node, left + shift.X, top + shift.Y, clip);
                }
            }
            if (flow is TableFlow { Borders.Count: > 0 } table) PaintCollapsedBorders(dc, table.Borders, x, y, clip);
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
        PaintPseudoBox(dc, id, false, rect, clip);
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
                if(span.Backdrop!=null)PaintBackdrop(dc,part.Node,bounds,bounds);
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
            for (int i = 0; i < ids.Length; i++)
            {
                var shadow = _boxes[ids[i]].Style.TextShadow;
                if (!shadow.Enabled || RunColor(i).Hidden) continue;
                paragraph.Layout.Paint(dc, new Point(x + shadow.X, y + shadow.Y), paragraph.Breaks,
                    paragraph.Labels, i, new Paint(shadow.Color));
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
                Fill(dc, new Rect(left + x, y + baseline + size * .1f, width, thickness), style.DecorationColor);
            if ((lines & TextDecorationLine.Overline) != 0)
                Fill(dc, new Rect(left + x, y + baseline - size * .8f, width, thickness), style.DecorationColor);
            if ((lines & TextDecorationLine.LineThrough) != 0)
                Fill(dc, new Rect(left + x, y + baseline - size * .3f, width, thickness), style.DecorationColor);
        }
    }
}
