using AwAUI;
using AwAUI.Graphics;
using AwAUI.Text;
using System.Numerics;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    private sealed class PseudoBox
    {
        internal BoxStyle Style;
        internal Playback? Playback;
        internal bool InFlow;
        internal Rect Local;
        internal string? Text;
        internal TextLayout? Layout;
        internal float LayoutWidth;
    }

    private readonly Dictionary<(int Id, bool Before), PseudoBox> _generatedBoxes = [];
    private int _activePseudos;

    // Positioned generated text uses its own box, even on a flex or grid owner.
    // In-flow inline content remains part of the owner's paragraph.
    private void ResolvePseudoBox(CssCascade css, int id, bool before)
    {
        var key = (id, before);
        _generatedBoxes.TryGetValue(key, out var pseudo);
        ref readonly var owner = ref _boxes[id].Style;
        BoxStyle style = default;
        string? text = null;
        if (owner.Display != BoxDisplay.None && css.HasPseudoRules && css.PseudoContent(id, before) is { } content)
        {
            style = css.PseudoStyle(id, before, owner, out _, out _);
            bool inlineBox = content.Length == 0 && style.Display == BoxDisplay.InlineBlock &&
                Position(style) == BoxPosition.Static && !Floating(style) && style.Motion?.Path == null;
            if (inlineBox || content.Length != 0 && style.Display != BoxDisplay.None)
            {
                if (Position(style) == BoxPosition.Absolute || style.Motion?.Path != null) text = content;
                else
                {
                    if (owner.Display is BoxDisplay.Inline or BoxDisplay.InlineBlock or BoxDisplay.Block or BoxDisplay.FlowRoot or BoxDisplay.Cell)
                        _boxes[id].GeneratedText |= (byte)(before ? 1 : 2);
                    style = default;
                }
            }
        }
        if (pseudo?.Playback is { Done: false }) _activePseudos--;
        bool inFlow = owner.Display is BoxDisplay.Block or BoxDisplay.FlowRoot or BoxDisplay.InlineBlock &&
            owner.Flow?.Columns != true && style.Display is BoxDisplay.Block or BoxDisplay.FlowRoot or BoxDisplay.Table &&
            Position(style) == BoxPosition.Static && !Floating(style) && style.Motion?.Path == null;
        if (style.Display == BoxDisplay.None || !inFlow && Position(style) != BoxPosition.Absolute && style.Motion?.Path == null)
        {
            if (pseudo != null)
            {
                DamagePseudoBox(id, pseudo);
                _generatedBoxes.Remove(key);
            }
            if (!_all && pseudo?.InFlow == true) Invalidate(id);
            return;
        }
        if (pseudo == null)
        {
            if (_generatedBoxes.Count >= 4096) return;
            _generatedBoxes.Add(key, pseudo = new());
        }
        if (style.Animation != null && _activePseudos < MaxTransitions)
        {
            var playback = pseudo.Playback ??= new();
            playback.Sync(style, _transitionTime, ref _animationSerial);
            if (playback.Timeline != null) _hasTimelines = _refreshVisible = true;
            style = playback.Sample(_transitionTime);
            if (!playback.Done) _activePseudos++;
        }
        else pseudo.Playback = null;
        if (inFlow) MarkFlow(id, BoxPosition.Static);
        if (!_all && (pseudo.InFlow != inFlow || inFlow && GeometryKey(pseudo.Style) != GeometryKey(style)))
            Invalidate(id);
        UpdatePseudoStyle(id, pseudo, style, inFlow, text);
    }

    private string? GeneratedRun(int node, bool before, out BoxStyle style)
    {
        style = CascadeAt(node).PseudoStyle(node, before, _boxes[node].Style, out var value, out _);
        if (style.Display == BoxDisplay.None || value == null || value.Length == 0 && style.Display != BoxDisplay.InlineBlock) return null;
        int length = Math.Max(1, value.Length); // An atomic placeholder consumes a paragraph offset.
        if (length > MaxPseudoTextPerLayout - _pseudoTextWork)
            throw new InvalidOperationException("Generated pseudo-text layout budget exceeded.");
        _pseudoTextWork += length;
        return value;
    }

    // A generated inline-block with empty content still has a margin box,
    // e.g. when transparent borders provide the angled sides of an arrow.
    private static Size EmptyInlineSize(in BoxStyle style, float width, float height)
    {
        float px = style.PaddingLeft + style.PaddingRight, py = style.PaddingTop + style.PaddingBottom;
        float x = style.BorderBox ? px : 0, y = style.BorderBox ? py : 0;
        return new Size(px + ClampSize((style.WidthSize.Resolve(width) ?? 0) - x, width, style.MinWidthSize, style.MaxWidthSize, x),
            py + ClampSize((style.HeightSize.Resolve(height) ?? 0) - y, height, style.MinHeightSize, style.MaxHeightSize, y));
    }

    private bool UpdatePseudoStyle(int id, PseudoBox box, in BoxStyle next, bool inFlow) =>
        UpdatePseudoStyle(id, box, next, inFlow, box.Text);

    private bool UpdatePseudoStyle(int id, PseudoBox box, in BoxStyle next, bool inFlow, string? text)
    {
        UsesBackdrop |= next.BackdropFilter != null;
        if (box.InFlow == inFlow && box.Style == next && box.Text == text) return false;
        DamagePseudoBox(id, box);
        if (text != box.Text || !SameParagraph(next, box.Style))
        {
            box.Layout = null;
            box.Text = text;
        }
        box.InFlow = inFlow;
        box.Style = next;
        DamagePseudoBox(id, box);
        return true;
    }

    private bool AdvancePseudoBoxes(double timestamp)
    {
        if (_activePseudos == 0) return false;
        bool changed = false;
        _activePseudos = 0;
        foreach (var (key, box) in _generatedBoxes)
        {
            if (!InViewportTree(key.Id)) { _generatedBoxes.Remove(key); continue; }
            if (box.Playback is not { Done: false } playback) continue;
            var next = playback.Sample(timestamp);
            if (!playback.Done) _activePseudos++;
            changed |= UpdatePseudoStyle(key.Id, box, next, box.InFlow);
        }
        return changed;
    }

    private bool HasFlowPseudo(int id) => _generatedBoxes.Count != 0 &&
        (_generatedBoxes.GetValueOrDefault((id, true))?.InFlow == true || _generatedBoxes.GetValueOrDefault((id, false))?.InFlow == true);

    // Generated blocks share their owner's exclusion list without acquiring a
    // DOM handle or displacing the owner's used box in the geometry index.
    private void PlaceFlowPseudo(int id, bool before, Exclusions exclusions, float width, float height, ref float cursor)
    {
        if (_generatedBoxes.Count == 0 || !_generatedBoxes.TryGetValue((id, before), out var pseudo) || !pseudo.InFlow) return;
        ref readonly var parent = ref _boxes[id].Style;
        ref readonly var s = ref pseudo.Style;
        float px = s.PaddingLeft + s.PaddingRight, py = s.PaddingTop + s.PaddingBottom;
        float inner = s.WidthSize.Resolve(width) is float w ? w - (s.BorderBox ? px : 0) :
            width - px - s.MarginLeft - s.MarginRight;
        float block = s.HeightSize.Resolve(height) is float h ? h - (s.BorderBox ? py : 0) : 0;
        inner = ClampSize(Math.Max(0, inner), width, s.MinWidthSize, s.MaxWidthSize, s.BorderBox ? px : 0);
        block = ClampSize(Math.Max(0, block), height, s.MinHeightSize, s.MaxHeightSize, s.BorderBox ? py : 0);
        cursor = exclusions.Clear(cursor, s.Flow?.Clear ?? FloatSide.None);
        pseudo.Local = new Rect(parent.PaddingLeft + s.MarginLeft, parent.PaddingTop + cursor + s.MarginTop,
            inner + px, block + py);
        cursor = Math.Max(0, cursor + s.MarginTop + block + py + s.MarginBottom);
    }

    private Rect PseudoRect(PseudoBox box, Rect container)
    {
        ref readonly var style = ref box.Style;
        if (box.InFlow)
            return box.Local.Offset(container.X + style.TranslateX + style.TranslateXFraction * box.Local.Width,
                container.Y + style.TranslateY + style.TranslateYFraction * box.Local.Height);
        float? left = style.Flow?.Left.Resolve(container.Width), right = style.Flow?.Right.Resolve(container.Width);
        float? top = style.Flow?.Top.Resolve(container.Height), bottom = style.Flow?.Bottom.Resolve(container.Height);
        float px = style.PaddingLeft + style.PaddingRight, py = style.PaddingTop + style.PaddingBottom;
        float? w = style.WidthSize.Resolve(container.Width) + (style.BorderBox ? 0 : px) ??
            container.Width - left - right - style.MarginLeft - style.MarginRight;
        float? h = style.HeightSize.Resolve(container.Height) + (style.BorderBox ? 0 : py) ??
            container.Height - top - bottom - style.MarginTop - style.MarginBottom;
        if (box.Text is { } value)
        {
            if (box.Layout == null)
            {
                if (value.Length > MaxPseudoTextPerLayout - _pseudoTextWork) return default;
                _pseudoTextWork += value.Length;
                box.Layout = LayoutText(value, style, float.PositiveInfinity);
                box.LayoutWidth = float.PositiveInfinity;
                _paragraphs++;
            }
            var layout = box.Layout;
            float available = container.Width - (left ?? 0) - (right ?? 0) - style.MarginLeft - style.MarginRight - px;
            float inner = w - px ?? Math.Min(layout.MaxIntrinsicWidth, Math.Max(layout.MinIntrinsicWidth, available));
            inner = ClampSize(inner, container.Width, style.MinWidthSize, style.MaxWidthSize, style.BorderBox ? px : 0);
            if (box.LayoutWidth != inner) layout.Layout(box.LayoutWidth = inner);
            w = px + inner;
            h = UsedHeight(style, h - py ?? layout.Height, container.Height);
        }
        float width = Math.Max(px, w ?? px), height = Math.Max(py, h ?? py);
        float x = (left ?? container.Width - right - width ?? 0) + style.MarginLeft;
        float y = (top ?? container.Height - bottom - height ?? 0) + style.MarginTop;
        return new(container.X + x + style.TranslateX + style.TranslateXFraction * width,
            container.Y + y + style.TranslateY + style.TranslateYFraction * height, width, height);
    }

    private bool ContainsPseudo(int id, PseudoBox pseudo, Rect reference, Point point)
    {
        ref readonly var s = ref pseudo.Style;
        if (s.IgnorePointer || s.Invisible) return false;
        reference = reference.Offset(-ScrollLeft(id), -ScrollOffset(id));
        var rect = PseudoRect(pseudo, reference);
        var matrix = BoxMatrix(s, rect);
        if (s.Motion?.Path != null) matrix *= PathMatrix(s, rect, reference, _boxes[id].Style.Radius);
        return InversePoint(matrix, ref point) && CssClip.Contains(CssMotion.RoundBox(rect, s.Radius), point) &&
            (s.ClipPath == null || s.ClipPath.Contains(rect, point));
    }

    private void DamagePseudoBox(int id, PseudoBox pseudo)
    {
        if (_all || _fullDamage || pseudo.Style.Display == BoxDisplay.None || pseudo.Style.Opacity <= 0 || pseudo.Style.Invisible) return;
        if (!HasEffectBox(id)) { DamageEffectBounds(id); return; }
        var owner = Bounds(id);
        if (!TryPseudoInk(id, pseudo, owner, out _, out _, out _, out var ink)) return;
        if (_boxes[id].Style.Clip) ink = ink.Intersect(owner);
        // A detached tooltip may fall entirely below its owner's indexed row.
        // Make a partial repaint visit that row as well as the new text bounds.
        else if (pseudo.Text != null && !ink.Intersects(owner)) ink = ink.Union(owner);
        DamageInk(id, ink);
    }

    private bool TryPseudoInk(int id, PseudoBox pseudo, Rect reference, out Rect rect,
        out Matrix3x2 matrix, out Rect bounds, out Rect ink)
    {
        ref readonly var s = ref pseudo.Style;
        reference = reference.Offset(-ScrollLeft(id), -ScrollOffset(id));
        rect = PseudoRect(pseudo, reference);
        if (rect.IsEmpty || !rect.IsFinite) { matrix = default; bounds = ink = default; return false; }
        matrix = BoxMatrix(s, rect);
        if (s.Motion?.Path != null) matrix *= PathMatrix(s, rect, reference, _boxes[id].Style.Radius);
        bounds = EffectBounds(rect, s);
        var effectBounds = s.Filter?.Inflate(bounds) ?? bounds;
        if (s.BackdropFilter is { } backdropFilter) effectBounds = backdropFilter.Inflate(effectBounds);
        ink = effectBounds.TransformBounds(matrix);
        return true;
    }

    private readonly record struct PseudoLayer(PseudoBox? Box, long Order);

    // At stack level zero the two generated children bracket the contents.
    // A positioned negative ::after can serve as a background beneath text.
    private (PseudoLayer First, PseudoLayer Last) PseudoLayers(int id)
    {
        if (_generatedBoxes.Count == 0) return default;
        var first = LayerFor(true);
        var last = LayerFor(false);
        return first.Order <= last.Order ? (first, last) : (last, first);

        PseudoLayer LayerFor(bool before)
        {
            if (!_generatedBoxes.TryGetValue((id, before), out var box)) return default;
            int z = Position(box.Style) == BoxPosition.Static ? 0 : box.Style.Grid?.ZIndex ?? 0;
            return new(box, z * 2L + (before ? -1 : 1));
        }
    }

    private void PaintPseudoBox(DrawingContext dc, int id, PseudoBox pseudo, Rect reference, Rect clip)
    {
        ref readonly var s = ref pseudo.Style;
        if (s.Opacity <= 0 || s.Invisible) return;
        if (!TryPseudoInk(id, pseudo, reference, out var rect, out var matrix, out var bounds, out var ink) ||
            !ink.Intersects(clip)) return;
        PaintPseudoSurface(dc, s, rect, matrix, bounds, clip, pseudo.Layout);
    }

    private void PaintPseudoSurface(DrawingContext dc, in BoxStyle s, Rect rect, Matrix3x2 matrix, Rect bounds, Rect clip,
        TextLayout? layout)
    {
        if (!TryInverse(matrix, out var inverse)) return;
        var output = clip.TransformBounds(inverse);
        if (s.Mask != null) output = output.Intersect(rect);
        if (!output.IsFinite || output.IsEmpty) return;
        var input = FilterInput(s.Filter, output).Intersect(bounds);
        if (!input.IsFinite || input.IsEmpty) return;
        Flush(dc);
        dc.Save();
        try
        {
            dc.Transform(matrix);
            if (s.ClipPath != null)
            {
                var shape = s.ClipPath.Resolve(rect);
                if (!shape.Rect.IsFinite || shape.Rect.IsEmpty) return;
                dc.ClipRoundRect(shape);
            }
            if (s.BackdropFilter != null) PaintBackdropFilter(dc, s, rect, output);
            bool layer = s.Filter != null || s.Opacity < 1 || s.Mask != null;
            if (layer) dc.PushLayer(new LayerOptions(s.Opacity, BlendMode.SrcOver,
                s.Mask == null ? input : output, s.Mask == null ? s.Filter : null));
            if (s.Mask != null && s.Filter != null) dc.PushLayer(new LayerOptions(1, BlendMode.SrcOver, input, s.Filter));
            var rounded = CssMotion.RoundBox(rect, s.Radius);
            if (s.Shadow.Enabled) PaintShadow(dc, rect, s, inset: false);
            if (!s.Background.IsTransparent) dc.FillRoundRect(rounded, s.Background);
            if (s.Image != null) dc.FillRoundRect(rounded, new Paint(s.Image.BrushFor(rect)));
            if (s.ImageStack is { } pseudoStack)
                for (int i = pseudoStack.Layers.Length - 1; i >= 0; i--) dc.FillRoundRect(rounded, new Paint(pseudoStack.Layers[i].BrushFor(rect)));
            if (s.Shadow.Effect != null) PaintShadow(dc, rect, s, inset: true);
            if (s.Flow?.Edges != null) PaintStyledBorder(dc, rect, s, s.Flow.Edges);
            if (layout is { } text)
            {
                Flush(dc);
                if (s.Clip) { dc.Save(); dc.ClipRect(rect); }
                text.Paint(dc, new Point(rect.X + s.PaddingLeft, rect.Y + s.PaddingTop), new Paint(s.Foreground));
                if (s.Clip) dc.Restore();
            }
            if (s.OutlineWidth > 0) PaintOutline(dc, rect, s, input);
            Flush(dc);
            if (s.Mask != null)
            {
                if (s.Filter != null) dc.PopLayer();
                dc.FillRect(rect, new Paint(s.Mask.BrushFor(rect), BlendMode.DstIn));
            }
            if (layer) dc.PopLayer();
            _paintedBottom = float.PositiveInfinity;
        }
        finally { dc.Restore(); }
    }

    private void PaintStyledBorder(DrawingContext dc, Rect rect, in BoxStyle style, BoxEdges edges)
    {
        if (style.Radius.Unit == SizeUnit.Auto) { PaintBorder(dc, rect, edges); return; }
        var shape = CssMotion.RoundBox(rect, style.Radius);
        Flush(dc);
        if (edges.Top == edges.Right && edges.Top == edges.Bottom && edges.Top == edges.Left &&
            edges.TopStyle == edges.RightStyle && edges.TopStyle == edges.BottomStyle && edges.TopStyle == edges.LeftStyle &&
            edges.Ink == edges.RightInk && edges.Ink == edges.BottomInk && edges.Ink == edges.LeftInk)
        {
            PaintRounded(shape, edges.Top, edges.Ink, edges.TopStyle);
            return;
        }
        void Side(float width, Color color, byte borderStyle, Rect limit)
        {
            if (width <= 0 || color.IsTransparent || borderStyle == 0) return;
            dc.Save();
            dc.ClipRect(limit);
            PaintRounded(shape, width, color, borderStyle);
            dc.Restore();
        }
        float w = rect.Width / 2, h = rect.Height / 2;
        Side(edges.Top, edges.Ink, edges.TopStyle, new(rect.X, rect.Y, rect.Width, h));
        Side(edges.Bottom, edges.BottomInk, edges.BottomStyle, new(rect.X, rect.Y + h, rect.Width, h));
        Side(edges.Left, edges.LeftInk, edges.LeftStyle, new(rect.X, rect.Y, w, rect.Height));
        Side(edges.Right, edges.RightInk, edges.RightStyle, new(rect.X + w, rect.Y, w, rect.Height));

        void PaintRounded(RoundRect path, float width, Color color, byte borderStyle)
        {
            if (width <= 0 || color.IsTransparent || borderStyle == 0) return;
            if (borderStyle == 4 && width >= 3)
            {
                float line = DoubleStripe(width);
                dc.StrokeRoundRect(path.Inflate(-line / 2), color, new Stroke(line));
                dc.StrokeRoundRect(path.Inflate(-width + line / 2), color, new Stroke(line));
                return;
            }
            if (borderStyle is not (2 or 3))
            {
                dc.StrokeRoundRect(path.Inflate(-width / 2), color, new Stroke(width));
                return;
            }

            float dash = borderStyle == 2 ? width * 3 : Math.Max(float.Epsilon, width * .01f);
            float gap = borderStyle == 2 ? width * 2 : Math.Max(float.Epsilon, width * 2 - dash);
            double step = dash + gap;
            double runs = Math.Ceiling(2 * ((double)rect.Width + rect.Height) / step);
            if (!double.IsFinite(runs) || runs > 4096)
            {
                dc.StrokeRoundRect(path.Inflate(-width / 2), color, new Stroke(width));
                return;
            }
            var cap = borderStyle == 3 ? StrokeCap.Round : StrokeCap.Butt;
            var stroke = new Stroke(width, cap, StrokeJoin.Round, 4, [dash, gap]);
            dc.StrokeRoundRect(path.Inflate(-width / 2), color, stroke);
        }
    }
}
