using AwAUI;
using AwAUI.Graphics;
using AwAUI.Text;
using AwAUI.Graphics.Text;
using System.Numerics;

namespace Shone.Html5;

public sealed partial class LayoutTree
{
    private readonly Rect[] _rectangles = new Rect[1024];
    private int _rectCount;
    private Color _ink, _backdrop;
    private float _paintedBottom;
    private int _backdropCommands;
    private double _backdropPixels, _deviceScale;
    private readonly List<int> _fixedPaint = [];
    private readonly List<int> _mixedLayers = [];
    private readonly HashSet<int> _positiveAbsolute = [];
    private readonly List<int> _documentLayers = [];
    private readonly HashSet<int> _layeredAbsolute = [];
    private readonly Dictionary<int, int> _stackingRoots = [];
    private List<int> ViewportLayers => _mixedLayers.Count == 0 ? _fixedPaint : _mixedLayers;

    private int CompareLayers(int a, int b)
    {
        int modal = _modals.IndexOf(a).CompareTo(_modals.IndexOf(b));
        if (modal != 0) return modal;
        int topLayer = _dom.PopoverOrder(a).CompareTo(_dom.PopoverOrder(b));
        if (topLayer != 0) return topLayer;
        int rootA = _stackingRoots.GetValueOrDefault(a, a), rootB = _stackingRoots.GetValueOrDefault(b, b);
        // The positioned ancestor paints its background before a fixed descendant
        // and competes with outside layers at its own stacking level.
        if (rootA == rootB)
        {
            if (a == rootA || b == rootB) return a == b ? 0 : a == rootA ? -1 : 1;
        }
        else { a = rootA; b = rootB; }
        int order = Layer(_boxes[a].Style).CompareTo(Layer(_boxes[b].Style));
        if (order != 0) return order;
        int scopeA = _dom.ShadowScope(a), scopeB = _dom.ShadowScope(b);
        return scopeA != scopeB ? scopeA.CompareTo(scopeB) : _dom.Compare(new(a, 0), new(b, 0));
    }

    private void OrderFixed()
    {
        _fixedPaint.Clear();
        _mixedLayers.Clear();
        _documentLayers.Clear();
        _layeredAbsolute.Clear();
        _stackingRoots.Clear();
        foreach (int id in _fixed)
        {
            if (!FixedVisible(id)) continue;
            _fixedPaint.Add(id);
            for (int p = _dom.FlatParent(id); p > 0 && p != _documentRoot; p = _dom.FlatParent(p))
            {
                ref readonly var s = ref _boxes[p].Style;
                if (s.Fixed || Position(s) != BoxPosition.Static && s.Grid?.ZIndex != null)
                    _stackingRoots[id] = p;
            }
        }
        if (_fixedPaint.Count > 1) _fixedPaint.Sort(CompareLayers);
        // Fixed and absolute descendants of the initial containing block
        // share stacking levels. A fixed background can precede document
        // content at the same level. Keep the normal fast path otherwise.
        if (_fixedPaint.Count != 0 && _boxes[_documentRoot].Flow is FragmentFlow flow)
        {
            foreach (var row in flow.Rows)
            {
                if (row.Inline != null || Position(_boxes[row.Node].Style) != BoxPosition.Absolute) continue;
                if (CompareLayers(row.Node, _fixedPaint[0]) > 0 && _layeredAbsolute.Add(row.Node))
                    _mixedLayers.Add(row.Node);
            }
        }
        // A containing block with z-index:auto does not isolate an absolute
        // descendant. For example, a dropdown in an inline-block must be
        // above following document content. Keep it in the scrollable bands
        // unless it actually interleaves with a fixed layer.
        foreach (int id in _positiveAbsolute)
        {
            if (!InViewportTree(id)) { _positiveAbsolute.Remove(id); continue; }
            if (!_boxes[id].Measured || _layeredAbsolute.Contains(id) || !SharesRootStack(id)) continue;
            _layeredAbsolute.Add(id);
            if (_fixedPaint.Count > 0 && CompareLayers(id, _fixedPaint[0]) > 0) _mixedLayers.Add(id);
            else _documentLayers.Add(id);
        }
        if (_documentLayers.Count > 1) _documentLayers.Sort(CompareLayers);
        if (_mixedLayers.Count == 0) return;
        _mixedLayers.AddRange(_fixedPaint);
        _mixedLayers.Sort(CompareLayers);
    }

    private bool SharesRootStack(int id)
    {
        for (int p = _dom.FlatParent(id); p > 0 && p != _documentRoot; p = _dom.FlatParent(p))
        {
            ref readonly var s = ref _boxes[p].Style;
            if (s.Display == BoxDisplay.None || s.Grid?.ZIndex != null || s.Clip || s.Opacity < 1 ||
                Position(s) is BoxPosition.Fixed or BoxPosition.Sticky || FixedContainer(s) ||
                s.ClipPath != null || s.Mask != null || s.MaskStack != null ||
                s.Visual?.Isolated == true || s.Visual?.Mix is not (null or BlendMode.SrcOver)) return false;
        }
        return true;
    }

    private bool InViewportLayers(int child) => _layeredAbsolute.Count != 0 && _layeredAbsolute.Contains(child);
    private int CanvasBackground => _html >= 0 && (!_boxes[_html].Style.Background.IsTransparent || _boxes[_html].Style.Image != null || _boxes[_html].Style.ImageStack != null || _boxes[_html].Style.Backdrop!=null) ? _html : _body;

    private bool FixedVisible(int id)
    {
        if ((uint)id >= _boxes.Length || !InViewportTree(id) || !_boxes[id].Measured) return false;
        for (int i = id; i > 0 && i != _documentRoot; i = _dom.FlatParent(i))
            if (_boxes[i].Style.Display == BoxDisplay.None) return false;
        return true;
    }

