using AwAUI;
using AwAUI.Text;
using System.Runtime.InteropServices;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    private bool _hasTables;
    private TableScratch? _tableScratch;
    private int _tableDepth;

    private sealed class TableFlow : FlowIndex
    {
        internal float CaptionHeight, CaptionAbove;
        internal bool IndependentCells;
        internal List<BorderSegment>? Borders;
    }

    // One slot per track, not per (row,column). Occupancy expires at a row index;
    // the end-of-span linked lists below also avoid expanding rowspan=0 into N rows.
    private struct Track
    {
        internal int Until, ColumnId;
        internal float Min, Max, Width, Left;
        internal bool Specified;
    }

    private struct TableCell(int id, int column, int span, int end, int next)
    {
        internal readonly int Id = id, Column = column, Span = span, End = end, Next = next;
        internal float Height, Top, Baseline;
        internal TextLayout? Text;
    }

    private struct TableRow(int id)
    {
        internal readonly int Id = id;
        internal int First, Limit, Ending = -1;
        internal float Height, Top, Baseline;
    }

    private readonly record struct Section(int Id, int First, int Limit);
    private readonly record struct ColumnBox(int Id, int Start, int Count);

    private sealed class TableScratch
    {
        internal readonly List<Section> Groups = [];
        internal readonly List<TableRow> Rows = [];
        internal readonly List<TableCell> Cells = [];
        internal readonly List<ColumnBox> Columns = [];
        internal readonly List<int> Captions = [];
        internal readonly List<Track> Tracks = [];
        internal readonly List<BorderCandidate> Edges = [];
        internal int Work;

        internal void Reserve(int count)
        {
            if (count > 16_384) throw new InvalidOperationException("Table column budget exceeded.");
            while (Tracks.Count < count) Tracks.Add(default);
        }

        internal void Clear()
        {
            Groups.Clear(); Rows.Clear(); Cells.Clear(); Columns.Clear(); Captions.Clear(); Tracks.Clear();
            Edges.Clear();
            Work = 0;
        }
    }

    // Pure text changes in a fixed grid cannot change track widths. If a definite
    // row minimum still contains the line boxes, no other cell or prefix sum moves.
    private bool CanUpdateCell(int id)
    {
        if (!_hasTables || id <= 0 || !_boxes[id].Measured || _boxes[id].Style.Display != BoxDisplay.Cell) return false;
        ref var cell = ref _boxes[id];
        ref var row = ref _boxes[cell.Owner];
        if (row.Style.Display != BoxDisplay.Row || row.Style.Height != row.Local.Height || cell.Local.Height != row.Local.Height) return false;
        int table = row.Owner;
        if (_boxes[table].Style.Display != BoxDisplay.Table) table = _boxes[table].Owner;
        return _boxes[table].Flow is TableFlow { IndependentCells: true } && _dom.FlatParent(id) == cell.Owner;
    }

    private void UpdateCell(int id)
    {
        ref var cell = ref _boxes[id];
        int table = _boxes[cell.Owner].Owner;
        if (_boxes[table].Style.Display != BoxDisplay.Table) table = _boxes[table].Owner;
        if (_boxes[table].Dirty) return; // a batched structural change will visit the dirty cell
        var rect = cell.Local;
        float required = MeasureCell(id, rect.Width, cell.AvailableHeight, null);
        if (required <= rect.Height)
        {
            AlignCell(id, rect);
            return;
        }
        _fullDamage = _refreshVisible = true;
        ref var grid = ref _boxes[table];
        grid.Dirty = true;
        Measure(table, grid.Available, grid.AvailableHeight);
        PropagateHeight(table);
    }

    private void MeasureTable(int id, float available, float availableHeight, float? width, float? height)
    {
        if (_tableDepth >= 32) throw new InvalidOperationException("Nested table layout budget exceeded.");
        _tableDepth++;
        _hasTables = true;
        var scratch = _tableScratch ?? new TableScratch();
        _tableScratch = null;
        try
        {
            ref var box = ref _boxes[id];
            ref readonly var style = ref box.Style;
            var flow = box.Flow as TableFlow ?? new TableFlow();
            box.Flow = flow;
            box.DeferredExtent = 0;
            flow.Reset();
            flow.CaptionHeight = 0;
            float dx = style.Collapse ? 0 : style.SpacingX, dy = style.Collapse ? 0 : style.SpacingY;
            float px = style.PaddingLeft + style.PaddingRight, py = style.PaddingTop + style.PaddingBottom;
            bool fixedLayout = style.FixedTable && width.HasValue;
            flow.IndependentCells = fixedLayout && !height.HasValue && _tableDepth == 1 && _gridDepth == 0;
            CollectTable(id, scratch);
            PlaceCells(scratch, flow);
            float inner = SizeTracks(scratch, Math.Max(0, available - px - style.MarginLeft - style.MarginRight),
                width - (style.BorderBox ? px : 0), dx, fixedLayout);
            float gridHeight = SizeRows(scratch, availableHeight, height - (style.BorderBox ? py : 0), dy);
            float above = 0;
            foreach (int caption in scratch.Captions)
            {
                Measure(caption, inner + px, availableHeight);
                ref var c = ref _boxes[caption];
                float h = OuterHeight(c);
                flow.CaptionHeight += h;
                if (!c.Style.CaptionBelow) above += h;
            }
            flow.CaptionAbove = above;
            float top = -above - style.PaddingTop, bottom = gridHeight + style.PaddingBottom;
            foreach (int caption in scratch.Captions)
            {
                ref var c = ref _boxes[caption];
                ref float y = ref (c.Style.CaptionBelow ? ref bottom : ref top);
                c.Local = new Rect(c.Style.MarginLeft - style.PaddingLeft, y + c.Style.MarginTop, c.Local.Width, c.Local.Height);
                y += OuterHeight(c);
                AttachBox(id, caption, 0);
            }
            flow.IncludeOverflow(flow.CaptionHeight + py);
            CommitGrid(id, scratch, inner, gridHeight, dx, dy);
            flow.Borders?.Clear();
            if (style.Collapse) CollapseBorders(id, flow, scratch);
            flow.Seal();
            box.Local = new Rect(style.MarginLeft, style.MarginTop + above, inner + px, gridHeight + py);
        }
        finally
        {
            _tableDepth--;
            scratch.Clear();
            if (scratch.Cells.Capacity <= 65_536 && scratch.Rows.Capacity <= 65_536 && scratch.Edges.Capacity <= 131_072 &&
                scratch.Captions.Capacity <= 4096 && scratch.Groups.Capacity <= 4096) _tableScratch = scratch;
        }
    }

    private void CollectTable(int id, TableScratch data)
    {
        int head = -1, foot = -1;
        for (int n = _dom.FlatFirst(id); n >= 0; n = _dom.FlatNext(n))
        {
            switch (_boxes[n].Style.Display)
            {
                case BoxDisplay.Caption: data.Captions.Add(n); break;
                case BoxDisplay.HeaderGroup when head < 0: head = n; break;
                case BoxDisplay.FooterGroup when foot < 0: foot = n; break;
                case BoxDisplay.Column: AddColumn(n, -1, data); break;
                case BoxDisplay.ColumnGroup:
                    int start = data.Tracks.Count, slot = data.Columns.Count;
                    data.Columns.Add(default);
                    for (int c = _dom.FlatFirst(n); c >= 0; c = _dom.FlatNext(c))
                        if (_boxes[c].Style.Display == BoxDisplay.Column) AddColumn(c, n, data);
                    if (data.Tracks.Count == start)
                    {
                        data.Columns.RemoveAt(slot);
                        AddColumn(n, -1, data);
                    }
                    else data.Columns[slot] = new(n, start, data.Tracks.Count - start);
                    break;
            }
        }
        if (head >= 0) AddGroup(head, data);
        int first = data.Rows.Count;
        for (int n = _dom.FlatFirst(id); n >= 0; n = _dom.FlatNext(n))
        {
            var role = _boxes[n].Style.Display;
            if (role == BoxDisplay.Row) data.Rows.Add(new(n));
            if (role is not (BoxDisplay.RowGroup or BoxDisplay.HeaderGroup or BoxDisplay.FooterGroup)) continue;
            if (data.Rows.Count > first) data.Groups.Add(new(-1, first, data.Rows.Count));
            if (n != head && n != foot) AddGroup(n, data);
            first = data.Rows.Count;
        }
        if (data.Rows.Count > first) data.Groups.Add(new(-1, first, data.Rows.Count));
        if (foot >= 0) AddGroup(foot, data);
    }

    private void AddGroup(int id, TableScratch data)
    {
        int first = data.Rows.Count;
        for (int n = _dom.FlatFirst(id); n >= 0; n = _dom.FlatNext(n))
            if (_boxes[n].Style.Display == BoxDisplay.Row) data.Rows.Add(new(n));
        if (data.Rows.Count != first) data.Groups.Add(new(id, first, data.Rows.Count));
        else { _boxes[id].Local = default; _boxes[id].Measured = false; _boxes[id].Flow = null; }
    }

    private void AddColumn(int id, int group, TableScratch data)
    {
        int start = data.Tracks.Count, count = TableAttributes.ColSpan(_dom.Attribute(id, "span"));
        data.Reserve(start + count);
        data.Columns.Add(new(id, start, count));
        ref readonly var s = ref _boxes[id].Style;
        int source = s.Width.HasValue || s.WidthFraction.HasValue || group < 0 ? id : group;
        ref readonly var spec = ref _boxes[source].Style;
        foreach (ref var track in CollectionsMarshal.AsSpan(data.Tracks).Slice(start, count))
        {
            track.ColumnId = id;
            track.Specified = spec.Width.HasValue || spec.WidthFraction.HasValue;
            track.Min = spec.Width ?? 0;
            track.Width = spec.WidthFraction ?? 0;
        }
    }

    // CSS 2.1 §17.5.3 treats inline-only vertical-align values as baseline on table cells.
    private static bool BaselineCell(CellAlign align) => align is not (CellAlign.Top or CellAlign.Middle or CellAlign.Bottom);

    private void PlaceCells(TableScratch data, TableFlow flow)
    {
        var rows = CollectionsMarshal.AsSpan(data.Rows);
        foreach (var section in data.Groups)
        for (int i = section.First; i < section.Limit; i++)
        {
            ref var row = ref rows[i];
            row.First = data.Cells.Count;
            int x = 0;
            for (int n = _dom.FlatFirst(row.Id); n >= 0; n = _dom.FlatNext(n))
            {
                if (_boxes[n].Style.Display != BoxDisplay.Cell) continue;
                int span = TableAttributes.ColSpan(_dom.Attribute(n, "colspan"));
                int down = TableAttributes.RowSpan(_dom.Attribute(n, "rowspan"));
                int end = down == 0 ? section.Limit : Math.Min(section.Limit, i + down);
                if (end > i + 1 || BaselineCell(_boxes[n].Style.Vertical)) flow.IndependentCells = false;
                while (x < data.Tracks.Count && data.Tracks[x].Until > i)
                {
                    x++;
                    if (++data.Work > 4_000_000) throw new InvalidOperationException("Table placement budget exceeded.");
                }
                if ((data.Work += span) > 4_000_000) throw new InvalidOperationException("Table span budget exceeded.");
                data.Reserve(x + span);
                foreach (ref var track in CollectionsMarshal.AsSpan(data.Tracks).Slice(x, span)) track.Until = Math.Max(track.Until, end);
                ref var last = ref rows[end - 1];
                data.Cells.Add(new(n, x, span, end, last.Ending));
                last.Ending = data.Cells.Count - 1;
                x += span;
            }
            row.Limit = data.Cells.Count;
        }
    }

    private float SizeRows(TableScratch data, float availableHeight, float? specified, float dy)
    {
        var tracks = CollectionsMarshal.AsSpan(data.Tracks);
        var rows = CollectionsMarshal.AsSpan(data.Rows);
        var cells = CollectionsMarshal.AsSpan(data.Cells);
        float top = dy;
        for (int i = 0; i < rows.Length; i++)
        {
            ref var row = ref rows[i];
            row.Top = top;
            row.Height = _boxes[row.Id].Style.Height ?? 0;
            foreach (ref var cell in cells[row.First..row.Limit])
            {
                float width = SpanWidth(tracks, cell.Column, cell.Span);
                cell.Top = top;
                cell.Height = MeasureCell(cell.Id, width, availableHeight, cell.Text);
                if (BaselineCell(_boxes[cell.Id].Style.Vertical))
                {
                    cell.Baseline = FirstBaseline(cell.Id);
                    row.Baseline = Math.Max(row.Baseline, cell.Baseline);
                }
            }
            if (row.Baseline > 0)
                foreach (ref var cell in cells[row.First..row.Limit])
                {
                    ref var box = ref _boxes[cell.Id];
                    if (!BaselineCell(box.Style.Vertical)) continue;
                    cell.Baseline = row.Baseline - cell.Baseline;
                    float content = (box.Flow?.Total ?? 0) + box.Style.PaddingTop + box.Style.PaddingBottom;
                    cell.Height = Math.Max(cell.Height, content + cell.Baseline);
                }
            for (int c = row.Ending; c >= 0; c = cells[c].Next)
                row.Height = Math.Max(row.Height, cells[c].Height - (top - cells[c].Top));
            top += row.Height + dy;
        }
        if (rows.IsEmpty) return Math.Max(0, specified ?? 0);
        if (specified > top)
        {
            float extra = (specified.Value - top) / rows.Length;
            for (int i = 0; i < rows.Length; i++) { rows[i].Height += extra; rows[i].Top += extra * i; }
            top = specified.Value;
        }
        return top;
    }

    private float MeasureCell(int id, float width, float availableHeight, TextLayout? text)
    {
        ref var b = ref _boxes[id];
        ref readonly var s = ref b.Style;
        float inner = Math.Max(0, width - s.PaddingLeft - s.PaddingRight);
        float padding = s.PaddingTop + s.PaddingBottom;
        if (_all || !b.Measured || b.Dirty || b.Available != width || b.AvailableHeight != availableHeight)
        {
            _layouts++;
            b.Dirty = b.Inline = false;
            b.Measured = true;
            b.Available = width;
            b.AvailableHeight = availableHeight;
            b.DeferredExtent = 0;
            int first = _dom.FlatFirst(id);
            if (b.Flow is TableFlow or IndexedFlow) b.Flow = null;
            if (first < 0 && b.GeneratedText == 0) b.Flow = null;
            else if (text == null) BuildRows(id, inner, availableHeight);
            else
            {
                text.Layout(inner);
                var flow = b.Flow ??= new FlowIndex();
                flow.Reset();
                var paragraph = SingleText(id, first, 0, text);
                flow.Rows.Add(new() { Node = first, Inline = paragraph, Height = paragraph.Height });
                flow.Seal();
            }
        }
        return Math.Max((b.Flow?.Total ?? 0) + padding, (s.Height ?? 0) + (s.BorderBox ? 0 : padding));
    }

    private float FirstBaseline(int id)
    {
        ref var box = ref _boxes[id];
        float fallback = box.Style.PaddingTop + (box.Flow?.Total ?? 0);
        float top = 0;
        while (_boxes[id].Flow is { Rows.Count: > 0 } flow)
        {
            top += _boxes[id].Style.PaddingTop;
            var first = flow.Rows[0];
            if (first.Inline is { } line) return line.Layout.LineCount == 0 ? fallback : top + line.Layout.GetLine(0).Baseline;
            id = first.Node;
            if (_boxes[id].Style.Display == BoxDisplay.Table) break;
            top += _boxes[id].Local.Y;
        }
        return fallback;
    }

    private void AlignCell(int id, Rect rect, float baseline = 0)
    {
        ref var box = ref _boxes[id];
        box.Local = rect;
        if (box.Flow is not { } flow) return;
        float extra = Math.Max(0, rect.Height - box.Style.PaddingTop - box.Style.PaddingBottom - flow.Total);
        flow.ContentOffset = box.Style.Vertical switch { CellAlign.Middle => extra / 2, CellAlign.Bottom => extra, CellAlign.Top => 0, _ => baseline };
    }

    private void AttachBox(int owner, int id, float advance)
    {
        ref var b = ref _boxes[id];
        var flow = _boxes[owner].Flow!;
        b.Owner = owner;
        b.Inline = b.Dirty = false;
        b.Measured = true;
        b.Slot = flow.Rows.Count;
        flow.Rows.Add(new() { Node = id, Height = advance });
        flow.IncludeOverflow(Overflow(b));
    }

    private FlowIndex BeginPart(int id, Rect rect)
    {
        _layouts++;
        ref var box = ref _boxes[id];
        box.Local = rect;
        box.DeferredExtent = 0;
        if (box.Flow is null or TableFlow or IndexedFlow) box.Flow = new FlowIndex();
        box.Flow.Reset();
        return box.Flow;
    }

    private static float SpanWidth(ReadOnlySpan<Track> tracks, int start, int count)
    {
        ref readonly var last = ref tracks[start + count - 1];
        return last.Left + last.Width - tracks[start].Left;
    }

    private void CommitGrid(int id, TableScratch data, float width, float height, float dx, float dy)
    {
        var tracks = CollectionsMarshal.AsSpan(data.Tracks);
        var rows = CollectionsMarshal.AsSpan(data.Rows);
        var cells = CollectionsMarshal.AsSpan(data.Cells);
        var grid = _boxes[id].Flow!;
        foreach (var col in data.Columns)
        {
            ref var b = ref _boxes[col.Id];
            b.Flow = null;
            b.Local = new Rect(dx + tracks[col.Start].Left, dy, SpanWidth(tracks, col.Start, col.Count), Math.Max(0, height - 2 * dy));
            AttachBox(id, col.Id, 0);
        }
        grid.Prefix = grid.Rows.Count;
        float rowWidth = Math.Max(0, width - 2 * dx);
        foreach (var group in data.Groups)
        {
            int owner = group.Id >= 0 ? group.Id : id;
            ref var last = ref rows[group.Limit - 1];
            float groupHeight = last.Top + last.Height - rows[group.First].Top;
            if (group.Id >= 0) BeginPart(owner, new Rect(dx, dy, rowWidth, groupHeight));
            for (int i = group.First; i < group.Limit; i++)
            {
                ref var row = ref rows[i];
                float gap = group.Id < 0 || i > group.First ? dy : 0;
                var rowFlow = BeginPart(row.Id, new Rect(group.Id < 0 ? dx : 0, gap, rowWidth, row.Height));
                rowFlow.Horizontal = true;
                int until = i + 1;
                for (int c = row.First; c < row.Limit; c++)
                {
                    ref var cell = ref cells[c];
                    ref var end = ref rows[cell.End - 1];
                    float h = end.Top + end.Height - row.Top;
                    AlignCell(cell.Id, new Rect(tracks[cell.Column].Left, 0, SpanWidth(tracks, cell.Column, cell.Span), h), cell.Baseline);
                    AttachBox(row.Id, cell.Id, c == row.Limit - 1 ? row.Height : 0);
                    _boxes[cell.Id].Ordinal = tracks[cell.Column].ColumnId;
                    until = Math.Max(until, cell.End);
                }
                rowFlow.Seal();
                AttachBox(owner, row.Id, row.Height + gap);
                if (until > i + 1)
                {
                    int slot = _boxes[row.Id].Slot;
                    int capacity = owner == id ? grid.Prefix + data.Groups.Count + rows.Length : group.Limit - group.First;
                    _boxes[owner].Flow!.SpanTo(slot, slot + until - i, capacity);
                }
            }
            if (group.Id >= 0)
            {
                _boxes[owner].Flow!.Seal();
                AttachBox(id, owner, groupHeight + dy);
            }
        }
    }
}
