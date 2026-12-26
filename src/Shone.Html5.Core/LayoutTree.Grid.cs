using System.Runtime.InteropServices;
using AwAUI;
using AwAUI.Text;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    private enum GridConstraint : byte { None, Area, Intrinsic, Stretch, FlexWidth, FlexSize, FlexNatural }
    private sealed class GridScratch
    {
        internal readonly List<GridItem> Items = [], Positioned = [];
        internal readonly GridPlacement Placement = new();
        internal readonly GridAxis X = new(), Y = new();
    }

    private bool _hasGrids, _hasContents;
    private int _gridDepth, _gridWork;
    private GridScratch? _gridScratch;

    private (float Min, float Max) GridIntrinsicRange(int id)
    {
        if (_gridDepth >= 32) throw new InvalidOperationException("Grid nesting budget exceeded.");
        if (_gridDepth++ == 0) _gridWork = 8_000_000;
        var scratch = _gridScratch ?? new GridScratch();
        _gridScratch = null;
        try
        {
            var box = _boxes[id].Style;
            var style = box.Grid ?? GridStyle.Default;
            var axis = scratch.X;
            axis.Expand(style.Columns, null, style.ColumnGap, box.FontSize, style.JustifyContent);
            scratch.Y.Expand(style.Rows, null, style.RowGap, box.FontSize, style.AlignContent);
            CollectGridItems(id, scratch.Items, scratch.Positioned, intrinsic: true);
            var items = CollectionsMarshal.AsSpan(scratch.Items);
            var placement = scratch.Placement;
            placement.Place(items, style, axis.ExplicitCount, scratch.Y.ExplicitCount);
            foreach (ref readonly var item in items)
                if ((_gridWork -= item.ColumnSpan + item.RowSpan) < 0) throw new InvalidOperationException("Grid sizing budget exceeded.");
            axis.Initialize(placement.Columns, placement.ColumnOffset, style.AutoColumns, items, true);
            SizeGridColumns(items, axis, style);
            float max = axis.Extent;
            foreach (ref var item in items) item.MaxContent = item.MinContent;
            axis.Initialize(placement.Columns, placement.ColumnOffset, style.AutoColumns, items, true);
            SizeGridColumns(items, axis, style, reuse: true);
            return (axis.Extent, Math.Max(max, axis.Extent));
        }
        finally
        {
            scratch.Items.Clear();
            scratch.Positioned.Clear();
            if (scratch.Items.Capacity <= 65_536) _gridScratch = scratch;
            _gridDepth--;
        }
    }

    private bool CanUpdateGridText(int id)
    {
        if (!_hasGrids || id <= 0) return false;
        ref var b = ref _boxes[id];
        int first = _dom.FlatFirst(id);
        return b.Measured && b.GridConstraint == GridConstraint.Stretch && b.Style.Display == BoxDisplay.Block &&
            b.Owner == _dom.FlatParent(id) && _boxes[b.Owner].Flow is GridFlow { Independent: true } &&
            ItemAlignment(b.Style, _boxes[b.Owner].Style.Grid ?? GridStyle.Default, true) is GridAlign.Normal or GridAlign.Stretch &&
            first >= 0 && _dom.FlatNext(first) < 0 && _dom.Tag(first) == "#text";
    }

    // With fixed tracks and stretched items content cannot change either the occupied
    // cells or the track lengths. Keep the old position and update just the leaf.
    private void UpdateGridText(int id)
    {
        ref var b = ref _boxes[id];
        if (_boxes[b.Owner].Dirty) return;
        var rect = b.Local;
        Measure(id, b.Available, b.AvailableHeight, GridConstraint.Stretch);
        b.Local = rect;
        PropagateOverflow(id);
        _refreshVisible = true;
    }

    private float MeasureGrid(int id, ref float width, float? height, float availableHeight, GridStyle? subgrid)
    {
        if (_gridDepth >= 32) throw new InvalidOperationException("Grid nesting budget exceeded.");
        if (_gridDepth++ == 0) _gridWork = 8_000_000;
        _hasGrids = true;
        var scratch = _gridScratch ?? new GridScratch();
        _gridScratch = null;
        try
        {
            ref var box = ref _boxes[id];
            var style = subgrid ?? box.Style.Grid ?? GridStyle.Default;
            bool stackRows = style.Rows?.Masonry == true, stackColumns = style.Columns?.Masonry == true && !stackRows;
            if (stackRows || stackColumns) style = style with { ColumnFlow = stackColumns };
            var flow = box.Flow as GridFlow ?? new GridFlow();
            box.Flow = flow;
            var x = scratch.X;
            var y = scratch.Y;
            bool shrink = box.Style.Display == BoxDisplay.InlineGrid && box.Style.WidthSize.Unit == SizeUnit.Auto;
            x.Expand(style.Columns, shrink ? null : width, style.ColumnGap, box.Style.FontSize, style.JustifyContent);
            y.Expand(style.Rows, height, style.RowGap, box.Style.FontSize, style.AlignContent);
            CollectGridItems(id, scratch.Items, scratch.Positioned);
            var items = CollectionsMarshal.AsSpan(scratch.Items);
            var placement = scratch.Placement;
            placement.Place(items, style, x.ExplicitCount, y.ExplicitCount);
            foreach (ref readonly var item in items)
                if ((_gridWork -= item.ColumnSpan + item.RowSpan) < 0) throw new InvalidOperationException("Grid sizing budget exceeded.");
            x.Initialize(placement.Columns, placement.ColumnOffset, style.AutoColumns, items, true);
            y.Initialize(placement.Rows, placement.RowOffset, style.AutoRows, items, false);
            flow.Independent = !stackRows && !stackColumns && !x.NeedsContent && !y.NeedsContent && !shrink && _gridDepth == 1 && _tableDepth == 0;
            if (stackColumns)
            {
                x.Resolve();
                float packedWidth = PackMasonry(items, style, x, placement.Rows, width, availableHeight, vertical: false);
                if (shrink) width = packedWidth;
            }
            else SizeGridColumns(items, x, style);
            if (shrink && !stackColumns)
            {
                width = Math.Min(width, x.Extent);
                x.Rebase(width, style.ColumnGap);
                x.Initialize(placement.Columns, placement.ColumnOffset, style.AutoColumns, items, true);
                SizeGridColumns(items, x, style, reuse: true);
                width = Math.Max(width, x.Extent);
            }
            float naturalHeight;
            if (stackRows)
            {
                y.Resolve();
                naturalHeight = PackMasonry(items, style, x, placement.Columns, width, height ?? availableHeight,
                    vertical: true, gap: y.Gap);
            }
            else
            {
                if (!stackColumns)
                    foreach (ref var item in items) BindSubgrid(ref item, style.Columns, x, columns: true);
                SizeGridRows(items, y, style, availableHeight, reuse: stackColumns);
                naturalHeight = y.Extent;
            }
            // A min-height can leave space for auto tracks even when there
            // is no explicit height. Use the constrained inner size for track
            // distribution before placing centered and stretched items.
            float rowBasis = naturalHeight;
            if (!stackRows && !height.HasValue)
            {
                float padding = box.Style.PaddingTop + box.Style.PaddingBottom;
                rowBasis = ClampSize(naturalHeight, availableHeight,
                    BlockLimit(box.Style.MinHeightSize, box.IndefiniteHeightBasis),
                    BlockLimit(box.Style.MaxHeightSize, box.IndefiniteHeightBasis),
                    box.Style.BorderBox ? padding : 0);
            }
            if (!stackRows && !height.HasValue && (y.CyclicPercentage || rowBasis > naturalHeight))
            {
                // Percent tracks and gaps count as auto / zero for intrinsic height,
                // then use that height as their basis without growing the container.
                y.Rebase(rowBasis, style.RowGap);
                y.Initialize(placement.Rows, placement.RowOffset, style.AutoRows, items, false);
                SizeGridRows(items, y, style, availableHeight, reuse: true);
            }
            if (!stackRows)
                foreach (ref var item in items) BindSubgrid(ref item, style.Rows, y, columns: false);
            if (scratch.Positioned.Count > 0)
            {
                // Out-of-flow items never occupy a track or contribute to sizing.
                scratch.Items.AddRange(scratch.Positioned);
                items = CollectionsMarshal.AsSpan(scratch.Items);
                items.Sort(CompareOrder);
            }
            OrderLayers(items);
            flow.Begin(items.Length);
            flow.OnlyPositionedItems = !items.IsEmpty;
            float bottom = 0;
            foreach (ref var item in items)
            {
                float end = Position(_boxes[item.Id].Style) == BoxPosition.Absolute
                    ? PlaceGridOverlay(id, item, scratch, width, height ?? naturalHeight, flow)
                    : PositionGridItem(id, ref item, style, x, y, flow, stackRows, stackColumns, naturalHeight);
                if (flow.OnlyPositionedItems && !InPositionedGroup(_boxes[item.Id])) flow.OnlyPositionedItems = false;
                bottom = Math.Max(bottom, end);
            }
            float extent = stackRows ? naturalHeight : y.Extent;
            if (CollectIndexedOverlays(id, scratch.Items, width, height ?? naturalHeight))
                bottom = IndexLayers(id, flow, CollectionsMarshal.AsSpan(scratch.Items), extent);
            flow.Complete(extent, bottom);
            if (_dom.Scripting) flow.CaptureTracks(x, placement.Columns, y, placement.Rows);
            return naturalHeight;
        }
        finally
        {
            _gridDepth--;
            scratch.Items.Clear(); // never retain styles or paragraphs from a detached subtree
            scratch.Positioned.Clear();
            if (scratch.Items.Capacity <= 65_536) _gridScratch = scratch;
        }
    }

    private void BindSubgrid(ref GridItem item, GridTemplate? parent, GridAxis axis, bool columns)
    {
        var own = item.Subgrid ?? item.Style;
        var template = columns ? own.Columns : own.Rows;
        if (template?.Subgrid != true) return;
        ref readonly var child = ref _boxes[item.Id].Style;
        if (!IsGrid(child.Display)) return;
        var s = child.Flow?.Edges?.Resolve(child, item.Width) ?? child;
        int first = columns ? item.Column : item.Row, count = columns ? item.ColumnSpan : item.RowSpan;
        float before = columns ? s.MarginLeft + s.PaddingLeft : s.MarginTop + s.PaddingTop;
        float after = columns ? s.MarginRight + s.PaddingRight : s.MarginBottom + s.PaddingBottom;
        var specified = columns ? own.ColumnGap : own.RowGap;
        float gap = specified.Unit == GridUnit.Auto ? axis.Gap :
            FlexGap(specified, s.FontSize, Math.Max(0, axis.Size(first, count) - before - after));
        var tracks = template.Bind(axis, parent, first, count, gap, before, after);
        var usedGap = new GridBreadth(GridUnit.Px, gap);
        item.Subgrid = columns ? own with { Columns = tracks, ColumnGap = usedGap }
            : own with { Rows = tracks, RowGap = usedGap };
    }

    // Place in order-modified document order. Explicit grid lines select a lane
    // directly. An automatic span uses the first range with the lowest maximum end.
    private float PackMasonry(Span<GridItem> items, GridStyle style, GridAxis x, int lanes, float width,
        float availableHeight, bool vertical, float gap = 0)
    {
        var ends = new float[lanes];
        if (!vertical) gap = x.Gap;
        float extent = 0;
        foreach (ref var item in items)
        {
            var start = vertical ? item.Style.ColumnStart : item.Style.RowStart;
            var end = vertical ? item.Style.ColumnEnd : item.Style.RowEnd;
            int span = vertical ? item.ColumnSpan : item.RowSpan;
            int lane = vertical ? item.Column : item.Row;
            bool auto = (start == default || start.Span) && (end == default || end.Span);
            int last = auto ? lanes - span : lane;
            float best = float.PositiveInfinity;
            for (int i = auto ? 0 : lane; i <= last; i++)
            {
                if ((_gridWork -= span) < 0) throw new InvalidOperationException("Masonry sizing budget exceeded.");
                float offset = 0;
                foreach (float pos in ends.AsSpan(i, span)) offset = Math.Max(offset, pos);
                if (offset >= best) continue;
                lane = i;
                best = offset;
                if (best == 0) break;
            }
            item.StackOffset = best;
            ref var b = ref _boxes[item.Id];
            if (vertical)
            {
                item.Column = lane;
                item.Width = GridItemWidth(item, x, b.Style, style);
                BindSubgrid(ref item, style.Columns, x, columns: true);
            }
            else
            {
                item.Row = lane;
                GridIntrinsic(ref item, b.Style);
                item.Width = b.Style.WidthSize.Unit == SizeUnit.Auto
                    ? Math.Clamp(width, item.MinContent, item.MaxContent) : width;
            }
            MeasureGridChild(ref item, availableHeight, GridConstraint.Intrinsic);
            float size = vertical ? OuterHeight(b) : b.Local.Width + b.Style.MarginLeft + b.Style.MarginRight;
            extent = Math.Max(extent, best + size);
            ends.AsSpan(lane, span).Fill(best + size + gap);
        }
        return extent;
    }

    // A transparent static grid of positioned items has no in-flow paint of
    // its own. Keep the items in tree order with earlier positioned siblings
    // (e.g. a moving selection background underneath a grid of buttons).
    private static bool InPositionedGroup(in Box box)
    {
        ref readonly var s = ref box.Style;
        if (s.Grid?.ZIndex != null) return false;
        if (Position(s) != BoxPosition.Static) return true;
        return box.Flow is GridFlow { OnlyPositionedItems: true } && !s.Clip && s.Background.IsTransparent &&
            s.Image == null && s.ImageStack == null && s.Backdrop == null &&
            s.Flow?.Edges is null or { Top: 0, Right: 0, Bottom: 0, Left: 0 } &&
            !s.Shadow.Enabled && s.OutlineWidth == 0 && box.GeneratedText == 0;
    }

    private static int CompareOrder(GridItem a, GridItem b)
    {
        int order = a.Style.Order.CompareTo(b.Style.Order);
        return order != 0 ? order : a.Sequence.CompareTo(b.Sequence);
    }

    private void OrderLayers(Span<GridItem> items)
    {
        long Level(GridItem item)
        {
            int z = item.Style.ZIndex ?? 0;
            return z != 0 ? 2L * z : Layer(_boxes[item.Id].Style) == 3 ? 1 : 0;
        }
        // The common case is document order with a single foreground or background
        // overlay. Rotate just that run instead of sorting the entire grid.
        int special = -1;
        for (int i = 0; i < items.Length; i++)
        {
            if (Level(items[i]) == 0) continue;
            if (special >= 0)
            {
                items.Sort((a, b) =>
                {
                    int z = Level(a).CompareTo(Level(b));
                    return z != 0 ? z : CompareOrder(a, b);
                });
                return;
            }
            special = i;
        }
        if (special < 0) return;
        var overlay = items[special];
        if (Level(overlay) > 0)
        {
            items[(special + 1)..].CopyTo(items[special..]);
            items[^1] = overlay;
        }
        else
        {
            items[..special].CopyTo(items[1..]);
            items[0] = overlay;
        }
    }

    // Contents wrappers remain style and DOM parents, but have no principal box.
    // The UA display value of a slot is contents in every formatting context.
    private int NextFormattingItem(int owner, int previous)
    {
        int next = previous < 0 ? _dom.FlatFirst(owner) : _dom.FlatNext(previous);
        if (!_hasContents) return next;
        for (;;)
        {
            if (next < 0)
            {
                if (previous < 0 || (previous = _dom.FlatParent(previous)) == owner || previous < 0) return -1;
                next = _dom.FlatNext(previous);
                continue;
            }
            if (_boxes[next].Style.Display != BoxDisplay.Contents) return next;
            previous = next;
            next = _dom.FlatFirst(previous);
            if (next < 0) next = _dom.FlatNext(previous);
        }
    }

    private void CollectGridItems(int id, List<GridItem> list, List<GridItem> positioned, bool intrinsic = false)
    {
        bool ordered = _dom.Tag(id) == "ol";
        bool reversed = ordered && _dom.Attribute(id, "reversed") != null;
        int ordinal = ordered ? FirstOrdinal(id, reversed) : 1;
        bool sortOrder = false;
        int lastOrder = 0;
        for (int n = NextFormattingItem(id, -1); n >= 0; n = NextFormattingItem(id, n))
        {
            ref var b = ref _boxes[n];
            if (b.Style.Display == BoxDisplay.None) continue;
            if (b.Style.Fixed)
            {
                if (intrinsic) continue;
                b.Inline = false;
                b.Owner = id;
                MeasureFixed(n);
                continue;
            }
            if (Position(b.Style) == BoxPosition.Absolute)
            {
                if (PositionedContainer(_boxes[id].Style))
                    positioned.Add(new() { Id = n, Sequence = list.Count + positioned.Count, Style = b.Style.Grid ?? GridStyle.Default });
                continue;
            }
            if (!intrinsic) b.Owner = id;
            bool anonymous = _dom.Tag(n) == "#text";
            if (anonymous && OnlyCollapsible(_dom.TextContent(n), b.Style.WhiteSpace)) continue;
            var style = b.Style.Grid ?? GridStyle.Default;
            sortOrder |= list.Count > 0 && lastOrder > style.Order;
            lastOrder = style.Order;
            if (!intrinsic && _dom.Tag(n) == "li")
            {
                if (ordered) ordinal = Integer(_dom.Attribute(n, "value")) ?? ordinal;
                b.Ordinal = ordinal;
                ordinal = (int)Math.Clamp((long)ordinal + (reversed ? -1 : 1), int.MinValue, int.MaxValue);
                _hasDeferred = _refreshVisible = true;
            }
            // Only take the extra count pass when a large scratch list would grow.
            // Counting links is cheaper than repeatedly copying all item structs.
            if (list.Count == 256 && list.Capacity == 256)
            {
                int capacity = list.Count;
                for (int c = n; c >= 0; c = _dom.FlatNext(c))
                    if (_boxes[c].Style.Display != BoxDisplay.None && !_boxes[c].Style.Fixed) capacity++;
                list.Capacity = capacity;
            }
            list.Add(new() { Id = n, Sequence = list.Count + positioned.Count, Style = style, Anonymous = anonymous });
        }
        if (sortOrder) CollectionsMarshal.AsSpan(list).Sort(CompareOrder);
    }

    private static GridAlign Self(GridAlign item, GridAlign parent) => item == GridAlign.Auto ? parent : item;

    private static GridAlign ItemAlignment(in BoxStyle style, GridStyle parent, bool horizontal)
    {
        var auto = style.AutoMargins;
        var start = horizontal ? AutoMargin.Left : AutoMargin.Top;
        var end = horizontal ? AutoMargin.Right : AutoMargin.Bottom;
        if ((auto & start) != 0) return (auto & end) != 0 ? GridAlign.Center : GridAlign.End;
        if ((auto & end) != 0) return GridAlign.Start;
        return horizontal ? Self(style.Grid?.JustifySelf ?? GridAlign.Auto, parent.JustifyItems) :
            Self(style.Grid?.AlignSelf ?? GridAlign.Auto, parent.AlignItems);
    }
    private static float AlignOffset(GridAlign alignment, float space) => alignment switch
    {
        GridAlign.End or GridAlign.FlexEnd => space, GridAlign.Center => space * .5f, _ => 0
    };

    private void SizeGridColumns(Span<GridItem> items, GridAxis axis, GridStyle style, bool reuse = false)
    {
        foreach (ref var item in items)
        {
            ref readonly var s = ref _boxes[item.Id].Style;
            var align = ItemAlignment(s, style, true);
            if (!reuse && (align is not (GridAlign.Normal or GridAlign.Stretch) ||
                axis.RequiresIntrinsic(item.Column, item.ColumnSpan, s.Clip || item.Style.ZeroMinWidth))) GridIntrinsic(ref item, s);
            if (axis.NeedsContent && item.ColumnSpan == 1)
                axis.Contribute(item.Column, 1, item.MinContent, item.MaxContent, s.Clip || item.Style.ZeroMinWidth);
        }
        if (axis.NeedsContent)
            foreach (ref readonly var item in items)
                if (item.ColumnSpan > 1) axis.Contribute(item.Column, item.ColumnSpan, item.MinContent, item.MaxContent,
                    _boxes[item.Id].Style.Clip || item.Style.ZeroMinWidth);
        axis.Resolve();
        foreach (ref var item in items) item.Width = GridItemWidth(item, axis, _boxes[item.Id].Style, style);
    }

    private static float GridItemWidth(in GridItem item, GridAxis axis, in BoxStyle child, GridStyle parent)
    {
        float area = axis.Size(item.Column, item.ColumnSpan);
        var align = ItemAlignment(child, parent, true);
        return align is GridAlign.Normal or GridAlign.Stretch || child.WidthSize.Unit != SizeUnit.Auto
            ? area : Math.Clamp(area, item.MinContent, item.MaxContent);
    }

    private void GridIntrinsic(ref GridItem item, in BoxStyle s)
    {
        float edges = s.MarginLeft + s.MarginRight + s.PaddingLeft + s.PaddingRight;
        int n = item.Id;
        string tag = _dom.Tag(n);
        float inset = s.BorderBox ? s.PaddingLeft + s.PaddingRight : 0;
        float min = 0, max = 0;
        int leaf = item.Anonymous ? n : _dom.FlatFirst(n);
        if (s.Width is float px) min = max = Math.Max(0, px - inset);
        else if (tag is "canvas" or "img" or "svg" or "iframe" or "video")
        {
            max = ReplacedIntrinsicWidth(n);
            // For a cyclic percentage on a replaced item, resolve against
            // zero for min-content and use its natural size for max-content.
            min = s.WidthSize.Unit == SizeUnit.Fraction ? Math.Max(0, s.WidthSize.Resolve(0)!.Value - inset) : max;
            if (s.MaxWidthSize.Unit == SizeUnit.Fraction) min = Math.Min(min, Math.Max(0, s.MaxWidthSize.Resolve(0)!.Value - inset));
        }
        else if (leaf >= 0 && (item.Anonymous || _boxes[n].GeneratedText == 0 && _dom.Tag(leaf) == "#text" && _dom.FlatNext(leaf) < 0 && s.Display == BoxDisplay.Block))
        {
            ref var b = ref _boxes[n];
            if (!_all && !b.Dirty && !item.Anonymous && b.Flow is { Rows.Count: 1 } flow && flow.Rows[0].Inline is { } text)
                item.Text = text.Layout;
            else
            {
                string value = _dom.TextContent(leaf);
                if (!OnlyCollapsible(value, s.WhiteSpace))
                {
                    item.Text = LayoutText(value, s, float.PositiveInfinity);
                    _paragraphs++;
                }
            }
            if (item.Text != null) { min = item.Text.MinIntrinsicWidth; max = item.Text.MaxIntrinsicWidth; }
        }
        else if (leaf >= 0 || _boxes[n].GeneratedText != 0) (min, max) = IntrinsicChildren(n);
        if (s.WidthSize.Unit == SizeUnit.MinContent) max = min;
        if (s.WidthSize.Unit == SizeUnit.MaxContent) min = max;
        if (s.MaxWidthSize.Unit == SizeUnit.Pixels)
        {
            float limit = Math.Max(0, s.MaxWidthSize.Value - inset);
            min = Math.Min(min, limit);
            max = Math.Min(max, limit);
        }
        if (s.MinWidthSize.Unit == SizeUnit.Pixels) min = Math.Max(min, s.MinWidthSize.Value - inset);
        item.MinContent = Math.Max(0, min + edges);
        item.MaxContent = Math.Max(item.MinContent, max + edges);
    }

    private void SizeGridRows(Span<GridItem> items, GridAxis y, GridStyle style, float availableHeight, bool reuse = false)
    {
        // Determine block contributions only after the inline containing size is known.
        // Fixed tracks skip this pass, including for long grids of deferred text.
        bool baseline = false;
        foreach (ref var item in items)
        {
            bool align = ItemAlignment(_boxes[item.Id].Style, style, false) == GridAlign.Baseline;
            if (!align && !y.NeedsContent) continue;
            if (!reuse) MeasureGridChild(ref item, availableHeight, GridConstraint.Intrinsic);
            if (align)
            {
                baseline = true;
                item.Baseline = FirstBaseline(item.Id) + _boxes[item.Id].Style.MarginTop;
                y.RaiseBaseline(item.Row, item.Baseline);
            }
        }
        if (y.NeedsContent)
        {
            for (int pass = 0; pass < 2; pass++)
            foreach (ref readonly var item in items)
            {
                if ((item.RowSpan == 1) != (pass == 0)) continue;
                ref var b = ref _boxes[item.Id];
                float contribution = OuterHeight(b);
                if (baseline && ItemAlignment(b.Style, style, false) == GridAlign.Baseline)
                    contribution += y.Baseline(item.Row) - item.Baseline;
                y.Contribute(item.Row, item.RowSpan, contribution, contribution, b.Style.Clip || item.Style.ZeroMinHeight);
            }
        }
        y.Resolve();
    }

    private void MeasureGridChild(ref GridItem item, float height, GridConstraint constraint)
    {
        ref var box = ref _boxes[item.Id];
        if (!item.Anonymous)
        {
            Measure(item.Id, item.Width, height, constraint, item.Text, subgrid: item.Subgrid);
            return;
        }
        // The anonymous grid item has no DOM element or separate JS wrapper.
        if (item.Text == null)
        {
            item.Text = LayoutText(_dom.TextContent(item.Id), box.Style, item.Width);
            _paragraphs++;
        }
        else item.Text.Layout(item.Width);
        var flow = box.Flow ??= new FlowIndex();
        flow.Reset();
        var paragraph = new Paragraph(item.Text, [item.Id], [], [], [], []) { InkOverflow = EffectOverflow(box.Style) };
        flow.Rows.Add(new() { Node = item.Id, Height = paragraph.Height, Inline = paragraph });
        flow.Seal();
        box.Local = new Rect(0, 0, item.Width, constraint is GridConstraint.Stretch or GridConstraint.FlexSize ? height : paragraph.Height);
        box.Measured = true;
        box.Dirty = false;
        _layouts++;
    }

    private float PositionGridItem(int owner, ref GridItem item, GridStyle style, GridAxis x, GridAxis y, GridFlow flow,
        bool stackRows, bool stackColumns, float naturalHeight)
    {
        ref var b = ref _boxes[item.Id];
        ref readonly var s = ref b.Style;
        float width = stackColumns ? item.Width : x.Size(item.Column, item.ColumnSpan);
        float height = stackRows ? OuterHeight(b) : y.Size(item.Row, item.RowSpan);
        var horizontal = ItemAlignment(s, style, true);
        var vertical = ItemAlignment(s, style, false);
        bool stretch = (vertical == GridAlign.Stretch || vertical == GridAlign.Normal && s.AspectRatio <= 0) &&
            s.HeightSize.Unit == SizeUnit.Auto &&
            _dom.Tag(item.Id) is not ("img" or "canvas" or "svg" or "iframe" or "video") && s.Display != BoxDisplay.Table;
        bool provisional = stackColumns || y.NeedsContent || vertical == GridAlign.Baseline;
        if (!stackRows && (!provisional || item.Subgrid?.Rows?.Bound == true || s.HeightFraction.HasValue || stretch && OuterHeight(b) != height))
            MeasureGridChild(ref item, height, stretch ? GridConstraint.Stretch : GridConstraint.Area);
        float spaceX = width - b.Local.Width - s.MarginLeft - s.MarginRight, spaceY = height - OuterHeight(b);
        if ((s.AutoMargins & (AutoMargin.Left | AutoMargin.Right)) != 0) spaceX = Math.Max(0, spaceX);
        if ((s.AutoMargins & (AutoMargin.Top | AutoMargin.Bottom)) != 0) spaceY = Math.Max(0, spaceY);
        float left = stackColumns ? item.StackOffset + s.MarginLeft :
            x.Start(item.Column) + s.MarginLeft + AlignOffset(horizontal, spaceX);
        float top = stackRows ? item.StackOffset + s.MarginTop :
            y.Start(item.Row) + s.MarginTop + (vertical == GridAlign.Baseline ? y.Baseline(item.Row) - item.Baseline :
            AlignOffset(vertical, spaceY));
        if (s.Flow is { Position: BoxPosition.Relative } relative)
        {
            left += relative.Left.Resolve(width) ?? -relative.Right.Resolve(width) ?? 0;
            top += relative.Top.Resolve(height) ?? -relative.Bottom.Resolve(height) ?? 0;
        }
        if (b.Flow is TableFlow table) top += table.CaptionAbove;
        b.Local = new Rect(left, top, b.Local.Width, b.Local.Height);
        b.Owner = owner;
        b.Inline = false;
        b.Slot = flow.Rows.Count;
        var range = FlexRange(b, stackRows ? naturalHeight : y.Extent);
        flow.AddItem(item.Id, range.Top, range.Bottom);
        return range.Bottom;
    }

    private float PlaceGridOverlay(int id, in GridItem item, GridScratch scratch, float width, float height, GridFlow flow)
    {
        ref readonly var parent = ref _boxes[id].Style;
        ref var b = ref _boxes[item.Id];
        var p = scratch.Placement;
        var (left, w) = Area(scratch.X, item.Style.ColumnStart, item.Style.ColumnEnd, p.ColumnOffset, p.Columns,
            -parent.PaddingLeft, width + parent.PaddingRight);
        var (top, h) = Area(scratch.Y, item.Style.RowStart, item.Style.RowEnd, p.RowOffset, p.Rows,
            -parent.PaddingTop, height + parent.PaddingBottom);
        b.Owner = id;
        b.Inline = false;
        b.Slot = flow.Rows.Count;
        var pt = MeasurePositioned(item.Id, w, h, Math.Max(0, -left), Math.Max(0, -top));
        b.Local = new Rect(left + pt.X + b.Style.MarginLeft, top + pt.Y + b.Style.MarginTop, b.Local.Width, b.Local.Height);
        var range = GridRange(b);
        flow.AddItem(item.Id, range.Top, range.Bottom);
        return range.Bottom;

        static (float, float) Area(GridAxis axis, GridLine start, GridLine end, int offset, int count, float lo, float hi)
        {
            int a = Index(start), b = Index(end);
            if (a >= 0 && end.Span) b = a + Math.Max(1, end.Number);
            if (b >= 0 && start.Span) a = b - Math.Max(1, start.Number);
            if (a >= 0 && b >= 0 && a > b) (a, b) = (b, a);
            if (a >= 0 && a < count) lo = axis.Start(a);
            if (b > 0 && b <= count && b != a) hi = axis.Start(b - 1) + axis.Size(b - 1, 1);
            return (lo, Math.Max(0, hi - lo));

            int Index(GridLine line) => line.Span || line.Name != null || line.Number == 0 ? -1 :
                offset + (line.Number > 0 ? line.Number - 1 : axis.ExplicitCount + line.Number + 1);
        }
    }

    private static (float Top, float Bottom) GridRange(in Box b)
    {
        float translate = b.Style.TranslateY + b.Style.TranslateYFraction * b.Local.Height;
        float extra = Overflow(b) - Math.Abs(translate);
        return (b.Local.Top + translate - extra, b.Local.Bottom + translate + extra);
    }

    private void RefreshGridRun(IndexedFlow grid, int slot)
    {
        if ((uint)slot >= grid.Rows.Count) return;
        var fragments = grid as FragmentFlow;
        if (fragments != null) slot = fragments.Offsets[slot].Order;
        float top = float.PositiveInfinity, bottom = float.NegativeInfinity;
        for (int i = grid.RunStart(slot); i < grid.RunEnd(slot); i++)
        {
            var range = fragments != null ? FragmentRange(fragments, fragments.PaintSlot(i)) :
                FlexRange(_boxes[grid.Rows[i].Node], grid.Total);
            top = Math.Min(top, range.Top);
            bottom = Math.Max(bottom, range.Bottom);
        }
        grid.UpdateRun(slot, top, bottom);
    }
}
