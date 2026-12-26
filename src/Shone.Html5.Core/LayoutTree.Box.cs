using AwAUI;
using AwAUI.Graphics;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    private static float ClampSize(float content, float basis, BoxSize min, BoxSize max, float inset)
    {
        if (max.Resolve(basis) is float limit) content = Math.Min(content, limit - inset);
        return Math.Max(content, Math.Max(0, (min.Resolve(basis) ?? 0) - inset));
    }

    private static float UsedHeight(in BoxStyle s, float height, float basis)
    {
        float py = s.PaddingTop + s.PaddingBottom;
        return py + ClampSize(height, basis, s.MinHeightSize, s.MaxHeightSize, s.BorderBox ? py : 0);
    }

    private static float MarginOverlap(float previous, float next) =>
        previous > 0 && next > 0 ? Math.Min(previous, next) : previous < 0 && next < 0 ? Math.Max(previous, next) : 0;

    private static float AfterMargin(in Box box)
    {
        float bottom = box.Style.MarginBottom;
        if (box.Flow is not { CollapsedAfter: not 0 } flow) return bottom;
        return bottom + flow.CollapsedAfter - MarginOverlap(bottom, flow.CollapsedAfter);
    }

    private void CollapseDetailsMargin(int id, FlowIndex flow)
    {
        ref readonly var b = ref _boxes[id];
        ref readonly var s = ref b.Style;
        if (s.Display != BoxDisplay.Block || IsFormattingRoot(s) || s.PaddingBottom != 0 || SpecifiedBlockHeight(b) ||
            s.MinHeightSize.Unit is not (SizeUnit.Auto or SizeUnit.Pixels) || s.MinHeightSize.Value != 0 ||
            (uint)b.Owner >= _boxes.Length || _boxes[b.Owner].Flow is IndexedFlow ||
            flow.Rows.Count == 0 || flow.Rows[^1].Inline != null) return;
        ref readonly var last = ref _boxes[flow.Rows[^1].Node];
        if (last.Style.Display == BoxDisplay.Block && !IsFormattingRoot(last.Style))
            flow.CollapsedAfter = AfterMargin(last);
    }

    // Keep offsets relative to the row so a height-only edit can still update
    // the prefix index, including the first legend's overlap with the border.
    private float BlockHeight(FlowIndex flow, int slot, int id, ref Box box)
    {
        float height = OuterHeight(box);
        if (flow.Horizontal || flow is IndexedFlow || box.Flow is TableFlow || box.Style.Display < BoxDisplay.Block) return height;
        // A measured box may now be first, or follow inline text. Restore its own
        // offset rather than retaining the previous layout's collapsed margin.
        float top = box.Style.MarginTop;
        float previous = slot == 0 || top == 0 || flow.Rows[slot - 1].Inline != null
            ? 0 : AfterMargin(_boxes[flow.Rows[slot - 1].Node]);
        float overlap = MarginOverlap(previous, top);
        if (slot == 0 && _dom.Tag(id) == "legend" && _dom.Tag(box.Owner) == "fieldset")
        {
            ref readonly var field = ref _boxes[box.Owner].Style;
            top -= field.PaddingTop;
            overlap = Math.Min(height, field.Flow?.Edges?.Top ?? 0);
            flow.IncludeOverflow(-top + overlap);
        }
        else top -= overlap;
        if (box.Local.Y != top) box.Local = new Rect(box.Local.X, top, box.Local.Width, box.Local.Height);
        return Math.Max(0, height - overlap);
    }

    // Fit a whole number of gaps to each side. Both ends then meet their
    // neighbours, and clipping a paint band never restarts the dash phase.
    private void PaintDashedEdge(DrawingContext dc, Rect strip, bool horizontal, Color color, Rect? clip = null)
    {
        if (strip.IsEmpty || !strip.IsFinite || color.IsTransparent || clip is { } area && !area.Intersects(strip)) return;
        float start = horizontal ? strip.Left : strip.Top;
        float end = horizontal ? strip.Right : strip.Bottom;
        float width = horizontal ? strip.Height : strip.Width;
        double length = end - (double)start;
        double gaps = Math.Round((length - 3 * width) / (5 * width));
        if (gaps < 1 || !double.IsFinite(gaps)) { Fill(dc, strip, color); return; }
        double unit = length / (5 * gaps + 3);
        double step = unit * 5;
        double first = 0, last = gaps;
        if (clip is { } visible)
        {
            first = Math.Max(first, Math.Floor(((horizontal ? visible.Left : visible.Top) - start) / step));
            last = Math.Min(last, Math.Floor(((horizontal ? visible.Right : visible.Bottom) - start) / step));
        }
        if (last - first >= 4096 || start + step == start || first + 1 == first) { Fill(dc, strip, color); return; }
        for (int i = 0; i <= last - first; i++)
        {
            double index = first + i;
            float pos = (float)(start + index * step);
            float stop = index == gaps ? end : (float)(start + index * step + 3 * unit);
            Fill(dc, horizontal ? new Rect(pos, strip.Top, stop - pos, width) :
                new Rect(strip.Left, pos, width, stop - pos), color);
        }
    }

    private static float DoubleStripe(float width) => width < 3 ? width : MathF.Round(width / 3);

    private void PaintBorder(DrawingContext dc, Rect r, BoxEdges edges)
    {
        // With a zero-sized inner box each solid side meets at one point.
        // Transparent adjacent sides contribute geometry even without ink.
        if (r.Width == edges.Left + edges.Right && r.Height == edges.Top + edges.Bottom &&
            edges.TopStyle <= 1 && edges.BottomStyle <= 1 && edges.LeftStyle <= 1 && edges.RightStyle <= 1)
        {
            float cx = r.Left + edges.Left, cy = r.Top + edges.Top;
            Flush(dc);
            if (edges.TopStyle == 1 && edges.Top > 0 && !edges.Ink.IsTransparent) Side(r.Left, r.Top, r.Right, r.Top, edges.Ink);
            if (edges.RightStyle == 1 && edges.Right > 0 && !edges.RightInk.IsTransparent) Side(r.Right, r.Top, r.Right, r.Bottom, edges.RightInk);
            if (edges.BottomStyle == 1 && edges.Bottom > 0 && !edges.BottomInk.IsTransparent) Side(r.Right, r.Bottom, r.Left, r.Bottom, edges.BottomInk);
            if (edges.LeftStyle == 1 && edges.Left > 0 && !edges.LeftInk.IsTransparent) Side(r.Left, r.Bottom, r.Left, r.Top, edges.LeftInk);
            return;

            void Side(float x1, float y1, float x2, float y2, Color color) =>
                dc.FillPath(new PathBuilder().MoveTo(x1, y1).LineTo(x2, y2).LineTo(cx, cy).Close().ToPath(), color);
        }
        float middle = r.Height - edges.Top - edges.Bottom;
        PaintHorizontal(dc, r.Left, r.Top, r.Width, edges.Top, edges.Ink, edges.TopStyle, true);
        PaintHorizontal(dc, r.Left, r.Bottom - edges.Bottom, r.Width, edges.Bottom, edges.BottomInk, edges.BottomStyle, false);
        PaintVertical(dc, r.Left, r.Top + edges.Top, middle, edges.Left, edges.LeftInk, edges.LeftStyle, true);
        PaintVertical(dc, r.Right - edges.Right, r.Top + edges.Top, middle, edges.Right, edges.RightInk, edges.RightStyle, false);

        void PaintHorizontal(DrawingContext dc, float x, float y, float width, float thickness, Color color, byte style, bool topOrLeft)
        {
            if (thickness <= 0 || style == 0) return;
            if (style == 1 || style == 4 && thickness < 3) { Fill(dc, new Rect(x, y, width, thickness), color); return; }
            if (style is >= 5 and <= 8) { PaintRelief(x, y, width, thickness, color, style, topOrLeft, true); return; }
            if (style == 4)
            {
                float line = DoubleStripe(thickness);
                float left = edges.LeftStyle == 4 ? edges.Left - DoubleStripe(edges.Left) : 0;
                float right = edges.RightStyle == 4 ? edges.Right - DoubleStripe(edges.Right) : 0;
                Fill(dc, new Rect(x, topOrLeft ? y : y + thickness - line, width, line), color);
                Fill(dc, new Rect(x + left, topOrLeft ? y + thickness - line : y, width - left - right, line), color);
                return;
            }
            if (style == 3)
            {
                float step = Math.Max(2, thickness * 2), radius = thickness / 2;
                double dotCount = width < thickness ? 1 : 1 + Math.Floor((width - thickness) / (double)step);
                if (dotCount > 4096 || x + step == x) { Fill(dc, new Rect(x, y, width, thickness), color); return; }
                Flush(dc);
                dc.Save();
                dc.ClipRect(new Rect(x, y, width, thickness));
                int dots = (int)dotCount;
                for (int i = 0; i < dots; i++)
                    dc.FillCircle(new Point((float)((double)x + radius + i * (double)step), y + radius), radius, color);
                dc.Restore();
                return;
            }
            PaintDashedEdge(dc, new Rect(x, y, width, thickness), true, color);
        }
        void PaintVertical(DrawingContext dc, float x, float y, float height, float thickness, Color color, byte style, bool topOrLeft)
        {
            if (thickness <= 0 || style == 0) return;
            if (style == 1 || style == 4 && thickness < 3) { Fill(dc, new Rect(x, y, thickness, height), color); return; }
            if (style is >= 5 and <= 8) { PaintRelief(x, y, thickness, height, color, style, topOrLeft, false); return; }
            if (style == 4)
            {
                float line = DoubleStripe(thickness);
                float top = edges.TopStyle == 4 ? edges.Top - DoubleStripe(edges.Top) : 0;
                float bottom = edges.BottomStyle == 4 ? edges.Bottom - DoubleStripe(edges.Bottom) : 0;
                Fill(dc, new Rect(topOrLeft ? x : x + thickness - line, y - top, line, height + top + bottom), color);
                Fill(dc, new Rect(topOrLeft ? x + thickness - line : x, y, line, height), color);
                return;
            }
            if (style == 3)
            {
                float step = Math.Max(2, thickness * 2), radius = thickness / 2;
                double dotCount = height < thickness ? 1 : 1 + Math.Floor((height - thickness) / (double)step);
                if (dotCount > 4096 || y + step == y) { Fill(dc, new Rect(x, y, thickness, height), color); return; }
                Flush(dc);
                dc.Save();
                dc.ClipRect(new Rect(x, y, thickness, height));
                int dots = (int)dotCount;
                for (int i = 0; i < dots; i++)
                    dc.FillCircle(new Point(x + radius, (float)((double)y + radius + i * (double)step)), radius, color);
                dc.Restore();
                return;
            }
            PaintDashedEdge(dc, new Rect(x, y, thickness, height), false, color);
        }

        void PaintRelief(float x, float y, float width, float height, Color color, byte style, bool topOrLeft, bool horizontal)
        {
            Color dark = Shade(color, .6f), light = Shade(color, 1.4f);
            bool grooveOrRidge = style is 5 or 6;
            bool outerDark = style switch
            {
                5 or 7 => topOrLeft,
                _ => !topOrLeft
            };
            float first = grooveOrRidge ? (horizontal ? height : width) / 2 : horizontal ? height : width;
            float second = grooveOrRidge ? (horizontal ? height : width) - first : 0;
            Color outer = outerDark ? dark : light;
            if (horizontal)
            {
                Fill(dc, new Rect(x, y, width, first), outer);
                if (second > 0) Fill(dc, new Rect(x, y + first, width, second), outerDark ? light : dark);
            }
            else
            {
                Fill(dc, new Rect(x, y, first, height), outer);
                if (second > 0) Fill(dc, new Rect(x + first, y, second, height), outerDark ? light : dark);
            }
        }

        static Color Shade(Color color, float factor) => Color.FromRgba(
            (byte)Math.Clamp((int)MathF.Round(color.R * 255 * factor), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(color.G * 255 * factor), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(color.B * 255 * factor), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(color.A * 255), 0, 255));
    }
}
