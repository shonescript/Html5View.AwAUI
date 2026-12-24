using AwAUI;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static class G4FlowChecks
{
    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException("G4 flow: " + label);
    }

    internal static void Run(HtmlDocument shared)
    {
        using var renderer = new SoftwareRenderBackend();
        using var target = renderer.CreateOffscreenTarget(new PixelSize(1280, 900), 1);

        byte[] Snapshot(HtmlDocument page)
        {
            using var dc = new DrawingContext();
            page.Paint(dc, new Rect(0, 0, 1280, 900));
            target.Render(dc.Finish(), new RenderOptions(Color.White));
            var bytes = new byte[1280 * 900 * 4];
            target.ReadPixels(new PixelRect(0, 0, 1280, 900), bytes, PixelFormat.Rgba8888);
            return bytes;
        }

        static Color Pixel(byte[] bytes, int x, int y)
        {
            int p = (y * 1280 + x) * 4;
            return Color.FromRgb(bytes[p], bytes[p + 1], bytes[p + 2]);
        }

        Check(shared.GetText("out") == "PASS", "shared scripted geometry: " + shared.GetText("out"));
        var fixedBox = shared.GetBoundingClientRect("fixed");
        Check(fixedBox.Right == 1268 && fixedBox.Bottom == 888, "fixed viewport offsets in 1280x900 headless viewport");
        var initialPixels = Snapshot(shared);
        G4FlowFixture.CheckPixels((x, y) => Pixel(initialPixels, x, y));
        shared.Evaluate("for (const id of ['left','right','avoid','percent','nested','fixed','i1']) document.getElementById(id).onclick=()=>document.getElementById('out').textContent=id;");
        Hit(shared, shared.GetBoundingClientRect("left"), "left");
        Hit(shared, shared.GetBoundingClientRect("right"), "right");
        Hit(shared, shared.GetBoundingClientRect("percent"), "percent");
        Hit(shared, shared.GetBoundingClientRect("nested"), "nested");
        Hit(shared, shared.GetBoundingClientRect("fixed"), "fixed");
        shared.Evaluate("for (const id of ['piece','slices','overlay','second']) document.getElementById(id).addEventListener('click',e=>{e.stopPropagation();document.getElementById('out').textContent=id;});");
        Hit(shared, new Rect(130, 694, 10, 10), "piece");
        Hit(shared, new Rect(100, 694, 10, 10), "slices");
        Hit(shared, new Rect(130, 715, 10, 10), "slices");
        Hit(shared, shared.GetBoundingClientRect("overlay"), "overlay");
        shared.SetAttribute("overlay", "style", "z-index:-1");
        Hit(shared, shared.GetBoundingClientRect("overlay"), "second");
        shared.SetAttribute("overlay", "style", null);

        // Repeated mutation is deliberately compared before and after a full rebuild. This
        // catches stale float/column/absolute indexes, not merely a successful rAF count.
        string[] ids = ["left", "right", "avoid", "c1", "c2", "c3", "percent", "stretch", "nested", "i1", "i2"];
        for (int i = 0; i < 16; i++)
        {
            var before = ids.Select(shared.GetBoundingClientRect).ToArray();
            shared.SetAttribute("left", "style", $"float:left;width:{60 + i % 4 * 10}px;height:40px;background:red");
            shared.SetAttribute("right", "style", $"float:right;width:{50 + i % 3 * 10}px;height:30px;background:blue");
            shared.SetAttribute("balanced", "style", $"width:320px;height:80px;column-count:{(i % 2 == 0 ? 3 : 2)};column-gap:{8 + i % 3}px;column-fill:balance;background:#eeeeee");
            shared.SetAttribute("percent", "style", $"position:absolute;left:{10 + i % 3 * 5}%;right:{15 + i % 2 * 5}px;top:10px;bottom:70px;background:red");
            shared.SetAttribute("nested", "style", $"position:absolute;left:{35 + i}px;top:30px;width:30px;height:20px;background:#00aaaa;z-index:3");
            shared.AdvanceFrame(i + 1);
            var incremental = Snapshot(shared);
            Check(Pixel(incremental, 140, 600) == Color.Parse("#0088ff"), "restored z-index");
            var after = ids.Select(shared.GetBoundingClientRect).ToArray();
            shared.RecalculateForComparison();
            Check(after.SequenceEqual(ids.Select(shared.GetBoundingClientRect)), $"geometry read {i}");
            Check(incremental.AsSpan().SequenceEqual(Snapshot(shared)), $"incremental/full pixels {i}");
            Check(before[0].Width != after[0].Width || before[7].Left != after[7].Left, $"mutation was ignored {i}");
        }

        using var atomic = HtmlDocument.Parse("""
            <style>body{margin:0}section{columns:3;column-gap:10px;width:320px}section div{height:20px;break-inside:avoid;background:blue}</style>
            <section id=list><div></div><div id=edit></div><div id=mid></div><div></div><div></div><div id=last></div></section><div id=below></div>
            """);
        atomic.Layout(new TestTextEngine(), new Size(1280, 900));
        string[] targets = ["list", "edit", "mid", "last", "below"];
        for (int i = 0; i < 6; i++)
        {
            var metrics = atomic.Metrics;
            atomic.SetAttribute("edit", "style", $"height:{(i % 2 == 0 ? 45 : 20)}px");
            var positions = targets.Select(atomic.GetBoundingClientRect).ToArray();
            // With a 45px second item a limit below 65 leaves four 20px items for the last column.
            Check(positions[4].Top == (i % 2 == 0 ? 65 : 40) && atomic.Metrics.Layouts - metrics.Layouts == 2,
                $"atomic rebalance at {i}: {positions[4].Top}");
            atomic.AdvanceFrame(i + 1);
            var incremental = Snapshot(atomic);
            atomic.RecalculateForComparison();
            Check(positions.SequenceEqual(targets.Select(atomic.GetBoundingClientRect)) && incremental.AsSpan().SequenceEqual(Snapshot(atomic)),
                $"retained columns vs full at {i}");
        }
        CheckPositionChanges(renderer);
        CheckExclusionsAndColumns();
        CheckResourcesAndInvalidSyntax();
        CheckLongScroll(renderer);
        Console.WriteLine("G4 flow PASS: float/clear/BFC, columns, positioned layers, integrated cards, hit testing, 16 mixed + 6 atomic incremental/full comparisons, invalid syntax and indexed long scroll");
    }

    private static void Hit(HtmlDocument page, Rect box, string id)
    {
        page.SetText("out", "pending");
        page.Click(new Point(box.Left + Math.Max(1, box.Width / 2), box.Top + Math.Max(1, box.Height / 2)));
        Check(page.GetText("out") == id, $"hit {id}: got {page.GetText("out")}");
    }

    private static void CheckPositionChanges(SoftwareRenderBackend renderer)
    {
        var engine = new TestTextEngine();
        using var page = HtmlDocument.ParseTrusted("""
            <style>body{margin:0}#host{width:200px;height:240px;padding:10px}
            #pin{position:sticky;top:6px;width:40px;height:18px;background:red;z-index:1}
            #badge{position:absolute;right:10%;bottom:10%;width:20px;height:10px}
            #fixed{position:fixed;right:10px;bottom:15px;width:20px;height:10px}</style>
            <div id=host><div id=pin></div><div><div><div id=badge></div></div></div></div>
            <div style='height:400px'></div><div id=fixed></div><div id=out></div>
            """);
        page.Layout(engine, new Size(320, 160));
        Rect Box(string id) => page.GetBoundingClientRect(id);
        Check(Box("badge") == new Rect(268, 134, 20, 10), "initial containing block");
        page.SetAttribute("badge", "style", "inset:5px 12px auto auto");
        Check(Box("badge") == new Rect(288, 5, 20, 10), "viewport-relative absolute update");
        page.SetAttribute("badge", "style", null);
        page.SetAttribute("host", "style", "position:relative;left:5px");
        Check(Box("badge") == new Rect(183, 224, 20, 10), $"switch containing block: {Box("badge")}");
        page.SetAttribute("host", "style", null);
        Check(Box("badge") == new Rect(268, 134, 20, 10), "release containing block");
        page.SetAttribute("badge", "style", "inset:0;margin:auto");
        Check(Box("badge") == new Rect(150, 75, 20, 10), "absolute auto margins");
        page.Evaluate("document.getElementById('pin').onclick=()=>document.getElementById('out').textContent='pin'");
        var before = page.Metrics;
        page.ScrollTo(100);
        Check(Box("pin").Top == 6 && Box("fixed").Top == 135 && Box("badge").Top == -25, "scroll attachment");
        using var target = renderer.CreateOffscreenTarget(new PixelSize(320, 160), 1);
        using var dc = new DrawingContext();
        page.Paint(dc, new Rect(0, 0, 320, 160));
        target.Render(dc.Finish(), new RenderOptions(Color.White));
        byte[] pixel = new byte[4];
        target.ReadPixels(new PixelRect(20, 10, 1, 1), pixel, PixelFormat.Rgba8888);
        Check(pixel[0] == 255 && pixel[1] == 0 && pixel[2] == 0 && page.Metrics.Layouts == before.Layouts, "sticky pixel without layout");
        Hit(page, Box("pin"), "pin");
        page.ScrollTo(235);
        Check(Box("pin").Top == -3, "sticky constrained by parent content end");
        page.Layout(engine, new Size(400, 200));
        Check(Box("fixed") == new Rect(370, 175, 20, 10), "fixed resize");
    }

    private static void CheckExclusionsAndColumns()
    {
        var text = new TestTextEngine();
        using var doc = HtmlDocument.Parse("""
            <style>body{margin:0;font:10px/10px sans-serif}main{width:100px;display:flow-root}
            #a{float:left;width:40px;height:10px}#b{float:right;width:20px;height:30px}
            #cols{columns:2;column-gap:20px;width:220px}#cols div{height:20px;break-inside:avoid}</style>
            <main id=root><i id=a></i><i id=b></i><div id=words>abc def ghi jkl mno</div><div id=clear style='clear:left;height:2px'></div></main>
            <div id=cols><div></div><div id=second></div><div id=third></div><div></div></div>
            <div id=lines style='columns:2;column-gap:0;width:60px'>abc def ghi jkl</div>
            """);
        doc.Layout(text, new Size(300, 200));
        Rect Box(string id) => doc.GetBoundingClientRect(id);
        Check(Box("root").Height == 32 && Box("words").Width == 100 && Box("words").Height == 30,
            $"line width returns after float bottom {Box("words")} {Box("root")}");
        doc.SetText("words", "");
        Check(Box("clear").Top == 10 && Box("root").Height == 30, "side-specific clearance and BFC height");
        doc.SetAttribute("clear", "style", "clear:right;height:2px");
        Check(Box("clear").Top == 30 && Box("root").Height == 32, "clear:right");
        doc.SetAttribute("a", "style", "width:90px");
        Check(Box("b").Top == 10 && Box("clear").Top == 40, "float dropped to next band");
        Check(Box("lines").Height == 20 && Box("third").Left == 120, "plain text and atomic column breaks");
        doc.SetAttribute("second", "style", "break-before:column");
        Check(Box("second").Left == 120 && Box("cols").Height == 60, "forced break and rebalance");
        doc.SetAttribute("cols", "style", "columns:auto;column-count:0");
        Check(Box("second").Left == 0 && Box("cols").Height == 80, "disable columns");
        doc.SetAttribute("cols", "style", "columns:80px;column-gap:normal");
        Check(Box("second").Left == 115 && Box("second").Width == 105, "width-only columns with normal gap");
        var after = Box("second");
        doc.RecalculateForComparison();
        Check(after == Box("second"), "column mode transition vs full layout");
    }

    private static void CheckResourcesAndInvalidSyntax()
    {
        using var bad = HtmlDocument.ParseUntrusted("<style>#a{float:left;column-count:wat;position:bogus} @@@</style><div id=a>safe</div><script>throw Error('inert')</script>");
        bad.Layout(new TestTextEngine(), new Size(320, 160));
        Check(bad.GetText("a") == "safe", "invalid declaration recovery");
        Check(bad.GetBoundingClientRect("a").Width < 100, "invalid position or column-count changed float sizing");
        using var excessive = HtmlDocument.Parse("<div style='column-count:65537'><div></div></div>");
        try { excessive.Layout(new TestTextEngine(), new Size(320, 160)); throw new InvalidDataException("column limit not enforced"); }
        catch (InvalidOperationException error) when (error.Message.Contains("Column count budget")) { }
        bad.Dispose();
        try { bad.Evaluate("1+1"); throw new InvalidOperationException("G4 flow: disposed realm remained accessible"); }
        catch (ObjectDisposedException) { }
    }

    private static void CheckLongScroll(SoftwareRenderBackend renderer)
    {
        const int rows = 4_000;
        var html = new System.Text.StringBuilder("<style>body{margin:0}.row{height:20px;position:relative;background:#eeeeee}.f{float:left;width:24px;height:20px;background:red}.a{position:absolute;right:0;top:0;width:12px;height:12px;background:blue}</style><div id=log></div>");
        for (int i = 0; i < rows; i++)
            html.Append("<div class=row id=r").Append(i).Append("><span class=f></span><i class=a></i></div>");
        using var page = HtmlDocument.ParseTrusted(html.ToString());
        page.Layout(new TestTextEngine(), new Size(320, 160));
        page.Evaluate("document.getElementById('r2500').onclick=()=>document.getElementById('log').textContent='hit';");
        using var target = renderer.CreateOffscreenTarget(new PixelSize(320, 160), 1);
        byte[] Snapshot()
        {
            using var dc = new DrawingContext();
            page.Paint(dc, new Rect(0, 0, 320, 160));
            target.Render(dc.Finish(), new RenderOptions(Color.White));
            var bytes = new byte[320 * 160 * 4];
            target.ReadPixels(new PixelRect(0, 0, 320, 160), bytes, PixelFormat.Rgba8888);
            return bytes;
        }
        static Color P(byte[] p, int x, int y)
        {
            int i = (y * 320 + x) * 4;
            return Color.FromRgb(p[i], p[i + 1], p[i + 2]);
        }

        var before = page.Metrics;
        foreach (int top in new[] { 0, 20_000, 50_000, 79_980, 10_000, 0 })
        {
            page.ScrollTo(top);
            var pixels = Snapshot();
            Check(P(pixels, 8, 10) == Color.Parse("#ff0000") && P(pixels, 312, 5) == Color.Parse("#0000ff"), "indexed float/absolute paint");
        }
        page.ScrollTo(50_000);
        page.SetText("log", "");
        page.Click(new Point(8, 10));
        Check(page.GetText("log") == "hit", "indexed float hit");
        Check(page.Metrics.VisibleRows - before.VisibleRows < 800, "long flow visited whole document");
    }
}