    public Rect Geometry(int id)
    {
        var viewport = ViewFor(id);
        if (viewport != this) return viewport.Geometry(id);
        Ensure(true);
        RealizeAncestors(id);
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
    private static Matrix3x2 BoxMatrix(in BoxStyle style, Rect rect, Matrix3x2? projection = null)
    {
        var m = style.Transform.Resolve(rect);
        if (projection.HasValue)
        {
            m = projection.Value;
            m.Translation += style.Transform.Width * rect.Width + style.Transform.Height * rect.Height;
        }
        m.M31 -= style.TranslateX + style.TranslateXFraction * rect.Width;
        m.M32 -= style.TranslateY + style.TranslateYFraction * rect.Height;
        var origin = style.TransformOrigin;
        var pivot = new Vector2(rect.X + origin.X + rect.Width * origin.Fx, rect.Y + origin.Y + rect.Height * origin.Fy);
        m.Translation += pivot - Vector2.TransformNormal(pivot, m);
        // CSS zoom scales the local coordinate space from the block start.
        // Only the author's transform is relative to transform-origin.
        if (style.CssZoom is > 0 and not 1)
            m.Translation += (style.CssZoom - 1) * (pivot - new Vector2(rect.X, rect.Y));
        return m;
    }

    private Matrix3x2 LocalMatrix(int id, Rect rect)
    {
        ref readonly var box = ref _boxes[id];
        ref readonly var s = ref box.Style;
        Matrix3x2? projection = null;
        if (s.Transform.Spatial is { } spatial)
        {
            var plane = spatial.Matrix;
            Matrix3x2 compensation = Matrix3x2.Identity;
            if ((uint)box.Owner < _boxes.Length && box.Owner != id && !s.Fixed)
            {
                ref readonly var parent = ref _boxes[box.Owner].Style;
                bool preserve = parent.Options?.Get("transform-style") is "preserve-3d" && parent.Transform.Spatial != null;
                var perspective = parent.Options?.Perspective;
                if (preserve || perspective.HasValue)
                {
                    var bounds = Bounds(box.Owner);
                    var center = new Vector3(rect.X + rect.Width * s.TransformOrigin.Fx + s.TransformOrigin.X - s.TranslateX -
                        s.TranslateXFraction * rect.Width - bounds.X - bounds.Width / 2,
                        rect.Y + rect.Height * s.TransformOrigin.Fy + s.TransformOrigin.Y - s.TranslateY -
                        s.TranslateYFraction * rect.Height - bounds.Y - bounds.Height / 2, 0);
                    var to = Matrix4x4.CreateTranslation(center);
                    var from = Matrix4x4.CreateTranslation(-center);
                    plane *= to;
                    if (perspective.HasValue) plane *= CssTransform.Perspective(perspective.Value);
                    if (preserve)
                    {
                        // The enclosing drawing context already applies the parent's
                        // projected affine transform. Replace it with joint projection.
                        plane *= parent.Transform.Full;
                        if (!TryInverse(CssTransform.Project(to * parent.Transform.Full * from), out compensation)) return default;
                    }
                    plane *= from;
                }
            }
            if (s.Options?.Get("backface-visibility") is "hidden" &&
                (!Matrix4x4.Invert(plane, out var inverse) || inverse.M33 < 0)) return default;
            projection = CssTransform.Project(plane) * compensation;
        }
        var matrix = BoxMatrix(s, rect, projection);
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
        var visual = m.IsIdentity ? rect : rect.TransformBounds(m);
        return visual.IsFinite ? visual : default;
    }

    // A transform scales the finished frame at paint time. Its child viewport
    // is the CSS content box before that transform, excluding border and padding.
    public Rect FrameContentBounds(int id)
    {
        Ensure(true);
        RealizeAncestors(id);
        var rect = Bounds(id);
        if (rect.IsEmpty) return default;
        ref readonly var s = ref _boxes[id].Style;
        return new Rect(rect.X + s.PaddingLeft, rect.Y + s.PaddingTop,
            Math.Max(0, rect.Width - s.PaddingLeft - s.PaddingRight),
            Math.Max(0, rect.Height - s.PaddingTop - s.PaddingBottom));
    }

    public bool TryFramePoint(int id, Point point, out Point local)
    {
        var content = FrameContentBounds(id);
        local = default;
        if (content.IsEmpty || !InversePoint(VisualMatrix(id), ref point) || !content.Contains(point)) return false;
        local = new Point(point.X - content.X, point.Y - content.Y);
        return true;
    }

    private static bool InversePoint(in Matrix3x2 matrix, ref Point p)
    {
        if (matrix.IsIdentity) return true;
        if (!TryInverse(matrix, out var inverse)) return false;
        var value = Vector2.Transform(new Vector2(p.X, p.Y), inverse);
        p = new Point(value.X, value.Y);
        return float.IsFinite(value.X) && float.IsFinite(value.Y);
    }

    private static bool TryInverse(in Matrix3x2 matrix, out Matrix3x2 inverse)
    {
        inverse = default;
        // Invert can succeed with non-finite components after overflow.
        return float.IsFinite(matrix.GetDeterminant()) && Matrix3x2.Invert(matrix, out inverse) &&
            float.IsFinite(inverse.M11) && float.IsFinite(inverse.M12) && float.IsFinite(inverse.M21) &&
            float.IsFinite(inverse.M22) && float.IsFinite(inverse.M31) && float.IsFinite(inverse.M32);
    }

    private Rect[]? Slices(int id)
    {
        ref var box = ref _boxes[id];
        return !box.Inline && !box.Style.Fixed && id != _documentRoot && (uint)box.Owner < _boxes.Length &&
            _boxes[box.Owner].Flow is FragmentFlow f ? f.Slices(box.Slot) : null;
    }

    private Rect Bounds(int id)
    {
        if ((uint)id >= _boxes.Length || !InViewportTree(id) || _boxes[id].Style.Display == BoxDisplay.None) return default;
        int start = id;
        Rect result = _boxes[id].Local;
        for (int remaining = _boxes.Length; remaining > 0; remaining--)
        {
            ref var box = ref _boxes[id];
            result = result.Offset(box.Style.TranslateX + box.Style.TranslateXFraction * box.Local.Width,
                box.Style.TranslateY + box.Style.TranslateYFraction * box.Local.Height);
            if (box.Style.Fixed) return FixedVisible(id) ? result : default;
            if (id == _documentRoot) return result.Offset(-ScrollX, -ScrollY);
            if (id == box.Owner || (uint)box.Owner >= _boxes.Length) return default;
            id = box.Owner;
            ref var parent = ref _boxes[id];
            if (parent.Style.Display == BoxDisplay.None || parent.Flow is not { } flow || (uint)box.Slot >= flow.Rows.Count) return default;
            float top = flow.Top(box.Slot);
            if (flow is IndexedFlow && Position(box.Style) == BoxPosition.Sticky)
                return StickyBounds(start);
            result = result.Offset(parent.Local.X + parent.Style.PaddingLeft + flow.Left(box.Slot) - ScrollLeft(id),
                parent.Local.Y + parent.Style.PaddingTop + flow.ContentOffset + top - ScrollOffset(id));
        }
        return default;
    }

    private static Rect PaddingPort(Rect rect, in BoxStyle style) => style.Flow?.Edges is { } e
        ? new(rect.Left + e.Left, rect.Top + e.Top, Math.Max(0, rect.Width - e.Left - e.Right),
            Math.Max(0, rect.Height - e.Top - e.Bottom)) : rect;

    // Computing the containing box and then calling Bounds again for its
    // scroll port doubles the work at each nested sticky scroll container.
    // Replay this path once from the root, carrying the nearest port forward.
    private List<int>? _stickyPath;
    private Rect StickyBounds(int id)
    {
        var path = _stickyPath ??= [];
        path.Clear();
        while (id != _documentRoot && !_boxes[id].Style.Fixed)
        {
            int owner = _boxes[id].Owner;
            if ((uint)owner >= _boxes.Length || id == owner || path.Count >= _boxes.Length) return default;
            path.Add(id);
            id = owner;
        }
        ref readonly var root = ref _boxes[id];
        if (root.Style.Fixed && !FixedVisible(id)) return default;
        var rect = root.Local.Offset(root.Style.TranslateX + root.Style.TranslateXFraction * root.Local.Width - (root.Style.Fixed ? 0 : ScrollX),
            root.Style.TranslateY + root.Style.TranslateYFraction * root.Local.Height - (root.Style.Fixed ? 0 : ScrollY));
        var port = Screen;
        for (int i = path.Count - 1; i >= 0; i--)
        {
            ref readonly var parent = ref _boxes[id];
            int child = path[i];
            ref readonly var b = ref _boxes[child];
            if (parent.Style.Display == BoxDisplay.None || parent.Flow is not { } flow || (uint)b.Slot >= flow.Rows.Count) return default;
            if (id != _html && id != _documentRoot && parent.Style.Overflow >= OverflowMode.Hidden)
                port = PaddingPort(rect, parent.Style);
            float x = rect.X + parent.Style.PaddingLeft - ScrollLeft(id);
            float y = rect.Y + parent.Style.PaddingTop + flow.ContentOffset - ScrollOffset(id);
            var shift = StickyShift(child, flow, x, y, port);
            rect = b.Local.Offset(x + flow.Left(b.Slot) + shift.X + b.Style.TranslateX + b.Style.TranslateXFraction * b.Local.Width,
                y + flow.Top(b.Slot) + shift.Y + b.Style.TranslateY + b.Style.TranslateYFraction * b.Local.Height);
            id = child;
        }
        return rect;
    }

    public List<Rect> ClientRects(int id)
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

    public List<int> ElementsAt(Point point)
    {
        Ensure(true);
        List<int> hits = [];
        if (!Screen.Contains(point)) return hits;
        // Traverse in paint order, including underlying boxes and fixed overlays.
        int top = HitBox(_documentRoot, point, hits);
        foreach (int id in _documentLayers)
            if (HitBox(id, point, hits) is >= 0 and var hit) top = hit;
        foreach (int id in ViewportLayers)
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
        if (hits.Count > 1)
        {
            HashSet<int> seen = [];
            hits.RemoveAll(element => !seen.Add(element));
        }
        return hits;
    }

    private bool AcceptsPointer(int id) => !_boxes[id].Style.Inert && !_boxes[id].Style.Invisible && !_boxes[id].Style.IgnorePointer;

    public int HitTest(Point point, bool wheelScrollOnly = false)
    {
        Ensure(true);
        if (!Screen.Contains(point)) return -1;
        if (wheelScrollOnly && !_hasNestedWheelPort && ActiveModal < 0) return _documentRoot;
        int top = -1;
        foreach (int fixedId in ViewportLayers)
        {
            if (!FixedVisible(fixedId)) continue;
            int hit = HitBox(fixedId, point);
            if (hit >= 0) top = hit;
        }
        for (int i = _documentLayers.Count - 1; i >= 0 && top < 0; i--)
            top = HitBox(_documentLayers[i], point);
        if (top < 0) top = HitBox(_documentRoot, point);
        if (ActiveModal > 0 && !_dom.FlatContains(ActiveModal, top)) return ElementsAt(point)[0];
        return top;
    }

    private int HitBox(int id, Point p, List<int>? hits = null)
    {
        ref var box = ref _boxes[id];
        if (box.Style.Inert) return -1;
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
        if (result == id && box.Style.Resize != CssResize.None && hits == null &&
            ResizeGrip(id, rect, box.Style) is { IsEmpty: false } grip && grip.Contains(p)) return id;
        if (box.Style.Clip)
        {
            var port = PaddingPort(rect, box.Style);
            if (result == id && hits == null && box.Style.OverflowY >= OverflowMode.Auto &&
                p.X >= port.Right - 16 && VerticalBar(id, port).Bounds is { IsEmpty: false } bar && bar.Contains(p))
                return id;
            if (!(box.Style.Radius.Unit == SizeUnit.Auto ? port.Contains(p) :
                CssClip.Contains(CssMotion.RoundBox(port, box.Style.Radius), p)))
            {
                if (result > 0) hits?.Add(result);
                return result;
            }
        }
        var (firstPseudo, lastPseudo) = PseudoLayers(id);
        bool hitLast = lastPseudo.Box != null && ContainsPseudo(id, lastPseudo.Box, rect, p);
        bool hitFirst = !hitLast && firstPseudo.Box != null && ContainsPseudo(id, firstPseudo.Box, rect, p);
        if (hitLast || hitFirst) result = id;
        if (result > 0) hits?.Add(result);
        if (box.Flow is not { } flow) return result;
        float local = p.Y - rect.Y - box.Style.PaddingTop - flow.ContentOffset + ScrollOffset(id);
        foreach (var (i, top) in flow.Visible(local, local))
        {
            var row = flow.Rows[i];
            if (row.Inline is { } text)
            {
                if (local >= top && local < top + row.Height)
                {
                    if (flow is FragmentFlow && text.Columns == null && text.Generated == null && text.TextIds.Length == 1 && text.Fragments.Length == 0)
                    {
                        // A text node can own several line bands or columns; test this
                        // fragment, not the box of the final shaped segment.
                        float x = p.X - rect.X - box.Style.PaddingLeft - flow.Left(i) + ScrollLeft(id);
                        for (int line = 0; line < text.Layout.LineCount; line++)
                        {
                            var part = text.Layout.GetLine(line);
                            if (local - top + text.TrimTop < part.Top || local - top + text.TrimTop >= part.Top + part.Height) continue;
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
                        var point = new Point(p.X - rect.X - box.Style.PaddingLeft - flow.Left(i) + ScrollLeft(id), local - top + text.TrimTop);
                        foreach (ref readonly var part in text.Fragments.AsSpan())
                            if (AcceptsPointer(part.Node) && part.Bounds.Contains(point))
                            {
                                result = part.Node;
                                hits?.Add(result);
                            }
                    }
                    else foreach (int leaf in text.TextIds)
                        if (leaf != id && AcceptsPointer(leaf) && Bounds(leaf).Contains(p))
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
                if (InViewportLayers(row.Node)) continue;
                int h = HitBox(row.Node, p, hits);
                // A cell extending from an earlier row is above this row's background.
                if (h >= 0 && !(h == row.Node && _boxes[h].Style.Display == BoxDisplay.Row && result != id && result >= 0)) result = h;
            }
        }
        if (result != id && (hitLast && lastPseudo.Order > 0 || hitFirst && firstPseudo.Order > 0))
        {
            hits?.Add(id);
            return id;
        }
        return result;
    }

    public void Paint(DrawingContext dc, Rect clip)
    {
        if (_viewTransition != null && PaintTransition(dc, clip)) return;
        PaintScene(dc, clip);
    }

    private void PaintScene(DrawingContext dc, Rect clip, bool documentOnly = false, bool overlayOnly = false)
    {
        // All mutation, geometry barriers and Canvas commits precede this callback.
        _paints++;
        _paintContent = false;
        SvgVisible = SvgMissing = SvgPainted = 0;
        _rectCount = 0;
        _backdropCommands = 0;
        _backdropPixels = 0;
        _deviceScale = Dpr / Math.Max(.001, Math.Sqrt(Math.Abs(dc.CurrentTransform.GetDeterminant())));
        dc.Save();
        try
        {
            dc.ClipRect(clip, false);
            if (!overlayOnly) PaintDocument(dc, clip, documentOnly);
            if (!documentOnly)
            {
                _paintedBottom = float.PositiveInfinity;
                foreach (int id in ViewportLayers)
                    if (FixedVisible(id))
                    {
                        if (!_boxes[id].Style.Fixed)
                        {
                            PaintAbsoluteLayer(dc, id, clip);
                            continue;
                        }
                        PaintTopLayerBackdrop(dc, id, clip);
                        PaintBox(dc, id, 0, 0, clip);
                    }
                if (_choiceMenu != null && _viewCapture == null) PaintChoiceMenu(dc, clip);
            }
            Flush(dc);
        }
        finally { dc.Restore(); }
        if (!clip.IsEmpty && _viewCapture == null && (!documentOnly || clip.Intersects(Screen))) ObservePaint?.Invoke(_paintContent);
    }

    private void PaintDocument(DrawingContext dc, Rect clip, bool band)
    {
        // The root background (or body when the root is transparent) covers the entire viewport.
        int background = CanvasBackground;
        if (background >= 0 && _boxes[background].Style.Visual?.ClipText == true) background = -1;
        _backdrop = background >= 0 && _boxes[background].Style.Display != BoxDisplay.None
            ? _boxes[background].Style.Background : Color.Transparent;
        // Keep the viewport behind a transparent document in the same scheme as
        // its initial text. The canvas color is not an inherited CSS background.
        if (_backdrop.IsTransparent && _preferences.Colors is { } colors)
        {
            string? scheme = _html >= 0 ? _boxes[_html].Style.Options?.Get("color-scheme") : null;
            _backdrop = scheme switch
            {
                "light" or "only light" => _css.ColorsFor(false).Canvas,
                "dark" or "only dark" => _css.ColorsFor(true).Canvas,
                _ => colors.Canvas
            };
        }
        Fill(dc, band ? clip : Screen, _backdrop);
        _paintedBottom = float.NegativeInfinity;
        if (background >= 0 && _boxes[background].Style.Display != BoxDisplay.None && !Screen.IsEmpty)
        {
            var canvasStyle = _boxes[background].Style;
            if (canvasStyle.ImageStack is { } canvasStack)
            {
                Flush(dc);
                for (int i = canvasStack.Layers.Length - 1; i >= 0; i--) dc.FillRect(Screen, new Paint(canvasStack.Layers[i].BrushFor(Screen), canvasStyle.Visual?.Background ?? BlendMode.SrcOver));
                _paintedBottom = Screen.Bottom;
            }
            else if (canvasStyle.Image is { } canvasImage)
            {
                Flush(dc);
                dc.FillRect(Screen, new Paint(canvasImage.BrushFor(Screen), canvasStyle.Visual?.Background ?? BlendMode.SrcOver));
                _paintedBottom = Screen.Bottom;
            }
        }
        if(background>=0 && _boxes[background].Style.Backdrop!=null)PaintBackdrop(dc,background,Screen,clip);
        PaintBox(dc, _documentRoot, -ScrollX, -ScrollY, clip);
        foreach (int id in _documentLayers) PaintAbsoluteLayer(dc, id, clip);
    }

    private void PaintAbsoluteLayer(DrawingContext dc, int id, Rect clip)
    {
        var rect = Bounds(id);
        if (rect.IsFinite && (_viewCapture == null || !CaptureViewBox(dc, id, rect, clip)))
            PaintPlacedBox(dc, id, rect, clip);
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
        if (_viewCapture != null || _customHighlights.Count != 0 || _textFragment != null || _dom.Selected is { Collapsed: false } || !_backdrop.IsOpaque || rect.Y < _paintedBottom || !style.Background.IsOpaque || style.Clip ||
            style.ClipPath != null || style.Radius.Unit != SizeUnit.Auto || style.Flow?.Edges != null ||
            _generatedBoxes.Count != 0 && (_generatedBoxes.ContainsKey((id,true)) || _generatedBoxes.ContainsKey((id,false))) ||
            id == CanvasBackground || style.Image != null || style.ImageStack != null || style.Backdrop!=null || style.Fixed || b.Inline || b.Flow is IndexedFlow || style.Decoration != 0 || rect.IsEmpty) return false;
        int leaf = _dom.FlatFirst(id);
        if (leaf < 0 || _dom.FlatNext(leaf) >= 0 || _dom.Tag(leaf) != "#text" ||
            b.Flow is not { Rows.Count: 1 } flow || flow.Rows[0].Inline is not { Generated: null, InlinePseudos: null } paragraph ||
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
        if (!rect.IsFinite) return;
        if (_viewCapture != null && CaptureViewBox(dc, id, rect, clip)) return;
        PaintPlacedBox(dc, id, rect, clip);
    }

    private void PaintPlacedBox(DrawingContext dc, int id, Rect rect, Rect clip)
    {
        ref readonly var s = ref _boxes[id].Style;
        if (s.MatrixRequired)
        {
            var matrix = LocalMatrix(id, rect);
            if (!TryInverse(matrix, out var inverse)) return;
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

    private static Rect FilterInput(Filter? filter, Rect clip)
    {
        if (filter == null) return clip;
        // Reverse the outsets when finding source pixels. A shadow cast
        // to the right requires input from beyond the left clip edge.
        var expanded = filter.Inflate(clip);
        return new Rect(clip.X - (expanded.Right - clip.Right), clip.Y - (expanded.Bottom - clip.Bottom),
            expanded.Width, expanded.Height);
    }

    private void PaintBackdropFilter(DrawingContext dc, in BoxStyle style, Rect rect, Rect clip)
    {
        // Sample the current surface before opening the element's own isolated layer.
        // Cap the source including blur outsets. Skipping a command must leave foreground ink intact.
        if (style.BackdropFilter is not { IsEmpty: false } filter || dc.Depth >= 64 || _backdropCommands >= 128) return;
        var visible = rect.Intersect(clip);
        if (visible.IsEmpty || !visible.IsFinite) return;
        var input = FilterInput(filter, visible).Union(filter.Inflate(visible)).TransformBounds(dc.CurrentTransform);
        double width = Math.Ceiling(input.Width * _deviceScale) + 2, height = Math.Ceiling(input.Height * _deviceScale) + 2;
        if (!input.IsFinite || width > 8192 || height > 8192 || !(width * height <= 16_777_216 - _backdropPixels)) return;
        _backdropCommands++;
        _backdropPixels += width * height;
        _paintedBottom = float.PositiveInfinity;
        Flush(dc);
        if (visible == rect || style.Radius.Unit == SizeUnit.Auto)
            dc.DrawBackdrop(CssMotion.RoundBox(visible, style.Radius), filter, style.Opacity);
        else
        {
            dc.Save();
            dc.ClipRoundRect(CssMotion.RoundBox(rect, style.Radius));
            dc.DrawBackdrop(new RoundRect(visible, 0), filter, style.Opacity);
            dc.Restore();
        }
    }

    private void PaintBoxLayer(DrawingContext dc, int id, Rect rect, Rect clip)
    {
        ref var box = ref _boxes[id];
        ref readonly var s = ref box.Style;
        if (Slices(id) is { } slices)
        {
            // Resolve transforms and hard clips on the same unfragmented
            // reference box used by HitBox, then paint the pieces in order.
            if (s.Invisible || s.Opacity <= 0) return;
            var color = s.Background.WithAlpha(s.Background.A * s.Opacity);
            foreach (var part in slices)
            {
                var bounds = part.Offset(rect.X, rect.Y);
                if (!bounds.Intersects(clip)) continue;
                _paintedBottom = Math.Max(_paintedBottom, bounds.Bottom);
                Fill(dc, bounds, color);
            }
            return;
        }
        var paintBounds = EffectBounds(rect, s);
        if (s.Filter != null) paintBounds = s.Filter.Inflate(paintBounds);
        if (!paintBounds.Intersects(clip) && (s.Clip || box.Flow == null && (_generatedBoxes.Count == 0 ||
            !_generatedBoxes.ContainsKey((id, true)) && !_generatedBoxes.ContainsKey((id, false))))) return;
        if (s.Invisible && box.Flow == null && _generatedBoxes.Count == 0) return;
        if (!s.Invisible && s.Display == BoxDisplay.Cell && _boxes[box.Owner].Flow is { Horizontal: true }) CellBackdrop(dc, box, rect);
        if (s.Opacity <= 0) return;
        bool mask = s.Mask != null || s.MaskStack != null;
        var output = mask ? rect.Intersect(clip) : clip;
        if (output.IsEmpty || !output.IsFinite) return;
        clip = FilterInput(s.Filter, output);
        if (!clip.IsFinite || clip.IsEmpty) return;
        if (!s.Invisible && s.BackdropFilter != null) PaintBackdropFilter(dc, s, rect, output);
        var blend = s.Visual?.Mix ?? BlendMode.SrcOver;
        bool layer = s.Opacity < 1 || mask || s.Filter != null || blend != BlendMode.SrcOver || s.Visual?.Isolated == true;
        if (layer)
        {
            if (!s.Invisible && !mask && s.Filter == null && s.Visual == null && PaintFlatOpacity(dc, id, rect)) return;
            _paintedBottom = float.PositiveInfinity;
            Flush(dc);
            dc.PushLayer(new LayerOptions(s.Opacity, blend, mask ? output : clip, mask ? null : s.Filter));
            if (mask && s.Filter != null) dc.PushLayer(new LayerOptions(1, BlendMode.SrcOver, clip, s.Filter));
        }
        if (!s.Invisible)
        {
            if (s.Shadow.Enabled) PaintShadow(dc, rect, s, inset: false);
            bool background = id != CanvasBackground && s.Visual?.ClipText != true;
            var mode = s.Visual?.Background ?? BlendMode.SrcOver;
            bool isolateBackground = background && mode != BlendMode.SrcOver && rect.Intersects(clip) && dc.Depth < 64;
            if (isolateBackground)
            {
                Flush(dc);
                dc.PushLayer(new LayerOptions(1, BlendMode.SrcOver, rect.Intersect(clip)));
            }
            if (background && !s.Background.IsTransparent && s.Display is not (BoxDisplay.Row or BoxDisplay.RowGroup or BoxDisplay.HeaderGroup or BoxDisplay.FooterGroup))
            {
                _paintedBottom = Math.Max(_paintedBottom, rect.Bottom);
                if (s.Radius.Unit == SizeUnit.Auto) Fill(dc, rect, s.Background);
                else { Flush(dc); dc.FillRoundRect(CssMotion.RoundBox(rect, s.Radius), s.Background); }
            }
            if (background && s.Image is { } image && !rect.IsEmpty)
            {
                Flush(dc);
                if (s.Radius.Unit == SizeUnit.Auto) dc.FillRect(rect, new Paint(image.BrushFor(rect), mode));
                else dc.FillRoundRect(CssMotion.RoundBox(rect, s.Radius), new Paint(image.BrushFor(rect), mode));
                _paintedBottom = Math.Max(_paintedBottom, rect.Bottom);
            }
            if (background && s.ImageStack is { } stack && !rect.IsEmpty)
            {
                Flush(dc);
                if (s.Radius.Unit == SizeUnit.Auto)
                    for (int i = stack.Layers.Length - 1; i >= 0; i--) dc.FillRect(rect, new Paint(stack.Layers[i].BrushFor(rect), mode));
                else
                {
                    var shape = CssMotion.RoundBox(rect, s.Radius);
                    for (int i = stack.Layers.Length - 1; i >= 0; i--) dc.FillRoundRect(shape, new Paint(stack.Layers[i].BrushFor(rect), mode));
                }
                _paintedBottom = Math.Max(_paintedBottom, rect.Bottom);
            }
            if (s.Backdrop != null && background) PaintBackdrop(dc, id, rect, clip);
            if (isolateBackground) { Flush(dc); dc.PopLayer(); }
            if (s.Shadow.Effect != null) PaintShadow(dc, rect, s, inset: true);
            if (s.Flow?.Edges is { } edges && !CollapsedPart(id))
            {
                if (_dom.Tag(id) != "fieldset" || !PaintFieldsetBorder(dc, id, rect, s, edges))
                    PaintStyledBorder(dc, rect, s, edges);
            }
            if (_dom.Tag(id) is "li" or "summary") PaintMarker(dc, id, rect, s);
        }
        var outlineClip = clip;
        if (s.Clip)
        {
            Flush(dc);
            var port = PaddingPort(rect, s);
            clip = clip.Intersect(port);
            dc.Save();
            if (s.Radius.Unit == SizeUnit.Auto) dc.ClipRect(port);
            else dc.ClipRoundRect(CssMotion.RoundBox(port, s.Radius));
        }
        var (firstPseudo, lastPseudo) = PseudoLayers(id);
        if (firstPseudo.Order < 0) PaintPseudoBox(dc, id, firstPseudo.Box!, rect, clip);
        if (lastPseudo.Order < 0) PaintPseudoBox(dc, id, lastPseudo.Box!, rect, clip);
        float x = rect.X + s.PaddingLeft, y = rect.Y + s.PaddingTop;
        if (!s.Invisible && _dom.Tag(id) == "details") PaintDisclosure(dc, id, new Point(x, y - s.LineHeight), s);
        if (box.Flow is { } flow)
        {
            if (_detailsStyles != null && _dom.Tag(id) == "details") PaintDetailsContent(dc, id, rect, s, flow);
            x -= ScrollLeft(id);
            y += flow.ContentOffset - ScrollOffset(id);
            foreach (var (slot, offset) in flow.Visible(clip.Top - y, clip.Bottom - y))
            {
                var row = flow.Rows[slot];
                float top = y + offset;
                _visited++;
                float left = x + flow.Left(slot);
                if (row.Inline is { } paragraph) PaintInline(dc, paragraph, s, left, top, clip);
                else
                {
                    if (InViewportLayers(row.Node)) continue;
                    var shift = StickyShift(row.Node, flow, x, y);
                    PaintBox(dc, row.Node, left + shift.X, top + shift.Y, clip);
                }
            }
            if (flow is TableFlow { Borders.Count: > 0 } table) PaintCollapsedBorders(dc, table.Borders, x, y, clip);
        }
        else if (_dom.Tag(id) is "input" or "textarea" or "select" or "progress" or "meter")
        {
            if (!s.Invisible) PaintFormControl(dc, id, x, y, clip);
        }
        else if (!s.Invisible && _dom.Tag(id) is "canvas" or "img" or "svg" or "iframe" or "video" or "audio")
        {
            _paintedBottom = Math.Max(_paintedBottom, rect.Bottom);
            var inner = new Rect(x, y, rect.Width - s.PaddingLeft - s.PaddingRight, rect.Height - s.PaddingTop - s.PaddingBottom);
            Flush(dc);
            if (_dom.Tag(id) == "canvas") _canvas.Paint(id, dc, inner);
            else PaintImage(id, dc, inner, s.Foreground);
            if (!inner.IsEmpty && (SvgPainted > 0 || _images.ContainsKey(id) ||
                _imageVectors.ContainsKey(id) || _videoSizes.ContainsKey(id))) _paintContent = true;
        }
        if (firstPseudo.Order > 0) PaintPseudoBox(dc, id, firstPseudo.Box!, rect, clip);
        if (lastPseudo.Order > 0) PaintPseudoBox(dc, id, lastPseudo.Box!, rect, clip);
        if (!s.Invisible && s.OverflowY >= OverflowMode.Auto && id != _html && id != _documentRoot && _dom.Tag(id) != "select")
            PaintVerticalScrollBar(dc, id, PaddingPort(rect, s), clip);
        if (s.Resize != CssResize.None) PaintResizeGrip(dc, id, rect, s, clip);
        if (!s.Invisible && !s.AuthorOutline && _focus == id && Focused == id) FocusRing(dc, rect);
        if (s.Clip) { Flush(dc); dc.Restore(); }
        if (!s.Invisible && s.OutlineWidth > 0) PaintOutline(dc, rect, s, outlineClip);
        if (layer)
        {
            Flush(dc);
            if (mask)
            {
                if (s.Filter != null) dc.PopLayer();
                if (s.MaskStack is { } masks)
                {
                    dc.PushLayer(new LayerOptions(1, BlendMode.DstIn, output));
                    for (int i = masks.Layers.Length - 1; i >= 0; i--)
                        dc.FillRect(rect, new Paint(masks.Layers[i].BrushFor(rect),
                            i == masks.Layers.Length - 1 ? BlendMode.SrcOver : s.Visual?.Mask ?? BlendMode.SrcOver));
                    dc.PopLayer();
                }
                else dc.FillRect(rect, new Paint(s.Mask!.BrushFor(rect), BlendMode.DstIn));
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
        Color? selectionInk = null;
        if (selected.Start != selected.End)
        {
            var highlight = HighlightStyle(id, CssCascade.PseudoTarget.Selection);
            selectionInk = highlight.Ink;
            control.Layout.GetSelectionRects(new TextRange(selected.Start, selected.End), _selection);
            foreach (var range in _selection) Fill(dc, range.Offset(inner.X, inner.Y), highlight.Background);
        }
        Flush(dc);
        bool placeholder = _dom.FormValue(id).Length == 0;
        var ink = placeholder ? style.Foreground.WithAlpha(style.Foreground.A * .55f) : style.Foreground;
        if (placeholder && CascadeAt(id).HasPseudo(CssCascade.PseudoTarget.Placeholder))
        {
            var data = CascadeAt(id).ResolvePseudo(id, CssCascade.PseudoTarget.Placeholder, style);
            if (data.BackgroundSet) dc.FillRect(inner, data.Style.Background);
            if (data.ColorSet) ink = data.Style.Foreground;
            ink = ink.WithAlpha(data.Style.Invisible ? 0 : ink.A * data.Style.Opacity);
        }
        var origin = new Point(inner.X, inner.Y);
        control.Layout.Paint(dc, origin, new Paint(ink));
        if (selectionInk is { } selectedColor && dc.Depth < 62)
            foreach (var range in _selection)
            {
                dc.Save();
                dc.ClipRect(range.Offset(inner.X, inner.Y), false);
                control.Layout.Paint(dc, origin, new Paint(selectedColor));
                dc.Restore();
            }
        if (selected.Start == selected.End && Focused == id && _dom.IsEditable(id))
        {
            var caret = control.Layout.GetCaretRect(new TextPosition(selected.End));
            Fill(dc, new Rect(inner.X + caret.X, inner.Y + caret.Y, 1, Math.Max(1, caret.Height)), style.Options?.Ink("caret-color") ?? style.Foreground);
            Flush(dc);
        }
        dc.Restore();
        _paintedBottom = float.PositiveInfinity;
    }

    private bool PaintFieldsetBorder(DrawingContext dc, int id, Rect rect, in BoxStyle style, BoxEdges edges)
    {
        if (edges.Top <= 0 || edges.TopStyle == 0 || style.Radius.Unit != SizeUnit.Auto) return false;
        int legend = _dom.FlatFirst(id);
        while (legend >= 0 && (_dom.Tag(legend) == "#text" && string.IsNullOrWhiteSpace(_dom.TextContent(legend)) ||
            _boxes[legend].Style.Display == BoxDisplay.None)) legend = _dom.FlatNext(legend);
        if (legend <= 0 || _dom.Tag(legend) != "legend" || _boxes[legend].Owner != id) return false;
        var label = _boxes[legend].Local;
        if (label.IsEmpty) return false;
        float top = rect.Top + style.PaddingTop + label.Y + (label.Height - edges.Top) / 2;
        if (top <= rect.Top || top + edges.Top >= rect.Bottom) return false;
        // Leave a real gap, so a transparent legend also works over images and gradients.
        float left = Math.Clamp(rect.Left + style.PaddingLeft + label.X, rect.Left, rect.Right);
        float right = Math.Min(rect.Right, left + label.Width);
        PaintBorder(dc, new Rect(rect.Left, top, rect.Width, rect.Bottom - top), edges with { TopStyle = 0 });
        var topOnly = edges with { Right = 0, Bottom = 0, Left = 0, RightStyle = 0, BottomStyle = 0, LeftStyle = 0 };
        if (left > rect.Left) PaintBorder(dc, new Rect(rect.Left, top, left - rect.Left, edges.Top), topOnly);
        if (right < rect.Right) PaintBorder(dc, new Rect(right, top, rect.Right - right, edges.Top), topOnly);
        return true;
    }

    private void PaintInline(DrawingContext dc, Paragraph paragraph, in BoxStyle root, float x, float y, Rect clip)
    {
        if (paragraph.Columns != null)
        {
            PaintColumns(dc, paragraph, x, y, clip);
            return;
        }
        y -= paragraph.TrimTop;
        var ids = paragraph.TextIds;
        bool outlines = false;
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
                if (span.Shadow.Enabled) PaintShadow(dc, bounds, span, inset: false);
                bool clipText = span.Visual?.ClipText == true;
                if (!clipText) Fill(dc, bounds, span.Background);
                if (!clipText && span.Backdrop != null) PaintBackdrop(dc,part.Node,bounds,bounds);
                if (!clipText && span.Image is { } image && !bounds.IsEmpty)
                {
                    Flush(dc);
                    dc.FillRect(bounds, new Paint(image.BrushFor(bounds), span.Visual?.Background ?? BlendMode.SrcOver));
                }
                if (!clipText && span.ImageStack is { } inlineStack && !bounds.IsEmpty)
                {
                    Flush(dc);
                    for (int i = inlineStack.Layers.Length - 1; i >= 0; i--) dc.FillRect(bounds, new Paint(inlineStack.Layers[i].BrushFor(bounds)));
                }
                if (span.Shadow.Effect != null) PaintShadow(dc, bounds, span, inset: true);
                outlines |= span.OutlineWidth > 0;
                decorations |= span.Decoration;
            }
            _highlightInk?.Clear();
            PaintInitialBackground(dc, paragraph, origin);
            if (_textFragment is { } fragment && _dom.Connected(fragment.Start.Node))
                Highlight(dc, paragraph, x, y, fragment, CssCascade.PseudoTarget.TargetText);
            foreach (var mark in _customHighlights)
                if (!mark.Range.Collapsed && _dom.Connected(mark.Range.Start.Node) && _dom.Connected(mark.Range.End.Node))
                    Highlight(dc, paragraph, x, y, mark.Range, mark.Target, mark.Name);
            if (_dom.Selected is { Collapsed: false } range) Highlight(dc, paragraph, x, y, range);
            if (_focus > 0 && Focused == _focus)
                foreach (ref readonly var part in paragraph.Fragments.AsSpan())
                    if (part.Node == _focus && !_boxes[part.Node].Style.AuthorOutline) FocusRing(dc, part.Bounds.Offset(x, y));
            Flush(dc);
            (Color Ink, bool Hidden) RunColor(int index)
            {
                if (paragraph.Generated != null && paragraph.Generated.TryGetValue(index, out var generated))
                    return (generated.Ink, generated.Hidden);
                ref readonly var style = ref _boxes[ids[index]].Style;
                return (style.Foreground, style.Invisible);
            }
            BoxShadow RunShadow(int index)
            {
                if (paragraph.Generated != null && paragraph.Generated.TryGetValue(index, out var generated))
                    return generated.Hidden ? default : generated.Shadow;
                ref readonly var style = ref _boxes[ids[index]].Style;
                return style.Invisible ? default : style.TextShadow;
            }
            for (int i = 0; i < ids.Length; i++)
            {
                var shadow = RunShadow(i);
                if (!shadow.Enabled || shadow.Color.IsTransparent) continue;
                int end = i + 1;
                while (end < ids.Length && RunShadow(end) == shadow) end++;
                var blur = shadow.Effect?.TextFilter;
                if (blur != null) dc.PushLayer(new LayerOptions(1, BlendMode.SrcOver, FilterInput(blur, clip), blur));
                var shifted = new Point(x + shadow.X, y + shadow.Y);
                var paint = new Paint(shadow.Color);
                if (i == 0 && end == ids.Length) paragraph.Layout.Paint(dc, shifted, paint);
                else for (int run = i; run < end; run++)
                    paragraph.Layout.Paint(dc, shifted, paragraph.Breaks, paragraph.Labels, run, paint);
                if (blur != null) dc.PopLayer();
                i = end - 1;
            }
            if ((decorations & (TextDecorationLine.Underline | TextDecorationLine.Overline)) != 0)
            {
                Decorate(dc, paragraph, root, x, y, TextDecorationLine.Underline | TextDecorationLine.Overline, clip);
                Flush(dc);
            }
            var (ink, hidden) = RunColor(0);
            if (!hidden && !ink.IsTransparent && paragraph.Layout.Width > 0) _paintContent = true;
            int same = 1;
            while (same < ids.Length && RunColor(same) == (ink, hidden) && _boxes[ids[same]].Style.Visual == null) same++;
            if (same == ids.Length && _boxes[ids[0]].Style.Visual == null && root.Visual?.ClipText != true)
            {
                if (!hidden) paragraph.Layout.Paint(dc, origin, new Paint(ink));
            }
            else
                for (int i = 0; i < ids.Length; i++)
                {
                    var color = RunColor(i);
                    if (!color.Hidden && !color.Ink.IsTransparent && paragraph.Layout.Width > 0) _paintContent = true;
                    if (!color.Hidden) PaintTextRun(dc, paragraph, i, root, origin, color.Ink, clip);
                }
            PaintHighlightedText(dc, paragraph, origin, clip);
            if ((decorations & TextDecorationLine.LineThrough) != 0)
                Decorate(dc, paragraph, root, x, y, TextDecorationLine.LineThrough, clip);
        }
        foreach (int obj in paragraph.Objects) PaintBox(dc, obj, x, y, clip);
        if (paragraph.InlinePseudos != null)
            foreach (var item in paragraph.InlinePseudos)
            {
                var style = item.Style;
                if (style.Invisible || style.Opacity <= 0 || item.Size.Width <= 0 || item.Size.Height <= 0) continue;
                var outer = paragraph.Layout.GetPlaceholderRect(item.Slot);
                var rect = new Rect(x + outer.X + style.MarginLeft + style.TranslateX + style.TranslateXFraction * item.Size.Width,
                    y + outer.Y + style.MarginTop + style.TranslateY + style.TranslateYFraction * item.Size.Height,
                    item.Size.Width, item.Size.Height);
                PaintPseudoSurface(dc, style, rect, BoxMatrix(style, rect), EffectBounds(rect, style), clip, null);
            }
        if (outlines)
            foreach (ref readonly var part in paragraph.Fragments.AsSpan())
            {
                ref readonly var span = ref _boxes[part.Node].Style;
                if (!span.Invisible && span.OutlineWidth > 0) PaintOutline(dc, part.Bounds.Offset(x, y), span, clip);
            }
    }

    private void PaintTextRun(DrawingContext dc, Paragraph paragraph, int run, in BoxStyle root, Point origin, Color ink, Rect clip)
    {
        int node = paragraph.TextIds[run];
        var visual = _boxes[node].Style.Visual;
        var layout = paragraph.Layout;
        void Draw(Point at, Paint paint)
        {
            if (paragraph.TextIds.Length == 1) layout.Paint(dc, at, paint);
            else layout.Paint(dc, at, paragraph.Breaks, paragraph.Labels, run, paint);
        }

        if (root.Visual?.ClipText == true || visual?.ClipText == true)
        {
            int parent = _dom.FlatParent(node);
            bool inline = parent > 0 && _boxes[parent].Style.Visual?.ClipText == true;
            var style = inline ? _boxes[parent].Style : root;
            Rect bounds = new(origin.X, origin.Y, layout.Width, layout.Height);
            if (!bounds.IsEmpty)
            {
                if (!style.Background.IsTransparent) Draw(origin, new Paint(style.Background));
                if (style.Image is { } gradient) Draw(origin, new Paint(gradient.BrushFor(bounds)));
                if (style.ImageStack is { } stack)
                    for (int i = stack.Layers.Length - 1; i >= 0; i--) Draw(origin, new Paint(stack.Layers[i].BrushFor(bounds)));
                if (style.Backdrop != null && dc.Depth < 62 && bounds.Intersects(clip))
                {
                    // A nested mask keeps transparent pixels outside the shaped
                    // range from changing the backdrop of neighboring runs.
                    var area = bounds.Intersect(clip);
                    dc.PushLayer(new LayerOptions(1, BlendMode.SrcOver, area));
                    PaintBackdrop(dc, inline ? parent : _boxes[node].Owner, bounds, clip);
                    dc.PushLayer(new LayerOptions(1, BlendMode.DstIn, area));
                    Draw(origin, new Paint(Color.Black));
                    dc.PopLayer();
                    dc.PopLayer();
                }
            }
        }
        bool outline = paragraph.TextIds.Length == 1 && layout.Text.Length <= 4096;
        bool strokeFirst = visual?.Get("paint-order") is "stroke" or "stroke fill" || !outline;
        if (!strokeFirst && !ink.IsTransparent) Draw(origin, new Paint(ink));
        if (visual is { StrokeWidth: > 0 })
        {
            var paint = new Paint(visual.StrokeColor ?? ink);
            if (outline)
            {
                var path = new PathBuilder();
                layout.AppendOutlines(path, origin);
                dc.StrokePath(path.ToPath(), paint, new Stroke(Math.Min(128, visual.StrokeWidth), join: StrokeJoin.Round));
            }
            else
            {
                // Partial runs can only be replayed as glyph masks.
                float radius = Math.Min(64, visual.StrokeWidth / 2);
                for (int i = 0; i < 8; i++)
                {
                    var (sin, cos) = MathF.SinCos(i * MathF.PI / 4);
                    Draw(new(origin.X + radius * cos, origin.Y + radius * sin), paint);
                }
            }
        }
        if (strokeFirst && !ink.IsTransparent) Draw(origin, new Paint(ink));
        if (visual?.Emphasis is not { } mark || ink.IsTransparent) return;
        int start = paragraph.Runs?[run].Start ?? 0;
        int end = paragraph.Runs?[run].End ?? layout.Text.Length;
        float size = Math.Clamp(_boxes[node].Style.FontSize * .5f, 1, 128);
        var glyph = _text.CreateLayout(mark, new ParagraphStyle { TextStyle = new TextStyle { FontSize = size } }, 2 * size);
        int budget = 4096;
        for (int i = start; i < end && i < layout.Text.Length && budget-- > 0;)
        {
            int next = Math.Max(i + 1, layout.GetGraphemeAt(i).End);
            if (!char.IsWhiteSpace(layout.Text[i]))
            {
                var left = layout.GetCaretRect(new TextPosition(i));
                var right = layout.GetCaretRect(new TextPosition(next, TextAffinity.Upstream));
                var at = new Point(origin.X + (left.Left + right.Left - glyph.Width) / 2, origin.Y + left.Top - size);
                if (clip.Intersects(new(at.X, at.Y, glyph.Width, glyph.Height))) glyph.Paint(dc, at, new Paint(ink));
            }
            i = next;
        }
    }

    // Paint the decorating element's fragments, not the leaf's union bounds. The line therefore
    // keeps its own currentColor across nested spans and survives text-decoration:none on a child.
    private void Decorate(DrawingContext dc, Paragraph paragraph, in BoxStyle root, float x, float y, TextDecorationLine phase, Rect clip)
    {
        int maskBudget = 32;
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
            float size = style.FontSize, thickness = style.Visual?.Thickness ?? Math.Max(1, size / 16);
            if (thickness <= 0) return;
            var lines = style.Decoration & phase;
            if ((lines & TextDecorationLine.Underline) != 0)
            {
                var line = new Rect(left + x, y + baseline + (style.Visual?.Underline ?? size * .1f), width, thickness);
                var region = line.Inflate(3 * thickness).Intersect(clip);
                bool skip = style.Visual?.Get("text-decoration-skip-ink") is "auto" or "all" &&
                    !region.IsEmpty && dc.Depth < 64 && maskBudget-- > 0;
                if (skip)
                {
                    Flush(dc);
                    dc.PushLayer(new LayerOptions(1, BlendMode.SrcOver, region));
                }
                PaintDecoration(dc, style, line, clip);
                if (skip)
                {
                    Flush(dc);
                    var erase = new Paint(Color.Black, BlendMode.DstOut);
                    paragraph.Layout.PaintGlyphMask(dc, new(x, y), erase);
                    paragraph.Layout.PaintGlyphMask(dc, new(x - thickness, y), erase);
                    paragraph.Layout.PaintGlyphMask(dc, new(x + thickness, y), erase);
                    dc.PopLayer();
                }
            }
            if ((lines & TextDecorationLine.Overline) != 0)
                PaintDecoration(dc, style, new Rect(left + x, y + baseline - size * .8f, width, thickness), clip);
            if ((lines & TextDecorationLine.LineThrough) != 0)
                PaintDecoration(dc, style, new Rect(left + x, y + baseline - size * .3f, width, thickness), clip);
        }
    }
}
