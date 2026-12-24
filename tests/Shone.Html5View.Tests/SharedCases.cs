using AwAUI;
using AwAUI.Graphics;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static partial class Program
{
    private static void SharedCases()
    {
        Case("H-0185[1]", () => MarginGap(16, 24, 24));
        Case("H-0185[2]", () => MarginGap(16, -6, 10));
        Case("H-0185[3]", () => MarginGap(-7, -3, -7));
        Case("H-0186", InlineBorderAspect);
        Case("H-0182", GeneratedBlockOwnsMetrics);
        Case("H-0188", InlineNoWrap);
        Case("H-0189", MarginBoxClear);
        Case("H-0361", PinNavigation);
        Case("H-0362", StickyOrder);
        Case("H-0363", MovingPort);
        Case("H-0364", StickyFlex);
        Case("H-0411", SeparateTable);
        Case("H-0412", NestedTable);
        Case("H-0516", HiddenDescendants);
        Case("H-0517", EmptyGeneratedScroll);
        Case("H-0515", PreLineWrap);
        Case("H-0519", HiddenImage);
        Case("H-0520", NestedScrollHit);
        Case("H-0523[1]", () => FlexAuto(false));
        Case("H-0523[2]", () => FlexAuto(true));
        Case("H-0526", ColumnCenter);
    }

    private static void MarginGap(int bottom, int top, int expected)
    {
        using var page = Layout($"""
            <div id=a style="height:30px;margin-bottom:{bottom}px"></div>
                <!-- collapsible gap -->
            <div id=b style="height:20px;margin-top:{top}px"></div>
            """);
        float Gap() => page.GetBoundingClientRect("b").Top - page.GetBoundingClientRect("a").Bottom;
        Require(Gap() == expected, $"collapsed gap {Gap()}");
        page.SetAttribute("a", "style", "height:30px;margin-bottom:0");
        Require(Gap() == top, "margin removal");
    }

    private static void InlineBorderAspect()
    {
        using var page = Layout("""
            <style>i{display:inline-block;border:2px solid black;box-sizing:border-box}</style>
            <i id=a style="width:64px;aspect-ratio:2"></i>   <i id=b style="width:14px;height:18px"></i>
            """);
        var a = page.GetBoundingClientRect("a");
        var b = page.GetBoundingClientRect("b");
        Require(a.Height == 32 && a.Bottom == b.Bottom && b.Left - a.Right == 8, $"atomic baseline {a}/{b}");
        page.SetAttribute("a", "style", "width:64px;aspect-ratio:4");
        Require(page.GetBoundingClientRect("a").Height == 16, "aspect ratio mutation");
    }

    private static void GeneratedBlockOwnsMetrics()
    {
        using var page = Layout("""
            <style>
              #host::before { content:""; display:block; height:18px; margin-bottom:4px; }
              #host { padding:2px 0; }
            </style>
            <div id=host><span id=body>body</span></div><div id=tail style="height:6px"></div>
            """);
        var host = page.GetBoundingClientRect("host");
        var tail = page.GetBoundingClientRect("tail");
        Require(host.Height >= 24 && tail.Top >= host.Bottom,
            $"generated block did not reserve its own margin and height {host}/{tail}");
        page.SetAttribute("host", "style", "padding:2px 0;--unused:1");
        Require(page.GetBoundingClientRect("host").Height == host.Height &&
            page.GetBoundingClientRect("tail").Top == tail.Top, "generated box changed owner metrics unexpectedly");
    }

    private static void InlineNoWrap()
    {
        using var page = Layout("""
            <style>i{display:inline-block;white-space:normal;width:50px}</style>
            <div id=row style="width:70px;white-space:nowrap"><i id=x>A B</i> <i id=y>C D</i></div>
            """);
        var a = page.GetBoundingClientRect("x");
        var b = page.GetBoundingClientRect("y");
        Require(a.Top == b.Top && a.Right < b.Left, $"atomic nowrap {a}/{b}");
        page.SetAttribute("row", "style", "width:70px");
        Require(page.GetBoundingClientRect("y").Top >= a.Bottom, "normal flow did not wrap");
    }

    private static void MarginBoxClear()
    {
        using var page = Layout("""
            <div id=float style="float:left;width:48px;height:40px;margin:0 12px 9px 0"></div>
            <div id=copy>text</div><div id=end style="clear:both;height:8px"></div>
            """);
        var box = page.GetBoundingClientRect("float");
        var tree = page.Tree;
        Require(page.GetBoundingClientRect("copy").Left == box.Left && tree.HitTest(new Point(61, 5)) == page.Dom.ById("copy") &&
            tree.Geometry(page.Dom.FirstChild(page.Dom.ById("copy"))).Left == box.Right + 12, $"line does not follow float edge {tree.Geometry(page.Dom.FirstChild(page.Dom.ById("copy")))}");
        Require(page.GetBoundingClientRect("end").Top == 49, "clearance did not include margin");
        page.SetAttribute("float", "style", "display:none");
        Require(page.GetBoundingClientRect("end").Top == 22, "clearance remained");
    }

    private static void SeparateTable()
    {
        using var page = Layout("""
            <table id=t style="width:240px;table-layout:fixed;border-spacing:5px 7px;caption-side:bottom">
            <caption id=cap>Total</caption><col style="width:78px"><col>
            <tr><td id=a style="padding:4px">AB</td><td id=b style="padding:2px">CD</td></tr>
            <tr><td colspan=2 id=c>Sum</td></tr></table>
            """);
        var a = page.GetBoundingClientRect("a");
        var b = page.GetBoundingClientRect("b");
        var c = page.GetBoundingClientRect("c");
        Require(page.GetBoundingClientRect("t").Width == 240 && a is { Left:5, Top:7, Width:78 } &&
            b.Left == a.Right + 5 && c.Top == a.Bottom + 7 && c.Right == b.Right &&
            page.GetBoundingClientRect("cap").Top == c.Bottom + 7, $"table spacing {a}/{b}/{c}/{page.GetBoundingClientRect("cap")}");
        Require(page.Tree.Geometry(page.Dom.FirstChild(page.Dom.ById("a"))).Left == a.Left + 4 &&
            page.Tree.Geometry(page.Dom.FirstChild(page.Dom.ById("b"))).Left == b.Left + 2, "table text insets");
        page.SetAttribute("c", "colspan", "1");
        Require(page.GetBoundingClientRect("c").Width == a.Width, "stale colspan width");
    }

    private static void NestedTable()
    {
        using var page = Layout("""
            <table id=t cellspacing=0><tbody><tr><td rowspan=999 id=span>A</td></tr></tbody>
            <tbody><tr><td id=cell><table id=nested><tr><td id=word>Tea</td></tr></table>
            <table id=hidden hidden><tr><td>Coffee</td></tr></table></td></tr></tbody></table>
            """);
        var first = page.GetBoundingClientRect("span");
        var cell = page.GetBoundingClientRect("cell");
        var inner = page.GetBoundingClientRect("nested");
        Require(page.GetBoundingClientRect("t").Width is > 0 and < 480 && first.Bottom == cell.Top && first.Left == cell.Left &&
            cell.Contains(new Point(inner.X, inner.Y)) && page.GetBoundingClientRect("hidden").IsEmpty &&
            !page.GetBoundingClientRect("word").IsEmpty && page.Metrics.Layouts < 50, $"row group span {first}/{cell}/{inner}");
        page.SetText("word", "Tea time");
        Require(page.GetBoundingClientRect("cell").Width > cell.Width, "nested content did not resize table");
    }

    private static void HiddenDescendants()
    {
        using var page = Layout("""
            <div id=back style="margin-bottom:-30px;width:40px;height:30px"></div>
            <div id=front style="position:relative;visibility:hidden;width:40px;height:30px">
              <span id=copy>Hi</span><div id=shown style="visibility:visible;position:absolute;left:20px;top:10px;width:9px;height:9px"></div>
            </div><div id=tail style="height:6px"></div>
            """);
        Bounds(page, "front", 0, 0, 40, 30);
        Require(page.GetBoundingClientRect("tail").Top == 30, "hidden flow collapsed");
        int Hit(int x, int y) => page.Tree.HitTest(new Point(x, y));
        Require(Hit(2, 28) == page.Dom.ById("back") && Hit(2, 6) == page.Dom.ById("back") &&
            Hit(22, 12) == page.Dom.ById("shown"), $"visibility inheritance or override {Hit(2,28)}/{Hit(2,6)}/{Hit(22,12)} expected {page.Dom.ById("back")}/{page.Dom.ById("shown")} at {page.GetBoundingClientRect("shown")}");
        page.SetAttribute("front", "style", "position:relative;width:40px;height:30px");
        Require(Hit(2, 28) == page.Dom.ById("front"), "restored visibility missed");
    }

    private static void EmptyGeneratedScroll()
    {
        using var page = Layout("""
            <style>#port::after{content:"";display:block;clear:both}</style>
            <div id=port style="height:30px;overflow:auto"><div id=fill style="height:84px"></div></div>
            """);
        int id = page.Dom.ById("port");
        Require(page.Tree.ScrollElement(id, 120) && page.Tree.ScrollMetric(id, 0) == 54 &&
            page.GetBoundingClientRect("fill").Top == -54, "generated box replaced scroll owner");
        page.SetAttribute("fill", "style", "height:12px");
        Require(page.Tree.ScrollMetric(id, 0) == 0 && !page.Tree.ScrollElement(id, 3), "stale region after shrink");
    }

    private static void PreLineWrap()
    {
        using var page = Layout("<div id=x style='white-space:pre-line;width:34px'>one   two\nthree</div>");
        var first = page.GetBoundingClientRect("x");
        Require(first.Height >= 44 && page.GetText("x").Contains("one   two\nthree"),
            $"pre-line did not preserve newline or wrap text {first}/{page.GetText("x")}");
        page.SetText("x", "one two");
        var second = page.GetBoundingClientRect("x");
        Require(second.Height < first.Height && second.Width <= 34, "pre-line mutation kept stale line boxes");
    }

    private static void HiddenImage()
    {
        using var page = Layout("""
            <style>#photo{display:block;width:44px;height:28px;overflow:hidden}</style>
            <img id=photo style="visibility:hidden"><div id=tail style="height:2px"></div>
            """);
        int id = page.Dom.ById("photo");
        foreach (bool visible in new[] { false, true, false })
        {
            page.SetAttribute("photo", "style", $"visibility:{(visible ? "visible" : "hidden")};background:red");
            Bounds(page, "photo", 0, 0, 44, 28);
            Require(page.GetBoundingClientRect("tail").Top == 28 && page.Tree.ScrollMetric(id, 1) == 28 &&
                (page.Tree.HitTest(new Point(4, 4)) == id) == visible, "image visibility hit or flow");
            using var dc = new DrawingContext();
            page.Paint(dc, new Rect(0,0,480,320));
            Require(!dc.Finish().Bounds.IsEmpty == visible, "hidden image generated paint");
        }
    }

    private static void NestedScrollHit()
    {
        using var page = Layout("""
            <div id=port style="overflow:auto;height:26px;width:80px">
              <div style="height:94px"></div><div id=item style="background:red">Go</div></div>
            """);
        int id = page.Dom.ById("item");
        Require(page.Tree.HitTest(new Point(2, 3)) != id && page.Tree.ScrollElement(page.Dom.ById("port"), 100), "initial hit");
        var item = page.GetBoundingClientRect("item");
        Require(item is { X:0, Y:4, Width:80 } && page.Tree.HitTest(new Point(1, 5)) == id, $"nested scroll {item}");
        using var dc = new DrawingContext();
        page.Paint(dc, new Rect(0,0,480,320));
        Require(dc.Finish().Bounds.Contains(new Point(1, 5)), "scrolled item omitted from paint");
    }

    private static void FlexAuto(bool reverse)
    {
        string direction = reverse ? "row-reverse" : "row";
        using var page = Layout($$"""
            <style>:root{--edge:clamp(12px,5vw,30px)}header{display:flex;flex-direction:{{direction}};padding:0 var(--edge);gap:12px;justify-content:center}</style>
            <header><div id=left style="width:64px;height:20px"></div><div id=right style="width:84px;height:20px;margin-left:auto"></div></header>
            """, 800);
        Bounds(page, "left", reverse ? 706 : 30, 0, 64, 20);
        Bounds(page, "right", reverse ? 610 : 686, 0, 84, 20);
        page.Layout(new TestTextEngine(), new Size(500, 320));
        Bounds(page, "right", reverse ? 315 : 391, 0, 84, 20);
    }

    private static void ColumnCenter()
    {
        using var page = Layout("""
            <div id=col style="display:flex;flex-direction:column;min-height:128px;justify-content:center;width:112px">
              <div id=label style="margin-inline:auto">Logo</div>
              <div id=row style="display:flex;align-items:center;height:42px"><div id=word>Hi</div></div>
            </div>
            """);
        Bounds(page, "label", 40, 32, 32, 22);
        Bounds(page, "row", 0, 54, 112, 42);
        Require(page.GetBoundingClientRect("word").Y == 64, "word cross alignment");
        page.SetText("label", "Go");
        Bounds(page, "label", 48, 32, 16, 22);
    }

    private static void PinNavigation()
    {
        using var page = Layout("""
            <section><div style="height:70px"></div>
              <nav id=nav style="position:sticky;top:5dvh;display:flex;height:36px">
                <div id=link style="width:44px;height:22px">Go</div>
              </nav><div id=content style="height:420px"></div>
            </section><div style="height:700px"></div>
            """);
        float Scroll(float y)
        {
            page.ScrollTo(y);
            return page.GetBoundingClientRect("nav").Top;
        }
        Require(Scroll(0) == 70 && page.GetBoundingClientRect("content").Top == 106 &&
            !Style(page, "nav").Fixed && Scroll(20) == 50, "sticky slot");
        Require(Scroll(300) == 16 && page.GetBoundingClientRect("link").Top == 16 &&
            page.Tree.HitTest(new Point(6, 22)) == page.Dom.ById("link") &&
            page.Tree.HitTest(new Point(100, 22)) == page.Dom.ById("nav"), "sticky hit");
        Require(Scroll(500) == -10 && Scroll(540) < -36 && Scroll(0) == 70, "sticky section boundary");
    }

    private static void StickyOrder()
    {
        using var page = Layout("""
            <div id=band style="position:sticky;top:0;height:120px;margin-bottom:-120px;background:blue;overflow:clip"></div>
            <div id=normal style="height:90px;background:lime"></div>
            <div id=card style="position:relative;height:45px;margin-top:-90px;background:white">Hello</div>
            """);
        int At(int y) => page.Tree.HitTest(new Point(8, y));
        Require(At(8) == page.Dom.ById("card") && At(64) == page.Dom.ById("band"), "sticky stacking levels");
        page.SetAttribute("band", "style", "display:none");
        Require(At(64) == page.Dom.ById("normal"), "normal content hidden by removed sticky");
    }

    private static void MovingPort()
    {
        using var page = Layout("""
            <div style="height:90px"></div><div id=port style="height:120px;overflow:auto">
              <div style="height:45px"></div>
              <nav id=nav style="position:sticky;top:10%;height:32px;overflow:hidden">
                <div id=inside style="height:70px;background:red"></div></nav>
              <div style="height:450px"></div>
            </div><div style="height:500px"></div>
            """);
        page.ScrollTo(55);
        page.Tree.ScrollElement(page.Dom.ById("port"), 210);
        var nav = page.GetBoundingClientRect("nav");
        Require(nav.Top == 47 && page.GetBoundingClientRect("inside").Top == 47, $"sticky port {nav}");
        int id = page.Dom.ById("inside");
        Require(page.Tree.HitTest(new Point(5, 77)) == id && page.Tree.HitTest(new Point(5, 80)) != id, "sticky clip");
        page.ScrollTo(65);
        Require(page.GetBoundingClientRect("inside").Top == 37, "port motion counted twice");
    }

    private static void StickyFlex()
    {
        using var page = Layout("""
            <div style="display:flex;flex-direction:column">
            <div style="height:52px"></div><nav id=nav style="position:sticky;top:0;height:36px;overflow:hidden">
              <div id=action style="height:60px;background:red"></div></nav>
            <div style="height:760px"></div></div>
            """);
        Require(page.GetBoundingClientRect("nav").Top == 52, "initial flex slot");
        page.ScrollTo(240);
        int action = page.Dom.ById("action");
        Require(page.Tree.HitTest(new Point(10, 3)) == action && page.Tree.HitTest(new Point(10, 37)) != action,
            $"sticky flex clip {page.GetBoundingClientRect("nav")}");
        page.ScrollTo(0);
        Require(page.GetBoundingClientRect("nav").Top == 52, "flex slot after scrolling");
    }
}
