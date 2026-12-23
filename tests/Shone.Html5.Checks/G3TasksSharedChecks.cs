using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static class G3TasksSharedChecks
{
    internal static void Run()
    {
        Console.WriteLine($"G3 tasks shared input bytes={G3TasksFixture.Utf8.Length} sha256={G3TasksFixture.Sha256}");
        var document = HtmlDocument.ParseTrusted(G3TasksFixture.Html);
        try
        {
            document.Layout(new TestTextEngine(), new Size(320, 180));
            // Fixed logical checkpoints keep Jaunt deterministic while remaining within the
            // page-task budget. The final extra tick proves no callback remains armed.
            foreach (double timestamp in new[] { 0d, 4d, 5d, 8d, 12d, 16d, 32d, 40d, 48d })
                document.AdvanceFrame(timestamp);
            G3TasksFixture.CheckResult(document.GetText("out"));
            if (document.NeedsFrame) throw new InvalidDataException("G3 tasks left a frame callback queued.");
            G3TasksFixture.CheckNegative();
            Console.WriteLine("G3 tasks headless Jaunt PASS: key order, timer cancellation, microtasks, rAF and teardown.");
        }
        finally
        {
            document.Dispose();
        }
        if (document.NeedsFrame) throw new InvalidDataException("G3 tasks teardown retained work.");
    }
}
