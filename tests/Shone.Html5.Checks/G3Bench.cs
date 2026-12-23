using System.Diagnostics;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;

namespace Shone.Html5;

internal static class G3Bench
{
    private const int Warmup = 50;
    private const int Samples = 500;
    private const int Repeats = 3;

    internal static void Run()
    {
        Console.WriteLine($"G3 host Click -> Promise -> synchronous geometry -> rAF -> AdvanceFrame; warmup={Warmup}, samples={Samples}, repeats={Repeats}.");
        Console.WriteLine("Headless software framebuffer only; elapsed times on the owner thread, not screen presentation.");
        for (int repeat = 1; repeat <= Repeats; repeat++) RunRepeat(repeat);
    }

    internal static void Responsive()
    {
        const int count = 4000, warmup = 30, samples = 200;
        string rows = string.Concat(Enumerable.Repeat("<div class=item></div>", count - 1)) + "<div id=last class=item></div>";
        foreach (bool variables in new[] { false, true })
        {
            string css = variables
                ? ".group{--width:21px}.group.wide{--width:35px}.item{width:var(--width)}"
                : ".group .item{width:21px}.group.wide .item{width:35px}";
            using var page = HtmlDocument.Parse($"<style>{css}.item{{height:1px}}</style><div class=group id=group>{rows}</div>");
            page.Layout(new TestTextEngine(), new Size(400, 200));
            double[] times = new double[samples];
            long bytes = 0, styles = 0, layouts = 0;
            for (int i = -warmup; i < samples; i++)
            {
                bool wide = (i & 1) == 0;
                var before = page.Metrics;
                long allocated = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
                page.SetAttribute("group", "class", wide ? "group wide" : "group");
                float width = page.GetBoundingClientRect("last").Width;
                page.AdvanceFrame(i + warmup);
                double us = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
                Require(width == (wide ? 35 : 21) && page.GetBoundingClientRect("last").Width == width, "responsive write/read");
                if (i < 0) continue;
                times[i] = us;
                bytes += GC.GetAllocatedBytesForCurrentThread() - allocated;
                styles += page.Metrics.Styles - before.Styles;
                layouts += page.Metrics.Layouts - before.Layouts;
            }
            Array.Sort(times);
            Console.WriteLine($"responsive rows={count} variables={variables} samples={samples} bytes={bytes/samples} styles={styles/samples} layouts={layouts/samples} p50/p95/p99={times[99]:F1}/{times[189]:F1}/{times[197]:F1} us; CPU only");
        }
    }

    private static void RunRepeat(int repeat)
    {
        var platform = new HeadlessPlatform();
        using var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Size = new Size(320, 180) });
        using var backend = new SoftwareRenderBackend();
        using var document = HtmlDocument.ParseTrusted(CreatePage());
        using var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher);
        window.Show();
        host.Mount(new Html5View { Document = document });
        platform.RunFrame();

        for (int i = 0; i < Warmup; i++)
        {
            Tick(i, platform, window);
            Verify(i + 1, document);
        }
        var samples = new double[Samples];
        long allocated = 0, styles = 0, layouts = 0, geometry = 0;
        for (int i = 0; i < Samples; i++)
        {
            long beforeAlloc = GC.GetAllocatedBytesForCurrentThread();
            var beforeMetrics = document.Metrics;
            long start = Stopwatch.GetTimestamp();
            Tick(Warmup + i, platform, window);
            samples[i] = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
            allocated += GC.GetAllocatedBytesForCurrentThread() - beforeAlloc;
            var after = document.Metrics;
            styles += after.Styles - beforeMetrics.Styles;
            layouts += after.Layouts - beforeMetrics.Layouts;
            geometry += after.GeometryFlushes - beforeMetrics.GeometryFlushes;
            Verify(Warmup + i + 1, document);
        }
        Array.Sort(samples);
        Console.WriteLine($"repeat={repeat} n={Samples} ownerAlloc/frame={allocated / (double)Samples:F1} B styles/frame={styles / (double)Samples:F2} layouts/frame={layouts / (double)Samples:F2} geometryFlushes/frame={geometry / (double)Samples:F2} p50={Percentile(samples, .50):F2}us p95={Percentile(samples, .95):F2}us p99={Percentile(samples, .99):F2}us");
        Require(document.GetText("count") == (Warmup + Samples).ToString(System.Globalization.CultureInfo.InvariantCulture), "final event count / no lost click");
        Console.WriteLine($"repeat={repeat} verifiedEvents={Warmup + Samples} finalWidth={document.GetBoundingClientRect("box").Width:F0}px");
    }

    private static void Tick(int sequence, HeadlessPlatform platform, HeadlessWindow window)
    {
        var when = TimeSpan.FromTicks((sequence + 1) * TimeSpan.TicksPerMillisecond * 20);
        window.SendPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1, new Point(10, 20),
            PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, when));
        window.SendPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1, new Point(10, 20),
            PointerButtons.Left, PointerButtons.None, KeyModifiers.None, when + TimeSpan.FromMilliseconds(5)));
        platform.RunFrame();
    }

    private static void Verify(int expected, HtmlDocument document)
    {
        Require(document.GetText("count") == expected.ToString(System.Globalization.CultureInfo.InvariantCulture), $"event {expected} not committed by frame");
        float width = document.GetBoundingClientRect("box").Width;
        Require(width == 100 + expected % 80, $"event {expected} synchronous geometry / rAF width: {width}");
    }

    private static string CreatePage()
    {
        // Keep a fixed G2-sized document: one interactive target plus 10,000 inert fixed-height rows.
        var html = new System.Text.StringBuilder(260_000);
        html.Append("<style>body{margin:0}#box{height:40px;background:#123456} .row{height:12px}</style><body><div id=box><span id=count>0</span></div>");
        for (int i = 0; i < 10_000; i++) html.Append("<div class=row>").Append(i).Append("</div>");
        html.Append("<script>var box=document.getElementById('box'),count=document.getElementById('count'),n=0;box.addEventListener('click',()=>{n++;Promise.resolve().then(()=>{box.style.width=(100+n%80)+'px';let measured=box.offsetWidth;if(measured!==100+n%80)throw Error('sync geometry');requestAnimationFrame(()=>{count.textContent=''+n;});});});</script></body>");
        return html.ToString();
    }

    private static double Percentile(double[] sorted, double p) => sorted[(int)Math.Ceiling(p * sorted.Length) - 1];

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("G3 bench: " + message);
    }
}
