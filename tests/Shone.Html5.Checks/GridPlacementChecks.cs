namespace Shone.Html5;

internal static class GridPlacementChecks
{
    private static GridItem Item(int column = 0, int row = 0, int width = 1, int height = 1) => new()
    {
        Style = GridStyle.Default with
        {
            ColumnStart = new(column), RowStart = new(row),
            ColumnEnd = width == 1 ? default : new(width, Span: true),
            RowEnd = height == 1 ? default : new(height, Span: true)
        }
    };

    private static void Check(bool valid, string label)
    {
        if (!valid) throw new InvalidOperationException("G4 grid placement: " + label);
    }

    private static void At(in GridItem item, int x, int y, int width = 1, int height = 1)
    {
        var actual = (item.Column, item.Row, item.ColumnSpan, item.RowSpan);
        if (actual != (x, y, width, height))
            throw new InvalidOperationException($"G4 grid placement: expected {(x, y, width, height)}, got {actual}.");
    }

    internal static void Run()
    {
        var grid = new GridPlacement();
        grid.Place([], GridStyle.Default, 0, 0);
        Check(grid.Columns == 0 && grid.Rows == 0, "empty grid grew implicit tracks");
        Lines(grid);
        Packing(grid);
        Names(grid);
        Limits(grid);
    }

    private static void Lines(GridPlacement grid)
    {
        GridItem[] items =
        [
            new() { Style = new() { ColumnStart = new(3, Span: true), ColumnEnd = new(1), RowEnd = new(-4) } },
            Item(-1, -1, 2, 2),
            new() { Style = new() { ColumnStart = new(-3), ColumnEnd = new(-1), RowStart = new(3), RowEnd = new(1) } },
            new() { Style = new() { ColumnStart = new(2), ColumnEnd = new(2), RowStart = new(1) } },
            Item(-5, -4), Item()
        ];
        grid.Place(items, GridStyle.Default, 3, 2);
        Check((grid.ColumnOffset, grid.RowOffset, grid.Columns, grid.Rows) == (3, 2, 8, 6), "explicit grid moved");
        At(items[0], 0, 0, 3); // end-only row and a backwards span
        At(items[1], 6, 4, 2, 2);
        At(items[2], 4, 2, 2, 2);
        At(items[3], 4, 2); // duplicate lines and deliberate overlap
        At(items[4], 2, 1);
        At(items[5], 3, 0);

        GridItem[] spans =
        [
            Item(), new() { Style = new() { ColumnStart = new(4, Span: true), ColumnEnd = new(7, Span: true) } },
            new() { Style = new() { ColumnEnd = new(3, "missing", true) } }
        ];
        grid.Place(spans, GridStyle.Default, 1, 0);
        Check(grid.Columns == 4 && grid.Rows == 3 && grid.ColumnOffset == 0 && grid.RowOffset == 0, "span conflict or stale tracks");
        At(spans[1], 0, 1, 4);
        At(spans[2], 0, 2);
    }

    private static void Packing(GridPlacement grid)
    {
        foreach (bool dense in new[] { false, true })
        {
            var style = GridStyle.Default with { Dense = dense };
            GridItem[] locked = [Item(), Item(row: 1, width: 2), Item(row: 1), Item(row: 2), Item(2, 1), Item(2, 1)];
            grid.Place(locked, style, 3, 0);
            Check(grid.Columns == (dense ? 4 : 5) && grid.Rows == 2, "row-locked implicit growth");
            At(locked[0], dense ? 1 : 0, dense ? 1 : 0);
            At(locked[1], 2, 0, 2);
            At(locked[2], dense ? 0 : 4, 0);
            At(locked[3], 0, 1);
            At(locked[4], 1, 0);
            At(locked[5], 1, 0);

            GridItem[] spans = [Item(width: 2, height: 2), Item(), Item(2, 2)];
            grid.Place(spans, style, 4, 0);
            At(spans[0], 2, 0, 2, 2); // collision on the second row of the candidate
            At(spans[1], 0, dense ? 0 : 1);

            GridItem[] fixedColumns = [Item(3), Item(1), Item(2), Item(2)];
            grid.Place(fixedColumns, style, 3, 0);
            At(fixedColumns[0], 2, 0);
            At(fixedColumns[1], 0, dense ? 0 : 1);
            At(fixedColumns[2], 1, dense ? 0 : 1);
            At(fixedColumns[3], 1, dense ? 1 : 2);

            GridItem[] vertical = [Item(height: 2), Item(height: 2), Item()];
            grid.Place(vertical, style with { ColumnFlow = true }, 0, 3);
            Check(grid.Columns == 2 && grid.Rows == 3, "column flow dimensions");
            At(vertical[0], 0, 0, 1, 2);
            At(vertical[1], 1, 0, 1, 2);
            At(vertical[2], dense ? 0 : 1, 2);
        }

        // An out-of-order bridge must join multiple disjoint fixed runs.
        GridItem[] merge = [Item(), Item(6, 1), Item(2, 1), Item(4, 1), Item(1, 1), Item(3, 1, 3), Item(8, 1)];
        grid.Place(merge, GridStyle.Default, 0, 0);
        At(merge[0], 6, 0);

        GridItem[] verticalOffset = [Item(-4, -5), Item(column: -4), Item(row: -5), Item()];
        grid.Place(verticalOffset, new() { ColumnFlow = true }, 1, 3);
        Check((grid.ColumnOffset, grid.RowOffset, grid.Columns, grid.Rows) == (2, 1, 3, 4), "column flow offsets");
        At(verticalOffset[0], 0, 0);
        At(verticalOffset[1], 0, 1);
        At(verticalOffset[2], 1, 0);
        At(verticalOffset[3], 1, 1);
    }

