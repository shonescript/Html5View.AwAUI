using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static partial class Program
{
    private static void CascadeCases()
    {
        Case("H-0386", CascadeAliases);
        Case("H-0387", CyclicFallback);
        Case("H-0388[1]", () => InheritedLeading("150%", false));
        Case("H-0388[2]", () => InheritedLeading("1.5em", false));
        Case("H-0388[3]", () => InheritedLeading("1.5", true));
        Case("H-0389", ResponsiveFont);
        Case("H-0390", ResetFont);
        Case("H-0391", CellEdges);
        Case("H-0428", ViewportResize);
        Case("H-0429", ViewportVariants);
        Case("H-0430[1]", () => ResponsiveHeading(360, 30));
        Case("H-0430[2]", () => ResponsiveHeading(800, 40));
        Case("H-0430[3]", () => ResponsiveHeading(1600, 60));
        Case("H-0431", ComputedLengths);
    }

    // Read the cascade before layout so a used width cannot masquerade as a computed percentage.
    private static BoxStyle Style(HtmlDocument page, string id, int width = 500, int height = 300)
    {
        var dom = page.Dom;
        var css = new CssCascade(dom);
        css.UpdateMedia(new(width, height, 2));
        BoxStyle Visit(int node) => node <= 0 ? new() : css.Compute(node, Visit(dom.Parent(node)));
        int target = dom.ById(id);
        Require(target > 0, "missing style target " + id);
        return Visit(target);
    }

    private static void CascadeAliases()
    {
        using var page = HtmlDocument.Parse("""
            <style>
            :root { --Tone:var(--step); --tone:6px; --step:22px }
            article { font-size:var(--Tone);padding:var(--edge);--edge:var(--tone)!important;
              width:var(--absent,calc(50% - 3 * var(--tone))) }
            </style>
            <main id=outer style="width:350px"><article id=card style="--step:9px;--edge:18px"></article></main>
            """);
        var style = Style(page, "card");
        Require(style.FontSize == 22 && style.PaddingLeft == 6 && style.WidthSize.Resolve(350) == 157,
            $"alias, priority or percentage fallback {style.FontSize} {style.PaddingLeft} {style.WidthSize}");
        page.Layout(new TestTextEngine(), new Size(500, 300));
        Require(page.GetBoundingClientRect("card").Width == 169, "content plus padding");
        page.SetAttribute("outer", "style", "width:350px;--tone:10px;--absent:45px");
        Require(page.GetBoundingClientRect("card").Width == 65, "variable update");
        page.SetAttribute("outer", "style", "width:350px;--tone:10px");
        Require(page.GetBoundingClientRect("card").Width == 165, "fallback after removal");
    }

    private static void CyclicFallback()
    {
        using var page = HtmlDocument.Parse("""
            <main id=host style="--x:var(--y);--y:var(--x);--safe:37px">
              <div id=card style="width:var(--x,var(--safe));font-size:24px;height:calc((3em + 1rem) / 2)"></div>
            </main>
            """);
        page.Layout(new TestTextEngine(), new Size(300, 140));
        void Check(float w)
        {
            var box = page.GetBoundingClientRect("card");
            Require(box.Width == w && box.Height == 44, $"cycle fallback or unrelated arithmetic {box}");
        }
        Check(37);
        page.SetAttribute("host", "style", "--x:var(--y);--y:53px");
        Check(53);
        page.SetAttribute("host", "style", "--x:var(--x,5px);--safe:11px");
        Check(11);
    }

    private static void ViewportResize()
    {
        using var page = HtmlDocument.Parse("""
            <style>body{margin:0}main{width:28px;height:14px}main div{width:100vw;height:100vh}</style>
            <main><div id=flow></div><div id=fixed style="position:fixed;left:0;top:0"></div></main>
            """);
        var text = new TestTextEngine();
        foreach (var size in new Size[] { new(640, 240), new(265, 525), new(265, 320) })
        {
            page.Layout(text, size);
            foreach (string id in new[] { "flow", "fixed" })
                Require(page.GetBoundingClientRect(id) == new Rect(0, 0, size.Width, size.Height), $"{id} at {size}");
        }
    }

    private static void ViewportVariants()
    {
        using var page = HtmlDocument.Parse("""
            <div id=x style="width:calc(25svi + 20lvb);height:75dvh;height:60vhh;left:-10vmax;left:4vvw"></div>
            """);
        var style = Style(page, "x", 400, 600);
        Require(style.Width == 220 && style.Height == 450 && style.Flow?.Left.Resolve(1) == -60, "logical units or invalid suffix");
        page.SetAttribute("x", "style", "height:40svh;width:50lvw;left:-5dvmin;width:calc(1px / 0);height:calc(2px * 4px)");
        style = Style(page, "x", 600, 400);
        Require(style.Width == 300 && style.Height == 160 && style.Flow?.Left.Resolve(1) == -20, "invalid math displaced valid lengths");
    }

    private static void ResponsiveHeading(int width, float expected)
    {
        using var page = HtmlDocument.Parse("""
            <style>:root{font-size:20px;--small:1.5rem}article{font-size:10px}
            h3{font-size:clamp(var(--small), 5vw, calc(2rem + 2em));line-height:1;margin:0}</style>
            <article><h3 id=h>Delta</h3></article>
            """);
        var computed = Style(page, "h", width);
        Require(computed.FontSize == expected, $"computed font at {width} was {computed.FontSize}");
        var text = new TestTextEngine();
        page.Layout(text, new Size(width, 250));
        Require(page.GetBoundingClientRect("h").Height == expected, "line used a different size");
        page.Layout(text, new Size(900, 250));
        Require(page.GetBoundingClientRect("h").Height == 45, "stale clamp after resize");
    }

    private static void ComputedLengths()
    {
        using var page = HtmlDocument.Parse("""
            <div id=x style="--t:80VH;width:90vw;height:var(--t);padding:5vmin 3vmax;
               min-height:calc(40vh - 4px);max-width:calc(25% + 5vw)"></div>
            """);
        var dom = page.Dom;
        int id = dom.ById("x");
        var css = new CssCascade(dom);
        foreach (int width in new[] { 600, 800 })
        {
            css.UpdateMedia(new(width, 400, 3));
            var s = css.Compute(id, new BoxStyle());
            Require(s.Width == width * .9f && s.Height == 320 && s.PaddingTop == 20 && s.PaddingLeft == width * .03f, "viewport axes or DPR");
            Require(s.MinHeightSize.Resolve(0) == 156 && s.MaxWidthSize == new BoxSize(.25f, SizeUnit.Fraction, width / 20f),
                "lost percentage or pixel component");
            Require(css.EnvironmentAt(id)?.Get("--t") == "80VH" && !page.Initialized, "variable stream was rewritten or layout forced");
        }
    }

    private static void InheritedLeading(string value, bool scales)
    {
        using var page = HtmlDocument.Parse($"""
            <div style='font-size:24px;line-height:{value};font-weight:350;font-family:"Lake Sans", serif'>
              <span id=small style="font-size:10px">a</span></div>
            """);
        var small = Style(page, "small");
        Require(small.LineHeight == (scales ? 15 : 36) && small.FontWeight == 350 &&
            small.FontList?.Names is ["Lake Sans","serif"] && small.FontList.Source == "\"Lake Sans\", serif", "inherited line metrics");
        page.SetAttribute("small", "style", "font-size:16px");
        Require(Style(page, "small").LineHeight == (scales ? 24 : 36), "line-height did not inherit computed value");
    }

    private static void ResponsiveFont()
    {
        using var page = HtmlDocument.Parse("""
            <style>:root{--face:"Poster Type", sans-serif}
            h2{font-size:9px;font:italic 620 clamp(40px, 11vw, 120px) / 1.25 var(--face);font-weight:710}
            h2{font:12px / bogus monospace}</style><h2 id=head>Chapter</h2>
            """);
        var h = Style(page, "head", 920);
        Require(Math.Abs(h.FontSize - 101.2f) < .001 && h.FontWeight == 710 && h.LineScale == 1.25f &&
            h.FontStyle == AwAUI.Graphics.Text.FontStyle.Italic && h.FontList?.Names is ["Poster Type","sans-serif"] &&
            h.FontList.Source == "\"Poster Type\", sans-serif", $"font cascade {h.FontSize}/{h.FontWeight}/{h.FontList?.Source}");
        Require(Style(page, "head", 200).FontSize == 40 && Style(page, "head", 1600).FontSize == 120, "font clamp");
        page.SetAttribute("head", "style", "font-weight:325");
        Require(Style(page, "head").FontWeight == 325, "font longhand override");
    }

    private static void ResetFont()
    {
        using var page = HtmlDocument.Parse("""
            <p style="font:italic bold 22px/2.2 serif"><b id=key style="font:14px 'X/Y', monospace">t</b></p>
            """);
        var child = Style(page, "key");
        Require(child.FontSize == 14 && child.FontWeight == 400 && child.FontStyle == AwAUI.Graphics.Text.FontStyle.Normal &&
            child.LineScale == new BoxStyle().LineScale && child.FontList?.Names is ["X/Y","monospace"], "font reset");
        page.SetAttribute("key", "style", "font:inherit");
        Require(Style(page, "key") is { FontWeight:700, LineScale:2.2f, FontSize:22 }, "explicit font inheritance");
    }

    private static void CellEdges()
    {
        using var page = HtmlDocument.Parse("""
            <table id=cost border=1 cellpadding=8 cellspacing=5 style="border-collapse:collapse">
            <tr><th id=cell style="border-width:3px 6px 7px;border-right:none;padding-top:11px">C</th></tr></table>
            """);
        var cell = Style(page, "cell");
        Require(cell.Collapse && cell.SpacingX == 5 && cell.Vertical == CellAlign.Middle &&
            cell.Flow?.Edges is { Top:3, Right:0, Bottom:7, Left:6 }, $"table hints {cell.Flow?.Edges}");
        Require(cell is { PaddingTop:12.5f, PaddingRight:8, PaddingBottom:11.5f, PaddingLeft:11 }, "collapsed padding including half borders");
        page.Layout(new TestTextEngine(), new Size(300, 100));
        page.SetAttribute("cost", "cellpadding", "2");
        _ = page.GetBoundingClientRect("cell");
        var changed = page.Tree.ContainerStyleAt(page.Dom.ById("cell"));
        Require(changed is {PaddingTop:12.5f, PaddingRight:2, PaddingLeft:5},
            $"cellpadding mutation overwrote explicit edge {changed.PaddingTop}/{changed.PaddingRight}/{changed.PaddingLeft}");
    }
}
