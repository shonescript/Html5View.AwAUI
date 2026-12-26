namespace Shone.Html5;

// CSS Grid §8. The input is already in order-modified document order. During
// packing only, Column is the fast axis and Row the slow one, even for column flow.
internal sealed class GridPlacement
{
    private const int Auto = int.MinValue, MaxTracks = 65_536;
    private int _budget;
    internal int Columns { get; private set; }
    internal int Rows { get; private set; }
    internal int ColumnOffset { get; private set; }
    internal int RowOffset { get; private set; }

    private readonly record struct Axis(GridTemplate? Template, GridAreas? Areas, int Tracks, int Size, bool Column);
    private readonly Dictionary<(GridLine Line, bool Column, bool End, int Anchor), int> _names = [];
    private readonly Dictionary<(int X, int Y, int Width, int Height), (int X, int Y)> _dense = [];

    internal void Place(Span<GridItem> items, GridStyle container, int explicitColumns, int explicitRows)
    {
        PlaceItems(items, container, explicitColumns, explicitRows);
        // A subgridded axis cannot create implicit tracks beyond its assigned span.
        if (container.Columns?.Bound == true)
        {
            foreach (ref var item in items)
                Clamp(ref item.Column, ref item.ColumnSpan, ColumnOffset, explicitColumns);
            Columns = explicitColumns;
            ColumnOffset = 0;
        }
        if (container.Rows?.Bound == true)
        {
            foreach (ref var item in items)
                Clamp(ref item.Row, ref item.RowSpan, RowOffset, explicitRows);
            Rows = explicitRows;
            RowOffset = 0;
        }
        static void Clamp(ref int first, ref int span, int offset, int count)
        {
            int end = first + span - offset;
            first = Math.Clamp(first - offset, 0, count - 1);
            span = Math.Clamp(end, first + 1, count) - first;
        }
    }

    private void PlaceItems(Span<GridItem> items, GridStyle container, int explicitColumns, int explicitRows)
    {
        // Charge a probe per row visited, run traversed or template line tested,
        // not per cell covered. This bounds irregular spans and dense rescans.
        _budget = 4_000_000;
        ColumnOffset = RowOffset = 0;
        Columns = Limit(Math.Max(explicitColumns, container.Areas?.ColumnCount ?? 0));
        Rows = Limit(Math.Max(explicitRows, container.Areas?.RowCount ?? 0));
        var columns = new Axis(container.Columns, container.Areas, explicitColumns, Columns, true);
        var rows = new Axis(container.Rows, container.Areas, explicitRows, Rows, false);
        try
        {
            // Resolve against the original explicit grid, never against a grid
            // enlarged by earlier items. Negative starts are valid until rebased.
            bool pack = false;
            foreach (ref var item in items)
            {
                var style = item.Style;
                (item.Column, item.ColumnSpan) = Resolve(columns, style.ColumnStart, style.ColumnEnd);
                (item.Row, item.RowSpan) = Resolve(rows, style.RowStart, style.RowEnd);
                if (item.Column != Auto)
                {
                    ColumnOffset = Math.Max(ColumnOffset, -item.Column);
                    Columns = Math.Max(Columns, item.Column + item.ColumnSpan);
                }
                if (item.Row != Auto)
                {
                    RowOffset = Math.Max(RowOffset, -item.Row);
                    Rows = Math.Max(Rows, item.Row + item.RowSpan);
                }
                pack |= item.Column == Auto || item.Row == Auto;
            }
            Columns = Limit(Columns + ColumnOffset);
            Rows = Limit(Rows + RowOffset);
            if (!pack && ColumnOffset == 0 && RowOffset == 0) return;
            foreach (ref var item in items)
            {
                if (item.Column != Auto) item.Column += ColumnOffset;
                if (item.Row != Auto) item.Row += RowOffset;
                if (pack && container.ColumnFlow) Transpose(ref item);
            }
            if (!pack) return;
            if (container.ColumnFlow)
            {
                (Rows, Columns) = Pack(items, Rows, Columns, container.Dense);
                foreach (ref var item in items) Transpose(ref item);
            }
            else (Columns, Rows) = Pack(items, Columns, Rows, container.Dense);
        }
        finally
        {
            _names.Clear(); // GridLine can refer to a string from the stylesheet.
            _dense.Clear();
            Array.Clear(_rows, 0, _usedRows);
            _usedRows = _usedRuns = 0;
            // The null sentinel pushes a full 65,536-row grid into the next capacity bucket.
            if (_runs.Length > 2 * MaxTracks) _runs = [];
        }
    }

    private static void Transpose(ref GridItem item)
    {
        (item.Column, item.Row) = (item.Row, item.Column);
        (item.ColumnSpan, item.RowSpan) = (item.RowSpan, item.ColumnSpan);
    }

