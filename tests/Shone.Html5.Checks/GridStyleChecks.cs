using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static class GridStyleChecks
{
    internal static void Run()
    {
        Templates();
        Cascade();
        Shorthands();
        InlineUpdates();
        Script();
        Invalidation();
        Console.WriteLine("Grid CSS checks PASS: tracks, areas, cascade, inline reuse, CSSOM and limits.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Grid CSS: " + message);
    }

    private static void Templates()
    {
        var columns = GridTemplate.Parse("[A] repeat(2, [B] minmax(1em, 2fr) 25% [C]) [D] min-content max-content auto")!;
        List<GridTrack> tracks = [];
        columns.Expand(400, 0, 12, tracks, out int start, out int count);
        Require(start == -1 && count == 0 && tracks.Count == 7 && tracks[0] == tracks[2] &&
            tracks[0] == new GridTrack(new(GridUnit.Px, 12), new(GridUnit.Fr, 2)) &&
            tracks[1].Min == new GridBreadth(GridUnit.Fraction, .25f) && tracks[4].Min.Unit == GridUnit.MinContent &&
            tracks[5].Max.Unit == GridUnit.MaxContent && tracks[6] == default, "repeat and track units");
        Require(columns.HasName(0, "A", 7) && !columns.HasName(0, "a", 7) && columns.HasName(2, "B", 7) &&
            columns.HasName(2, "C", 7) && columns.HasName(4, "D", 7) && !columns.HasName(4, "B", 7), "repeated name boundaries");
        var automatic = GridTemplate.Parse("20px [Begin] repeat(auto-fit, [Tile] minmax(3em,1fr) 10px [Tail]) [Last] 20px")!;
        tracks.Clear();
        automatic.Expand(165, 5, 10, tracks, out start, out count);
        Require(tracks.Count == 6 && start == 1 && count == 4 && automatic.HasName(3, "Tile", 6) &&
            automatic.HasName(5, "Tail", 6) && automatic.HasName(5, "Last", 6) && !automatic.HasName(3, "Last", 6), "auto-fit groups");
        tracks.Clear();
        automatic.Expand(null, 5, 10, tracks, out start, out count);
        Require(tracks.Count == 4 && start == 1 && count == 2, "indefinite auto-repeat");
        tracks.Clear();
        GridTemplate.Parse("repeat(auto-fill, 0)")!.Expand(1_000_000, 0, 10, tracks, out start, out count);
        Require(tracks.Count == GridStyle.MaxTracks && count == 0 && start == -1, "auto-fill floor and track limit");
        foreach (string invalid in new[] { "", "1", "-1px", "repeat(0, 20px)", "repeat(1000000000, 1fr)", "repeat(800,1px 1fr)",
            "repeat(2,repeat(2,1px))", "repeat(auto-fill,1fr)", "repeat(auto-fit,10px) auto", "repeat(auto-fill,1px) repeat(auto-fit,10px)",
            "minmax(2fr,3fr)", "minmax(10px,20px,30px)", "minmax(10px, 1fr", "[span] auto", "1e40px", "[bad name" })
            Require(GridTemplate.Parse(invalid) == null, "invalid template accepted: " + invalid);
        var areas = GridAreas.Parse("'Head Head ..' 'Side.Main' 'Side.Main'")!;
        Require(areas.ColumnCount == 3 && areas.RowCount == 3 && areas.TryGetValue("Side", out var side) &&
            side == new GridArea(1, 0, 3, 1) && !areas.TryGetValue("side", out _), "rectangles and null cells");
        foreach (string invalid in new[] { "''", "A", "'a b' 'a'", "'a b a'", "'a a' 'a b'", "'a' '.' 'a'", "'a !'" })
            Require(GridAreas.Parse(invalid) == null, "invalid area accepted: " + invalid);
    }

    private static void Cascade()
    {
        var dom = DomTree.Parse("""
            <style>
            #g { display:GRID; grid-template-columns: [Lane] 2fr 1fr; grid-template-rows: 2em;
                grid-template-areas:'Hero Hero'; grid-auto-columns:auto 15%; grid-auto-rows:minmax(1em, max-content) 12px;
                grid-auto-flow:dense column; gap: 5px 6%; place-items: stretch center; place-content: space-between space-evenly }
            .grid { grid-row-gap: 3em !important; place-items:start; grid-column-gap:1px }
            #i {grid-area:Hero; order:-4; z-index:2; place-self:end start; min-width:0; min-height:0px}
            .item { grid-row:span 2 / -1 !important; align-self:baseline !important }
            </style>
            <div class=grid id=g style="gap:8px 7px;grid-auto-flow:row row;grid-template-columns:minmax(3fr, auto);grid-template-areas:'A A' 'A B'">
              <div class=item id=i style="grid-column:2 Lane / span Label 3; grid-row:auto; place-self:center;"></div>
              <div id=plain></div>
            </div>
            """);
        var css = new CssCascade(dom);
        int g = dom.ById("g"), i = dom.ById("i");
        var parent = css.Compute(g, new());
        var grid = parent.Grid!;
        Require(parent.Display == BoxDisplay.Grid && grid is { ColumnFlow: true, Dense: true, Rows: not null } &&
            grid.Columns!.HasName(0, "Lane", 2) && grid.Areas!.TryGetValue("Hero", out _), "template cascade");
        Require(grid.RowGap == new GridBreadth(GridUnit.Em, 3) && grid.ColumnGap == new GridBreadth(GridUnit.Px, 7) &&
            grid.AlignItems == GridAlign.Stretch && grid.JustifyItems == GridAlign.Center && grid.AlignContent == GridAlign.SpaceBetween &&
            grid.JustifyContent == GridAlign.SpaceEvenly && grid.AutoColumns![1].Min == new GridBreadth(GridUnit.Fraction, .15f) &&
            grid.AutoRows![0].Max.Unit == GridUnit.MaxContent, "gaps, auto tracks and alignment");
        Require(css.Compute(dom.ById("plain"), parent).Grid == null, "ordinary boxes do not inherit grid data");
        var item = css.Compute(i, parent).Grid!;
        Require(item is { Order: -4, ZIndex: 2, ZeroMinWidth: true, ZeroMinHeight: true, AlignSelf: GridAlign.Baseline,
            JustifySelf: GridAlign.Center } && item.RowStart == new GridLine(2, null, true) && item.RowEnd.Number == -1 &&
            item.ColumnStart == new GridLine(2, "Lane") && item.ColumnEnd == new GridLine(3, "Label", true), "placement and important longhands");
        dom.SetAttribute(i, "class", null);
        Require(!css.GridMayInherit, "non-inherited grids must not force descendant restyling");
        dom.SetAttribute(i, "style", "grid-area: 0 / -1; grid-area: span -2; grid-column: 1 /; grid-row:span; order:1.5; z-index:auto;place-self:unset;gap:inherit;min-width:auto;grid-template-rows:inherit;grid-auto-rows:inherit;font-size:8px");
        item = css.Compute(i, parent).Grid!;
        var hero = new GridLine(0, "Hero");
        Require(item.ColumnStart == hero && item.ColumnEnd == hero && item.RowStart == hero && item.RowEnd == hero &&
            item is { Order: -4, ZIndex: null, AlignSelf: GridAlign.Auto, JustifySelf: GridAlign.Auto, ZeroMinWidth: false } &&
            item.ColumnGap == grid.ColumnGap && item.RowGap == new GridBreadth(GridUnit.Px, 48) && css.GridMayInherit,
            "invalid declarations are atomic, resets and explicit inheritance");
        List<GridTrack> inherited = [];
        item.Rows!.Expand(200, 0, 8, inherited, out _, out _);
        Require(inherited[0].Min == new GridBreadth(GridUnit.Px, 32) && item.AutoRows![0].Min == new GridBreadth(GridUnit.Px, 16),
            "inherit must freeze em units at the parent's font size");
        dom.SetAttribute(i, "style", "grid-area:1 / 2 / span 3 / -1;order:3!important;order:5;grid-auto-flow:dense");
        item = css.Compute(i, parent).Grid!;
        Require(item.RowStart.Number == 1 && item.ColumnStart.Number == 2 && item.RowEnd == new GridLine(3, null, true) &&
            item.ColumnEnd.Number == -1 && item.Order == 3 && item.Dense && !item.ColumnFlow, "four-part area and inline priority");
    }

    private static void Shorthands()
    {
        var dom = DomTree.Parse("""
            <style>
            .grid {display:inline-grid;grid: 10px 15px / auto-flow dense minmax(1em,1fr) 20px; gap:4px;grid-column:span 2}
            #g {grid-template:[a] 'Top Top' 30px [b] [c] 'Side Main' [d] / 40px 1fr;grid-auto-rows:5px!important}
            </style>
            <div id=g class=grid></div>
            """);
        int id = dom.ById("g");
        var css = new CssCascade(dom);
        GridStyle Set(string? inline)
        {
            dom.SetAttribute(id, "style", inline);
            var style = css.Compute(id, new());
            Require(style.Display == BoxDisplay.InlineGrid && style.Grid!.ColumnGap.Value == 4 && style.Grid.ColumnStart.Span,
                "grid must not reset gap or item placement");
            return style.Grid!;
        }
        var template = Set(null);
        Require(template is { ColumnFlow: true, Dense: true, AutoColumns.Length: 2 } && template.AutoRows![0].Min.Value == 5 &&
            template.Areas!.TryGetValue("Main", out _) && template.Rows!.HasName(1, "b", 2) && template.Rows.HasName(1, "c", 2),
            "grid-template resets only explicit tracks and merges adjacent line names");
        Require(Set("grid: 20px / bad; grid-template: 'a b' 'a a';grid:auto-flow 1fr / auto-flow;grid-template: 'a' 2px 3px") == template,
            "a malformed shorthand must not partially reset any longhand");
        var explicitGrid = Set("grid: minmax(0, 1fr) / repeat(3, 10px)");
        Require(explicitGrid is { ColumnFlow: false, Dense: false, AutoColumns: null, Areas: null, Rows: not null, Columns: not null } &&
            explicitGrid.AutoRows![0].Min.Value == 5, "grid reset vs important longhand");
        var flow = Set("grid: dense auto-flow 2em / 1fr 1fr !important;grid-auto-flow:column;grid-template-columns:none");
        Require(flow is { ColumnFlow: false, Dense: true, Columns: not null, Rows: null, Areas: null, AutoColumns: null } &&
            flow.AutoRows![0].Min == new GridBreadth(GridUnit.Em, 2), "important implicit row flow");
        Require(Set("grid:none!important") == (GridStyle.Default with
        {
            ColumnGap = new(GridUnit.Px, 4), RowGap = new(GridUnit.Px, 4), ColumnStart = new(2, null, true)
        }), "none resets all six properties");
    }

    private static void InlineUpdates()
    {
        var dom = DomTree.Parse("<div id=a></div><div id=b></div>");
        var css = new CssCascade(dom);
        int id = dom.ById("a"), b = dom.ById("b");
        const string original = "display:grid;grid-template-columns:repeat(2, 1fr);grid-auto-rows:10px 20px;grid-template-areas:'A B';";
        dom.SetAttribute(id, "style", original);
        var first = css.Compute(id, new());
        dom.SetAttribute(id, "style", original + "transform:translateX(5px)");
        var moved = css.Compute(id, new());
        Require(ReferenceEquals(first.Grid, moved.Grid) && moved == (first with { TranslateX = 5, HasTransform = true }), "animation must reuse inline grid values");
        for (int n = 0; n < 300; n++)
        {
            dom.SetAttribute(b, "style", $"order:{n}");
            Require(css.Compute(b, new()).Grid!.Order == n, "stale inline winners");
        }
        Require(css.Compute(id, new()) == moved, "value equality after cache eviction");
        dom.SetAttribute(id, "style", original + "grid-auto-rows:11px 20px");
        Require(css.Compute(id, new()) != first, "a real track mutation must invalidate layout");
        dom.SetAttribute(id, "style", "display:grid");
        Require(css.Compute(id, new()).Grid == GridStyle.Default, "inline buffer leaked a previous grid");
    }

    private static void Invalidation()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <style>body{margin:0} #child{display:grid;grid-template-columns:inherit;gap:inherit;font-size:8px}</style>
            <div id=parent style="font-size:10px;grid-template-columns:2em 1fr;gap:1em;transform:translateX(0px)"><div id=child><div></div><div id=second></div></div></div>
            """);
        page.Layout(new TestTextEngine(), new Size(180, 100));
        Require(page.GetBoundingClientRect("second").Left == 30, "inherited lengths used the wrong font");
        page.Evaluate("document.getElementById('parent').style.gridTemplate='auto / 3em 1fr'");
        Require(page.GetBoundingClientRect("second").Left == 40, "a new inherited template must cascade");
        var layouts = page.Metrics.Layouts;
        page.Evaluate("document.getElementById('parent').style.transform='translateX(5px)'");
        Require(page.GetBoundingClientRect("second").Left == 45 && page.Metrics.Layouts == layouts,
            "paint-only inline mutation must not invalidate a grid");

        // Crossing the none/transform boundary also changes the containing
        // block for fixed descendants. Subsequent translations are paint-only.
        using var anchored = HtmlDocument.ParseTrusted("""
            <body style="margin:0;padding:20px 0 0 40px"><div id=anchor style="height:40px">
            <div id=fixed style="position:fixed;left:2px;top:1px;width:8px;height:8px"></div></div></body>
            """);
        anchored.Layout(new TestTextEngine(), new Size(180, 100));
        bool At(float x, float y) => anchored.GetBoundingClientRect("fixed") == new Rect(x, y, 8, 8);
        Require(At(2, 1), "fixed descendant starts in viewport coordinates");
        anchored.Evaluate("document.getElementById('anchor').style.transform='translateX(0px)'");
        Require(At(42, 21), "identity transform establishes a containing block");
        layouts = anchored.Metrics.Layouts;
        anchored.Evaluate("document.getElementById('anchor').style.transform='translateX(5px)'");
        Require(At(47, 21) && anchored.Metrics.Layouts == layouts, "fixed child follows paint-only translation");
        anchored.Evaluate("document.getElementById('anchor').style.transform='none'");
        Require(At(2, 1), "removing transform restores viewport coordinates");
    }

    private static void Script()
    {
        using var page = HtmlDocument.ParseTrusted("<div id=g></div>");
        page.Layout(new TestTextEngine(), new Size(200, 100));
        page.Evaluate("""
            const s = document.getElementById('g').style;
            function check(value, msg) { if (!value) throw Error(msg); }
            s.display='grid'; s.gridTemplateColumns='repeat(2, 1fr)'; s.gridTemplateColumns='repeat(0, 3px)';
            s.gridAutoFlow='column dense'; s.gridAutoRows='3em'; s.gridTemplateAreas='"Hero Hero"';
            check(s.display==='grid' && s.gridTemplateColumns==='repeat(2, 1fr)' && s.gridAutoFlow==='column dense' &&
                s.gridAutoRows==='3em' && s.gridTemplateAreas==='"Hero Hero"', 'template CSSOM');
            s.setProperty('gap', '2px 3px', 'important'); s.rowGap='4px';
            check(s.gridRowGap==='4px' && s.columnGap==='3px' && s.getPropertyPriority('column-gap')==='important' && s.gap==='', 'gap priority');
            s.gridGap='2px'; check(s.gap==='2px' && s.columnGap==='2px', 'alias');
            s.gridArea='Hero'; s.gridColumn='2 / span 3'; s.gridRowEnd='0';
            check(s.gridRowStart==='Hero' && s.gridRowEnd==='Hero' && s.gridColumnStart==='2' && s.gridColumnEnd==='span 3', 'placement CSSOM');
            check(s.removeProperty('grid-column-end')==='span 3' && s.gridColumnEnd==='' && s.gridColumnStart==='2', 'remove a longhand');
            s.order=-2; s.zIndex=3; s.placeSelf='start end'; s.alignSelf='center';
            check(s.order==='-2' && s.zIndex==='3' && s.placeSelf==='center end' && s.justifySelf==='end', 'alignment CSSOM');
            s.placeSelf=''; check(s.justifySelf==='' && s.alignSelf==='', 'remove a shorthand');
            s.display='inline-grid'; s.grid='10px / auto-flow dense 20px';
            check(s.display==='inline-grid' && s.grid==='10px / auto-flow dense 20px' && s.gridAutoColumns==='20px' &&
                s.gridAutoFlow==='column dense' && s.gridTemplateAreas==='none' && s.gridTemplateColumns==='none', 'implicit grid shorthand');
            s.gridTemplate='"Head Head" 10px "Side Main" / 1fr 2fr';
            check(s.gridTemplateRows==='10px auto' && s.gridTemplateAreas==='"Head Head" "Side Main"' &&
                s.gridTemplate==='"Head Head" 10px "Side Main" / 1fr 2fr' && s.gridAutoColumns==='20px' && s.grid==='', 'quoted template');
            s.grid='auto-flow 10px / repeat(2, 1fr)'; s.grid='10px / oops';
            check(s.grid==='auto-flow 10px / repeat(2, 1fr)' && s.gridAutoFlow==='row', 'invalid grid assignment');
            s.setProperty('grid','1fr / 2fr','important'); s.gridTemplateRows='20px';
            check(s.gridTemplateColumns==='2fr' && s.getPropertyPriority('grid-auto-rows')==='important' && s.gridTemplate==='', 'mixed priority');
            s.gridTemplate='none'; check(s.gridTemplate==='none' && s.gridAutoRows==='auto', 'partial reset');
            s.grid=''; check(s.gridAutoRows==='' && s.gridTemplate==='' && s.gap==='2px', 'grid removal');
            """);
    }
}
