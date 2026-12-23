using System.Diagnostics;
using System.Text;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static class G4FlowBench
{
    internal static void Run()
    {
        using var dc = new DrawingContext();
        DrawingContext.FrameBuffer storage = default;
        var engine = new TestTextEngine();
        foreach (int count in new[] { 4_000, 40_000 })
        {
            var input = new StringBuilder("""
                <!doctype html><style>body{margin:0}main{display:flow-root;width:400px}
                #float{float:right;width:30px;height:40px;background:red}
                #pin{position:sticky;top:0;width:40px;height:20px;background:lime}
                section{columns:4;column-gap:0}section div{height:20px;break-inside:avoid;background:blue}</style>
                <main><aside id=float></aside><header id=pin></header><section id=cols>
                """);
            input.Append("<div id=last></div>");
            for (int i = 1; i < count; i++) input.Append("<div></div>");
            input.Append("</section></main>");
            using var page = HtmlDocument.Parse(input.ToString());
            long start = Stopwatch.GetTimestamp(), bytes = GC.GetAllocatedBytesForCurrentThread();
            page.Layout(engine, new Size(400, 200));
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            if (page.GetBoundingClientRect("last").Bottom != 40 || page.GetBoundingClientRect("cols").Height != count * 5)
                throw new InvalidDataException("lost column items or invalid column distribution");
            Console.WriteLine($"flow items={count}+float+sticky layout ms={ms:F2} ownerBytes={bytes}");
            GridBench.Measure("scroll+record", page, i =>
            {
                page.ScrollTo(10_000 + i % 20 * 20);
                dc.ResetForFrame(ref storage);
                page.Paint(dc, new Rect(0, 0, 400, 200));
                if (dc.FinishReusing(ref storage).CommandCount == 0 || page.GetBoundingClientRect("pin").Top != 0)
                    throw new InvalidDataException("missing sticky header");
            });
            GridBench.Measure("rebalance+geometry", page, i =>
            {
                page.SetAttribute("last", "style", (i & 1) == 0 ? "height:40px" : "height:20px");
                float expected = count * 5 + ((i & 1) == 0 ? 20 : 0);
                if (page.GetBoundingClientRect("cols").Height != expected) throw new InvalidDataException("stale balanced height");
            });
        }
    }
}
