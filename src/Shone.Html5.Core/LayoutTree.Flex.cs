using System.Runtime.InteropServices;
using AwAUI;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    // Rows are indexed in paint order, not spatial order. A reversed axis only
    // changes coordinates; it never reverses the DOM or the painting sequence.
    private sealed class FlexFlow : IndexedFlow { }

    private static (float Top, float Bottom) FlexRange(in Box box, float height)
    {
        var range = GridRange(box);
        if (box.Style.Flow is { Position: BoxPosition.Sticky } sticky)
        {
            if (sticky.Top.Unit != SizeUnit.Auto) range.Bottom = Math.Max(range.Bottom, height);
            if (sticky.Bottom.Unit != SizeUnit.Auto) range.Top = Math.Min(range.Top, 0);
        }
        return range;
    }
    private sealed class FlexScratch
    {
        internal readonly List<GridItem> Items = [], Positioned = [];
        internal readonly List<FlexLine> Lines = [];
        internal readonly List<FlexMetric> Metrics = [];
    }
    private struct FlexMetric
    {
        internal float Basis, Minimum, Maximum, Padding, Margin, Size, Cross, Violation;
        internal bool Frozen, Natural;
        internal readonly float Clamp(float size) => Math.Clamp(size, Minimum, Maximum);
    }
    private readonly record struct FlexLine(int First, int End, float Cross, float Baseline);
    private FlexScratch? _flexScratch;
    private int _flexIntrinsicDepth;
    private static bool IsFlex(BoxDisplay display) => display is BoxDisplay.Flex or BoxDisplay.InlineFlex;

    private float MeasureFlex(int id, ref float width, float? height, float availableHeight)
    {
        // Share the nesting fence with Grid (including mixed trees), and charge
        // all redistribution passes against the document's flow work budget.
        if (_gridDepth >= 32) throw new InvalidOperationException("Flex nesting budget exceeded.");
        if (_gridDepth++ == 0) _gridWork = 8_000_000;
        _hasGrids = true;
        var scratch = _flexScratch ?? new FlexScratch();
        _flexScratch = null;
        try
        {
            ref var box = ref _boxes[id];
            var style = box.Style.Grid ?? GridStyle.Default;
            var flex = style.Flex ?? FlexStyle.Default;
            bool column = flex.Column, wrap = flex.Wrap != FlexWrap.NoWrap;
            CollectGridItems(id, scratch.Items, scratch.Positioned);
            var items = CollectionsMarshal.AsSpan(scratch.Items);
            ChargeFlow(items.Length + scratch.Positioned.Count + 1);
            CollectionsMarshal.SetCount(scratch.Metrics, items.Length);
            var metrics = CollectionsMarshal.AsSpan(scratch.Metrics);
            metrics.Clear();
            float rowGap = FlexGap(style.RowGap, box.Style.FontSize, height ?? 0);
            bool shrink = box.Style.Display == BoxDisplay.InlineFlex && box.Style.WidthSize.Unit == SizeUnit.Auto;
            if (shrink)
            {
                var (min, max) = FlexIntrinsicRange(id, items);
                width = Math.Clamp(width, min, max);
            }
            float columnGap = FlexGap(style.ColumnGap, box.Style.FontSize, width);
            float mainGap = column ? rowGap : columnGap, crossGap = column ? columnGap : rowGap;
            float? main = column ? height : width, cross = column ? width : height;
            float natural = mainGap * Math.Max(0, items.Length - 1);
            for (int i = 0; i < items.Length; i++)
            {
                ref var m = ref metrics[i];
                FlexBasis(ref items[i], ref m, style, column, width, height, availableHeight, shrink);
                natural += m.Size + m.Margin;
            }
            float inset = box.Style.BorderBox ? box.Style.PaddingTop + box.Style.PaddingBottom : 0;
            if (column && !main.HasValue)
            {
                float clamped = ClampSize(natural, availableHeight, box.Style.MinHeightSize, box.Style.MaxHeightSize, inset);
                if (clamped != natural) main = clamped;
            }
            float extent = main ?? Math.Max(0, natural);
            float totalCross = 0;
            for (int first = 0; first < items.Length;)
            {
                int end = first;
                float used = 0;
                do
                {
                    ref readonly var m = ref metrics[end];
                    float next = used + m.Size + m.Margin + (end == first ? 0 : mainGap);
                    if (end > first && wrap && next > extent) break;
                    used = next;
                } while (++end < items.Length);
                var line = items[first..end];
                var sizes = metrics[first..end];
                if (main.HasValue) DistributeFlex(line, sizes, extent - mainGap * (line.Length - 1), used < extent);
                var (size, baseline) = FlexCrossSizes(line, sizes, style, column, wrap ? null : cross, height, availableHeight);
                totalCross += size + (first > 0 ? crossGap : 0);
                scratch.Lines.Add(new(first, end, size, baseline));
                first = end;
            }
            float breadth = cross ?? ClampSize(totalCross, availableHeight, box.Style.MinHeightSize, box.Style.MaxHeightSize, inset);
            if (!wrap && scratch.Lines.Count == 1 && breadth != totalCross)
            {
                scratch.Lines[0] = scratch.Lines[0] with { Cross = breadth };
                totalCross = breadth;
            }
            float free = breadth - totalCross;
            int count = scratch.Lines.Count;
            float stretch = count > 0 && style.AlignContent is GridAlign.Normal or GridAlign.Stretch ? Math.Max(0, free) / count : 0;
            var (start, extra) = FlexSpacing(FlexRelative(style.AlignContent, flex.Wrap == FlexWrap.WrapReverse), free, count);
            foreach (var line in scratch.Lines)
            {
                float size = line.Cross + stretch;
                float offset = flex.Wrap == FlexWrap.WrapReverse ? breadth - start - size : start;
                PlaceFlexLine(items[line.First..line.End], metrics[line.First..line.End], style, flex, extent, mainGap, offset, size, line.Baseline, height.HasValue);
                start += size + crossGap + extra;
            }
            float usedHeight = column ? extent : breadth;
            if (scratch.Positioned.Count > 0)
            {
                foreach (var overlay in scratch.Positioned) PlaceFlexOverlay(id, overlay.Id, width, usedHeight);
                scratch.Items.AddRange(scratch.Positioned);
                items = CollectionsMarshal.AsSpan(scratch.Items);
                items.Sort(CompareOrder);
            }
            OrderLayers(items);
            var flow = box.Flow as FlexFlow ?? new FlexFlow();
            box.Flow = flow;
            flow.Begin(items.Length);
            float bottom = 0;
            foreach (ref readonly var item in items)
            {
                ref var child = ref _boxes[item.Id];
                child.Owner = id;
                child.Inline = false;
                child.Slot = flow.Rows.Count;
                var range = FlexRange(child, usedHeight);
                flow.AddItem(item.Id, range.Top, range.Bottom);
                bottom = Math.Max(bottom, range.Bottom);
            }
            flow.Complete(usedHeight, bottom);
            return usedHeight;
        }
        finally
        {
            _gridDepth--;
            scratch.Items.Clear();
            scratch.Positioned.Clear();
            scratch.Lines.Clear();
            if (scratch.Items.Capacity <= 65_536) _flexScratch = scratch;
        }
    }

    private static float FlexGap(GridBreadth gap, float font, float basis) =>
        gap.Unit == GridUnit.Fraction ? gap.Value * basis : gap.Pixels(font).Value;

    // Inline shrink-to-fit and a nested Flex item use the same contributions.
    // Outside layout, walk only in-flow children: collecting items here would
    // unexpectedly position fixed descendants while probing intrinsic widths.
    private (float Min, float Max) FlexIntrinsicRange(int id, Span<GridItem> items = default)
    {
        if (_flexIntrinsicDepth >= 32) throw new InvalidOperationException("Flex nesting budget exceeded.");
        _flexIntrinsicDepth++;
        try { return FlexContributions(id, items); }
        finally { _flexIntrinsicDepth--; }
    }

    private (float Min, float Max) FlexContributions(int id, Span<GridItem> items)
    {
        ref readonly var parent = ref _boxes[id].Style;
        var flex = parent.Grid?.Flex ?? FlexStyle.Default;
        float min = 0, max = 0;
        int count = 0;
        if (!items.IsEmpty)
        {
            foreach (ref var item in items) Contribute(ref item);
        }
        else for (int n = NextFormattingItem(id, -1); n >= 0; n = NextFormattingItem(id, n))
        {
            ref readonly var s = ref _boxes[n].Style;
            if (s.Display == BoxDisplay.None || Position(s) is BoxPosition.Absolute or BoxPosition.Fixed) continue;
            bool anonymous = _dom.Tag(n) == "#text";
            if (anonymous && OnlyCollapsible(_dom.TextContent(n), s.WhiteSpace)) continue;
            var item = new GridItem { Id = n, Anonymous = anonymous, Style = s.Grid ?? GridStyle.Default };
            Contribute(ref item);
        }
        if (!flex.Column && count > 1)
        {
            float gaps = FlexGap(parent.Grid?.ColumnGap ?? default, parent.FontSize, 0) * (count - 1);
            max += gaps;
            if (flex.Wrap == FlexWrap.NoWrap) min += gaps;
        }
        min = Math.Max(0, min);
        return (min, Math.Max(min, max));

        void Contribute(ref GridItem item)
        {
            ChargeFlow();
            count++;
            ref readonly var s = ref _boxes[item.Id].Style;
            GridIntrinsic(ref item, s with { WidthSize = default });
            float padding = s.PaddingLeft + s.PaddingRight, margins = s.MarginLeft + s.MarginRight;
            float preferred = FlexDimension(s.WidthSize, null, padding, s.BorderBox) ?? item.MaxContent - margins;
            float minimum = Math.Min(preferred, item.MinContent - margins);
            if (s.WidthSize.Unit == SizeUnit.MinContent) preferred = minimum;
            if (s.WidthSize.Unit == SizeUnit.MaxContent) minimum = preferred;
            if (!flex.Column && item.Style.Flex is { Shrink: 0 } child)
            {
                var basis = child.Basis.Pixels(s.FontSize);
                float fixedSize = basis.Unit == GridUnit.Px ? basis.Value + (s.BorderBox ? 0 : padding) : preferred;
                minimum = Math.Max(minimum, fixedSize);
                preferred = Math.Max(preferred, fixedSize);
            }
            minimum = FlexClampCross(s, true, minimum, null) + margins;
            preferred = FlexClampCross(s, true, preferred, null) + margins;
            min = flex.Column || flex.Wrap != FlexWrap.NoWrap ? Math.Max(min, minimum) : min + minimum;
            max = flex.Column ? Math.Max(max, preferred) : max + preferred;
        }
    }

    private static float? FlexDimension(BoxSize size, float? basis, float padding, bool borderBox)
    {
        if (basis == null && size.Unit == SizeUnit.Fraction) return null;
        return size.Resolve(basis ?? 0) is float n ? Math.Max(padding, n + (borderBox ? 0 : padding)) : null;
    }

    private static float FlexClampCross(in BoxStyle s, bool column, float size, float? basis)
    {
        float padding = column ? s.PaddingLeft + s.PaddingRight : s.PaddingTop + s.PaddingBottom;
        float min = FlexDimension(column ? s.MinWidthSize : s.MinHeightSize, basis, padding, s.BorderBox) ?? padding;
        float max = FlexDimension(column ? s.MaxWidthSize : s.MaxHeightSize, basis, padding, s.BorderBox) ?? float.PositiveInfinity;
        return Math.Clamp(size, min, Math.Max(min, max));
    }

    // Logical start/end follow the writing direction. Only flex-start/end
    // and their default fallbacks follow a reversed main or cross axis.
    private static GridAlign FlexRelative(GridAlign align, bool reversed) => align switch
    {
        GridAlign.Start when reversed => GridAlign.End,
        GridAlign.End when reversed => GridAlign.Start,
        GridAlign.FlexEnd => GridAlign.End,
        _ => align
    };

    private static GridAlign FlexAlignment(in BoxStyle s, GridStyle parent, bool column)
    {
        var auto = s.AutoMargins;
        if ((auto & (column ? AutoMargin.Left | AutoMargin.Right : AutoMargin.Top | AutoMargin.Bottom)) != 0) return GridAlign.Auto;
        var align = Self(s.Grid?.AlignSelf ?? GridAlign.Auto, parent.AlignItems);
        return align == GridAlign.Normal ? GridAlign.Stretch : FlexRelative(align, parent.Flex?.Wrap == FlexWrap.WrapReverse);
    }

    private void FlexBasis(ref GridItem item, ref FlexMetric m, GridStyle parent, bool column, float width,
        float? height, float availableHeight, bool intrinsic)
    {
        ref var child = ref _boxes[item.Id];
        // Percentage padding and margins use the flex container's inline size,
        // not the item's later, distributed border-box width.
        if (child.Style.Flow?.Edges is { } edges)
        {
            var used = edges.Resolve(child.Style, width);
            if (used != child.Style) { child.Style = used; child.Dirty = true; }
        }
        ref readonly var s = ref child.Style;
        var flex = item.Style.Flex ?? FlexStyle.Default;
        float? main = column ? height : width;
        m.Padding = column ? s.PaddingTop + s.PaddingBottom : s.PaddingLeft + s.PaddingRight;
        m.Margin = column ? s.MarginTop + s.MarginBottom : s.MarginLeft + s.MarginRight;
        var preferred = FlexDimension(column ? s.HeightSize : s.WidthSize, main, m.Padding, s.BorderBox);
        var minimum = FlexDimension(column ? s.MinHeightSize : s.MinWidthSize, main, m.Padding, s.BorderBox);
        var maximum = FlexDimension(column ? s.MaxHeightSize : s.MaxWidthSize, main, m.Padding, s.BorderBox);
        var basis = flex.Basis.Pixels(s.FontSize);
        float? declared = basis.Unit switch
        {
            GridUnit.Px => basis.Value,
            GridUnit.Fraction => main * basis.Value,
            _ => null
        };
        if (declared.HasValue && !s.BorderBox) declared += m.Padding;
        if (basis.Unit == GridUnit.Auto && !flex.Content) declared = preferred;
        bool automatic = !minimum.HasValue && !s.Clip && !(column ? item.Style.ZeroMinHeight : item.Style.ZeroMinWidth);
        float minContent = m.Padding, maxContent = m.Padding;
        if (column)
        {
            float px = s.PaddingLeft + s.PaddingRight, margins = s.MarginLeft + s.MarginRight;
            float? cross = FlexDimension(s.WidthSize, width, px, s.BorderBox);
            bool stretch = s.WidthSize.Unit == SizeUnit.Auto && FlexAlignment(s, parent, true) == GridAlign.Stretch && parent.Flex?.Wrap == FlexWrap.NoWrap;
            if (cross == null && !stretch)
            {
                if (!intrinsic) GridIntrinsic(ref item, s);
                cross = IntrinsicWidth(s.WidthSize.Unit, item.MinContent, item.MaxContent, width) - margins;
            }
            item.Width = FlexClampCross(s, true, cross ?? width - margins, width);
            m.Cross = item.Width;
            if ((automatic || !declared.HasValue) && (item.Anonymous || _dom.FlatFirst(item.Id) >= 0 || _dom.Tag(item.Id) is "canvas" or "img" or "svg" or "iframe" or "video"))
            {
                MeasureGridChild(ref item, height ?? availableHeight, GridConstraint.FlexNatural);
                m.Natural = true;
                // Flex-basis:auto needs the item's content contribution. Measure
                // with FlexNatural deliberately leaves the used min-height on the
                // box for normal geometry, so peel that clamp back off here.
                ref readonly var naturalBox = ref _boxes[item.Id];
                float naturalHeight = naturalBox.Flow?.Total + naturalBox.Style.PaddingTop + naturalBox.Style.PaddingBottom ?? naturalBox.Local.Height;
                minContent = maxContent = naturalHeight;
            }
        }
        else if (automatic || !declared.HasValue)
        {
            if (!intrinsic) GridIntrinsic(ref item, s with { WidthSize = default });
            minContent = item.MinContent - m.Margin;
            maxContent = item.MaxContent - m.Margin;
            if (basis.Unit == GridUnit.Auto && !flex.Content && s.WidthSize.Unit is SizeUnit.MinContent or SizeUnit.MaxContent or SizeUnit.FitContent)
                declared = IntrinsicWidth(s.WidthSize.Unit, minContent, maxContent, width - m.Margin);
        }
        m.Basis = declared ?? (basis.Unit == GridUnit.MinContent ? minContent : maxContent);
        float autoMin = automatic ? Math.Min(minContent, preferred ?? float.PositiveInfinity) : 0;
        if (!column && preferred.HasValue && basis.Unit == GridUnit.Auto && !flex.Content) autoMin = 0;
        m.Minimum = Math.Max(m.Padding, minimum ?? Math.Min(autoMin, maximum ?? float.PositiveInfinity));
        m.Maximum = Math.Max(m.Minimum, maximum ?? float.PositiveInfinity);
        m.Size = m.Clamp(m.Basis);
    }

    // Flexbox §9.7. Freeze only violations in the direction of the net clamp,
    // leaving the other items eligible for the next share of remaining space.
    private void DistributeFlex(Span<GridItem> items, Span<FlexMetric> sizes, float available, bool grow)
    {
        double initial = available;
        for (int i = 0; i < sizes.Length; i++)
        {
            ref var m = ref sizes[i];
            var flex = items[i].Style.Flex ?? FlexStyle.Default;
            m.Frozen = (grow ? flex.Grow : flex.Shrink) == 0 || (grow ? m.Basis > m.Size : m.Basis < m.Size);
            initial -= m.Margin + (m.Frozen ? m.Size : m.Basis);
        }
        while (true)
        {
            ChargeFlow(sizes.Length);
            double free = available, sum = 0, scaled = 0;
            for (int i = 0; i < sizes.Length; i++)
            {
                ref var m = ref sizes[i];
                free -= m.Margin + (m.Frozen ? m.Size : m.Basis);
                if (m.Frozen) continue;
                var flex = items[i].Style.Flex ?? FlexStyle.Default;
                sum += grow ? flex.Grow : flex.Shrink;
                scaled += (double)flex.Shrink * Math.Max(0, m.Basis - m.Padding);
            }
            if (sum == 0) return;
            if (sum < 1 && Math.Abs(initial * sum) < Math.Abs(free)) free = initial * sum;
            double violation = 0;
            for (int i = 0; i < sizes.Length; i++)
            {
                ref var m = ref sizes[i];
                if (m.Frozen) continue;
                var flex = items[i].Style.Flex ?? FlexStyle.Default;
                double change = grow ? free * flex.Grow / sum : scaled == 0 ? 0 :
                    -Math.Abs(free) * flex.Shrink * Math.Max(0, m.Basis - m.Padding) / scaled;
                float tentative = m.Basis + (float)change;
                m.Size = m.Clamp(tentative);
                m.Violation = m.Size - tentative;
                violation += m.Violation;
            }
            if (violation == 0) return;
            foreach (ref var m in sizes)
                if (violation > 0 ? m.Violation > 0 : m.Violation < 0) m.Frozen = true;
        }
    }

    private (float Cross, float Baseline) FlexCrossSizes(Span<GridItem> items, Span<FlexMetric> sizes, GridStyle parent,
        bool column, float? definiteCross, float? height, float availableHeight)
    {
        float largest = 0, ascent = 0, descent = 0;
        for (int i = 0; i < items.Length; i++)
        {
            ref var item = ref items[i];
            ref var m = ref sizes[i];
            ref var box = ref _boxes[item.Id];
            ref readonly var s = ref box.Style;
            if (column)
            {
                largest = Math.Max(largest, m.Cross + s.MarginLeft + s.MarginRight);
                continue;
            }
            item.Width = m.Size;
            var align = FlexAlignment(s, parent, false);
            if (definiteCross.HasValue && align == GridAlign.Stretch && s.HeightSize.Unit == SizeUnit.Auto) continue;
            var constraint = !height.HasValue && s.HeightFraction.HasValue ? GridConstraint.FlexNatural : GridConstraint.FlexWidth;
            MeasureGridChild(ref item, height ?? availableHeight, constraint);
            m.Natural = true;
            m.Cross = box.Local.Height + (box.Flow is TableFlow table ? table.CaptionHeight : 0);
            largest = Math.Max(largest, m.Cross + s.MarginTop + s.MarginBottom);
            if (align == GridAlign.Baseline)
            {
                item.Baseline = box.Flow == null ? m.Cross : FirstBaseline(item.Id);
                ascent = Math.Max(ascent, item.Baseline + s.MarginTop);
                descent = Math.Max(descent, m.Cross - item.Baseline + s.MarginBottom);
            }
        }
        return (definiteCross ?? Math.Max(largest, ascent + descent), ascent);
    }

    private static (float Start, float Extra) FlexSpacing(GridAlign align, float free, int count) => align switch
    {
        GridAlign.End => (free, 0), GridAlign.Center => (free / 2, 0),
        GridAlign.SpaceBetween when count > 1 && free > 0 => (0, free / (count - 1)),
        GridAlign.SpaceAround when count > 0 && free >= 0 => (free / (2 * count), free / count),
        GridAlign.SpaceEvenly when free >= 0 => (free / (count + 1), free / (count + 1)),
        GridAlign.SpaceAround or GridAlign.SpaceEvenly => (free / 2, 0),
        _ => (0, 0)
    };

    private void PlaceFlexLine(Span<GridItem> items, Span<FlexMetric> sizes, GridStyle style, FlexStyle flex,
        float extent, float gap, float offset, float breadth, float baseline, bool definiteHeight)
    {
        bool column = flex.Column, reverse = flex.Reverse;
        var before = column ? AutoMargin.Top : AutoMargin.Left;
        var after = column ? AutoMargin.Bottom : AutoMargin.Right;
        var crossBefore = column ? AutoMargin.Left : AutoMargin.Top;
        var crossAfter = column ? AutoMargin.Right : AutoMargin.Bottom;
        if (reverse) (before, after) = (after, before);
        float free = extent - gap * (items.Length - 1);
        int auto = 0;
        for (int i = 0; i < items.Length; i++)
        {
            free -= sizes[i].Size + sizes[i].Margin;
            var margins = _boxes[items[i].Id].Style.AutoMargins;
            if ((margins & before) != 0) auto++;
            if ((margins & after) != 0) auto++;
        }
        float share = auto > 0 ? Math.Max(0, free) / auto : 0;
        var (cursor, extra) = FlexSpacing(FlexRelative(style.JustifyContent, reverse), share > 0 ? 0 : free, items.Length);
        for (int i = 0; i < items.Length; i++)
        {
            ref var item = ref items[i];
            ref var m = ref sizes[i];
            ref var b = ref _boxes[item.Id];
            ref readonly var s = ref b.Style;
            var align = FlexAlignment(s, style, column);
            float margins = column ? s.MarginLeft + s.MarginRight : s.MarginTop + s.MarginBottom;
            bool stretch = align == GridAlign.Stretch && (column ? s.WidthSize : s.HeightSize).Unit == SizeUnit.Auto;
            if (stretch) m.Cross = FlexClampCross(s, column, breadth - margins, breadth);
            if (column || stretch)
            {
                item.Width = column ? m.Cross : m.Size;
                float target = column ? m.Size : m.Cross;
                // A nested auto-height column has already laid out this subtree
                // at its natural size. Re-entering it unconditionally would double
                // the work at each level and invent a definite percentage basis.
                if (!m.Natural || definiteHeight || s.HeightSize.Unit != SizeUnit.Auto ||
                    b.Local.Width != item.Width || b.Local.Height != target)
                    MeasureGridChild(ref item, target, GridConstraint.FlexSize);
            }
            float remaining = breadth - margins - m.Cross;
            float cross = offset + (column ? s.MarginLeft : s.MarginTop);
            if (align == GridAlign.Auto)
            {
                if ((s.AutoMargins & crossBefore) != 0)
                    cross += Math.Max(0, remaining) / ((s.AutoMargins & crossAfter) != 0 ? 2 : 1);
            }
            else if (!column && align == GridAlign.Baseline) cross = offset + baseline - item.Baseline;
            else
            {
                float shift = AlignOffset(align, remaining);
                cross += flex.Wrap == FlexWrap.WrapReverse ? remaining - shift : shift;
            }
            if ((s.AutoMargins & before) != 0) cursor += share;
            float main = (reverse ? extent - cursor - m.Size - m.Margin : cursor) + (column ? s.MarginTop : s.MarginLeft);
            if ((s.AutoMargins & after) != 0) cursor += share;
            cursor += m.Size + m.Margin + gap + extra;
            float x = column ? cross : main, y = column ? main : cross;
            if (s.Flow is { Position: BoxPosition.Relative } relative)
            {
                float w = column ? breadth : extent, h = column ? extent : breadth;
                x += relative.Left.Resolve(w) ?? -relative.Right.Resolve(w) ?? 0;
                y += relative.Top.Resolve(h) ?? -relative.Bottom.Resolve(h) ?? 0;
            }
            if (b.Flow is TableFlow table) y += table.CaptionAbove;
            b.Local = new Rect(x, y, b.Local.Width, b.Local.Height);
        }
    }

    private void PlaceFlexOverlay(int id, int child, float width, float height)
    {
        ref readonly var parent = ref _boxes[id].Style;
        ref var box = ref _boxes[child];
        box.Owner = id;
        var origin = MeasurePositioned(child, width + parent.PaddingLeft + parent.PaddingRight,
            height + parent.PaddingTop + parent.PaddingBottom, parent.PaddingLeft, parent.PaddingTop);
        box.Local = new Rect(origin.X - parent.PaddingLeft + box.Style.MarginLeft,
            origin.Y - parent.PaddingTop + box.Style.MarginTop, box.Local.Width, box.Local.Height);
    }
}
