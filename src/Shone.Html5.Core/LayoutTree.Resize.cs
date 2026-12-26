using System.Numerics;
using AwAUI;
using AwAUI.Graphics;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    internal readonly record struct ResizeDrag(int Node, Size Initial, Matrix3x2 Inverse, int Horizontal, bool Vertical);

    // Picking and painting share the padding-box corner, before transforms.
    private Rect ResizeGrip(int id, Rect rect, in BoxStyle s)
    {
        if (s.Resize == CssResize.None || s.Invisible || s.Inert || id == _html || id == _documentRoot ||
            s.Display is BoxDisplay.Inline or BoxDisplay.Contents or BoxDisplay.None ||
            s.Overflow < OverflowMode.Hidden && _dom.Tag(id) is not ("textarea" or "img" or "iframe" or "video" or "canvas"))
            return default;
        var port = PaddingPort(rect, s);
        float side = Math.Min(14, Math.Min(port.Width, port.Height));
        if (side < 5) return default;
        return new Rect(s.Options?.Get("direction") == "rtl" ? port.Left : port.Right - side,
            port.Bottom - side, side, side);
    }

    private void PaintResizeGrip(DrawingContext dc, int id, Rect rect, in BoxStyle s, Rect clip)
    {
        var grip = ResizeGrip(id, rect, s);
        if (grip.IsEmpty || !grip.Intersects(clip)) return;
        bool rtl = s.Options?.Get("direction") == "rtl";
        var ink = Color.FromRgb(128, 128, 128);
        _paintedBottom = Math.Max(_paintedBottom, grip.Bottom);
        for (int y = 2; y < grip.Height - 1; y += 3)
            for (int x = 2; x + y < grip.Width; x += 3)
                Fill(dc, new Rect(rtl ? grip.Left + x : grip.Right - x - 1.5f, grip.Bottom - y - 1.5f, 1.5f, 1.5f), ink);
    }

    internal ResizeDrag? PickResizeGrip(int id, Point point)
    {
        if (id <= 0) return null;
        ref readonly var s = ref _boxes[id].Style;
        if (s.Resize == CssResize.None || !TryInverse(VisualMatrix(id), out var inverse)) return null;
        var local = Vector2.Transform(new Vector2(point.X, point.Y), inverse);
        var rect = Bounds(id);
        var grip = ResizeGrip(id, rect, s);
        if (grip.IsEmpty || !grip.Contains(new Point(local.X, local.Y))) return null;
        bool vertical = s.Visual?.Vertical == true;
        bool x = s.Resize is CssResize.Both or CssResize.Horizontal || s.Resize == (vertical ? CssResize.Block : CssResize.Inline);
        bool y = s.Resize is CssResize.Both or CssResize.Vertical || s.Resize == (vertical ? CssResize.Inline : CssResize.Block);
        var initial = s.BorderBox ? rect.Size : new Size(Math.Max(0, rect.Width - s.PaddingLeft - s.PaddingRight),
            Math.Max(0, rect.Height - s.PaddingTop - s.PaddingBottom));
        return new(id, initial, inverse, !x ? 0 : s.Options?.Get("direction") == "rtl" ? -1 : 1, y);
    }

    internal bool DragResizeGrip(ResizeDrag drag, Point origin, Point point)
    {
        if (!_dom.ComposedConnected(drag.Node) || _boxes[drag.Node].Style.Resize == CssResize.None) return false;
        var delta = Vector2.TransformNormal(new Vector2(point.X - origin.X, point.Y - origin.Y), drag.Inverse);
        if (!float.IsFinite(delta.X) || !float.IsFinite(delta.Y)) return false;
        string? before = _dom.Attribute(drag.Node, "style"), css = before;
        if (drag.Horizontal != 0)
            css = CssCascade.SetProperty(css, "width", LengthText(drag.Initial.Width + delta.X * drag.Horizontal));
        if (drag.Vertical)
            css = CssCascade.SetProperty(css, "height", LengthText(drag.Initial.Height + delta.Y));
        if (css == before) return false;
        _dom.SetAttribute(drag.Node, "style", css);
        return true;

        static string LengthText(float size) => FormattableString.Invariant($"{Math.Clamp(size, 0, 16_777_216):0.###}px");
    }
}
