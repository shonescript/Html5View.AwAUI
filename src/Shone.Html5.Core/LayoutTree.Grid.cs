using System.Runtime.InteropServices;
using AwAUI;
using AwAUI.Text;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    private enum GridConstraint : byte { None, Area, Intrinsic, Stretch }
    private sealed class GridScratch
    {
        internal readonly List<GridItem> Items = [];
        internal readonly GridPlacement Placement = new();
        internal readonly GridAxis X = new(), Y = new();
    }

    private bool _hasGrids;
    private int _gridDepth, _gridWork;
    private GridScratch? _gridScratch;

    private bool CanUpdateGridText(int id)
    {
        if (!_hasGrids || id <= 0) return false;
        ref var b = ref _boxes[id];
        int first = _dom.FirstChild(id);
        return b.Measured && b.GridConstraint == GridConstraint.Stretch && b.Style.Display == BoxDisplay.Block &&
            b.Owner == _dom.Parent(id) && _boxes[b.Owner].Flow is GridFlow { Independent: true } &&
            ItemAlignment(b.Style, _boxes[b.Owner].Style.Grid ?? GridStyle.Default, true) is GridAlign.Normal or GridAlign.Stretch &&
            first >= 0 && _dom.NextSibling(first) < 0 && _dom.Tag(first) == "#text";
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

    private float MeasureGrid(int id, ref float width, float? height, float availableHeight)
    {
        if (_gridDepth >= 32) throw new InvalidOperationException("Grid nesting budget exceeded.");
        if (_gridDepth++ == 0) _gridWork = 8_000_000;
        _hasGrids = true;
        var scratch = _gridScratch ?? new GridScratch();
        _gridScratch = null;
        try
        {
            ref var box = ref _boxes[id];
            var style = box.Style.Grid ?? GridStyle.Default;
            var flow = box.Flow as GridFlow ?? new GridFlow();
            box.Flow = flow;
            var x = scratch.X;
            var y = scratch.Y;
            bool shrink = box.Style.Display == BoxDisplay.InlineGrid && box.Style.WidthSize.Unit == SizeUnit.Auto;
            x.Expand(style.Columns, shrink ? null : width, style.ColumnGap, box.Style.FontSize, style.JustifyContent);
            y.Expand(style.Rows, height, style.RowGap, box.Style.FontSize, style.AlignContent);
            CollectGridItems(id, scratch.Items);
            var items = CollectionsMarshal.AsSpan(scratch.Items);
            var placement = scratch.Placement;
            placement.Place(items, style, x.ExplicitCount, y.ExplicitCount);
            foreach (ref readonly var item in items)
                if ((_gridWork -= item.ColumnSpan + item.RowSpan) < 0) throw new InvalidOperationException("Grid sizing budget exceeded.");
            x.Initialize(placement.Columns, placement.ColumnOffset, style.AutoColumns, items, true);
            y.Initialize(placement.Rows, placement.RowOffset, style.AutoRows, items, false);
            flow.Independent = !x.NeedsContent && !y.NeedsContent && !shrink && _gridDepth == 1 && _tableDepth == 0;
            SizeGridColumns(items, x, style);
            if (shrink)
            {
                width = Math.Min(width, x.Extent);
                x.Rebase(width, style.ColumnGap);
                x.Initialize(placement.Columns, placement.ColumnOffset, style.AutoColumns, items, true);
                SizeGridColumns(items, x, style, reuse: true);
                width = Math.Max(width, x.Extent);
            }
            SizeGridRows(items, y, style, availableHeight);
            float naturalHeight = y.Extent;
            if (!height.HasValue && y.CyclicPercentage)
            {
                // Percent tracks and gaps count as auto / zero for intrinsic height,
                // then use that height as their basis without growing the container.
                y.Rebase(naturalHeight, style.RowGap);
                y.Initialize(placement.Rows, placement.RowOffset, style.AutoRows, items, false);
                SizeGridRows(items, y, style, availableHeight, reuse: true);
            }
            OrderLayers(items);
            flow.Begin(items.Length);
            float bottom = 0;
            foreach (ref var item in items) bottom = Math.Max(bottom, PositionGridItem(id, ref item, style, x, y, flow));
            flow.Complete(y.Extent, bottom);
            return naturalHeight;
        }
        finally
        {
            _gridDepth--;
            scratch.Items.Clear(); // never retain styles or paragraphs from a detached subtree
            if (scratch.Items.Capacity <= 65_536) _gridScratch = scratch;
        }
    }

    private static int CompareOrder(GridItem a, GridItem b)
    {
        int order = a.Style.Order.CompareTo(b.Style.Order);
        return order != 0 ? order : a.Sequence.CompareTo(b.Sequence);
    }

    private static void OrderLayers(Span<GridItem> items)
    {
        // The common case is document order with a single foreground or background
        // overlay. Rotate just that run instead of sorting the entire grid.
        int special = -1;
        for (int i = 0; i < items.Length; i++)
        {
            if ((items[i].Style.ZIndex ?? 0) == 0) continue;
            if (special >= 0)
            {
                items.Sort(static (a, b) =>
                {
                    int z = (a.Style.ZIndex ?? 0).CompareTo(b.Style.ZIndex ?? 0);
                    return z != 0 ? z : CompareOrder(a, b);
                });
                return;
            }
            special = i;
        }
        if (special < 0) return;
        var overlay = items[special];
        if (overlay.Style.ZIndex > 0)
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

    private void CollectGridItems(int id, List<GridItem> list)
    {
        bool ordered = _dom.Tag(id) == "ol";
        bool reversed = ordered && _dom.Attribute(id, "reversed") != null;
        int ordinal = ordered ? FirstOrdinal(id, reversed) : 1;
        bool sortOrder = false;
        int lastOrder = 0;
        for (int n = _dom.FirstChild(id); n >= 0; n = _dom.NextSibling(n))
        {
            ref var b = ref _boxes[n];
            if (b.Style.Display == BoxDisplay.None) continue;
            if (b.Style.Fixed)
            {
                b.Inline = false;
                b.Owner = id;
                Measure(n, _viewport.Width, _viewport.Height);
                continue;
            }
            bool anonymous = _dom.Tag(n) == "#text";
            if (anonymous && OnlyCollapsible(_dom.TextContent(n), b.Style.WhiteSpace)) continue;
            var style = b.Style.Grid ?? GridStyle.Default;
            sortOrder |= list.Count > 0 && lastOrder > style.Order;
            lastOrder = style.Order;
            if (_dom.Tag(n) == "li")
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
                for (int c = n; c >= 0; c = _dom.NextSibling(c))
                    if (_boxes[c].Style.Display != BoxDisplay.None && !_boxes[c].Style.Fixed) capacity++;
                list.Capacity = capacity;
            }
            list.Add(new() { Id = n, Sequence = list.Count, Style = style, Anonymous = anonymous });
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
        GridAlign.End => space, GridAlign.Center => space * .5f, _ => 0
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
        foreach (ref var item in items)
        {
            float area = axis.Size(item.Column, item.ColumnSpan);
            var align = ItemAlignment(_boxes[item.Id].Style, style, true);
            item.Width = align is GridAlign.Normal or GridAlign.Stretch || _boxes[item.Id].Style.WidthSize.Unit != SizeUnit.Auto
                ? area : Math.Clamp(area, item.MinContent, item.MaxContent);
        }
    }

    private void GridIntrinsic(ref GridItem item, in BoxStyle s)
    {
        float edges = s.MarginLeft + s.MarginRight + s.PaddingLeft + s.PaddingRight;
        int n = item.Id;
        string tag = _dom.Tag(n);
        if (s.Width is float px)
        {
            item.MinContent = item.MaxContent = px + edges - (s.BorderBox ? s.PaddingLeft + s.PaddingRight : 0);
            return;
        }
        if (tag is "canvas" or "img")
        {
            item.MinContent = item.MaxContent = edges + (Dimension(n, "width") ??
                (_images.TryGetValue(n, out var image) ? image.Width : tag == "canvas" ? 300 : 0));
            return;
        }
        float min = 0, max = 0;
        int leaf = item.Anonymous ? n : _dom.FirstChild(n);
        if (leaf >= 0 && (item.Anonymous || _dom.Tag(leaf) == "#text" && _dom.NextSibling(leaf) < 0 && s.Display == BoxDisplay.Block))
        {
            ref var b = ref _boxes[n];
            if (!_all && !b.Dirty && !item.Anonymous && b.Flow is { Rows.Count: 1 } flow && flow.Rows[0].Inline is { } text)
                item.Text = text.Layout;
            else
            {
                string value = _dom.TextContent(leaf);
                if (!OnlyCollapsible(value, s.WhiteSpace))
                {
                    item.Text = _text.CreateLayout(value, Formatting(s), float.PositiveInfinity);
                    _paragraphs++;
                }
            }
            if (item.Text != null) { min = item.Text.MinIntrinsicWidth; max = item.Text.MaxIntrinsicWidth; }
        }
        else if (leaf >= 0) (min, max) = IntrinsicChildren(n);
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
            Measure(item.Id, item.Width, height, constraint, item.Text);
            return;
        }
        // The anonymous grid item has no DOM element or separate JS wrapper.
        if (item.Text == null)
        {
            item.Text = _text.CreateLayout(_dom.TextContent(item.Id), Formatting(box.Style), item.Width);
            _paragraphs++;
        }
        else item.Text.Layout(item.Width);
        var flow = box.Flow ??= new FlowIndex();
        flow.Reset();
        var paragraph = new Paragraph(item.Text, [item.Id], [], [], [], []);
        flow.Rows.Add(new() { Node = item.Id, Height = paragraph.Height, Inline = paragraph });
        flow.Seal();
        box.Local = new Rect(0, 0, item.Width, constraint == GridConstraint.Stretch ? height : paragraph.Height);
        box.Measured = true;
        box.Dirty = false;
        _layouts++;
    }

    private float PositionGridItem(int owner, ref GridItem item, GridStyle style, GridAxis x, GridAxis y, GridFlow flow)
    {
        ref var b = ref _boxes[item.Id];
        ref readonly var s = ref b.Style;
        float width = x.Size(item.Column, item.ColumnSpan), height = y.Size(item.Row, item.RowSpan);
        var horizontal = ItemAlignment(s, style, true);
        var vertical = ItemAlignment(s, style, false);
        bool stretch = vertical is GridAlign.Normal or GridAlign.Stretch && s.HeightSize.Unit == SizeUnit.Auto &&
            _dom.Tag(item.Id) is not ("img" or "canvas") && s.Display != BoxDisplay.Table;
        bool provisional = y.NeedsContent || vertical == GridAlign.Baseline;
        if (!provisional || s.HeightFraction.HasValue || stretch && OuterHeight(b) != height)
            MeasureGridChild(ref item, height, stretch ? GridConstraint.Stretch : GridConstraint.Area);
        float spaceX = width - b.Local.Width - s.MarginLeft - s.MarginRight, spaceY = height - OuterHeight(b);
        if ((s.AutoMargins & (AutoMargin.Left | AutoMargin.Right)) != 0) spaceX = Math.Max(0, spaceX);
        if ((s.AutoMargins & (AutoMargin.Top | AutoMargin.Bottom)) != 0) spaceY = Math.Max(0, spaceY);
        float left = x.Start(item.Column) + s.MarginLeft + AlignOffset(horizontal, spaceX);
        float top = y.Start(item.Row) + s.MarginTop + (vertical == GridAlign.Baseline ? y.Baseline(item.Row) - item.Baseline :
            AlignOffset(vertical, spaceY));
        if (b.Flow is TableFlow table) top += table.CaptionAbove;
        b.Local = new Rect(left, top, b.Local.Width, b.Local.Height);
        b.Owner = owner;
        b.Inline = false;
        b.Slot = flow.Rows.Count;
        var range = GridRange(b);
        flow.AddItem(item.Id, range.Top, range.Bottom);
        return range.Bottom;
    }

    private static (float Top, float Bottom) GridRange(in Box b)
    {
        float extra = Overflow(b) - Math.Abs(b.Style.TranslateY);
        return (b.Local.Top + b.Style.TranslateY - extra, b.Local.Bottom + b.Style.TranslateY + extra);
    }

    private void RefreshGridRun(GridFlow grid, int slot)
    {
        if ((uint)slot >= grid.Rows.Count) return;
        float top = float.PositiveInfinity, bottom = float.NegativeInfinity;
        for (int i = grid.RunStart(slot); i < grid.RunEnd(slot); i++)
        {
            var range = GridRange(_boxes[grid.Rows[i].Node]);
            top = Math.Min(top, range.Top);
            bottom = Math.Max(bottom, range.Bottom);
        }
        grid.UpdateRun(slot, top, bottom);
    }
}
