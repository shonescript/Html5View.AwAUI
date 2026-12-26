using System.Runtime.InteropServices;
using AwAUI.Text;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    // CSS 2 table width algorithms: first allocate column hints, then first-row
    // hints (fixed) or intrinsic ranges (auto). Internal gaps belong to a span.
    private float SizeTracks(TableScratch data, float available, float? specified, float gap, bool fixedLayout)
    {
        var tracks = CollectionsMarshal.AsSpan(data.Tracks);
        if (tracks.IsEmpty) return Math.Max(0, specified ?? 0);
        float spacing = gap * (tracks.Length + 1);
        float basis = Math.Max(0, (specified ?? available) - spacing);
        foreach (ref var track in tracks) track.Max = track.Min = Math.Max(track.Min, track.Width * basis);
        var cells = CollectionsMarshal.AsSpan(data.Cells);
        if (fixedLayout && data.Rows.Count != 0) cells = cells[..data.Rows[0].Limit];
        // Resolve single tracks first; an explicit <col> wins over first-row hints.
        for (int pass = 0; pass < 2; pass++)
        foreach (ref var cell in cells)
        {
            if ((cell.Span == 1) != (pass == 0)) continue;
            var range = tracks.Slice(cell.Column, cell.Span);
            ref readonly var s = ref _boxes[cell.Id].Style;
            float padding = s.PaddingLeft + s.PaddingRight;
            float? hint = s.WidthSize.Resolve(basis);
            float requested = hint.HasValue ? hint.Value + (s.BorderBox ? 0 : padding) : 0;
            if (fixedLayout)
            {
                if (!hint.HasValue) continue;
                float remaining = requested - gap * (range.Length - 1);
                int free = 0;
                foreach (ref var t in range)
                    if (t.Specified) remaining -= t.Min; else free++;
                if (free == 0) continue;
                foreach (ref var t in range)
                {
                    if (t.Specified) continue;
                    t.Min = t.Max = Math.Max(0, remaining / free);
                    t.Specified = true;
                }
                continue;
            }
            var (min, max) = CellIntrinsic(ref cell);
            float gaps = gap * (range.Length - 1);
            min = Math.Max(min + padding, requested) - gaps;
            max = Math.Max(max + padding - gaps, min);
            if (range.Length == 1)
            {
                range[0].Min = Math.Max(range[0].Min, min);
                range[0].Max = Math.Max(range[0].Max, max);
                range[0].Specified |= hint.HasValue;
                continue;
            }
            int unconstrained = 0;
            foreach (ref var t in range)
            {
                min -= t.Min;
                max -= t.Max;
                if (!t.Specified) unconstrained++;
            }
            int recipients = unconstrained == 0 ? range.Length : unconstrained;
            foreach (ref var t in range)
            {
                if (unconstrained != 0 && t.Specified) continue;
                t.Min += Math.Max(0, min) / recipients;
                t.Max = Math.Max(t.Min, t.Max + Math.Max(0, max) / recipients);
            }
        }
        float minimum = 0, preferred = 0, flexible = 0;
        int auto = 0;
        foreach (ref var t in tracks)
        {
            minimum += t.Min;
            preferred += t.Max;
            if (!t.Specified) { auto++; flexible += t.Max; }
        }
        float used = Math.Max(minimum, specified.HasValue ? basis : Math.Min(preferred, basis));
        float ratio = preferred > minimum ? Math.Clamp((used - minimum) / (preferred - minimum), 0, 1) : 0;
        float surplus = Math.Max(0, used - preferred);
        float left = 0;
        foreach (ref var t in tracks)
        {
            t.Left = left;
            t.Width = t.Min + (t.Max - t.Min) * ratio;
            if (auto == 0) t.Width += surplus * (preferred > 0 ? t.Max / preferred : 1f / tracks.Length);
            else if (!t.Specified) t.Width += surplus * (flexible > 0 ? t.Max / flexible : 1f / auto);
            left += t.Width + gap;
        }
        return used + spacing;
    }

    private (float Min, float Max) CellIntrinsic(ref TableCell cell)
    {
        int id = cell.Id, child = _dom.FlatFirst(id);
        if (_boxes[id].GeneratedText != 0) return IntrinsicChildren(id);
        if (child < 0) return default;
        if (_dom.Tag(child) != "#text" || _dom.FlatNext(child) >= 0) return IntrinsicChildren(id);
        ref var box = ref _boxes[id];
        if (!_all && box.Measured && !box.Dirty && box.Flow is { Rows.Count: 1 } flow && flow.Rows[0].Inline is { } line)
            cell.Text = line.Layout;
        else
        {
            string value = _dom.TextContent(child);
            if (OnlyCollapsible(value, box.Style.WhiteSpace)) return default;
            _paragraphs++;
            cell.Text = LayoutText(value, box.Style, float.PositiveInfinity);
        }
        return (cell.Text.MinIntrinsicWidth, cell.Text.MaxIntrinsicWidth);
    }

    private static float IntrinsicWidth(SizeUnit unit, float min, float max, float available) => unit switch
    {
        SizeUnit.MinContent => min,
        SizeUnit.MaxContent => max,
        _ => Math.Max(min, Math.Min(max, available))
    };

    private (float Min, float Max) IntrinsicChildren(int parent)
    {
        if (IsFlex(_boxes[parent].Style.Display)) return FlexIntrinsicRange(parent);
        if (IsGrid(_boxes[parent].Style.Display)) return GridIntrinsicRange(parent);
        float min = 0, max = 0, run = 0;
        int pendingSpace = -1, measuredSpace = -1;
        float advance = 0;
        byte generated = _boxes[parent].GeneratedText;
        if ((generated & 1) != 0) IncludeGenerated(true);
        for (int n = _dom.FlatFirst(parent); n >= 0; n = _dom.FlatNext(n))
        {
            ref readonly var s = ref _boxes[n].Style;
            if (Position(s) is BoxPosition.Absolute or BoxPosition.Fixed || s.Display == BoxDisplay.None) continue;
            float lo, hi;
            if (_dom.Tag(n) == "#text")
            {
                string value = _dom.TextContent(n);
                bool collapse = s.WhiteSpace is WhiteSpace.Normal or WhiteSpace.NoWrap or WhiteSpace.PreLine;
                if (collapse && run > 0 && value.Length != 0 && Space(value[0], s.WhiteSpace)) pendingSpace = n;
                if (OnlyCollapsible(value, s.WhiteSpace)) continue;
                if (pendingSpace >= 0) IncludeSpace();
                if (collapse && Space(value[^1], s.WhiteSpace)) pendingSpace = n;
                _paragraphs++;
                var layout = LayoutText(value, s, float.PositiveInfinity);
                lo = layout.MinIntrinsicWidth;
                hi = layout.MaxIntrinsicWidth;
            }
            else
            {
                if (s.Display >= BoxDisplay.Block && !Floating(s)) pendingSpace = -1;
                else if (pendingSpace >= 0) IncludeSpace();
                if (s.Width.HasValue) lo = hi = s.Width.Value;
                else if (_dom.Tag(n) is "img" or "canvas" or "svg" or "iframe" or "video") lo = hi = ReplacedIntrinsicWidth(n);
                else if (_dom.Tag(n) is "input" or "textarea" or "select" or "progress" or "meter")
                {
                    float? width = null, height = null;
                    MeasureControl(n, s, ref width, ref height);
                    lo = hi = width ?? 0;
                }
                else (lo, hi) = IntrinsicChildren(n);
                if (s.WidthSize.Unit == SizeUnit.MinContent) hi = lo;
                if (s.WidthSize.Unit == SizeUnit.MaxContent) lo = hi;
                float padding = s.PaddingLeft + s.PaddingRight;
                float inset = s.BorderBox ? padding : 0;
                if (s.Width.HasValue) { lo -= inset; hi -= inset; }
                float minWidth = s.MinWidthSize.Unit == SizeUnit.Pixels ? Math.Max(0, s.MinWidthSize.Value - inset) : 0;
                float maxWidth = s.MaxWidthSize.Unit == SizeUnit.Pixels ? Math.Max(minWidth, s.MaxWidthSize.Value - inset) : float.PositiveInfinity;
                lo = Math.Clamp(lo, minWidth, maxWidth);
                hi = Math.Clamp(hi, minWidth, maxWidth);
                float edges = s.MarginLeft + s.MarginRight + padding;
                lo += edges;
                hi += edges;
            }
            min = Math.Max(min, lo);
            if (s.Display >= BoxDisplay.Block && !Floating(s))
            {
                max = Math.Max(max, Math.Max(run, hi));
                run = 0;
            }
            else run += hi;
        }
        if ((generated & 2) != 0) IncludeGenerated(false);
        return (min, Math.Max(min, Math.Max(max, run)));

        static bool Space(char c, WhiteSpace mode) => c is ' ' or '\t' || mode != WhiteSpace.PreLine && c is '\n' or '\r' or '\f';

        // A text node shaped alone discards its leading collapsible space.
        // Count it once between inline siblings, using the font at that space.
        void IncludeSpace()
        {
            ref readonly var style = ref _boxes[pendingSpace].Style;
            if (measuredSpace < 0 || !SameFont(_boxes[measuredSpace].Style, style))
            {
                measuredSpace = pendingSpace;
                if (style.FontSize == 0 && style.WordSpacing == 0 && style.LetterSpacing == 0) advance = 0;
                else
                {
                    _paragraphs++;
                    advance = LayoutText(" ", style with { WhiteSpace = WhiteSpace.Pre, TextIndent = default },
                        float.PositiveInfinity).MaxIntrinsicWidth;
                }
            }
            run += advance;
            pendingSpace = -1;
        }

        void IncludeGenerated(bool before)
        {
            if (GeneratedRun(parent, before, out var style) is not { } value) return;
            if (value.Length == 0)
            {
                if (pendingSpace >= 0) IncludeSpace();
                float width = EmptyInlineSize(style, 0, 0).Width + style.MarginLeft + style.MarginRight;
                min = Math.Max(min, width);
                run += width;
                return;
            }
            if (OnlyCollapsible(value, style.WhiteSpace)) return;
            if (pendingSpace >= 0) IncludeSpace();
            _paragraphs++;
            var layout = LayoutText(value, style, float.PositiveInfinity);
            min = Math.Max(min, layout.MinIntrinsicWidth);
            run += layout.MaxIntrinsicWidth;
        }
    }
}