    private static void Names(GridPlacement grid)
    {
        var style = new GridStyle { Areas = GridAreas.Parse("'top top side' 'main main side'") };
        GridLine side = new(Name: "side");
        GridItem[] areas =
        [
            new() { Style = new() { ColumnStart = side, ColumnEnd = side, RowStart = side, RowEnd = side } },
            new() { Style = new() { ColumnStart = new(1, "top-start"), ColumnEnd = new(-1, "top-end"), RowStart = new(1) } },
            Item(-2, -2), Item()
        ];
        grid.Place(areas, style, 0, 0);
        Check(grid.Columns == 3 && grid.Rows == 2, "areas define the explicit grid");
        At(areas[0], 2, 0, 1, 2);
        At(areas[1], 0, 0, 2);
        At(areas[2], 2, 1);
        At(areas[3], 0, 1);

        static GridItem Named(GridLine start, GridLine end = default) =>
            new() { Style = new() { ColumnStart = start, ColumnEnd = end, RowStart = new(1) } };
        var template = GridTemplate.Parse("[a] 1px [b foo-start] 1px [a] 1px [b foo-end] 1px [a]");
        GridItem[] lines =
        [
            Named(new(2, "a"), new(-1, "a")), Named(new(1), new(2, "b", true)),
            Named(new(2, "b", true), new(-1)), Named(new(Name: "foo"), new(Name: "foo")),
            Named(new(Name: "missing")), Named(new(-2, "missing")), Named(new(4), new(2, "b", true))
        ];
        grid.Place(lines, new() { Columns = template }, 4, 1);
        Check(grid.ColumnOffset == 2 && grid.Columns == 8, "missing names extend both ends");
        At(lines[0], 4, 0, 2);
        At(lines[1], 2, 0, 3);
        At(lines[2], 3, 0, 3);
        At(lines[3], 3, 0, 2);
        At(lines[4], 7, 0);
        At(lines[5], 0, 0);
        At(lines[6], 5, 0, 3);

        // The area's larger width must not invent extra copies of the repeated template.
        var repeats = new GridStyle { Columns = GridTemplate.Parse("repeat(auto-fill, [x] 10px) [last]"), Areas = style.Areas };
        GridItem[] repeated = [Named(new(2, "x"), new(Name: "last")), Named(new(-1, "x"))];
        grid.Place(repeated, repeats, 2, 0);
        At(repeated[0], 1, 0);
        At(repeated[1], 1, 0);
        Check(grid.Columns == 3, "area width vs auto-repeat count");
        grid.Place(repeated, repeats, 4, 0);
        At(repeated[0], 1, 0, 3);
        At(repeated[1], 3, 0);
        Check(grid.Columns == 4, "names stale after repeat expansion changed");
    }

    private static void Limits(GridPlacement grid)
    {
        static void Reject(GridPlacement grid, GridItem[] items, string label)
        {
            try { grid.Place(items, GridStyle.Default, 0, 0); }
            catch (InvalidOperationException e) when (e.Message.Contains("budget", StringComparison.Ordinal)) { return; }
            throw new InvalidOperationException("G4 grid placement did not enforce " + label);
        }

        GridItem[] huge = [Item(1, 1, 65_536, 65_535), Item()];
        grid.Place(huge, GridStyle.Default, 0, 0);
        At(huge[1], 0, 65_535);
        Check(grid.Rows == 65_536 && grid.Columns == 65_536, "sparse maximum rectangle");
        Reject(grid, [Item(65_536, 1, 2)], "track bound");
        Reject(grid, [Item(1, 1, 1, 65_536), Item()], "auto placement bound");
        var costly = new GridItem[64];
        Array.Fill(costly, Item(1, 1, 1, 65_536));
        costly[^1] = Item();
        Reject(grid, costly, "work bound");

        var many = new GridItem[40_000];
        Array.Fill(many, Item(width: 2));
        for (int i = 0; i < many.Length; i++) many[i].Id = many.Length - i;
        foreach (bool dense in new[] { true, false, true })
        {
            grid.Place(many, new() { Dense = dense }, 3, 0);
            Check(grid.Rows == many.Length && grid.Columns == 3, "large grid dimensions");
            for (int i = 0; i < many.Length; i++)
            {
                Check(many[i].Id == many.Length - i, "input order changed");
                At(many[i], 0, i, 2);
            }
        }
    }
}
