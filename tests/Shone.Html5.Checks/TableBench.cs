using System.Diagnostics;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static class TableBench
{
    internal static void Run()
    {
        const string start = "<style>body{margin:0}table{width:400px;table-layout:fixed;border-spacing:0}tr{height:24px}td{padding:0;background:blue}</style><table id=t>";
        var text = new TestTextEngine();
        using var dc = new DrawingContext();
        foreach (int rows in new[] { 1_000, 10_000 })
        {
            string rest = string.Concat(Enumerable.Repeat("<tr><td>", rows - 1));
            using var doc = HtmlDocument.Parse(start + "<tr><td id=a>X" + rest + "</table>");
            doc.Layout(text, new Size(400, 240));
            Measure($"text+sync rows={rows}", doc, i =>
            {
                doc.SetText("a", (i & 1) == 0 ? "X" : "Y");
                if (doc.GetBoundingClientRect("a").Height != 24) throw new InvalidOperationException("unexpected height");
            });
            using var span = HtmlDocument.Parse(start + "<tr><td rowspan=0 id=a><td>" + rest + "</table>");
            span.Layout(text, new Size(400, 240));
            if (span.GetBoundingClientRect("a").Height != 24 * rows) throw new InvalidOperationException("truncated spanning cell");
            Measure($"scroll+record rowspan=0 rows={rows}", span, i =>
            {
                span.ScrollTo((rows / 2 + (i & 15)) * 24);
                dc.Reset();
                span.Paint(dc, new Rect(0, 0, 400, 240));
                if (dc.Finish().CommandCount == 0) throw new InvalidOperationException("empty display list");
            });
        }
    }

    private static void Measure(string name, HtmlDocument page, Action<int> action)
    {
        const int count = 200;
        var times = new double[count];
        for (int i = 0; i < 30; i++) action(i);
        var before = page.Metrics;
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < count; i++)
        {
            long start = Stopwatch.GetTimestamp();
            action(i);
            times[i] = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
        }
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        var after = page.Metrics;
        Array.Sort(times);
        Console.WriteLine($"{name} n={count} ownerBytes={bytes/count} layouts={(after.Layouts-before.Layouts)/count} visits={(after.VisibleRows-before.VisibleRows)/count} p50={times[99]:F2} p95={times[189]:F2} p99={times[197]:F2} us (CPU only)");
    }
}
