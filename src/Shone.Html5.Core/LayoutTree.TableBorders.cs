using AwAUI;
using AwAUI.Graphics;
using System.Runtime.InteropServices;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    private readonly record struct BorderCandidate(int Line, float Start, float End, float Position,
        float Width, int Rank, Color Ink);
    private readonly record struct BorderSegment(Rect Bounds, Color Ink, float Bottom);

    private bool CollapsedPart(int id)
    {
        for (int depth = 0; depth <= 3; depth++)
        {
            ref readonly var b = ref _boxes[id];
            if (b.Flow is TableFlow table) return b.Style.Collapse && table.Borders != null;
            if (b.Style.Display is not (BoxDisplay.Cell or BoxDisplay.Row or BoxDisplay.HeaderGroup or
                BoxDisplay.RowGroup or BoxDisplay.FooterGroup) || b.Owner == id || b.Owner < 0) break;
            id = b.Owner;
        }
        return false;
    }

    // Keep spans intact. The starts and ends of incident cells split a shared
    // boundary, so rowspan=0 never allocates one edge for each row in the group.
    private void CollapseBorders(int id, TableFlow flow, TableScratch data)
    {
        var candidates = data.Edges;
        int nx = data.Tracks.Count, ny = data.Rows.Count;
        if (nx == 0 || ny == 0) { flow.Borders = null; return; }
        var last = data.Tracks[^1];
        float width = last.Left + last.Width, height = data.Rows[^1].Top + data.Rows[^1].Height;
        void Add(int source, int priority, int left, int right, int top, int bottom)
        {
            if (source < 0) return;
            var edge = _boxes[source].Style.Flow?.Edges;
            if (edge == null && priority != 10) return;
            float x1 = data.Tracks[left].Left, x2 = right == nx ? width : data.Tracks[right].Left;
            float y1 = data.Rows[top].Top, y2 = bottom == ny ? height : data.Rows[bottom].Top;
            // A zero-width cell side marks where row or column borders may
            // appear. The interior of a spanning cell has no incident side.
            float t = edge?.Hidden(0) == true ? float.PositiveInfinity : edge?.Top ?? 0;
            float r = edge?.Hidden(1) == true ? float.PositiveInfinity : edge?.Right ?? 0;
            float b = edge?.Hidden(2) == true ? float.PositiveInfinity : edge?.Bottom ?? 0;
            float l = edge?.Hidden(3) == true ? float.PositiveInfinity : edge?.Left ?? 0;
            if (priority == 10 || t > 0) candidates.Add(new(top, x1, x2, y1, t, priority, edge?.Ink ?? default));
            if (priority == 10 || b > 0) candidates.Add(new(bottom, x1, x2, y2, b, priority + 1, edge?.BottomInk ?? default));
            if (priority == 10 || l > 0) candidates.Add(new(~left, y1, y2, x1, l, priority, edge?.LeftInk ?? default));
            if (priority == 10 || r > 0) candidates.Add(new(~right, y1, y2, x2, r, priority + 1, edge?.RightInk ?? default));
        }
        Add(id, 0, 0, nx, 0, ny);
        foreach (var column in data.Columns)
            Add(column.Id, _boxes[column.Id].Style.Display == BoxDisplay.ColumnGroup ? 2 : 4,
                column.Start, column.Start + column.Count, 0, ny);
        foreach (var section in data.Groups) Add(section.Id, 6, 0, nx, section.First, section.Limit);
        for (int i = 0; i < ny; i++) Add(data.Rows[i].Id, 8, 0, nx, i, i + 1);
        bool needsBoundary = candidates.Count != 0;
        for (int i = 0; i < ny; i++)
        {
            var row = data.Rows[i];
            for (int j = row.First; j < row.Limit; j++)
            {
                var cell = data.Cells[j];
                if (!needsBoundary && _boxes[cell.Id].Style.Flow?.Edges == null) continue;
                Add(cell.Id, 10, cell.Column, cell.Column + cell.Span, i, cell.End);
            }
        }
        if (candidates.Count == 0) return;
        candidates.Sort(static (a, b) => a.Line == b.Line ? a.Start.CompareTo(b.Start) : a.Line.CompareTo(b.Line));
        var output = flow.Borders ??= [];
        var edges = CollectionsMarshal.AsSpan(candidates);
        var perimeter = _boxes[id].Style.Flow?.Edges;
        // Each side of a row/column boundary has one owner per table role.
        // Expire candidates by rank so a table-wide border does not retain
        // every shorter interval until the opposite corner.
        Span<int> active = stackalloc int[12];
        for (int i = 0; i < edges.Length;)
        {
            active.Fill(-1);
            int line = edges[i].Line;
            bool vertical = line < 0;
            float start = edges[i].Start;
            while (true)
            {
                while (i < edges.Length && edges[i].Line == line && edges[i].Start <= start)
                {
                    active[edges[i].Rank] = i;
                    i++;
                }
                float end = i < edges.Length && edges[i].Line == line ? edges[i].Start : float.PositiveInfinity;
                BorderCandidate winner = default;
                bool boundary = vertical ? line == ~0 || line == ~nx : line == 0 || line == ny;
                foreach (int j in active)
                {
                    if (j < 0) continue;
                    ref readonly var e = ref edges[j];
                    if (e.End <= start) continue;
                    boundary |= e.Rank >= 10;
                    end = Math.Min(end, e.End);
                    if (e.Width > winner.Width || e.Width == winner.Width && e.Rank > winner.Rank) winner = e;
                }
                if (boundary && winner.Width > 0 && float.IsFinite(winner.Width) && !winner.Ink.IsTransparent)
                {
                    float thickness = winner.Width;
                    float p = winner.Position - thickness / 2;
                    if (line == 0) p = Math.Max(p, -(perimeter?.Top ?? 0) / 2);
                    if (line == ~0) p = Math.Max(p, -(perimeter?.Left ?? 0) / 2);
                    if (line == ny) p = Math.Min(p, height + (perimeter?.Bottom ?? 0) / 2 - thickness);
                    if (line == ~nx) p = Math.Min(p, width + (perimeter?.Right ?? 0) / 2 - thickness);
                    var rect = vertical ? new Rect(p, start, thickness, end - start) : new Rect(start, p, end - start, thickness);
                    output.Add(new(rect, winner.Ink, rect.Bottom));
                }
                if (!float.IsFinite(end)) break;
                start = end;
            }
        }
        output.Sort(static (a,b) => a.Bounds.Top.CompareTo(b.Bounds.Top));
        float bottomEdge = float.NegativeInfinity;
        foreach (ref var segment in CollectionsMarshal.AsSpan(output))
        {
            bottomEdge = Math.Max(bottomEdge, segment.Bounds.Bottom);
            segment = segment with { Bottom = bottomEdge };
        }
    }

    private void PaintCollapsedBorders(DrawingContext dc, List<BorderSegment> borders, float x, float y, Rect clip)
    {
        int first = 0, end = borders.Count;
        while (first < end)
        {
            int mid = (first + end) / 2;
            if (borders[mid].Bottom <= clip.Top - y) first = mid + 1;
            else end = mid;
        }
        foreach (ref readonly var edge in CollectionsMarshal.AsSpan(borders)[first..])
        {
            if (edge.Bounds.Top > clip.Bottom - y) break;
            var rect = edge.Bounds.Offset(x, y);
            if (rect.Intersects(clip)) Fill(dc, rect, edge.Ink);
        }
    }
}
