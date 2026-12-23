using System.Diagnostics;
using System.Text;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static class GridBench
{
    internal static string Input(int count, bool text = false)
    {
        var html = new StringBuilder("""
            <!doctype html><style>body{margin:0}main{display:grid;width:400px;grid-template-columns:repeat(4,100px);grid-auto-rows:20px}
            main div{background:blue;overflow:hidden}#band{grid-row:1/span 1000;grid-column:1;z-index:1;background:red}</style>
            <main id=grid><div id=band></div><div id=first>A</div>
            """);
        for (int i = 1; i < count; i++)
            html.Append(i == count - 1 ? "<div id=last>" : "<div>").Append(text ? "a</div>" : "</div>");
        return html.Append("</main><div id=end></div>").ToString();
    }

    internal static void Run()
    {
        using var dc = new DrawingContext();
        DrawingContext.FrameBuffer storage = default;
        var engine = new TestTextEngine();
        foreach (int count in new[] { 4_000, 40_000 })
        {
            string source = Input(count);
            using var page = HtmlDocument.Parse(source);
            long start = Stopwatch.GetTimestamp(), bytes = GC.GetAllocatedBytesForCurrentThread();
            page.Layout(engine, new Size(400, 200));
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            if (page.GetBoundingClientRect("last").Bottom != (count + 1000) * 5) throw new InvalidDataException("missing grid tracks");
            Console.WriteLine($"grid items={count}+span layout ms={ms:F2} ownerBytes={bytes} paragraphs={page.Metrics.Paragraphs}");
            Measure("text+geometry", page, i =>
            {
                page.SetText("first", i % 2 == 0 ? "B" : "A");
                if (page.GetBoundingClientRect("first").X != 100 || page.GetBoundingClientRect("band").Height != 20000)
                    throw new InvalidDataException("stale grid geometry");
            });
            Measure("scroll+record", page, i =>
            {
                page.ScrollTo(10_000 + (i % 20) * 20);
                dc.ResetForFrame(ref storage);
                page.Paint(dc, new Rect(0, 0, 400, 200));
                if (dc.FinishReusing(ref storage).CommandCount == 0) throw new InvalidDataException("empty grid");
            });
        }
    }

    internal static void Measure(string name, HtmlDocument page, Action<int> step)
    {
        const int count = 200;
        var times = new double[count];
        for (int i = 0; i < 30; i++) step(i);
        var before = page.Metrics;
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < count; i++)
        {
            long start = Stopwatch.GetTimestamp();
            step(i);
            times[i] = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
        }
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        var after = page.Metrics;
        Array.Sort(times);
        Console.WriteLine($"{name} n={count} ownerBytes={bytes/count} layouts={(after.Layouts-before.Layouts)/count} visits={(after.VisibleRows-before.VisibleRows)/count} p50={times[99]:F2} p95={times[189]:F2} p99={times[197]:F2} us (CPU only)");
    }
}
