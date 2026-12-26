using AwAUI;
using AwAUI.Graphics;
using AwAUI.Text;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    private static Rect EffectBounds(Rect rect, in BoxStyle style)
    {
        var bounds = style.Shadow.Bounds(rect);
        if (style.TextShadow.Enabled) bounds = bounds.Union(style.TextShadow.Bounds(rect));
        if (style.OutlineExtent > 0) bounds = bounds.Union(rect.Inflate(style.OutlineExtent));
        return bounds;
    }

    private static float EffectOverflow(in BoxStyle style)
    {
        float size = style.OutlineExtent;
        if (style.Shadow.Enabled) size = Math.Max(size, style.Shadow.VerticalOverflow);
        if (style.TextShadow.Enabled)
            size = Math.Max(size, Math.Abs(style.TextShadow.Y) + style.TextShadow.Outset);
        return size;
    }

    private void PaintShadow(DrawingContext dc, Rect rect, in BoxStyle style, bool inset)
    {
        if (rect.IsEmpty ||
            style.Display is BoxDisplay.Row or BoxDisplay.RowGroup or BoxDisplay.HeaderGroup or BoxDisplay.FooterGroup) return;
        var radius = style.Radius;
        PaintLayer(style.Shadow);

        void PaintLayer(BoxShadow shadow)
        {
            var effect = shadow.Effect;
            if (effect?.Behind is { } behind) PaintLayer(behind);
            if ((effect?.Inset == true) != inset || shadow.Color.IsTransparent) return;
            _paintedBottom = Math.Max(_paintedBottom, rect.Bottom + (inset ? 0 : Math.Max(0, shadow.Y + shadow.Outset)));
            Flush(dc);
            dc.DrawBoxShadow(CssMotion.RoundBox(rect, radius), new AwAUI.Graphics.BoxShadow(
                shadow.X, shadow.Y, effect?.Blur ?? 0, effect?.Spread ?? 0, shadow.Color, inset));
        }
    }

    // Painting only reads geometry and never realizes deferred text.
    private void PaintVerticalScrollBar(DrawingContext dc, int id, Rect port, Rect clip)
    {
        var geometry = VerticalBar(id, port);
        var bar = geometry.Bounds;
        if (bar.IsEmpty || !bar.Intersects(clip)) return;
        var options = _boxes[id].Style.Options;
        _paintedBottom = Math.Max(_paintedBottom, bar.Bottom);
        Fill(dc, bar, options?.Ink("scrollbar-color",1) ?? Color.FromRgb(240, 240, 240));
        var ink = options?.Ink("scrollbar-color") ?? Color.FromRgb(139, 139, 139);
        float center = bar.Left + bar.Width / 2;
        float unit = geometry.Button / 16;
        for (int row = 0; row < 4; row++)
        {
            float radius = (1 + row) * unit;
            float offset = (6 + row) * unit;
            Fill(dc, new Rect(center - radius, bar.Top + offset, 2 * radius, unit), ink);
            Fill(dc, new Rect(center - radius, bar.Bottom - offset - unit, 2 * radius, unit), ink);
        }
        if (geometry.Range <= 0) return;
        float inset = bar.Width * .125f;
        Fill(dc, new Rect(bar.Left + inset, geometry.ThumbTop, bar.Width - 2 * inset, geometry.Thumb), ink);
    }

    private void PaintDecoration(DrawingContext dc, in BoxStyle style, Rect line, Rect clip)
    {
        Color ink = style.DecorationColor;
        if (ink.IsTransparent || line.IsEmpty) return;
        float t = line.Height;
        if (style.DecorationStyle is TextDecorationStyle.Solid or TextDecorationStyle.Double)
        {
            Fill(dc, line, ink);
            if (style.DecorationStyle == TextDecorationStyle.Double) Fill(dc, line.Offset(0, 2 * t), ink);
            return;
        }
        if (!line.Inflate(3 * t).Intersects(clip)) return;
        bool wave = style.DecorationStyle == TextDecorationStyle.Wavy;
        bool dots = style.DecorationStyle == TextDecorationStyle.Dotted;
        float step = (dots ? 2 : wave ? 4 : 6) * t;
        int first = Math.Max(0, (int)Math.Floor((clip.Left - line.Left - t) / step));
        float end = Math.Min(line.Right, clip.Right + t);
        float y = line.Top + t / 2;
        float start = line.Left + first * step;
        if (start >= end) return;
        if (!wave)
        {
            float dash = dots ? t : 3 * t;
            for (int i = 0; i < 4096 && start + i * step < end; i++)
            {
                float x = start + i * step;
                Fill(dc, new Rect(x, line.Top, Math.Min(dash, line.Right - x), t), ink);
            }
            return;
        }
        var path = new PathBuilder().MoveTo(start, y);
        for (int i = 0; i < 4096 && start + i * step < end; i++)
        {
            float x = start + i * step;
            float part = Math.Min(step, line.Right - x);
            float amplitude = ((first + i) % 2 == 0 ? -1 : 1) * part * .75f;
            path.QuadTo(new Point(x + part / 2, y + amplitude), new Point(x + part, y));
        }
        Flush(dc);
        dc.StrokePath(path.ToPath(), ink, new Stroke(t, join: StrokeJoin.Round));
    }

    private void PaintOutline(DrawingContext dc, Rect rect, in BoxStyle style, Rect clip)
    {
        float width = style.OutlineWidth;
        var color = style.OutlineColor;
        if (width <= 0 || color.IsTransparent || rect.IsEmpty) return;
        var inner = rect.Inflate(Math.Max(style.OutlineOffset, -.5f * Math.Min(rect.Width, rect.Height)));
        var outer = inner.Inflate(width);
        if (!outer.Intersects(clip)) return;
        _paintedBottom = Math.Max(_paintedBottom, outer.Bottom);
        var stroke = style.OutlineStyle;
        if (stroke == OutlineStroke.Double && width >= 3)
        {
            float line = DoubleStripe(width);
            Ring(outer, line);
            Ring(inner.Inflate(line), line);
            return;
        }
        void Ring(Rect frame, float line)
        {
            Fill(dc, new Rect(frame.X, frame.Y, frame.Width, line), color);
            Fill(dc, new Rect(frame.X, frame.Bottom - line, frame.Width, line), color);
            Fill(dc, new Rect(frame.X, frame.Y + line, line, frame.Height - 2 * line), color);
            Fill(dc, new Rect(frame.Right - line, frame.Y + line, line, frame.Height - 2 * line), color);
        }
        float dash = stroke == OutlineStroke.Dotted ? width : 0;
        Edge(new(outer.Left, outer.Top, outer.Width, width), true);
        Edge(new(outer.Left, inner.Bottom, outer.Width, width), true);
        Edge(new(outer.Left, inner.Top, width, inner.Height), false);
        Edge(new(inner.Right, inner.Top, width, inner.Height), false);

        void Edge(Rect strip, bool horizontal)
        {
            if (!strip.Intersects(clip)) return;
            if (stroke == OutlineStroke.Dashed) { PaintDashedEdge(dc, strip, horizontal, color, clip); return; }
            if (dash == 0) { Fill(dc, strip, color); return; }
            // Preserve the phase across tiles and skip all off-screen dashes.
            float start = horizontal ? strip.Left : strip.Top;
            float end = horizontal ? strip.Right : strip.Bottom;
            float low = Math.Max(start, horizontal ? clip.Left : clip.Top);
            float high = Math.Min(end, horizontal ? clip.Right : clip.Bottom);
            double step = 2d * dash;
            double first = start + Math.Floor((low - start) / step) * step;
            for (int i = 0; i < 4096; i++)
            {
                float pos = (float)(first + i * step);
                if (pos >= high) break;
                float length = Math.Min(end - pos, dash);
                Fill(dc, horizontal ? new Rect(pos, strip.Top, length, width) :
                    new Rect(strip.Left, pos, width, length), color);
            }
        }
    }
}
