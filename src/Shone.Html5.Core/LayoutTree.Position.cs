using AwAUI;
using System.Runtime.InteropServices;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    private static BoxPosition Position(in BoxStyle style) => style.Flow?.Position ?? BoxPosition.Static;
    private static bool PositionedContainer(in BoxStyle style) => Position(style) != BoxPosition.Static ||
        style.HasTransform || style.Motion?.Path != null || style.Filter != null || style.BackdropFilter != null;
    private static bool Floating(in BoxStyle style) => style.Flow is { Float: FloatSide.Left or FloatSide.Right,
        Position: not (BoxPosition.Absolute or BoxPosition.Fixed) };

    private void MarkFlow(int parent, BoxPosition position)
    {
        _hasFragments = true;
        if (position == BoxPosition.Absolute)
        {
            // Only flag ancestors between the placeholder and its containing block.
            // A static, even padded, wrapper is not the basis of percentage insets.
            while (parent > 0 && parent != _documentRoot && !PositionedContainer(_boxes[parent].Style))
            {
                _boxes[parent].AbsolutePath = true;
                parent = _dom.FlatParent(parent);
            }
            _boxes[parent].AbsolutePath = true;
        }
        _boxes[parent].Complex = true;
    }

    private static long Layer(in BoxStyle s) => Position(s) != BoxPosition.Static
        ? s.Grid?.ZIndex is < 0 and int z ? z : 3L + (s.Grid?.ZIndex ?? 0)
        : s.HasTransform || s.Motion?.Path != null || s.Filter != null || s.BackdropFilter != null || s.ClipPath != null || s.Mask != null || s.Opacity < 1 ? 3 :
            Floating(s) ? 1 : 0;

    private float ShrinkToFit(int id, float available)
    {
        ref readonly var s = ref _boxes[id].Style;
        if (s.WidthSize.Unit != SizeUnit.Auto || _dom.Tag(id) is "img" or "canvas" or "svg" or "iframe" or "video" || s.Display == BoxDisplay.Table)
            return available;
        var (min, max) = IntrinsicChildren(id);
        float edges = s.PaddingLeft + s.PaddingRight + s.MarginLeft + s.MarginRight;
        return Math.Max(0, Math.Clamp(available - edges, min, max) + edges);
    }

    private void MeasureFixed(int id)
    {
        var origin = MeasurePositioned(id, _viewport.Width, _viewport.Height, 0, 0);
        ref var b = ref _boxes[id];
        b.Local = new Rect(origin.X + b.Style.MarginLeft, origin.Y + b.Style.MarginTop +
            (b.Flow is TableFlow table ? table.CaptionAbove : 0), b.Local.Width, b.Local.Height);
    }

    // CSS Positioned Layout: solve the inset-modified containing block, then
    // distribute the residual space to auto margins. The returned origin excludes margins.
    private Point MeasurePositioned(int id, float width, float height, float staticX, float staticY)
    {
        ref var b = ref _boxes[id];
        ref readonly var s = ref b.Style;
        var p = s.Flow!;
        float? left = p.Left.Resolve(width), right = p.Right.Resolve(width);
        float? top = p.Top.Resolve(height), bottom = p.Bottom.Resolve(height);
        bool replaced = _dom.Tag(id) is "canvas" or "img" or "svg" or "iframe" or "video";
        float available = width;
        if (s.WidthSize.Unit == SizeUnit.Auto && !replaced)
        {
            available = Math.Max(0, width - (left ?? (right == null ? staticX : 0)) - (right ?? 0));
            if (left == null || right == null) available = ShrinkToFit(id, available);
        }
        bool stretch = !replaced && top.HasValue && bottom.HasValue && s.HeightSize.Unit == SizeUnit.Auto;
        Measure(id, available, stretch ? Math.Max(0, height - top!.Value - bottom!.Value) : height,
            stretch ? GridConstraint.Stretch : GridConstraint.None, containingWidth: width);
        float dx = width - b.Local.Width - s.MarginLeft - s.MarginRight;
        float dy = height - OuterHeight(b);
        return new Point(Axis(left, right, staticX, dx, s.AutoMargins, AutoMargin.Left, AutoMargin.Right),
            Axis(top, bottom, staticY, dy, s.AutoMargins, AutoMargin.Top, AutoMargin.Bottom));

        static float Axis(float? start, float? end, float fallback, float space, AutoMargin margins, AutoMargin a, AutoMargin b)
        {
            if (!start.HasValue) return end.HasValue ? space - end.Value : fallback;
            if (!end.HasValue || (margins & a) == 0) return start.Value;
            float rest = space - start.Value - end.Value;
            if ((margins & b) != 0) rest = (a == AutoMargin.Left ? Math.Max(0, rest) : rest) / 2;
            return start.Value + rest;
        }
    }

    private void CollectAbsolute(int owner, int parent, FragmentFlow target, float x, float y)
    {
        ref var wrapper = ref _boxes[parent];
        x += wrapper.Local.X + wrapper.Style.PaddingLeft;
        y += wrapper.Local.Y + wrapper.Style.PaddingTop;
        var source = wrapper.Flow;
        float cursor = 0;
        for (int n = _dom.FlatFirst(parent); n >= 0; n = _dom.FlatNext(n))
        {
            ChargeFlow();
            ref var b = ref _boxes[n];
            if (b.Style.Display == BoxDisplay.None) continue;
            var position = Position(b.Style);
            if (position == BoxPosition.Absolute)
            {
                b.Owner = owner;
                b.Slot = target.Rows.Count;
                b.Inline = false;
                target.Add(new() { Node = n }, x, y + cursor, Layer(b.Style));
            }
            else if (!b.Style.Fixed && source != null && b.Slot < source.Rows.Count)
            {
                float top = source.Top(b.Slot);
                if (b.AbsolutePath && !PositionedContainer(b.Style))
                    CollectAbsolute(owner, n, target, x + source.Left(b.Slot), y + top);
                if (!Floating(b.Style)) cursor = top + source.Rows[b.Slot].Height;
            }
        }
    }

    private void PlacePositioned(int owner, FragmentFlow flow, float width, float height, bool definite)
    {
        ref readonly var parent = ref _boxes[owner].Style;
        float cw = width + parent.PaddingLeft + parent.PaddingRight;
        float ch = owner == _documentRoot ? _viewport.Height : height + parent.PaddingTop + parent.PaddingBottom;
        var offsets = CollectionsMarshal.AsSpan(flow.Offsets);
        for (int i = 0; i < offsets.Length; i++)
        {
            var row = flow.Rows[i];
            if (row.Inline != null) continue;
            ref readonly var s = ref _boxes[row.Node].Style;
            ref var pt = ref offsets[i];
            if (Position(s) == BoxPosition.Absolute)
            {
                var origin = MeasurePositioned(row.Node, cw, ch, pt.X + parent.PaddingLeft, pt.Y + parent.PaddingTop);
                pt.X = origin.X - parent.PaddingLeft;
                pt.Y = origin.Y - parent.PaddingTop;
            }
            else if (s.Flow is { Position: BoxPosition.Relative } relative)
            {
                pt.X += relative.Left.Resolve(width) ?? -relative.Right.Resolve(width) ?? 0;
                pt.Y += relative.Top.Resolve(definite ? height : 0) ?? -relative.Bottom.Resolve(definite ? height : 0) ?? 0;
            }
        }
    }

    // Clamp at consumption time. Scrolling does not mutate layout or rebuild the index.
    private Point StickyShift(int id, FlowIndex flow, float x, float y, Rect? ancestorPort = null)
    {
        ref var box = ref _boxes[id];
        if (box.Style.Flow is not { Position: BoxPosition.Sticky } sticky || flow is not IndexedFlow) return default;
        ref var owner = ref _boxes[box.Owner];
        float width = owner.Local.Width - owner.Style.PaddingLeft - owner.Style.PaddingRight;
        float height = owner.Local.Height - owner.Style.PaddingTop - owner.Style.PaddingBottom;
        // A scroll container's content extends past its own padding box.
        if (flow is FragmentFlow fragments) height = Math.Max(height, fragments.ContentHeight);
        else height = Math.Max(height, flow.Total);
        if (sticky.Left.Unit != SizeUnit.Auto || sticky.Right.Unit != SizeUnit.Auto)
            width = Math.Max(width, flow is FragmentFlow f ? f.ContentWidth : width);
        var port = ancestorPort ?? Screen;
        for (int p = ancestorPort.HasValue ? 0 : box.Owner, budget = _boxes.Length;
            p > 0 && p != _html && p != _documentRoot && budget-- > 0; p = _boxes[p].Owner)
        {
            if ((uint)p >= _boxes.Length) return default;
            if (_boxes[p].Style.Overflow >= OverflowMode.Hidden) { port = ScrollPort(p); break; }
            if (_boxes[p].Style.Fixed || _boxes[p].Owner == p) break;
        }
        if ((uint)box.Slot >= flow.Rows.Count) return default;
        float left = flow.Left(box.Slot) + box.Local.X, top = flow.Top(box.Slot) + box.Local.Y;
        return new Point(
            ClampSticky(sticky.Left, sticky.Right, port.Left, port.Width, x + left, box.Local.Width,
                box.Style.MarginLeft - left, width - left - box.Local.Width - box.Style.MarginRight),
            ClampSticky(sticky.Top, sticky.Bottom, port.Top, port.Height, y + top, box.Local.Height,
                box.Style.MarginTop - top, height - top - box.Local.Height - box.Style.MarginBottom));

        static float ClampSticky(BoxSize start, BoxSize end, float edge, float length, float position,
            float size, float minimum, float maximum)
        {
            float shift = 0;
            if (end.Resolve(length) is float after)
                shift = Math.Min(0, edge + length - after - position - size);
            if (start.Resolve(length) is float before)
                shift = Math.Max(shift, edge + before - position);
            return Math.Clamp(shift, Math.Min(0, minimum), Math.Max(0, maximum));
        }
    }
}
