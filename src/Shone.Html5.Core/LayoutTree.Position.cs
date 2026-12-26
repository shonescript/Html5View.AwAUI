using AwAUI;
using System.Runtime.InteropServices;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    private static BoxPosition Position(in BoxStyle style) => style.Flow?.Position ?? BoxPosition.Static;
    private static bool PositionedContainer(in BoxStyle style) => Position(style) != BoxPosition.Static || FixedContainer(style);
    private static bool FixedContainer(in BoxStyle style) =>
        style.HasTransform || style.Motion?.Path != null || style.Filter != null || style.BackdropFilter != null ||
        style.Options is { } o && (o.ContainsLayout || o.PreparesTransform || o.Perspective.HasValue ||
            o.Get("transform-style") == "preserve-3d");
    private static bool Floating(in BoxStyle style) => style.Flow is { Float: FloatSide.Left or FloatSide.Right,
        Position: not (BoxPosition.Absolute or BoxPosition.Fixed) };

    private BoxStyle LocalizeFixed(BoxStyle style, int parent)
    {
        for (int ancestor = parent; ancestor > 0 && ancestor != _documentRoot; ancestor = _dom.FlatParent(ancestor))
        {
            if (!FixedContainer(_boxes[ancestor].Style)) continue;
            return style with { Flow = style.Flow! with { Position = BoxPosition.Absolute, FixedOwner = ancestor } };
        }
        return style;
    }

    private void MarkFlow(int parent, BoxPosition position, int fixedOwner = -1)
    {
        _hasFragments = true;
        if (position == BoxPosition.Absolute)
        {
            // Only flag ancestors between the placeholder and its containing block.
            // A static, even padded, wrapper is not the basis of percentage insets.
            while (parent > 0 && parent != _documentRoot &&
                (fixedOwner >= 0 ? parent != fixedOwner : !PositionedContainer(_boxes[parent].Style)))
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
        : FixedContainer(s) || s.ClipPath != null || s.Mask != null || s.Opacity < 1 || s.Visual?.Isolated == true ? 3 :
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

    private readonly Dictionary<int, Point> _fixedOrigins = [];
    private static bool NeedsStaticPosition(in BoxStyle style) => style.Flow is { } p &&
        (p.Left.Unit == SizeUnit.Auto && p.Right.Unit == SizeUnit.Auto ||
         p.Top.Unit == SizeUnit.Auto && p.Bottom.Unit == SizeUnit.Auto);

    // Auto insets refer to the placeholder in normal flow. Resolve it only
    // once the containing rows, including bottom-aligned ancestors, are placed.
    private Point FixedPlaceholder(int id)
    {
        ref readonly var box = ref _boxes[id];
        int owner = box.Owner;
        if ((uint)owner >= _boxes.Length || owner == id || !NeedsStaticPosition(box.Style) ||
            _dom.PopoverOpen(id) || _dom.Modal(id)) return default;
        ref readonly var parent = ref _boxes[owner];
        if (parent.Flow is not { } flow) return default;
        Point offset = default;
        if (flow is FragmentFlow) _fixedOrigins.TryGetValue(id, out offset);
        else if (flow is not IndexedFlow && (uint)box.Slot <= flow.Rows.Count)
            offset = StaticPosition(box.Style, flow, box.Slot - 1, flow.Top(box.Slot));
        // A viewport-fixed box uses the original, unscrolled document position.
        var rect = Bounds(owner);
        for (int n = owner; n != _documentRoot && n > 0; n = _dom.FlatParent(n))
        {
            if (_boxes[n].Style.Fixed) return Origin(rect);
            if (n != owner) rect = rect.Offset(ScrollLeft(n), ScrollOffset(n));
        }
        return Origin(rect.Offset(ScrollX, ScrollY));

        Point Origin(Rect bounds) => new(bounds.X + _boxes[owner].Style.PaddingLeft + offset.X,
            bounds.Y + _boxes[owner].Style.PaddingTop + flow.ContentOffset + offset.Y);
    }

    private void MeasureFixed(int id, Point placeholder = default)
    {
        var origin = MeasurePositioned(id, _viewport.Width, _viewport.Height, placeholder.X, placeholder.Y);
        ref var b = ref _boxes[id];
        b.Local = new Rect(origin.X + b.Style.MarginLeft, origin.Y + b.Style.MarginTop +
            (b.Flow is TableFlow table ? table.CaptionAbove : 0), b.Local.Width, b.Local.Height);
    }

    private readonly HashSet<int> _anchorCandidates = [];

    // Work in the containing block's padding coordinates. While the owner is
    // being measured its own box has not yet been inserted in its parent's flow.
    private Rect? AnchorRect(int id, string? name, float width, float height)
    {
        if (name is null or "auto") return null;
        ref readonly var target = ref _boxes[id];
        int owner = target.Owner, found = -1;
        foreach (int candidate in _anchorCandidates)
        {
            ChargeFlow();
            if (candidate == id || (uint)candidate >= _boxes.Length) continue;
            ref readonly var box = ref _boxes[candidate];
            if ((!box.Inline && !box.Measured) || box.Style.Options?.Get("anchor-name") is not { } names ||
                names != name && (!names.Contains(',') || !names.Split(',', StringSplitOptions.TrimEntries).Contains(name)) ||
                !HasBox(candidate) || _dom.ShadowScope(candidate) != _dom.ShadowScope(id)) continue;
            int position = _dom.DocumentPosition(candidate, id);
            if ((position & 9) != 0 || (position & 4) == 0 && Position(box.Style) is BoxPosition.Absolute or BoxPosition.Fixed)
                continue;
            if (found < 0 || (_dom.DocumentPosition(found, candidate) & 4) != 0) found = candidate;
        }
        if (found < 0) return null;
        if (target.Style.Fixed) return Bounds(found);
        if (found == owner) return new Rect(0, 0, width, height);
        var rect = _boxes[found].Local;
        for (int n = found, remaining = _boxes.Length; remaining > 0; remaining--)
        {
            ref readonly var box = ref _boxes[n];
            if (n == box.Owner || (uint)box.Owner >= _boxes.Length || box.Style.Fixed) break;
            ref readonly var parent = ref _boxes[box.Owner];
            var flow = parent.Flow;
            if (flow == null || (uint)box.Slot >= flow.Rows.Count)
            {
                if (box.Owner != owner || !IsFlex(parent.Style.Display)) break;
                return rect.Offset(parent.Style.PaddingLeft, parent.Style.PaddingTop);
            }
            rect = rect.Offset(parent.Style.PaddingLeft + flow.Left(box.Slot),
                parent.Style.PaddingTop + flow.ContentOffset + flow.Top(box.Slot));
            if (box.Owner == owner) return rect;
            rect = rect.Offset(parent.Local.X, parent.Local.Y);
            n = box.Owner;
        }
        // An anchor in a separate, already laid out subtree.
        if (!_boxes[owner].Measured || _boxes[owner].Local.IsEmpty) return null;
        var reference = Bounds(owner);
        return Bounds(found).Offset(-reference.X, -reference.Y);
    }

    private float? AnchorInset(int id, string property, float width, float height, float? inset,
        string? defaultName, Rect? defaultAnchor)
    {
        ref readonly var style = ref _boxes[id].Style;
        if (style.Options?.Get(property) is not { } value ||
            !CssCascade.AnchorParts(value, out var name, out var side, out var fallback, style.FontSize)) return inset;
        bool horizontal = property is "left" or "right", end = property is "right" or "bottom";
        float size = horizontal ? width : height;
        var anchor = name == null || name == defaultName ? defaultAnchor : AnchorRect(id, name, width, height);
        if (anchor is not { } r || horizontal && side is "top" or "bottom" || !horizontal && side is "left" or "right")
            return fallback.Resolve(size);
        float start = horizontal ? r.Left : r.Top, extent = horizontal ? r.Width : r.Height;
        bool reverse = horizontal && style.Options?.Get("direction") == "rtl";
        float point = side switch
        {
            "right" or "bottom" => start + extent,
            "center" => start + extent / 2,
            "start" when reverse => start + extent,
            "end" when !reverse => start + extent,
            "inside" when end => start + extent,
            "outside" when !end => start + extent,
            _ => start
        };
        return end ? size - point : point;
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
        float? centerX = null, centerY = null;
        if (s.Options is { AnchorDependent: true } options)
        {
            var name = options.Get("position-anchor");
            var anchor = AnchorRect(id, name, width, height);
            left = AnchorInset(id, "left", width, height, left, name, anchor);
            right = AnchorInset(id, "right", width, height, right, name, anchor);
            top = AnchorInset(id, "top", width, height, top, name, anchor);
            bottom = AnchorInset(id, "bottom", width, height, bottom, name, anchor);
            if (anchor is { } r && options.Get("position-area") is { } area && area != "none")
            {
                if (left == null && right == null)
                {
                    if (area.Contains("left", StringComparison.Ordinal)) right = width - r.Left;
                    else if (area.Contains("right", StringComparison.Ordinal)) left = r.Right;
                    else { centerX = r.Left + r.Width / 2; staticX = 0; }
                }
                if (top == null && bottom == null)
                {
                    if (area.Contains("top", StringComparison.Ordinal)) bottom = height - r.Top;
                    else if (area.Contains("bottom", StringComparison.Ordinal)) top = r.Bottom;
                    else centerY = r.Top + r.Height / 2;
                }
            }
        }
        if (_dom.PopoverOpen(id) || _dom.Modal(id))
        {
            if (!left.HasValue && !right.HasValue) centerX ??= width / 2;
            if (!top.HasValue && !bottom.HasValue) centerY ??= height / 2;
        }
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
        if (centerX.HasValue) staticX = centerX.Value - (width - dx) / 2;
        if (centerY.HasValue) staticY = centerY.Value - (height - dy) / 2;
        if (left.HasValue && right.HasValue && s.WidthSize.Unit != SizeUnit.Auto &&
            s.Options?.Get("direction") == "rtl" && (s.AutoMargins & (AutoMargin.Left | AutoMargin.Right)) == 0) left = null;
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

    private static Point StaticPosition(in BoxStyle style, FlowIndex? flow, int inlineSlot, float cursor)
    {
        if (style.Flow?.InlineStaticPosition == true && flow != null && (uint)inlineSlot < flow.Rows.Count &&
            flow.Rows[inlineSlot].Inline is { Layout.LineCount: > 0 } paragraph)
        {
            var line = paragraph.Layout.GetLine(paragraph.Layout.LineCount - 1);
            return new(flow.Left(inlineSlot) + line.Left + line.Width, flow.Top(inlineSlot) + line.Top - paragraph.TrimTop);
        }
        return new(0, cursor);
    }

    private void CollectAbsolute(int owner, int parent, FragmentFlow target, float x, float y, bool onlyFixed = false)
    {
        ref var wrapper = ref _boxes[parent];
        onlyFixed |= PositionedContainer(wrapper.Style);
        x += wrapper.Local.X + wrapper.Style.PaddingLeft;
        y += wrapper.Local.Y + wrapper.Style.PaddingTop;
        var source = wrapper.Flow;
        float cursor = 0;
        int inlineSlot = -1;
        for (int n = _dom.FlatFirst(parent); n >= 0; n = _dom.FlatNext(n))
        {
            ChargeFlow();
            ref var b = ref _boxes[n];
            if (b.Style.Display == BoxDisplay.None) continue;
            var position = Position(b.Style);
            if (position == BoxPosition.Absolute)
            {
                if (b.Style.Flow!.FixedOwner is >= 0 and var fixedOwner ? fixedOwner != owner : onlyFixed) continue;
                b.Owner = owner;
                b.Slot = target.Rows.Count;
                b.Inline = false;
                var origin = StaticPosition(b.Style, source, inlineSlot, cursor);
                target.Add(new() { Node = n }, x + origin.X, y + origin.Y, Layer(b.Style));
            }
            else if (!b.Style.Fixed && source != null && (uint)b.Slot < source.Rows.Count)
            {
                float top = source.Top(b.Slot);
                if (b.AbsolutePath && !FixedContainer(b.Style))
                    CollectAbsolute(owner, n, target, x + source.Left(b.Slot), y + top, onlyFixed);
                if (!Floating(b.Style))
                {
                    var row = source.Rows[b.Slot];
                    if (row.Inline == null && row.Node != n) continue;
                    cursor = top + row.Height;
                    inlineSlot = row.Inline != null ? b.Slot : -1;
                }
            }
        }
    }

    private FragmentFlow? _absoluteScratch;

    // A positioned flex/grid container can be the containing block of an
    // absolute descendant inside a static item. Its static position depends
    // on that item's final position, but it never contributes to track sizing.
    private bool CollectIndexedOverlays(int owner, List<GridItem> items, float width, float height)
    {
        ref readonly var container = ref _boxes[owner];
        if (!container.AbsolutePath || !PositionedContainer(container.Style)) return false;
        FragmentFlow? target = null;
        foreach (ref readonly var item in CollectionsMarshal.AsSpan(items))
        {
            ref readonly var child = ref _boxes[item.Id];
            if (!child.AbsolutePath || FixedContainer(child.Style)) continue;
            if (target == null)
            {
                target = _absoluteScratch ?? new FragmentFlow();
                _absoluteScratch = null;
                target.Start();
            }
            CollectAbsolute(owner, item.Id, target, 0, 0);
        }
        if (target == null) return false;
        int count = target.Rows.Count;
        for (int i = 0; i < count; i++)
        {
            int id = target.Rows[i].Node;
            var origin = target.Offsets[i];
            PlaceIndexedOverlay(owner, id, width, height, origin.X, origin.Y);
            items.Add(new() { Id = id, Sequence = items.Count, Style = _boxes[id].Style.Grid ?? GridStyle.Default });
        }
        if (target.Rows.Capacity <= 4096)
        {
            target.Start();
            _absoluteScratch = target;
        }
        return count != 0;
    }

    private void PlaceIndexedOverlay(int id, int child, float width, float height, float staticX = 0, float staticY = 0)
    {
        ref readonly var parent = ref _boxes[id].Style;
        ref var box = ref _boxes[child];
        box.Owner = id;
        var origin = MeasurePositioned(child, width + parent.PaddingLeft + parent.PaddingRight,
            height + parent.PaddingTop + parent.PaddingBottom, staticX + parent.PaddingLeft, staticY + parent.PaddingTop);
        box.Local = new Rect(origin.X - parent.PaddingLeft + box.Style.MarginLeft,
            origin.Y - parent.PaddingTop + box.Style.MarginTop, box.Local.Width, box.Local.Height);
    }

    private float IndexLayers(int owner, IndexedFlow flow, Span<GridItem> items, float height)
    {
        OrderLayers(items);
        flow.Begin(items.Length);
        float bottom = 0;
        foreach (ref readonly var item in items)
        {
            ref var child = ref _boxes[item.Id];
            child.Owner = owner;
            child.Inline = false;
            child.Slot = flow.Rows.Count;
            var range = FlexRange(child, height);
            flow.AddItem(item.Id, range.Top, range.Bottom);
            bottom = Math.Max(bottom, range.Bottom);
        }
        return bottom;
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
