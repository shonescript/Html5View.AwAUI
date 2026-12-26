using AwAUI;
using AwAUI.Text;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    // Geometry is in the control's untransformed coordinates. The list box
    // scrolls in whole rows, but exposes CSS pixels to the shared scrollbar.
    private readonly record struct VerticalBarGeometry(Rect Bounds, float Range, float Offset, float Step)
    {
        internal float Button => Math.Min(Bounds.Width, Bounds.Height / 3);
        private float Track => Bounds.Height - 2 * Button;
        internal float Thumb => Math.Clamp(Track * Bounds.Height / (Bounds.Height + Range),
            Math.Min(8, Track * .75f), Track);
        internal float Travel => Track - Thumb;
        internal float ThumbTop => Bounds.Top + Button + Travel * Math.Clamp(Offset / Range, 0, 1);
    }

    private static float ScrollBarWidth(in BoxStyle style) => style.Options?.Get("scrollbar-width") switch
    {
        "none" => 0, "thin" => 8, _ => 16
    };

    private static float ListScrollBarWidth(in BoxStyle style) => Math.Min(15, ScrollBarWidth(style));

    // Keep the outer box fixed. Only rewrap the shaped paragraph when its
    // actual height requires the scrollbar, before deriving glyph hit regions.
    private void ReserveScrollBarForText(int id, TextLayout text, ref float width, float height)
    {
        if (id == _documentRoot || id == _html || width <= 0) return;
        ref readonly var box = ref _boxes[id];
        ref readonly var style = ref box.Style;
        if (style.Options?.Get("scrollbar-gutter") is "stable" or "stable both-edges" or "both-edges stable") return;
        float gutter = ScrollBarWidth(style);
        if (gutter <= 0) return;
        if (style.OverflowY == OverflowMode.Auto)
        {
            float limit = SpecifiedBlockHeight(box) ? height :
                UsedBlockHeight(box, text.Height) - style.PaddingTop - style.PaddingBottom;
            if (text.Height <= limit + .01f) return;
        }
        width = Math.Max(0, width - gutter);
        text.Layout(width);
    }

    private VerticalBarGeometry VerticalBar(int id, Rect port)
    {
        if (port.IsEmpty || id == _html || id == _documentRoot) return default;
        ref readonly var box = ref _boxes[id];
        bool select = _visibleOptions.TryGetValue(id, out var options);
        float width = Math.Min(select ? ListScrollBarWidth(box.Style) : ScrollBarWidth(box.Style), port.Width);
        if (width <= 0) return default;
        var bar = new Rect(port.Right - width, port.Top, width, port.Height);
        if (options != null)
        {
            int rows = SelectRows(id);
            if (!IsListBox(id, rows)) return default;
            float line = SelectRowHeight(box.Style);
            return new(bar, Math.Max(0, options.Count - rows) * line, _selectStart.GetValueOrDefault(id) * line, line);
        }
        float range = MeasuredScrollExtent(box) - box.Local.Height;
        if (range <= 0 && box.Style.OverflowY != OverflowMode.Scroll) return default;
        return new(bar, range, ScrollOffset(id), Math.Min(port.Height, 40));
    }

    private VerticalBarGeometry ControlBar(int id)
    {
        ref readonly var style = ref _boxes[id].Style;
        var rect = Bounds(id);
        var port = _dom.Tag(id) == "select"
            ? new Rect(rect.Left + style.PaddingLeft, rect.Top + style.PaddingTop,
                Math.Max(0, rect.Width - style.PaddingLeft - style.PaddingRight),
                Math.Max(0, rect.Height - style.PaddingTop - style.PaddingBottom))
            : PaddingPort(rect, style);
        return VerticalBar(id, port);
    }

    // A negative grab means a track or arrow click. Capture the press even on
    // an inactive bar to avoid selecting an option beneath it on pointerup.
    internal readonly record struct ScrollBarDrag(int Node, float Grab);

    internal ScrollBarDrag? PressScrollBar(int id, Point point)
    {
        if (id <= 0 || _boxes[id].Style.OverflowY < OverflowMode.Auto && (_dom.Tag(id) != "select" || IsDropdown(id)) ||
            !InversePoint(VisualMatrix(id), ref point)) return null;
        var bar = ControlBar(id);
        if (bar.Bounds.IsEmpty || !bar.Bounds.Contains(point)) return null;
        if (bar.Range <= 0 || _dom.Tag(id) == "select" && _dom.Disabled(id)) return new(id, -1);
        float delta;
        if (point.Y < bar.Bounds.Top + bar.Button) delta = -bar.Step;
        else if (point.Y >= bar.Bounds.Bottom - bar.Button) delta = bar.Step;
        else if (point.Y < bar.ThumbTop) delta = -bar.Bounds.Height * .875f;
        else if (point.Y >= bar.ThumbTop + bar.Thumb) delta = bar.Bounds.Height * .875f;
        else return new(id, point.Y - bar.ThumbTop);
        ScrollElement(id, bar.Offset + delta);
        return new(id, -1);
    }

    internal void DragScrollBar(ScrollBarDrag drag, Point point)
    {
        int id = drag.Node;
        if (drag.Grab < 0 || !_dom.ComposedConnected(id)) return;
        Ensure(true);
        if (!HasBox(id) || (_dom.Tag(id) == "select" ? _dom.Disabled(id) : _boxes[id].Style.OverflowY < OverflowMode.Auto) ||
            !InversePoint(VisualMatrix(id), ref point)) return;
        var bar = ControlBar(id);
        if (bar.Range <= 0 || bar.Travel <= 0) return;
        float fraction = Math.Clamp((point.Y - bar.Bounds.Top - bar.Button - drag.Grab) / bar.Travel, 0, 1);
        ScrollElement(id, ScrollLeft(id), fraction * bar.Range, snap: false);
    }
}
