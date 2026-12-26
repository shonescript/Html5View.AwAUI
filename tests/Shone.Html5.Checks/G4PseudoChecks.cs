using AwAUI;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static class G4PseudoChecks
{
    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException("G4 pseudo-elements: " + label);
    }

    internal static void Run()
    {
        var parserDom = DomTree.Parse("<style>#multi::before{content:'one', 'two'} #unknown::marker{content:'bad'}</style><i id=multi></i><i id=unknown></i>");
        var parserCascade = new CssCascade(parserDom);
        Check(parserCascade.PseudoContent(parserDom.ById("multi"), true) == null &&
            parserCascade.PseudoContent(parserDom.ById("unknown"), true) == null,
            "multiple content items and unknown pseudo-elements are rejected");

        using var page = HtmlDocument.ParseTrusted(G4PseudoFixture.Html);
        page.Layout(new TestTextEngine(), new Size(320, 120));
        page.AdvanceFrame(0);

        var host = page.GetBoundingClientRect("host");
        var next = page.GetBoundingClientRect("next");
        Check(next.Left >= host.Right && host.Width > 0, "before and after content participate in inline layout");
        Check(page.GetText("host") == "text", "generated text stays outside DOM textContent");
        page.Evaluate("document.getElementById('host').onclick=e=>document.getElementById('out').textContent=e.target.id");
        page.Click(new Point(host.Left + 1, host.Top + 10));
        Check(page.GetText("out") == "host", "hit over generated text targets the originating element");
        var oldFollower = page.GetBoundingClientRect("after-toggle");
        page.SetAttribute("toggle", "class", "active");
        var newFollower = page.GetBoundingClientRect("after-toggle");
        Check(newFollower.Left > oldFollower.Left, "class mutation relayouts generated inline content");
        Check(page.GetText("toggle") == "t", "generated content stays outside textContent");
        var expanded = page.GetBoundingClientRect("bad");
        Check(expanded.Width > 40 && page.GetText("bad") == "b", "attr(title) participates in inline layout only");
        page.SetAttribute("bad", "title", "");
        var collapsed = page.GetBoundingClientRect("bad");
        Check(collapsed.Width is > 0 and < 20 && page.GetBoundingClientRect("after-bad").Left >= collapsed.Right,
            "clearing the source attribute removes generated text");
        page.SetAttribute("bad", "title", "not expanded");
        Check(page.GetBoundingClientRect("bad").Equals(expanded), "restoring the attribute restores geometry");
        Check(page.GetBoundingClientRect("suppressed").Width > 40 &&
            page.GetBoundingClientRect("after-suppressed").Left >= page.GetBoundingClientRect("suppressed").Right,
            "important content survives a later normal declaration");

        using var backend = new SoftwareRenderBackend();
        using var target = backend.CreateOffscreenTarget(new PixelSize(320, 120), 1);
        byte[] Snapshot()
        {
            using var dc = new DrawingContext();
            page.Paint(dc, new Rect(0, 0, 320, 120));
            target.Render(dc.Finish(), new RenderOptions(Color.White));
            var bytes = new byte[320 * 120 * 4];
            target.ReadPixels(new PixelRect(0, 0, 320, 120), bytes, PixelFormat.Rgba8888);
            return bytes;
        }
        var incrementalPixels = Snapshot();
        var geometry = new[] { page.GetBoundingClientRect("host"), page.GetBoundingClientRect("next"),
            page.GetBoundingClientRect("toggle"), page.GetBoundingClientRect("after-toggle") };
        page.RecalculateForComparison();
        Check(geometry.SequenceEqual(new[] { page.GetBoundingClientRect("host"), page.GetBoundingClientRect("next"),
            page.GetBoundingClientRect("toggle"), page.GetBoundingClientRect("after-toggle") }), "incremental/full geometry equality");
        Check(incrementalPixels.AsSpan().SequenceEqual(Snapshot()), "incremental/full pixel equality");

        var limitedHtml = "<style id=sheet>*::before{content:'" + new string('x', 4096) + "'}</style>" +
            string.Concat(Enumerable.Range(0, 257).Select(i => $"<span id=s{i}>x</span>"));
        using var limited = HtmlDocument.ParseTrusted(limitedHtml);
        bool limit = false;
        try { limited.Layout(new TestTextEngine(), new Size(320, 120)); }
        catch (InvalidOperationException e) when (e.Message.Contains("Generated pseudo-text layout budget", StringComparison.Ordinal)) { limit = true; }
        Check(limit, "aggregate generated text work is bounded without truncation");
        bool disposed = false;
        try { _ = limited.GetBoundingClientRect("s0"); }
        catch (ObjectDisposedException) { disposed = true; }
        Check(disposed, "layout-budget failure disposes the affected document");
        using var recovery = HtmlDocument.ParseTrusted("<style>*::before{content:none}</style><span id=s0>x</span>");
        recovery.Layout(new TestTextEngine(), new Size(320, 120));
        Check(recovery.GetBoundingClientRect("s0").Width > 0, "new document remains usable after budget failure");

        page.SetText("sheet", "body{margin:0;font:16px/20px monospace} #host::before{content:none} #host::after{content:'!'}");
        Check(page.GetText("host") == "text" && page.GetBoundingClientRect("host").Width < host.Width,
            "stylesheet replacement removes stale pseudo content");
        Console.WriteLine("G4 pseudo-elements PASS: bounded inline generated text, content cascade, dynamic relayout, DOM isolation and full-recalc comparison");
    }
}
