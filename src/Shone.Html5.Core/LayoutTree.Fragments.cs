using AwAUI;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    private bool _hasFragments;
    private int _flowDepth, _flowWork, _floatWork;
    private void ChargeFlow(int work = 1)
    {
        if ((_flowWork -= work) < 0) throw new InvalidOperationException("Flow placement budget exceeded.");
    }

    private static bool IsFormattingRoot(in BoxStyle s) => s.Display is BoxDisplay.FlowRoot or BoxDisplay.InlineBlock or
        BoxDisplay.Cell or BoxDisplay.Grid or BoxDisplay.Flex or BoxDisplay.Table || s.Clip || Floating(s) || s.Options?.ContainsLayout == true ||
        s.Flow is { Columns: true } or { Position: BoxPosition.Absolute or BoxPosition.Fixed };

    private (float Top, float Bottom) FragmentRange(FragmentFlow flow, int slot)
    {
        float y = flow.Top(slot);
        var row = flow.Rows[slot];
        if (row.Inline != null) return (y - row.Inline.InkOverflow, y + row.Height + row.Inline.InkOverflow);
        ref var box = ref _boxes[row.Node];
        if (flow.Slices(slot) is { } slices)
        {
            float start = y + box.Style.TranslateY + box.Style.TranslateYFraction * box.Local.Height;
            if (box.Style.MatrixRequired)
            {
                if (box.Style.Motion?.Path != null)
                {
                    var spread = Overflow(box) + slices[^1].Right;
                    return (start + slices[^1].Y - spread, start + slices[0].Height + spread);
                }
                var rect = box.Local.Offset(box.Style.TranslateX + box.Style.TranslateXFraction * box.Local.Width, start);
                var region = new Rect(rect.X, rect.Y + slices[^1].Y, slices[^1].Right, slices[0].Height - slices[^1].Y);
                var projected = region.TransformBounds(BoxMatrix(box.Style, rect));
                if (projected.IsFinite) return (projected.Top, projected.Bottom);
            }
            return (start + slices[^1].Y, start + slices[0].Height);
        }
        var range = GridRange(box);
        float top = y + range.Top, bottom = y + range.Bottom;
        if (box.Style.Flow is { Position: BoxPosition.Sticky } sticky)
        {
            if (sticky.Top.Unit != SizeUnit.Auto) bottom += Math.Max(0, flow.ContentHeight - y - OuterHeight(box));
            if (sticky.Bottom.Unit != SizeUnit.Auto) top -= y;
        }
        return (top, bottom);
    }

    private void FinishFragments(FragmentFlow flow, float advance, float height)
    {
        flow.ContentHeight = Math.Max(height, advance);
        flow.ContentWidth = 0;
        flow.ScrollBottom = advance;
        flow.OrderFragments();
        float bottom = 0;
        for (int i = 0; i < flow.Rows.Count; i++)
        {
            int slot = flow.PaintSlot(i);
            var range = FragmentRange(flow, slot);
            if (flow.Rows[slot].Inline == null)
            {
                ref var child = ref _boxes[flow.Rows[slot].Node];
                flow.ContentWidth = Math.Max(flow.ContentWidth, flow.Left(slot) + child.Local.Right + child.Style.MarginRight);
                // A definite box height does not clip the scrollable content
                // of an overflow-visible child. Propagate layout extents, not
                // paint outsets (shadows and outlines never add scroll range).
                float extent = child.Style.OverflowY == OverflowMode.Visible ? MeasuredScrollExtent(child) : child.Local.Height;
                flow.ScrollBottom = Math.Max(flow.ScrollBottom, flow.Top(slot) + child.Local.Top + extent * child.Style.CssZoom +
                    child.Style.TranslateY + child.Style.TranslateYFraction * child.Local.Height);
            }
            flow.Index(i, range.Top, range.Bottom);
            bottom = Math.Max(bottom, range.Bottom);
        }
        flow.Complete(advance, bottom);
    }

    private FragmentFlow StartFragments(int id)
    {
        _hasFragments = true;
        var flow = _boxes[id].Flow as FragmentFlow ?? new FragmentFlow();
        _boxes[id].Flow = flow;
        flow.Start();
        return flow;
    }

    private void BuildFragments(int id, float width, float height, bool definite, Exclusions? inherited = null)
    {
        if (_flowDepth >= 32) throw new InvalidOperationException("Flow nesting budget exceeded.");
        _flowDepth++;
        try
        {
            ref var box = ref _boxes[id];
            ref readonly var style = ref box.Style;
            bool columns = style.Flow?.Columns == true;
            bool hasPositioned = false;
            var tracks = columns ? ColumnTracks(style, width) : (Count: 1, Width: width, Gap: 0f);
            if (!definite && columns && _columnHeightEdit > 0 && _boxes[_columnHeightEdit].Owner == id &&
                _gridDepth == 0 && _tableDepth == 0 && box.Flow is FragmentFlow { AtomicColumns: true } previous)
            {
                ResizeColumnItem(previous, _columnHeightEdit, tracks, height);
                return;
            }
            var flow = StartFragments(id);
            flow.AtomicColumns = columns && !definite && !box.Complex && !box.AbsolutePath;
            bool containing = id == _documentRoot || PositionedContainer(style);
            bool ordered = _dom.Tag(id) == "ol";
            bool reversed = ordered && _dom.Attribute(id, "reversed") != null;
            int ordinal = ordered ? FirstOrdinal(id, reversed) : 1;
            var floats = inherited ?? _floatScratch ?? new Exclusions();
            if (inherited == null)
            {
                _floatScratch = null;
                floats.Reset(tracks.Width);
            }
            float y = 0;
            int inlineSlot = -1;
            byte generated = box.GeneratedText;
            PlaceFlowPseudo(id, true, floats, tracks.Width, definite ? height : 0, ref y);
            for (int n = _dom.FlatFirst(id); n >= 0;)
            {
                ChargeFlow();
                int child = n;
                n = _dom.FlatNext(n);
                // A plain inline wrapper around a single out-of-flow box
                // contributes no line of its own. Place the child directly
                // when this block owns its float or absolute positioning.
                if (SingleOutOfFlowChild(child, containing) is > 0 and var nested)
                {
                    ref var wrapper = ref _boxes[child];
                    wrapper.Owner = id;
                    wrapper.Slot = flow.Rows.Count;
                    wrapper.Local = Rect.Empty;
                    wrapper.Inline = true;
                    child = nested;
                }
                ref var b = ref _boxes[child];
                ref readonly var s = ref b.Style;
                if (s.Display == BoxDisplay.None) continue;
                if ((generated & 1) != 0 && s.Display >= BoxDisplay.Block &&
                    Position(s) is not (BoxPosition.Absolute or BoxPosition.Fixed) && !Floating(s))
                {
                    InlineAroundFloats(id, -1, -1, flow, floats, ref y, height, columns, 1);
                    generated &= 2;
                    flow.AtomicColumns = false;
                }
                b.Owner = id;
                b.Slot = flow.Rows.Count;
                b.Inline = false;
                if (s.Fixed)
                {
                    if (NeedsStaticPosition(s)) _fixedOrigins[child] = StaticPosition(s, flow, inlineSlot, y);
                    MeasureFixed(child);
                    continue;
                }
                if (flow.AtomicColumns && s.Display >= BoxDisplay.Block && s.Flow is not
                    { AvoidBreak: true, SpanAll: false, BreakAfter: false, BreakBefore: false }) flow.AtomicColumns = false;
                hasPositioned |= Position(s) is BoxPosition.Absolute or BoxPosition.Relative;
                if (Position(s) == BoxPosition.Absolute)
                {
                    if (containing && (s.Flow!.FixedOwner < 0 || s.Flow.FixedOwner == id))
                    {
                        var origin = StaticPosition(s, flow, inlineSlot, y);
                        flow.Add(new() { Node = child }, origin.X, origin.Y, Layer(s));
                    }
                    continue;
                }
                if (s.Display < BoxDisplay.Block)
                {
                    while (n >= 0 && _boxes[n].Style.Display < BoxDisplay.Block && SingleOutOfFlowChild(n, containing) < 0)
                        n = _dom.FlatNext(n);
                    int before = flow.Rows.Count;
                    InlineAroundFloats(id, child, n, flow, floats, ref y, height, columns, n < 0 ? generated : (byte)(generated & 1));
                    generated = n < 0 ? (byte)0 : (byte)(generated & 2);
                    if (flow.Rows.Count != before)
                    {
                        inlineSlot = flow.Rows.Count - 1;
                        flow.AtomicColumns = false;
                    }
                    continue;
                }
                if (flow.Rows.Count == 256 && flow.Rows.Capacity == 256)
                {
                    // Pay for one count pass only when a large list first grows.
                    int capacity = 257;
                    for (int c = n; c >= 0; c = _dom.FlatNext(c))
                        if (_boxes[c].Style.Display >= BoxDisplay.Block) capacity++;
                    flow.Rows.EnsureCapacity(capacity);
                    flow.Offsets.EnsureCapacity(capacity);
                }
                AssignOrdinal(child, ordered, reversed, ref ordinal);
                float x = 0, top = y;
                bool floating = Floating(s);
                float childWidth = columns && s.Flow?.SpanAll == true ? width : tracks.Width;
                if (floating)
                {
                    Measure(child, ShrinkToFit(child, childWidth), height);
                    float outer = Math.Max(0, b.Local.Width + s.MarginLeft + s.MarginRight);
                    top = Math.Max(floats.LastTop, floats.Clear(y, s.Flow!.Clear));
                    var band = floats.Fit(ref top, outer, ref _floatWork, floating: true);
                    bool left = s.Flow.Float == FloatSide.Left;
                    x = left ? band.Left : band.Right - outer;
                    floats.Add(left, left ? x + outer : x, top, top + OuterHeight(b), y, outer, s.Visual?.ShapeOutside);
                }
                else
                {
                    inlineSlot = -1;
                    float cleared = floats.Clear(y, s.Flow?.Clear ?? FloatSide.None);
                    // Clearance moves the block's border edge below the float.
                    // Its top margin is consumed by that clearance rather than
                    // being added a second time after the float's margin edge.
                    top = cleared > y ? Math.Max(y, cleared - s.MarginTop) : y;
                    if (floats.Active(top) && IsFormattingRoot(s))
                    {
                        float edges = s.MarginLeft + s.MarginRight;
                        float required = s.WidthSize.Resolve(childWidth) is float w
                            ? w + edges + (s.BorderBox ? 0 : s.PaddingLeft + s.PaddingRight) : edges + s.PaddingLeft + s.PaddingRight;
                        var band = floats.Fit(ref top, required, ref _floatWork);
                        x = band.Left;
                        if (s.WidthSize.Unit == SizeUnit.Auto) childWidth = band.Right - x;
                    }
                    if (!IsFormattingRoot(s) && (floats.Active(top) || b.FloatPath) &&
                        (_dom.FlatFirst(child) >= 0 || b.GeneratedText != 0 || HasFlowPseudo(child)))
                        Measure(child, childWidth, height, exclusions: floats, blockTop: top);
                    else Measure(child, childWidth, height);
                    y = top + OuterHeight(b);
                }
                long layer = Layer(s);
                if (layer == 0 && b.Flow is GridFlow && InPositionedGroup(b)) layer = 3;
                flow.Add(new() { Node = child, Height = floating ? 0 : OuterHeight(b) }, x, top, layer);
                if (containing && b.AbsolutePath && !FixedContainer(s))
                    CollectAbsolute(id, child, flow, x, top);
            }
            if (generated != 0)
            {
                InlineAroundFloats(id, -1, -1, flow, floats, ref y, height, columns, generated);
                flow.AtomicColumns = false;
            }
            PlaceFlowPseudo(id, false, floats, tracks.Width, definite ? height : 0, ref y);
            if (columns)
                y = ArrangeColumns(flow, tracks, definite ? height : null, style.Flow!.FillAuto);
            else if (inherited == null && (IsFormattingRoot(style) || id == _html || IsGrid(_boxes[box.Owner].Style.Display) || IsFlex(_boxes[box.Owner].Style.Display)))
                y = floats.Clear(y, FloatSide.Both);
            if (!definite && style.Display == BoxDisplay.Block && !IsFormattingRoot(style) && style.PaddingBottom == 0 &&
                style.MinHeightSize.Unit is (SizeUnit.Auto or SizeUnit.Pixels) && style.MinHeightSize.Value == 0 &&
                LastInFlowBlock(flow) is int lastChild and >= 0)
            {
                // UsedBlockHeight removes the collapsed margin from the content
                // box. Keep it in the flow so OuterHeight propagates it once.
                ref readonly var last = ref _boxes[lastChild];
                if (!IsFormattingRoot(last.Style)) flow.CollapsedAfter = AfterMargin(last);
            }
            float used = definite ? height : Math.Max(0, y - flow.CollapsedAfter);
            if (hasPositioned || box.AbsolutePath) PlacePositioned(id, flow, width, used, definite);
            FinishFragments(flow, y, used);
            if (inherited == null && floats.Reusable) _floatScratch = floats;
        }
        finally { _flowDepth--; }
    }

    private int SingleOutOfFlowChild(int id, bool containing)
    {
        ref readonly var wrapper = ref _boxes[id];
        if (!wrapper.FloatPath && !(containing && wrapper.AbsolutePath)) return -1;
        ref readonly var s = ref wrapper.Style;
        if (s.Display != BoxDisplay.Inline || wrapper.GeneratedText != 0 || PositionedContainer(s) ||
            s.Clip || s.ClipPath != null || s.Mask != null || s.MaskStack != null || s.Invisible ||
            s.Visual?.Isolated == true || s.Visual?.Mix is not (null or AwAUI.Graphics.BlendMode.SrcOver) ||
            s.Opacity < 1 || !s.Background.IsTransparent || s.Backdrop != null || s.Image != null ||
            s.ImageStack != null || s.PaddingLeft != 0 || s.PaddingRight != 0 || s.PaddingTop != 0 ||
            s.PaddingBottom != 0 || s.MarginLeft != 0 || s.MarginRight != 0 || s.OutlineWidth > 0 ||
            s.Shadow.Enabled || _generatedBoxes.Count != 0 &&
                (_generatedBoxes.ContainsKey((id, true)) || _generatedBoxes.ContainsKey((id, false)))) return -1;
        int found = -1;
        for (int child = _dom.FlatFirst(id); child >= 0; child = _dom.FlatNext(child))
        {
            ChargeFlow();
            ref readonly var style = ref _boxes[child].Style;
            if (style.Display == BoxDisplay.None ||
                _dom.Tag(child) == "#text" && OnlyCollapsible(_dom.TextContent(child), s.WhiteSpace)) continue;
            if (found >= 0 || !Floating(style) && !(containing && Position(style) == BoxPosition.Absolute &&
                style.Flow!.FixedOwner < 0)) return -1;
            found = child;
        }
        return found;
    }

    private int LastInFlowBlock(FragmentFlow flow)
    {
        for (int i = flow.Rows.Count - 1; i >= 0; i--)
        {
            var row = flow.Rows[i];
            if (row.Inline != null) return -1;
            ref readonly var style = ref _boxes[row.Node].Style;
            if (style.Display == BoxDisplay.None || Floating(style) || Position(style) is BoxPosition.Absolute or BoxPosition.Fixed) continue;
            return style.Display == BoxDisplay.Block ? row.Node : -1;
        }
        return -1;
    }

    private void AssignOrdinal(int child, bool ordered, bool reversed, ref int ordinal)
    {
        if (_dom.Tag(child) != "li") return;
        if (ordered) ordinal = Integer(_dom.Attribute(child, "value")) ?? ordinal;
        _boxes[child].Ordinal = ordinal;
        ordinal = (int)Math.Clamp((long)ordinal + (reversed ? -1 : 1), int.MinValue, int.MaxValue);
        _hasDeferred = _refreshVisible = true;
    }
}