    private (int Start, int Span) Resolve(Axis axis, GridLine start, GridLine end)
    {
        int a = Line(axis, start, false), b = Line(axis, end, true);
        if (a != Auto && b != Auto)
            return (Math.Min(a, b), Math.Max(1, Math.Abs(b - a)));
        // Two spans discard the end span. A lone named span cannot anchor
        // itself, so it becomes span 1 regardless of its occurrence count.
        var span = start.Span ? start : end;
        int count = span.Span ? Limit(Math.Max(1, span.Number)) : 1;
        if (a == Auto && b == Auto) return (Auto, span.Name == null ? count : 1);
        if (!span.Span || span.Name == null) return (a == Auto ? b - count : a, count);
        var key = (span, axis.Column, a != Auto, a == Auto ? b : a);
        if (!_names.TryGetValue(key, out int edge))
        {
            edge = a == Auto ? Named(axis, span.Name, b - 1, -count) : Named(axis, span.Name, a + 1, count);
            if (_names.Count < 4096) _names.Add(key, edge);
        }
        return a == Auto ? (edge, b - edge) : (a, edge - a);
    }

    private int Line(Axis axis, GridLine line, bool end)
    {
        if (line.Span || line == default) return Auto;
        int n = line.Number;
        if (n < -MaxTracks - 1 || n > MaxTracks + 1) throw new InvalidOperationException("Grid line budget exceeded.");
        if (line.Name is not { } name) return n > 0 ? n - 1 : axis.Size + n + 1;
        var key = (line, axis.Column, end, Auto);
        if (_names.TryGetValue(key, out int value)) return value;
        value = Auto;
        if (n == 0)
        {
            // A bare ident prefers the first foo-start / foo-end line, whether
            // it comes from an area or an explicitly declared line name.
            string suffix = end ? "-end" : "-start";
            if (name.Length > GridTemplate.MaxName) throw new InvalidOperationException("Grid name budget exceeded.");
            Span<char> full = stackalloc char[name.Length + suffix.Length];
            name.CopyTo(full);
            suffix.CopyTo(full[name.Length..]);
            value = Named(axis, full, 0, 1, exact: true);
            n = 1;
        }
        if (value == Auto) value = Named(axis, name, n > 0 ? 0 : axis.Size, n);
        if (_names.Count < 4096) _names.Add(key, value);
        return value;
    }

    private int Named(Axis axis, ReadOnlySpan<char> name, int from, int number, bool exact = false)
    {
        int areaLine = Auto;
        if (axis.Areas is { } areas)
        {
            bool start = name.EndsWith("-start", StringComparison.Ordinal);
            if ((start || name.EndsWith("-end", StringComparison.Ordinal)) &&
                areas.TryGetValue(name[..^(start ? 6 : 4)], out var area))
                areaLine = axis.Column ? (start ? area.ColumnStart : area.ColumnEnd) : (start ? area.RowStart : area.RowEnd);
        }
        int step = Math.Sign(number);
        int first = step > 0 ? Math.Max(0, from) : Math.Min(axis.Size, from);
        for (int i = first; (uint)i <= (uint)axis.Size; i += step)
        {
            Charge();
            if (i != areaLine && (i > axis.Tracks || axis.Template?.HasName(i, name, axis.Tracks, ref _budget) != true)) continue;
            number -= step;
            if (number == 0) return i;
        }
        // Only implicit lines on the side of the search count as matches.
        if (exact) return Auto;
        return (step > 0 ? Math.Max(axis.Size, from - 1) : Math.Min(0, from + 1)) + number;
    }

    private (int Width, int Height) Pack(Span<GridItem> items, int width, int height, bool dense)
    {
        // 1. Definite rectangles may overlap. Reserve their union before
        // considering any earlier auto item.
        Reserve(height);
        foreach (ref var item in items)
            if (item.Row != Auto && item.Column != Auto) Occupy(item.Column, item.Row, item.ColumnSpan, item.RowSpan);

        // 2. Row-locked items can generate more columns. Sparse cursors are
        // per starting row, not global, and ignore definite placements.
        // 3. Include the largest still-automatic column span before wrapping.
        foreach (ref var item in items)
        {
            if (item.Column != Auto) continue;
            width = Math.Max(width, item.ColumnSpan);
            if (item.Row == Auto) continue;
            int x = dense ? Resume(item).X : _rows[item.Row].Cursor;
            while (Conflict(x, item.Row, item.ColumnSpan, item.RowSpan, out int right, out _)) x = right;
            width = Limit(Math.Max(width, x + item.ColumnSpan));
            _rows[item.Row].Cursor = x + item.ColumnSpan;
            PlaceAt(ref item, x, item.Row, dense);
        }

        // 4. Remaining items can grow only the slow axis. The sparse cursor
        // stays at the *start* of the last placement, not its far edge.
        int column = 0, row = 0;
        foreach (ref var item in items)
        {
            if (item.Row != Auto) continue;
            if (dense) (column, row) = Resume(item);
            if (item.Column != Auto)
            {
                if (!dense && item.Column < column) row++;
                column = item.Column;
                while (Conflict(column, row, item.ColumnSpan, item.RowSpan, out _, out int below)) row = below;
            }
            else
            {
                while (true)
                {
                    if (column + item.ColumnSpan > width) { column = 0; row++; }
                    if (!Conflict(column, row, item.ColumnSpan, item.RowSpan, out int right, out _)) break;
                    column = right;
                }
            }
            height = Limit(Math.Max(height, row + item.RowSpan));
            Reserve(height);
            PlaceAt(ref item, column, row, dense);
        }
        return (width, height);
    }

