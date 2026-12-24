using AwAUI;

namespace Shone.Html5;

internal static partial class Program
{
    private static void SvgIconCases()
    {
        Case("A-0618[1]", () => SymbolViewport(false));
        Case("A-0618[2]", () => SymbolViewport(true));
        Case("A-0619", CrossRootPaint);
        Case("A-0620", LivePathStroke);
        Case("A-0621", VisibleVectorCounts);
        Case("A-0622", MissingVectorLinks);
        Case("A-0623", ExternalGradientDefinition);
    }

    private static void SymbolViewport(bool legacy)
    {
        string attr = legacy ? "xlink:href='#star' width='100%' height='100%'" : "href='#star'";
        using var page = Create($"""
            <body style="margin:0"><svg hidden><symbol id=star viewBox="0 0 800 800">
              <circle fill="currentColor" cx=400 cy=400 r=210></circle></symbol></svg>
            <svg id=badge width=24 height=24 style="color:teal"><use {attr}></use></svg>
            """);
        var first = Snapshot(page);
        Require(Pixel(first, 12, 12) == Color.Parse("#008080") && Pixel(first, 3, 3) == Color.White, "symbol viewport");
        page.SetAttribute("badge", "style", "color:red;width:48px;height:48px");
        page.AdvanceFrame(1);
        var next = Snapshot(page);
        Require(Pixel(next, 24, 24) == Color.Parse("#ff0000") && Pixel(next, 6, 6) == Color.White, "scaled instance");
    }

    private static void CrossRootPaint()
    {
        using var page = Create("""
            <style>.glyph {fill:currentColor;width:1em;height:1em}</style>
            <body style="margin:0;color:#5137ad;font-size:24px">
            <svg class=glyph id=g fill="none"><use href="#mark"/></svg>
            <svg hidden><symbol id=mark viewBox="0 0 10 10"><use xlink:href="#tile"/></symbol>
              <rect id=tile width=10 height=10></rect></svg>
            """);
        Require(page.GetBoundingClientRect("g") is {Width:24, Height:24} && page.Dom.ImageInfo(page.Dom.ById("g")) == null,
            "vector incorrectly sized or treated as a raster");
        Require(Pixel(Snapshot(page), 12, 12) == Color.Parse("#5137ad") && page.Tree.SvgPainted == 1, "CSS fill lost through nested use");
        page.SetAttribute("g", "class", "plain");
        page.AdvanceFrame(1);
        Require(Pixel(Snapshot(page), 12, 12) == Color.White, "stale CSS paint");
    }

    private static void LivePathStroke()
    {
        using var page = Create("""
            <style>.ink path{stroke:var(--line);stroke-width:8}</style>
            <body style="margin:0"><div id=scope style="--line:red">
              <svg class=ink width=24 height=24><path d="M2 12H22"/></svg>
            </div>
            """);
        var first = Snapshot(page);
        Require(Pixel(first, 12, 14) == Color.Parse("#ff0000") && Pixel(first, 12, 17) == Color.White, "stroke extent");
        page.SetAttribute("scope", "style", "--line:blue");
        page.AdvanceFrame(1);
        Require(Pixel(Snapshot(page), 12, 14) == Color.Parse("#0000ff") && page.Tree.SvgPainted == 1, "variable mutation");
    }

    private static void VisibleVectorCounts()
    {
        using var page = Create("""
            <body style="margin:0"><div style="display:flex">
              <svg width=20 height=20><use href="#unknown"/></svg>
              <svg width=20 height=20><symbol id=red viewBox="0 0 8 8"><circle cx=4 cy=4 r=3 fill=red></circle></symbol></svg>
              <svg width=20 height=20><use href="remote.svg#red"/></svg>
              <svg width=20 height=20><use href=" #red "/></svg>
              <svg width=20 height=20><path fill=blue d="M1 1H19V19H1Z"/></svg>
            </div><div style="height:400px"></div>
            """);
        for (int i = 0; i < 2; i++)
        {
            var pixels = Snapshot(page);
            Require(Pixel(pixels, 50, 10) == Color.White && Pixel(pixels, 70, 10) == Color.Parse("#ff0000") &&
                Pixel(pixels, 90, 10) == Color.Parse("#0000ff"), "invalid or valid vector pixels");
            Require(page.Tree is { SvgVisible:5, SvgMissing:2, SvgPainted:2 },
                $"submission counts {page.Tree.SvgVisible}/{page.Tree.SvgMissing}/{page.Tree.SvgPainted}");
        }
        page.ScrollTo(120);
        page.AdvanceFrame(1);
        Snapshot(page);
        Require(page.Tree is { SvgVisible:0, SvgMissing:0, SvgPainted:0 }, "offscreen count carried over");
    }

    private static void MissingVectorLinks()
    {
        using var page = Create("""
            <body style="margin:0"><svg hidden><symbol id=partial><use href="#absent"/></symbol></svg>
            <div id=html><svg width=24 height=24>
            <use href="#html"/><use href="#absent"/><use href="#partial"/><use href="#dot"/>
            <circle id=dot r=8 cx=12 cy=12 fill=blue></circle></svg></div>
            <div style="height:300px"></div><svg><use href="#missing"/></svg>
            """);
        Require(Pixel(Snapshot(page), 12, 12) == Color.Parse("#0000ff"), "unresolved siblings hid valid artwork");
        Require(page.Tree is { SvgVisible:1, SvgMissing:3, SvgPainted:1 }, $"per-use count {page.Tree.SvgMissing}");
        page.SetAttribute("dot", "id", "absent");
        page.AdvanceFrame(1);
        Snapshot(page);
        Require(page.Tree.SvgMissing == 2, "unresolved link count did not update");
    }

    private static void ExternalGradientDefinition()
    {
        using var page = Create("""
            <body style="margin:0"><svg hidden>
            <linearGradient id=wash><stop offset="0" stop-color="red"/><stop offset="1" stop-color="red"/></linearGradient>
            <symbol id=label viewBox="0 0 10 10"><circle r=4 cx=5 cy=5 fill="url(#wash)"/></symbol></svg>
            <svg width=24 height=24><use href="#label"/></svg>
            """);
        var first = Snapshot(page);
        Require(Pixel(first, 12, 12) == Color.Parse("#ff0000") && Pixel(first, 1, 1) == Color.White, "external paint server");
        page.SetAttribute("wash", "id", "changed");
        page.AdvanceFrame(1);
        Require(Pixel(Snapshot(page), 12, 12) != Color.Parse("#ff0000"), "detached gradient cached");
    }
}
