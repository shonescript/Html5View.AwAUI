using System.Runtime.InteropServices;
using AwAUI;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    private static (int Count, float Width, float Gap) ColumnTracks(in BoxStyle style, float width)
    {
        var gap = (style.Grid?.ColumnGap ?? default).Pixels(style.FontSize);
        float spacing = gap.Unit switch
        {
            GridUnit.Auto => style.FontSize, GridUnit.Fraction => width * gap.Value, _ => gap.Value
        };
        var columns = style.Flow!;
        int count = columns.ColumnCount;
        if (columns.ColumnWidth > 0)
        {
            float fit = Math.Max(1, MathF.Floor((width + spacing) / (Math.Max(1, columns.ColumnWidth) + spacing)));
            count = (int)Math.Min(count > 0 ? count : 65_537, fit);
        }
        if (count is < 1 or > 65_536) throw new InvalidOperationException("Column count budget exceeded.");
        return (count, Math.Max(0, (width - spacing * (count - 1)) / count), spacing);
    }

    private int _columnHeightEdit;

    // A single height-only edit in an auto-height set of indivisible items cannot
    // change membership or column width. Keep logical slots and reassign offsets.
    private void ResizeColumnItem(FragmentFlow flow, int id, (int Count, float Width, float Gap) tracks, float height)
    {
        _columnHeightEdit = -1;
        ref var item = ref _boxes[id];
        Measure(id, tracks.Width, height);
        var rows = CollectionsMarshal.AsSpan(flow.Rows);
        rows[item.Slot].Height = OuterHeight(item);
        float advance = ArrangeAtomic(rows, CollectionsMarshal.AsSpan(flow.Offsets), tracks);
        FinishFragments(flow, advance, advance);
    }

    private float ArrangeAtomic(ReadOnlySpan<FlowIndex.Row> rows, Span<FragmentFlow.Offset> offsets,
        (int Count, float Width, float Gap) tracks)
    {
        float limit = BalancedHeight(rows, tracks.Count, atomic: true);
        int col = 0;
        float cursor = 0, used = 0;
        for (int i = 0; i < rows.Length; i++)
        {
            if (cursor + rows[i].Height > limit) { col++; cursor = 0; }
            offsets[i].X = col * (tracks.Width + tracks.Gap);
            offsets[i].Y = cursor;
            cursor += rows[i].Height;
            used = Math.Max(used, cursor);
        }
        return used;
    }

    // Each spanner ends a column set. Balance the preceding set independently;
    // only the last set may just fill a definite height in sequence.
    private float ArrangeColumns(FragmentFlow flow, (int Count, float Width, float Gap) tracks, float? height, bool sequential)
    {
        float y = 0;
        var rows = CollectionsMarshal.AsSpan(flow.Rows);
        var offsets = CollectionsMarshal.AsSpan(flow.Offsets);
        if (flow.AtomicColumns) return ArrangeAtomic(rows, offsets, tracks);
        int start = 0;
        for (int end = 0; end <= rows.Length; end++)
        {
            if (end < rows.Length && (rows[end].Inline != null || _boxes[rows[end].Node].Style.Flow is not
                { SpanAll: true, Position: not BoxPosition.Absolute, Float: FloatSide.None })) continue;
            float available = height.HasValue ? Math.Max(0, height.Value - y) : float.PositiveInfinity;
            var set = rows[start..end];
            if (!set.IsEmpty)
            {
                float limit = sequential && end == rows.Length && height.HasValue ? available :
                    Math.Min(available, BalancedHeight(set, tracks.Count));
                int col = 0;
                float cursor = 0, used = 0;
                bool force = false;
                for (int i = start; i < end; i++)
                {
                    var flags = rows[i].Inline == null ? _boxes[rows[i].Node].Style.Flow : null;
                    if (flags?.Position == BoxPosition.Absolute) continue;
                    float h = rows[i].Height;
                    bool split = limit > 0 && cursor + h > limit && CanSlice(rows[i], limit);
                    if (i != start && (force || flags?.BreakBefore == true || cursor > 0 && cursor + h > limit && (!split || cursor >= limit)))
                    {
                        cursor = 0;
                        col++;
                    }
                    float pitch = tracks.Width + tracks.Gap;
                    offsets[i].X += col * pitch;
                    offsets[i].Y = y + cursor;
                    if (split && cursor + h > limit)
                    {
                        float extra = MathF.Ceiling((cursor + h - limit) / limit);
                        if (!float.IsFinite(extra) || extra > 65_535) throw new InvalidOperationException("Column fragment budget exceeded.");
                        ChargeFlow((int)extra + 1);
                        var parts = new Rect[(int)extra + 1];
                        float w = _boxes[rows[i].Node].Local.Width;
                        parts[0] = new Rect(0, 0, w, limit - cursor);
                        float remaining = h - parts[0].Height;
                        for (int j = 1; j < parts.Length; j++)
                        {
                            parts[j] = new Rect(j * pitch, -cursor, w, Math.Min(limit, remaining));
                            remaining -= parts[j].Height;
                        }
                        // Preserve a single DOM owner but never fill or hit the gutter.
                        flow.Slice(i, parts);
                        col += parts.Length - 1;
                        used = Math.Max(used, limit);
                        cursor = parts[^1].Height;
                    }
                    else cursor += h;
                    used = Math.Max(used, cursor);
                    force = flags?.BreakAfter == true;
                }
                y += used;
            }
            if (end == rows.Length) break;
            offsets[end].Y = y;
            y += rows[end].Height;
            start = end + 1;
        }
        return y;
    }

    // Simple empty blocks can fragment continuously. Replaced content, BFCs and
    // descendants need their own break opportunities, not a sliced bitmap.
    private bool CanSlice(in FlowIndex.Row row, float limit)
    {
        if (row.Inline != null || row.Height <= 0) return false;
        ref readonly var s = ref _boxes[row.Node].Style;
        return s.Display == BoxDisplay.Block && (s.Flow?.AvoidBreak != true || row.Height > limit) &&
            s.MarginTop == 0 && s.MarginBottom == 0 && s.PaddingTop == 0 && s.PaddingBottom == 0 &&
            !IsFormattingRoot(s) && _dom.FlatFirst(row.Node) < 0 && _dom.Tag(row.Node) is not ("canvas" or "img" or "svg" or "iframe" or "video");
    }

    // Search the minimum feasible height without remeasuring children. Equal
    // tiles and exact fits finish after one feasibility pass at the lower bound.
    private float BalancedHeight(ReadOnlySpan<FlowIndex.Row> rows, int columns, bool atomic = false)
    {
        float sum = 0, largest = 0;
        foreach (ref readonly var row in rows)
        {
            sum += row.Height;
            if (row.Height > largest && (atomic || !CanSlice(row, float.PositiveInfinity))) largest = row.Height;
        }
        if (columns == 1) return sum;
        float low = Math.Max(largest, sum / columns), high = sum;
        for (int pass = 0; pass < 32 && high > low; pass++)
        {
            ChargeFlow(rows.Length);
            float candidate = pass < 2 ? low : low + (high - low) / 2;
            float y = 0, used = 0, next = high;
            int count = 1;
            bool force = false;
            for (int i = 0; i < rows.Length; i++)
            {
                var flags = !atomic && rows[i].Inline == null ? _boxes[rows[i].Node].Style.Flow : null;
                if (flags?.Position == BoxPosition.Absolute) continue;
                bool forced = force || flags?.BreakBefore == true;
                if (!atomic && !forced && y + rows[i].Height > candidate && CanSlice(rows[i], candidate))
                {
                    float extra = MathF.Ceiling((y + rows[i].Height - candidate) / candidate);
                    if (extra > columns - count) { count = columns + 1; next = MathF.BitIncrement(candidate); break; }
                    count += (int)extra;
                    y += rows[i].Height - extra * candidate;
                    used = candidate;
                    next = MathF.BitIncrement(candidate);
                    force = flags?.BreakAfter == true;
                    continue;
                }
                if (i > 0 && (forced || y + rows[i].Height > candidate))
                {
                    // Until at least one additional item fits, every greedy break
                    // stays identical. Jump directly to the first such threshold.
                    if (!forced) next = Math.Min(next, y + rows[i].Height);
                    y = 0;
                    if (++count > columns) break;
                }
                y += rows[i].Height;
                used = Math.Max(used, y);
                force = flags?.BreakAfter == true;
            }
            if (count <= columns) high = used;
            else low = next;
        }
        return high;
    }
}
