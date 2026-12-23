using System.Diagnostics;
using System.Text;

namespace Shone.Html5;

internal static class ParseBench
{
    internal static void Run()
    {
        foreach (string scenario in new[] { "plain", "attributes", "entities" })
        {
            bool attributes = scenario == "attributes";
            bool entities = scenario == "entities";
            var page = new StringBuilder("<!doctype html><html><head></head><body>");
            for (int i = 0; i < 10000; ++i)
            {
                page.Append("<article id=r").Append(i);
                if (attributes) page.Append(" class=card lang=en data-note='A &amp; B' title=label");
                page.Append(entities ? ">A &amp; B &#x1F642; &copy;</article>" : ">text</article>");
            }
            string html = page.Append("</body></html>").ToString();
            var samples = new double[100];
            long bytes = 0;
            for (int i = -15; i < samples.Length; ++i)
            {
                long startBytes = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                using var document = HtmlDocument.Parse(html);
                double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                long delta = GC.GetAllocatedBytesForCurrentThread() - startBytes;
                if (document.GetText("r9999") != (entities ? "A & B 🙂 ©" : "text")) throw new InvalidOperationException("Incomplete benchmark input");
                if (i < 0) continue;
                samples[i] = ms;
                bytes += delta;
            }
            Array.Sort(samples);
            Console.WriteLine($"parse rows=10000 attrs={(attributes ? 5 : 1)} scenario={scenario} n=100 ownerBytes={bytes / samples.Length} p50={samples[49]:F3} p95={samples[94]:F3} p99={samples[98]:F3} ms");
        }
    }
}
