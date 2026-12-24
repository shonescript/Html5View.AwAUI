using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static partial class Program
{
    private static void GeometryCases()
    {
        Case("H-0169[1]", () => CrossHeight("", 104, 80, 8));
        Case("H-0169[2]", () => CrossHeight("max-height:70px;box-sizing:border-box", 70, 46, 8));
        Case("H-0169[3]", () => CrossHeight("margin-block:auto", 24, 0, 48));
        Case("H-0170", NestedFlexIntrinsic);
        Case("H-0171", GridContribution);
        Case("H-0172[1]", () => WordMinimum("", 74));
        Case("H-0172[2]", () => WordMinimum("min-width:auto", 74));
        Case("H-0172[3]", () => WordMinimum("min-width:0", 46));
        Case("H-0172[4]", () => WordMinimum("overflow:hidden", 46));
        Case("H-0172[5]", () => WordMinimum("overflow:auto", 46));
        Case("H-0172[6]", () => WordMinimum("max-width:50px", 60));
        Case("H-0172[7]", () => WordMinimum("width:68px", 46));
        Case("H-0172[8]", () => WordMinimum("flex:1", 74));
        Case("H-0173", Redistribute);
        Case("H-0174[1]", () => ColumnMinimum("", 44));
        Case("H-0174[2]", () => ColumnMinimum("min-height:0", 22));
        Case("H-0174[3]", () => ColumnMinimum("overflow:scroll", 22));
        Case("H-0175[1]", () => Share(240, 120, 120));
        Case("H-0175[2]", () => Share(88, 24, 64));
        Case("H-0176", AlternatingIntrinsicDescent);
        Case("H-0311", FixedDescendants);
        Case("H-0312", InsetMargins);
        Case("H-0313[1]", () => Popup(94));
        Case("H-0313[2]", () => Popup(431));
        Case("H-0314", ShrinkPanels);
    }

    private static HtmlDocument Layout(string html, int width = 480)
    {
        var page = HtmlDocument.Parse("<style>body{margin:0;font-size:8px;line-height:22px}</style>" + html);
        page.Layout(new TestTextEngine(), new Size(width, 320));
        return page;
    }

    private static void Bounds(HtmlDocument page, string id, float x, float y, float w, float h)
    {
        var actual = page.GetBoundingClientRect(id);
        var expected = new Rect(x, y, w, h);
        Require(actual == expected, $"{id} expected {expected}, observed {actual}");
    }

    private static void CrossHeight(string rule, int height, int inner, int top)
    {
        using var page = Layout($"""
            <main style="display:flex;height:120px"><div id=outer style="padding:12px;margin:8px 0;width:88px;{rule}">
            <div id=inner style="height:100%"></div></div></main>
            """);
        Bounds(page, "outer", 0, top, rule.Contains("border-box") ? 88 : 112, height);
        Require(page.GetBoundingClientRect("inner").Height == inner, $"percentage child {page.GetBoundingClientRect("inner")}");
        page.SetAttribute("inner", "style", "height:11px");
        Require(page.GetBoundingClientRect("inner").Height == 11, "fixed descendant");
    }

    private static void GridContribution()
    {
        using var page = Layout("""
            <main style="display:flex"><div id=cell><div style="display:grid;grid-template-columns:25px auto;gap:7px;padding:0 6px">
            <span>Z</span><span id=label>Winter</span></div></div></main>
            """);
        Require(page.GetBoundingClientRect("cell").Width == 92, $"nested grid width {page.GetBoundingClientRect("cell")}");
        page.SetText("label", "May");
        Require(page.GetBoundingClientRect("cell").Width == 68, "grid contribution stale");
    }

    private static void NestedFlexIntrinsic()
    {
        using var page = Layout("""
            <main style="display:flex;width:max-content">
              <div id=block><div style="display:flex"><span id=first>alpha</span><span id=second>beta</span></div></div>
              <div id=inline style="display:inline-block"><div style="display:flex"><span>gamma</span><span>delta</span></div></div>
            </main>
            """);
        var block = page.GetBoundingClientRect("block");
        var inline = page.GetBoundingClientRect("inline");
        Require(block.Width > 0 && inline.Width > 0 && block.Height > 0 && inline.Height > 0,
            $"nested flex rows were not measured through wrappers {block} {inline}");
        var before = block.Width + inline.Width;
        page.SetText("first", "a much longer label");
        var after = page.GetBoundingClientRect("block").Width + page.GetBoundingClientRect("inline").Width;
        Require(after > before, $"intrinsic wrapper width did not follow nested flex content {before}/{after}");
    }

    private static void WordMinimum(string rule, int expected)
    {
        using var page = Layout($"<main style='display:flex'><span id=t style='padding:0 5px;{rule}'>An elephant</span></main>", 46);
        var box = page.GetBoundingClientRect("t");
        Require(box.Width == expected && (expected != 74 || box.Height == 44), $"{rule} {box}");
        page.SetText("t", "ok");
        Require(page.GetBoundingClientRect("t").Width <= 46, "old minimum after shortening");
    }

    private static void Redistribute()
    {
        using var page = Layout("""
            <main style="display:flex"><svg id=art width="72" height="18"></svg>
            <div id=word>Planet</div><div id=space style="width:120px"></div></main>
            """, 150);
        void Check(int remaining)
        {
            var art = page.GetBoundingClientRect("art");
            var space = page.GetBoundingClientRect("space");
            var word = page.GetBoundingClientRect("word");
            Require(art.Width == 72 && word.Width == 150 - 72 - remaining && Math.Abs(space.Width - remaining) < .001f,
                $"shrink redistribution {art} {word} {space}");
        }
        Check(30);
        page.SetText("word", "Moon");
        Check(46);
    }

    private static void ColumnMinimum(string rule, int height)
    {
        using var page = Layout($"<main style='display:flex;flex-direction:column;height:22px'><div id=t style='{rule}'>Sun<br>Moon</div></main>");
        Require(page.GetBoundingClientRect("t").Height == height, $"column minimum {page.GetBoundingClientRect("t")}");
        page.SetText("t", "Sun");
        Require(page.GetBoundingClientRect("t").Height == 22, "column minimum retained after edit");
    }

    private static void Share(int width, int left, int right)
    {
        using var page = Layout("<style>span{flex:1}</style><main style='display:flex'><span id=a>B</span><span id=b>elephant</span></main>", width);
        Require(page.GetBoundingClientRect("a").Width == left && page.GetBoundingClientRect("b").Width == right, "flex distribution");
        page.SetText("b", "A");
        Require(page.GetBoundingClientRect("a").Width == width / 2 && page.GetBoundingClientRect("b").Width == width / 2, "unfreeze");
    }

    private static void AlternatingIntrinsicDescent()
    {
        using var page = Layout("""
            <main style="display:flex;width:max-content">
              <section id=outer><div style="display:flex"><span id=label>short</span></div></section>
            </main>
            """);
        var before = page.GetBoundingClientRect("outer");
        Require(before.Width > 0 && before.Height > 0, $"alternating block/flex descent produced no box {before}");
        page.SetText("label", "a longer intrinsic value");
        var after = page.GetBoundingClientRect("outer");
        Require(after.Width > before.Width, $"intrinsic descent did not invalidate after text mutation {before}/{after}");
    }

    private static void FixedDescendants()
    {
        using var page = Layout("""
            <style>#dock{position:fixed;top:25%;left:0;right:0;width:180px;height:100%;max-height:52px;margin:auto}
            #box{display:inline-flex;position:relative;width:100%;height:100%}
            #tip{position:absolute;left:0;top:100%;height:19px;width:100%}</style>
            <div id=dock><div id=box></div><div id=tip></div></div>
            """);
        Bounds(page, "dock", 150, 80, 180, 52);
        Bounds(page, "box", 150, 80, 180, 52);
        Bounds(page, "tip", 150, 132, 180, 19);
        page.SetAttribute("dock", "style", "max-height:36px");
        Bounds(page, "box", 150, 80, 180, 36);
        Bounds(page, "tip", 150, 116, 180, 19);
    }

    private static void InsetMargins()
    {
        using var page = Layout("""
            <style>main{position:relative;width:240px;height:120px}div{position:absolute;margin:auto;inset:0}</style><main>
            <div id=a style="inset:0 12px;width:80px;height:40px"></div>
            <div id=b style="inset:6px 15px 8px 25px;width:70px;height:20px;margin:auto 5px 3px auto"></div>
            <div id=c style="inset:auto 14px 9px auto;width:90px;height:15px"></div>
            <div id=d style="width:260px;height:150px"></div>
            <div id=e style="max-width:120px;max-height:60px"></div></main>
            """);
        Bounds(page, "a", 80, 40, 80, 40);
        Bounds(page, "b", 150, 89, 70, 20);
        Bounds(page, "c", 136, 96, 90, 15);
        Bounds(page, "d", 0, -15, 260, 150);
        Bounds(page, "e", 60, 30, 120, 60);
        page.SetAttribute("a", "style", "right:auto;width:80px;height:40px");
        Bounds(page, "a", 0, 40, 80, 40);
    }

    private static void Popup(int width)
    {
        using var page = Layout($$"""
            <style>*{box-sizing:border-box}</style>
            <main style="position:absolute;inset:0 auto auto 0;width:100%">
            <div id=menu style="position:absolute;top:0;left:0;transform:translate(0,0)">
            <div id=pad style="padding:6px 9px"><div id=msg style="width:{{width}}px;height:72px">Info</div></div>
            </div></main>
            """, 900);
        Bounds(page, "msg", 9, 6, width, 72);
        Bounds(page, "pad", 0, 0, width + 18, 84);
        Bounds(page, "menu", 0, 0, width + 18, 84);
        page.SetAttribute("pad", "style", "padding:6px");
        Bounds(page, "menu", 0, 0, width + 12, 84);
    }

    private static void ShrinkPanels()
    {
        using var page = Layout("""
            <style>main{position:absolute;right:360px;margin:0 6px;padding:0 7px;border:3px solid;box-sizing:border-box}</style>
            <main id=a><div>text text text text text</div></main>
            <main id=b><div id=wide style="width:132px;height:8px"></div><div style="position:absolute;width:999px"></div></main>
            <main id=c style="min-width:50%">ok</main>
            """);
        float W(string id) => page.GetBoundingClientRect(id).Width;
        Require(W("a") == 108 && W("b") == 152 && W("c") == 240, $"shrink widths {W("a")} {W("b")} {W("c")}");
        page.SetAttribute("wide", "style", "width:150px;height:8px");
        Require(W("b") == 170, "intrinsic width after mutation");
    }
}
