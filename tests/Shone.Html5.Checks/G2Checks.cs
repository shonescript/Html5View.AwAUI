using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.Imaging;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;

namespace Shone.Html5;

internal static class G2Checks
{
    internal static void Run()
    {
        CheckOfflineFixture();
        CheckIncremental();
        CheckScriptBoundaries();
        CheckScaleAndDependencies();
        CheckResources();
        CheckInput();
        Console.WriteLine("G2 native correctness preflight PASS. No screen performance verdict.");
    }

    private static void CheckOfflineFixture()
    {
        var platform = new HeadlessPlatform();
        using var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Size = new Size(1280, 900) });
        using var renderer = new SoftwareRenderBackend();
        var text = new TestTextEngine();
        var bytes = Encoding.UTF8.GetBytes(G2Fixture.Html);
        Console.WriteLine($"Native 1280x900 scale=1, htmlBytes={bytes.Length} sha256={Convert.ToHexString(SHA256.HashData(bytes))}");
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        using var document = HtmlDocument.ParseTrusted(G2Fixture.Html);
        using var host = new UIHost(window, renderer, text, platform.Dispatcher);
        window.Show();
        host.Mount(new Html5View { Document = document });
        for (int step = 0; step <= G2Fixture.Steps; step++)
        {
            var before = step == 0 ? default : document.Metrics;
            if (step != 0) document.Evaluate("advance(frame + 1)");
            platform.RunFrame();
            if (step == 0) Console.WriteLine($"Cold parse through first offscreen frame: {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} ms, owner allocated={GC.GetAllocatedBytesForCurrentThread() - allocated} B, nodes={document.NodeCount}");
            var after = document.Metrics;
            var bounds = document.GetBoundingClientRect("probe");
            G2Fixture.CheckGeometry(step, bounds.Left, bounds.Top, bounds.Width, bounds.Height);
            var pixels = window.Framebuffer ?? throw new InvalidOperationException("No native framebuffer");
            int mark = G2Fixture.CheckAndReadFrame(step, pixels.GetPixel);
            Console.WriteLine($"step={step} mark={mark} styles={after.Styles-before.Styles} layout={after.Layouts-before.Layouts} paragraphs={after.Paragraphs-before.Paragraphs} forced={after.GeometryFlushes-before.GeometryFlushes} rows={after.VisibleRows-before.VisibleRows}");
            Require(document.GetText("probe") == (step < 5 ? "Ready" : "Clicked"), "event result");
            if (step is >= 1 and <= 4 or 8 or 9 or 11 or 12) Require(after.Layouts == before.Layouts, "unexpected layout on visual change");
            if (step == 6) Require(after.GeometryFlushes - before.GeometryFlushes == 2, "write/read barrier count");
            if (step != 0) Require(after.Styles - before.Styles < 32 && after.Layouts - before.Layouts < 8, "unbounded update");
            Require(after.VisibleRows - before.VisibleRows < 1000, "viewport culling");
        }
    }

    private static void CheckIncremental()
    {
        const string html = "<style>body{margin:0}div{font-size:10px;line-height:14px} .accent span{color:red}</style>" +
            "<body><div id='a' style='width:96px'>ab <span id='t'>中文</span> end</div><div id='b' style='height:8px;background:#13579b'></div></body>";
        using var doc = HtmlDocument.Parse(html);
        var text = new TestTextEngine();
        doc.Layout(text, new Size(160, 160));
        doc.AdvanceFrame(0);
        float y = doc.GetBoundingClientRect("b").Top;
        var before = doc.Metrics;
        doc.SetAttribute("a", "class", "accent");
        doc.AdvanceFrame(1);
        Require(before.Paragraphs == doc.Metrics.Paragraphs && before.Layouts == doc.Metrics.Layouts, "inherited color remeasured text");
        doc.SetText("t", "long text that wraps across multiple lines");
        Require(doc.GetBoundingClientRect("b").Top > y, "inline reflow must move the next block");
        doc.AdvanceFrame(2);
        using var backend = new SoftwareRenderBackend();
        using var target = backend.CreateOffscreenTarget(new PixelSize(160, 160), 1);
        byte[] Snapshot()
        {
            using var dc = new DrawingContext();
            doc.Paint(dc, new Rect(0, 0, 160, 160));
            target.Render(dc.Finish(), new RenderOptions(Color.White));
            var bytes = new byte[160 * 160 * 4];
            target.ReadPixels(new PixelRect(0, 0, 160, 160), bytes, PixelFormat.Rgba8888);
            return bytes;
        }
        for (int i = 0; i < 12; i++)
        {
            doc.SetAttribute("a", "style", $"width:{72+i*3}px;background-color:#fcf7dd");
            doc.SetText("t", new string('字', i + 1));
            doc.AdvanceFrame(3 + i);
            var incremental = Snapshot();
            var next = doc.GetBoundingClientRect("b");
            doc.RecalculateForComparison();
            Require(next == doc.GetBoundingClientRect("b") && incremental.AsSpan().SequenceEqual(Snapshot()), "incremental/full mismatch");
        }
        Console.WriteLine("Incremental PASS: mixed inline flow, inheritance, 12 complete pixel/geometry comparisons");
    }

    private static void CheckScriptBoundaries()
    {
        using var doc = HtmlDocument.ParseTrusted("""
            <body><div id="first" style="width:80px">before</div><script>
            const first = document.getElementById('first');
            if (document.getElementById('later') || first.offsetWidth !== 80) throw Error('prefix');
            first.textContent='prefix';
            </script><style>#later{width:112px}</style><div id="later"></div><script>
            const later=document.getElementById('later');
            if(first.textContent!=='prefix' || later.offsetWidth!==112)throw Error('resume');
            later.textContent='ok';
            </script></body>
            """);
        doc.Layout(new TestTextEngine(), new Size(800, 400));
        Require(doc.GetText("later") == "ok", "parser-blocking script boundary");
        Console.WriteLine("Parser PASS: prefix visibility, reentrant geometry, later stylesheet, resumed DOM");
    }

    private static void CheckScaleAndDependencies()
    {
        var text = new TestTextEngine();
        foreach (int rows in new[] { 1_000, 10_000, 50_000 })
        {
            var builder = new StringBuilder("<style id=sheet>div{height:22px;overflow:hidden} body{margin:0}</style><body>");
            for (int i = 0; i < rows; i++) builder.Append("<div id='r").Append(i).Append("'>x</div>");
            builder.Append("<div id=end></div></body>");
            string html = builder.ToString();
            long start = Stopwatch.GetTimestamp(), allocated = GC.GetAllocatedBytesForCurrentThread();
            using var page = HtmlDocument.ParseTrusted(html);
            page.Layout(text, new Size(800, 600));
            page.AdvanceFrame(0);
            Console.WriteLine($"B1 rows={rows} nodes={page.NodeCount} parse+realm+layout={Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} ms ownerBytes={GC.GetAllocatedBytesForCurrentThread()-allocated} paragraphs={page.Metrics.Paragraphs}");
            // The scroll surface is capped, but layout still positions the tail
            // using all preceding rows, including those beyond the surface.
            Require(page.ContentHeight == Math.Min((rows + 1) * 22, 1_048_576) && page.Metrics.Paragraphs < 64,
                "fixed heights or exposure budget");
            var tail = page.GetBoundingClientRect("end");
            Require(tail.Top == rows * 22 && tail.Height == 22, "unclipped tail geometry");
            if (rows != 10_000) continue;
            foreach (int count in new[] { 1, 100, 1000 })
            {
                var before = page.Metrics;
                page.Evaluate($"for(let i=0;i<{count};i++) document.getElementById('r'+i).style.backgroundColor = '#aabbcc'");
                page.AdvanceFrame(count);
                Require(before.Layouts == page.Metrics.Layouts && before.Paragraphs == page.Metrics.Paragraphs, "color invalidated geometry");
                page.Evaluate($"for(let i=0;i<{count};i++) document.getElementById('r'+i).textContent='label {count}'");
                page.AdvanceFrame(count + 1);
                Require(page.Metrics.Layouts - before.Layouts == count && page.Metrics.Paragraphs - before.Paragraphs < 64,
                    "constrained text change affected unrelated containers");
                page.Evaluate($"for(let i=0;i<{count};i++){{let r=document.getElementById('r'+i);let t=r.firstChild;r.removeChild(t);r.appendChild(t);}}");
                page.AdvanceFrame(count + 2);
                Require(page.GetText("r0") == $"label {count}" && page.Metrics.Layouts - before.Layouts <= 2 * count, "structure coalescing");
                Console.WriteLine($"B3 count={count} color+text+reinsert layouts={page.Metrics.Layouts-before.Layouts} styles={page.Metrics.Styles-before.Styles}");
            }
            float last = page.GetBoundingClientRect("end").Y;
            page.SetAttribute("r500", "style", "height:51px");
            Require(page.GetBoundingClientRect("end").Y == last + 29, "height delta did not reach suffix");
            var beforeScroll = page.Metrics;
            for (int i = 0; i < 32; ++i) page.ScrollTo(i * 2000);
            page.ScrollTo(0);
            Require(beforeScroll.Layouts == page.Metrics.Layouts && page.GetBoundingClientRect("r0").Y == 0, "reverse scrolling");
            page.SetText("sheet", "div{height:12px;overflow:hidden} body{margin:0}");
            Require(page.GetBoundingClientRect("end").Y == rows * 12 + 39, "dynamic stylesheet");
        }

        using var layers = HtmlDocument.ParseTrusted("""
            <body style="margin:0"><div style="height:300px;overflow:hidden"><div id='moving' style="height:480px"></div></div>
            <div style="height:800px"></div><div id="top" style="position:fixed;top:4px;left:8px;width:80px;height:25px">hit</div>
            <script>document.getElementById('top').onclick=function(){this.textContent='fixed'}</script></body>
            """);
        layers.Layout(text, new Size(200, 100));
        layers.ScrollTo(500);
        layers.Click(new Point(30, 14));
        Require(layers.GetText("top") == "fixed" && layers.GetBoundingClientRect("top").Y == 4, "fixed layer ordering");
        layers.Evaluate("var n=0; var button=document.createElement('div'); button.onclick=()=>n++; for (let i=0;i<2000;i++) button.click(); if(n!==2000)throw Error('events dropped')");
        Console.WriteLine("B2/B7 PASS: scrolling, fixed hit test, 2000 synchronous events");
    }

    private static void CheckResources()
    {
        using var bitmap = new Bitmap(new PixelSize(20, 12));
        bitmap.Clear(Color.White);
        var png = PngCodec.Encode(bitmap);
        const string html = "<style>img{display:block}</style><img id=f width=20 height=16><img id=u><script>throw Error('must be inert')</script>";
        using var page = HtmlDocument.ParseUntrusted(html);
        page.Layout(new TestTextEngine(), new Size(128, 128));
        page.AdvanceFrame(0);
        var before = page.Metrics;
        var old = page.BeginImage("f");
        page.SetAttribute("f", "src", "other");
        var current = page.BeginImage("f");
        Require(!page.CompleteImage("f", old, png) && page.CompleteImage("f", current, png), "late image");
        page.AdvanceFrame(1);
        Require(page.Metrics.Layouts == before.Layouts, "explicit image size must not invalidate layout");
        var auto = page.BeginImage("u");
        Require(page.CompleteImage("u", auto, png) && page.GetBoundingClientRect("u").Height == 12, "intrinsic size");
        var late = page.BeginImage("u");
        page.Dispose();
        Require(!page.CompleteImage("u", late, png), "disposed completion");
        Console.WriteLine("B6 PASS: delayed, stale and disposed image completions, explicit/intrinsic size, inert script");
    }

    private static void CheckInput()
    {
        const string html = """
            <body style="margin:0"><div id="box" style="background:#ee0011;height:80px">a</div><script>
            var box = document.getElementById('box');
            box.addEventListener('click', () => Promise.resolve().then(() => requestAnimationFrame(() => {
              box.textContent = 'b'; box.style.backgroundColor = '#123456';
              requestAnimationFrame(() => box.textContent = 'c');
            })));
            </script></body>
            """;
        var platform = new HeadlessPlatform();
        using var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Size = new Size(320, 180) });
        using var backend = new SoftwareRenderBackend();
        using var doc = HtmlDocument.ParseTrusted(html);
        using var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher);
        window.Show();
        host.Mount(new Html5View { Document = doc });
        platform.RunFrame();
        window.SendPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1, new Point(100, 20),
            PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, TimeSpan.FromMilliseconds(20)));
        window.SendPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1, new Point(100, 20),
            PointerButtons.Left, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(25)));
        platform.RunFrame();
        Require(doc.GetText("box") == "b" && window.Framebuffer?.GetPixel(150, 40) == Color.Parse("#123456"), "click -> Promise -> rAF");
        platform.RunFrame();
        Require(doc.GetText("box") == "c", "nested rAF belongs to next frame");
        doc.Evaluate("for (let i=0; i<2000; i++) box.style.width = (100+i%20)+'px';");
        var before = doc.Metrics;
        platform.RunFrame();
        Require(doc.GetBoundingClientRect("box").Width == 119 && doc.Metrics.Layouts - before.Layouts == 1, "burst not coalesced");
        var idle = doc.Metrics;
        for (int i = 0; i < 3600; i++) platform.RunFrame();
        Require(doc.Metrics == idle, "idle frame churn");
        Console.WriteLine("B7 PASS: native click, Promise, two distinct animation frames, 2000 writes, idle");
    }

    private static void Require(bool pass, string condition)
    {
        if (!pass) throw new InvalidOperationException(condition);
    }
}
