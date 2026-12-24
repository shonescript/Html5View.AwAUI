using AwAUI;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static class GridLayoutChecks
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException("Grid layout: " + label);
    }

    private static void Expect(HtmlDocument page, string id, float x, float y, float width, float height)
    {
        var box = page.GetBoundingClientRect(id);
        Check(Math.Abs(box.X - x) < .02f && Math.Abs(box.Y - y) < .02f && Math.Abs(box.Width - width) < .02f && Math.Abs(box.Height - height) < .02f,
            $"{id}: got {box.X},{box.Y},{box.Width},{box.Height} expected {x},{y},{width},{height}");
    }

    internal static void Run(HtmlDocument page)
    {
        using var renderer = new SoftwareRenderBackend();
        using var target = renderer.CreateOffscreenTarget(new PixelSize(480, 520), 1);
        var first = Snapshot(page, target, 480, 520);
        G4GridFixture.CheckPixels((x, y) => Pixel(first, 480, x, y));
        page.Evaluate("""
            for(const id of ['front','back','ordered','under','added','small','flow']) {
                document.getElementById(id).addEventListener('click', e => {
                    e.stopPropagation(); document.getElementById('out').textContent = id;
                });
            }
            """);
        Hit(page, 40, 180, "ordered");
        Hit(page, 120, 180, "front");
        Hit(page, 130, 65, "added");
        Hit(page, 130, 105, "small");
        Hit(page, 130, 145, "flow");
        page.SetAttribute("back", "style", "z-index:3");
        Hit(page, 120, 180, "back");
        page.AdvanceFrame(.5); // commit the click handler's mutation of #out
        var before = page.Metrics;
        page.SetAttribute("back", "style", "z-index:3;background:lime");
        page.AdvanceFrame(1);
        Check(page.Metrics.Layouts == before.Layouts && Pixel(Snapshot(page, target, 480, 520), 480, 120, 180) == Color.Parse("#00ff00"), "color-only change moved a grid");
        Incremental(page, target);
        Tracks();
        Mixed();
        TextAndAlignment();
        Scroll(renderer);
        Limits();
        Console.WriteLine("Grid PASS: geometry, paint order, input, resize, nesting, 16 incremental/full pixel comparisons, 40000-item culling and budgets");
    }

    internal static byte[] Snapshot(HtmlDocument page, RenderTarget target, int width, int height)
    {
        using var dc = new DrawingContext();
        page.Paint(dc, new Rect(0, 0, width, height));
        target.Render(dc.Finish(), new RenderOptions(Color.White));
        var bytes = new byte[width * height * 4];
        target.ReadPixels(new PixelRect(0, 0, width, height), bytes, PixelFormat.Rgba8888);
        return bytes;
    }

    private static Color Pixel(byte[] bytes, int width, int x, int y)
    {
        int p = 4 * (width * y + x);
        return Color.FromRgb(bytes[p], bytes[p + 1], bytes[p + 2]);
    }

    private static void Hit(HtmlDocument page, int x, int y, string id)
    {
        page.SetText("out", "pending");
        page.Click(new Point(x, y));
        Check(page.GetText("out") == id, $"click {x},{y}: got {page.GetText("out")}, expected {id}");
    }

    private static void Incremental(HtmlDocument doc, RenderTarget target)
    {
        string[] ids = ["tall", "added", "small", "second", "layers", "fitted", "panel", "last"];
        for (int i = 0; i < 16; ++i)
        {
            doc.SetAttribute("tracks", "style", $"width:{300 + i * 10}px;gap:{i % 5}px 6px;grid-template-columns:60px 1fr 2fr");
            doc.SetAttribute("flow", "style", i % 2 == 0 ? "grid-auto-flow:dense" : "grid-auto-flow:row");
            doc.SetAttribute("small", "style", i % 3 == 0 ? "display:none" : $"order:{i % 4 - 1}");
            doc.SetAttribute("added", "style", $"grid-column:span {1 + i % 2};transform:translateX({i}px)");
            doc.SetAttribute("fit", "style", $"width:{100 + 10 * i}px");
            doc.SetAttribute("back", "style", $"z-index:{i % 4 - 1}");
            var before = doc.Metrics;
            var rects = ids.Select(doc.GetBoundingClientRect).ToArray();
            Check(doc.Metrics.GeometryFlushes == before.GeometryFlushes + 1, "batched mutations caused redundant geometry barriers");
            doc.AdvanceFrame(i + 2);
            var pixels = Snapshot(doc, target, 480, 520);
            doc.RecalculateForComparison();
            Check(ids.Select(doc.GetBoundingClientRect).SequenceEqual(rects) && pixels.AsSpan().SequenceEqual(Snapshot(doc, target, 480, 520)),
                $"incremental vs full at step {i}");
        }
    }

    private static void Tracks()
    {
        var text = new TestTextEngine();
        using var doc = HtmlDocument.Parse("""
            <style>body{margin:0}main{display:grid;width:200px;height:200px;grid-template-columns:minmax(120px,1fr) 1fr;
            grid-template-rows:minmax(120px,1fr) 1fr} #d{grid-column:2;grid-row:2} </style>
            <main id=g><div id=a></div><div></div><div></div><div id=d></div></main>
            """);
        doc.Layout(text, new Size(400, 200));
        Expect(doc, "d", 120, 120, 80, 80);
        doc.SetAttribute("g", "style", "width:400px;row-gap:10%;column-gap:10%");
        Expect(doc, "d", 220, 140, 180, 60);
        doc.SetAttribute("g", "style", "width:400px;grid-template-columns:repeat(2,.25fr);justify-content:space-around");
        Expect(doc, "a", 50, 0, 100, 120);
        doc.SetAttribute("g", "style", "width:100%;grid-template-columns:repeat(auto-fit,minmax(90px,1fr));grid-template-rows:repeat(2,24px);gap:10px");
        doc.SetAttribute("d", "style", "grid-area:auto");
        Expect(doc, "d", 307.5f, 0, 92.5f, 24);
        doc.Layout(text, new Size(389, 200));
        Expect(doc, "d", 0, 34, 123, 24);
        doc.Layout(text, new Size(390, 200));
        Expect(doc, "d", 300, 0, 90, 24);
        doc.SetAttribute("g", "style", "width:200px;height:auto;grid-template-columns:100px 100px;grid-template-rows:20px 30px;row-gap:10%");
        Expect(doc, "g", 0, 0, 200, 50);
        Expect(doc, "d", 100, 25, 100, 30);
        doc.SetAttribute("g", "style", "width:240px;grid-template-columns:60px [A] 80px [B];grid-auto-columns:10px 20px;grid-auto-rows:10px;grid-template-rows:20px");
        doc.SetAttribute("a", "style", "grid-column:-4/-3");
        doc.SetAttribute("d", "style", "grid-column:A/B;grid-row:1");
        Expect(doc, "a", 0, 0, 20, 20);
        Expect(doc, "d", 80, 0, 80, 20);
    }

    private static void Mixed()
    {
        var text = new TestTextEngine();
        using var doc = HtmlDocument.Parse("""
            <style>body{margin:0} main{display:grid;grid-template-columns:1fr 1fr;width:120px}
            #nested{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));grid-auto-rows:10px} </style>
            <main id=g><span id=word>WWWWWWWWWWWWWWWWWWWW</span><div id=nested><div></div><div id=last></div></div></main><div id=end></div>
            """);
        doc.Layout(text, new Size(400, 200));
        Check(doc.GetBoundingClientRect("word").Width > 120, "1fr lost automatic minimum");
        doc.SetAttribute("word", "style", "min-width:0");
        Check(doc.GetBoundingClientRect("word").Width == 60, "min-width:0 did not remove automatic minimum");
        doc.SetAttribute("g", "style", "grid-template-columns:repeat(2,minmax(0,1fr))");
        doc.SetText("word", "A");
        Expect(doc, "last", 90, 0, 30, 10);
        doc.SetInnerHtml("nested", "<table style='border-spacing:0;table-layout:fixed;width:30px'><td style='height:36px;padding:0' id=c></table><div id=last></div>");
        Check(doc.GetBoundingClientRect("end").Top >= 20, "nested content vanished");
        doc.SetAttribute("nested", "style", "grid-auto-rows:auto");
        doc.SetAttribute("c", "style", "height:48px;padding:0");
        Expect(doc, "end", 0, 48, 400, 0);
        doc.SetAttribute("g", "style", "display:block");
        Check(doc.GetBoundingClientRect("nested").Top > 0, "blockification survived display switch");
        doc.SetAttribute("g", "style", "display:grid;grid-template-columns:60px 60px");
        Expect(doc, "last", 90, 0, 30, 48);
        using var inline = HtmlDocument.Parse("<style>body{margin:0}#ig{display:inline-grid;grid-template-columns:30px 40px;grid-auto-rows:20px}</style><div><span id=ig><span></span><span id=item></span></span>tail</div>");
        inline.Layout(text, new Size(400, 200));
        Check(inline.GetBoundingClientRect("ig").Width == 70 && inline.GetBoundingClientRect("item").Left == 30, "inline grid shrink-to-fit");
        inline.SetAttribute("ig", "style", "grid-template-columns:50px 40px");
        Check(inline.GetBoundingClientRect("ig").Width == 90 && inline.GetBoundingClientRect("item").Left == 50, "inline grid placeholder not invalidated");
    }

    private static void TextAndAlignment()
    {
        using var page = HtmlDocument.Parse("""
            <style>body{margin:0} #g{display:grid;grid:40px / 160px 160px;justify-items:center}
            #i{margin-left:auto} #h{display:grid;grid-template-columns:fit-content(60px) 1fr;width:320px}
            #h div{font-size:10px} #pct{display:grid;grid:80px / 90px 100px;gap:4px;padding:8px 7px}
            </style><div id=g><span id=w>A</span><div id=i style="width:40px"></div></div>
            <div id=pct><span id=p style="width:50%;height:25%"></span><span id=q style="margin:5px"></span></div>
            <div id=h><div id=fit>one two three four five six</div><div id=rest></div></div>
            """);
        page.Layout(new TestTextEngine(), new Size(400, 200));
        var old = page.GetBoundingClientRect("w");
        page.SetText("w", "AAAA");
        var now = page.GetBoundingClientRect("w");
        Check(old.Width < now.Width && now.Left < old.Left && now.Left * 2 + now.Width == 160, "nonstretch text must recompute shrink-to-fit");
        Expect(page, "i", 280, 0, 40, 40);
        Expect(page, "p", 7, 48, 45, 20);
        Expect(page, "q", 106, 53, 90, 70);
        Check(page.GetBoundingClientRect("rest").Left == 60, "fit-content upper bound");
        page.SetText("fit", "A");
        Check(page.GetBoundingClientRect("rest").Left < 60, "fit-content must shrink with content");
        page.SetAttribute("g", "style", "justify-items:stretch");
        page.SetInnerHtml("g", "anonymous <span id=anon></span>");
        Expect(page, "anon", 160, 0, 160, 40);
        page.SetInnerHtml("g", "  <!-- whitespace --> <span id=anon></span>");
        Expect(page, "anon", 0, 0, 160, 40);
    }

    private static void Scroll(SoftwareRenderBackend renderer)
    {
        using var page = HtmlDocument.ParseTrusted(GridBench.Input(40_000, true) + "<div id=out>pending</div>");
        page.Layout(new TestTextEngine(), new Size(400, 200));
        page.Evaluate("document.getElementById('band').addEventListener('click',()=>document.getElementById('out').textContent='band')");
        using var target = renderer.CreateOffscreenTarget(new PixelSize(400, 200), 1);
        Check(page.Metrics.Paragraphs < 100, "eagerly shaped all items");
        var before = page.Metrics;
        page.SetText("first", "B");
        Expect(page, "first", 100, 0, 100, 20);
        Check(page.Metrics.Layouts == before.Layouts + 1, "fixed track mutation measured sibling items");
        before = page.Metrics;
        foreach (int top in new[] { 10000, 19900, 50000, 100, 180000, 10000 })
        {
            page.ScrollTo(top);
            var pixel = Pixel(Snapshot(page, target, 400, 200), 400, 70, 70);
            Check(pixel == Color.Parse(top < 20000 ? "#ff0000" : "#0000ff"), "offscreen span or stale paint");
        }
        Check(page.Metrics.Layouts == before.Layouts && page.Metrics.VisibleRows - before.VisibleRows < 1000, "scroll performed full grid traversal");
        Hit(page, 70, 70, "band");
        before = page.Metrics;
        page.SetAttribute("grid", "style", "grid-template-columns:repeat(4,1fr)");
        Expect(page, "last", 300, 194980, 100, 20);
        Check(page.Metrics.Paragraphs - before.Paragraphs < 100, "clipped flex tracks shaped all text");
        page.SetAttribute("last", "style", "transform:translateY(-194980px);background:lime;z-index:3");
        page.AdvanceFrame(1);
        Check(Pixel(Snapshot(page, target, 400, 200), 400, 370, 10) == Color.Parse("#00ff00"), "transformed tile not indexed");
        before = page.Metrics;
        page.SetAttribute("last", "style", "transform:translateY(-194940px);background:lime;z-index:3");
        page.AdvanceFrame(2);
        Check(page.Metrics.Layouts == before.Layouts && Pixel(Snapshot(page, target, 400, 200), 400, 370, 50) == Color.Parse("#00ff00"),
            "transform-only update relaid out or missed tile");
    }

    private static void Limits()
    {
        using var deep = HtmlDocument.Parse("<style>div{display:grid;grid-template-columns:2px;grid-template-rows:2px}</style>" + string.Concat(Enumerable.Repeat("<div>", 34)));
        try { deep.Layout(new TestTextEngine(), new Size(400, 200)); throw new InvalidOperationException("missing Grid nesting limit"); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("Grid nesting budget", StringComparison.Ordinal)) { }
        Check(!deep.Initialized && !deep.NeedsFrame, "failed grid remained active");
        using var inert = HtmlDocument.ParseUntrusted(G4GridFixture.Html);
        inert.Layout(new TestTextEngine(), new Size(1280, 900));
        Check(inert.GetText("out") == "PENDING", "untrusted grid script executed");
        inert.Dispose();
        Check(!inert.NeedsFrame && !inert.Initialized, "disposed grid retained work");
    }
}