    // Occupancy only grows. For identical constraints and spans, all earlier
    // failures are still failures. Other shapes must still retry from the origin.
    private (int X, int Y) Resume(in GridItem item) =>
        _dense.GetValueOrDefault((item.Column, item.Row, item.ColumnSpan, item.RowSpan));

    private void PlaceAt(ref GridItem item, int x, int y, bool dense)
    {
        if (dense && _dense.Count < MaxTracks)
            _dense[(item.Column, item.Row, item.ColumnSpan, item.RowSpan)] =
                item.Column == Auto ? (x + item.ColumnSpan, y) : (x, y + item.RowSpan);
        item.Column = x;
        item.Row = y;
        Occupy(x, y, item.ColumnSpan, item.RowSpan);
    }

    // Sorted, disjoint half-open runs per occupied row. Index zero is null.
    // A regular grid needs just one run per row. A moving finger handles both
    // appending fixed items and a cursor crossing holes without repeated scans.
    private struct Run { internal int Start, End, Next; }
    private struct Row { internal int First, Finger, Cursor; }
    private Row[] _rows = [];
    private Run[] _runs = [];
    private int _usedRows, _usedRuns;

    private void Reserve(int count)
    {
        if (count > _rows.Length)
        {
            int capacity = Math.Clamp(_rows.Length * 2, 8, MaxTracks);
            Array.Resize(ref _rows, Math.Max(count, capacity));
        }
        _usedRows = count;
    }

    private int Before(ref Row row, int x)
    {
        int prev = row.Finger;
        if (prev != 0 && _runs[prev].Start > x) prev = 0;
        int next = prev == 0 ? row.First : _runs[prev].Next;
        while (next != 0 && _runs[next].Start <= x)
        {
            Charge();
            prev = next;
            next = _runs[prev].Next;
        }
        return row.Finger = prev;
    }

    private bool Conflict(int x, int y, int width, int height, out int right, out int below)
    {
        int limit = Math.Min(_usedRows, y + height);
        for (int i = y; i < limit; i++)
        {
            Charge();
            ref var row = ref _rows[i];
            int run = Before(ref row, x);
            if (run == 0) run = row.First;
            else if (_runs[run].End <= x) run = _runs[run].Next;
            if (run == 0 || _runs[run].Start >= x + width) continue;
            right = _runs[run].End;
            below = i + 1;
            return true;
        }
        right = below = 0;
        return false;
    }

    private void Occupy(int x, int y, int width, int height)
    {
        int end = x + width;
        foreach (ref var row in _rows.AsSpan(y, height))
        {
            Charge();
            int prev = Before(ref row, x);
            int next = prev == 0 ? row.First : _runs[prev].Next;
            int run;
            if (prev != 0 && _runs[prev].End >= x) run = prev;
            else if (next != 0 && _runs[next].Start <= end)
            {
                run = next;
                _runs[run].Start = x;
                next = _runs[run].Next;
            }
            else
            {
                // At most 1,048,575 non-contiguous insertions (12 MiB of runs).
                if (++_usedRuns >= 1 << 20) throw new InvalidOperationException("Grid occupancy budget exceeded.");
                if (_usedRuns >= _runs.Length) Array.Resize(ref _runs, Math.Max(16, _runs.Length * 2));
                run = _usedRuns;
                _runs[run] = new Run { Start = x };
                if (prev == 0) row.First = run;
                else _runs[prev].Next = run;
            }
            row.Finger = run;
            ref var current = ref _runs[run];
            current.End = Math.Max(current.End, end);
            while (next != 0 && _runs[next].Start <= current.End)
            {
                Charge();
                current.End = Math.Max(current.End, _runs[next].End);
                next = _runs[next].Next;
            }
            current.Next = next;
        }
    }

    private static int Limit(int count) => (uint)count <= MaxTracks ? count :
        throw new InvalidOperationException("Grid track budget exceeded.");

    private void Charge()
    {
        if (--_budget < 0) throw new InvalidOperationException("Grid placement budget exceeded.");
    }
}
