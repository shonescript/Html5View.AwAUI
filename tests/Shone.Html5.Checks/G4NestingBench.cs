using System.Diagnostics;
using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static class G4NestingBench
{
    private const int Warmup = 30, Samples = 200;

    internal static void Run()
    {
        const int items = 400;
        string nestedRules = ".item{width:20px;height:10px;background:red;.child{width:5px;height:5px;background:blue}}";
        string flatRules = ".item{width:20px;height:10px;background:red}.item .child{width:5px;height:5px;background:blue}";
        string nodes = string.Concat(Enumerable.Repeat("<div class=item><i class=child></i></div>", items));
        Measure("nested", nestedRules, nodes);
        Measure("flat", flatRules, nodes);

        static void Measure(string name, string rules, string nodes)
        {
            var samples = new double[Samples];
            long allocation = 0, styles = 0, layouts = 0;
            for (int i = -Warmup; i < Samples; i++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                using var doc = HtmlDocument.Parse($"<style>body{{margin:0}}{rules}</style>{nodes}");
                doc.Layout(new TestTextEngine(), new Size(400, 200));
                double elapsed = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
                long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                if (i >= 0)
                {
                    samples[i] = elapsed;
                    allocation += bytes;
                    styles += doc.Metrics.Styles;
                    layouts += doc.Metrics.Layouts;
                }
            }
            Array.Sort(samples);
            double P(double q) => samples[(int)Math.Ceiling(q * Samples) - 1];
            Console.WriteLine($"{name} items=400 warmup={Warmup} samples={Samples} parse+layout-us(p50/p95/p99)={P(.50):F1}/{P(.95):F1}/{P(.99):F1} threadAllocBytes(avg)={allocation / Samples} changedStyles(avg)={styles / Samples} layouts(avg)={layouts / Samples}");
        }
    }
}
