using System.Runtime.CompilerServices;
using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

// Destruction diagnostic, not an end-to-end private-memory measurement. A real
// loader may retain an obsolete token after cancellation; keep those tokens alive.
internal static class G3LifetimeChecks
{
    internal static void Run()
    {
        const int rounds = 100;
        var pages = new WeakReference[rounds];
        var requests = new List<HtmlImageRequest>(rounds);
        // Run document creation and disposal on a short-lived worker so conservative
        // stack roots from the final iterations cannot look like retained documents.
        var worker = new Thread(() =>
        {
            var text = new TestTextEngine();
            for (int i = 0; i < rounds; i++) pages[i] = Exercise(text, requests);
        });
        worker.Start();
        worker.Join();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        int alive = pages.Count(p => p.IsAlive);
        int cancelled = requests.Count(r => r.Cancellation.IsCancellationRequested);
        GC.KeepAlive(requests);
        if (alive != 0 || cancelled != rounds)
            throw new InvalidDataException($"G3 lifetime: retained={alive}, cancelled={cancelled}/{rounds}");
        Console.WriteLine($"G3 lifetime PASS: cycles={rounds}, retained documents={alive}, cancelled requests={cancelled}; headless, not process memory or presentation");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Exercise(TestTextEngine text, List<HtmlImageRequest> requests)
    {
        using var page = HtmlDocument.ParseTrusted(G3DemoPage.Content);
        var weak = new WeakReference(page);
        int n = requests.Count;
        page.SetImageLoader(requests.Add);
        page.Layout(text, new Size(980, 720));
        page.AdvanceFrame(0);
        page.AdvanceFrame(16);
        page.Evaluate("el('change').click();el('stamp').src='asset:pending'; setInterval(()=>el('count').textContent='stale',5000)");
        page.AdvanceFrame(32);
        if (requests.Count != n+1 || page.GetText("count") != "01") throw new InvalidDataException("Incomplete lifetime fixture");
        page.Evaluate("requestAnimationFrame(()=>el('period').textContent='late')");
        page.Dispose();
        if (page.NeedsFrame || page.CompleteImage(requests[n], null) || page.ImageVersions != 0)
            throw new InvalidDataException("Resource or work survived disposal");
        return weak;
    }
}
