using AwAUI;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static class TableLayoutChecks
{
    private static void Check(bool valid, string label)
    {
        if (!valid) throw new InvalidOperationException("G4 tables: " + label);
    }

    internal static void Run(HtmlDocument shared)
    {
        using var renderer = new SoftwareRenderBackend();
        using var target = renderer.CreateOffscreenTarget(new PixelSize(320, 160), 1);
        byte[] Snapshot(HtmlDocument page)
        {
            using var dc = new DrawingContext();
            page.Paint(dc, new Rect(0, 0, 320, 160));
            target.Render(dc.Finish(), new RenderOptions(Color.White));
            var bytes = new byte[320 * 160 * 4];
            target.ReadPixels(new PixelRect(0, 0, 320, 160), bytes, PixelFormat.Rgba8888);
            return bytes;
        }
        static Color Sample(byte[] pixels, int x, int y)
        {
            int p = (y * 320 + x) * 4;
            return Color.FromRgb(pixels[p], pixels[p + 1], pixels[p + 2]);
        }

        var initial = Snapshot(shared);
        G4Fixture.CheckPixels((x, y) => Sample(initial, x, y));
        shared.Evaluate("document.getElementById('g4a').addEventListener('click',()=>document.getElementById('out').textContent='span')");
        shared.Click(new Point(20, 72));
        Check(shared.GetText("out") == "span", "second-row click hit background");
        shared.AdvanceFrame(0);
        var before = shared.Metrics;
        shared.SetAttribute("g4a", "style", "background:lime");
        shared.AdvanceFrame(1);
        Check(shared.Metrics.Layouts == before.Layouts && shared.Metrics.Paragraphs == before.Paragraphs &&
              Sample(Snapshot(shared), 20, 72) == Color.Parse("#00ff00"), "cell color caused layout or stale paint");
        for (int i = 0; i < 12; i++)
        {
            shared.SetAttribute("g4a", "rowspan", i % 2 == 0 ? "1" : "0");
            shared.SetAttribute("g4col", "style", $"width:{60 + i * 2}px");
            shared.SetAttribute("g4cap", "style", i % 3 == 0 ? "caption-side:bottom" : null);
            shared.SetAttribute("g4", "style", i % 4 == 0 ? "border-collapse:collapse" : "border-spacing:6px 4px");
            shared.SetInnerHtml("g4r2", "<td id=g4c><td id=g4d><div style='height:" + (20 + i) + "px'></div>");
            shared.AdvanceFrame(i + 2);
            var box = shared.GetBoundingClientRect("g4d");
            var end = shared.GetBoundingClientRect("g4end");
            byte[] incremental = Snapshot(shared);
            shared.RecalculateForComparison();
            Check(box == shared.GetBoundingClientRect("g4d") && end == shared.GetBoundingClientRect("g4end") &&
                incremental.AsSpan().SequenceEqual(Snapshot(shared)), $"incremental/full mismatch {i}");
        }

        const string header = "<style>body{margin:0}table{width:320px;table-layout:fixed;border-spacing:0}td{padding:0}tr{height:20px;background:blue}</style>";
        using var longPage = HtmlDocument.ParseTrusted(header + "<table><tr><td id=tall rowspan=0 style='background:red'><td>" +
            string.Concat(Enumerable.Repeat("<tr><td>", 9999)) + "</table><div id=log></div>");
        longPage.Layout(new TestTextEngine(), new Size(320, 160));
        longPage.Evaluate("document.getElementById('tall').addEventListener('click',()=>document.getElementById('log').textContent='ok')");
        before = longPage.Metrics;
        foreach (int y in new[] { 0, 100005, 199840, 40 })
        {
            longPage.ScrollTo(y);
            var pixels = Snapshot(longPage);
            Check(Sample(pixels, 40, 72) == Color.Parse("#ff0000") && Sample(pixels, 240, 72) == Color.Parse("#0000ff"), "span culling or row paint order");
            longPage.SetText("log", "");
            longPage.Click(new Point(40, 72));
            Check(longPage.GetText("log") == "ok", "scroll hit-test");
        }
        Check(longPage.Metrics.VisibleRows - before.VisibleRows < 200, "scroll scanned an entire row group");
        using var hints = HtmlDocument.Parse("""
            <style>body{margin:0}table{table-layout:fixed}td{padding:0}</style>
            <table cellspacing=0 width=320><tr id=row height=40 bgcolor=RED valign=bottom>
            <td id=low><div id=child style="height:10px"></div><td id=high bgcolor=lime style="background:blue"></table>
            """);
        hints.Layout(new TestTextEngine(), new Size(320, 160));
        var hinted = Snapshot(hints);
        Check(hints.GetBoundingClientRect("child").Top == 30 && Sample(hinted, 8, 12) == Color.Parse("#ff0000") &&
            Sample(hinted, 220, 12) == Color.Parse("#0000ff"), "HTML alignment/background hints vs CSS");
        hints.SetAttribute("row", "valign", "top");
        Check(hints.GetBoundingClientRect("child").Top == 0, "alignment propagation");
        CheckSizing();
        CheckLimits();
        Console.WriteLine("G4 geometry, pixel/hit, 12 incremental/full passes, 10000-row culling and limits PASS");
    }

    private static void CheckSizing()
    {
        var text = new TestTextEngine();
        using var doc = HtmlDocument.Parse("""
            <style>body{margin:0} table{width:100%;table-layout:fixed;border-spacing:0}tr{height:30px}td{padding:0}</style>
            <table><tr><td id=left style="width:25%">a<td id=right style="vertical-align:bottom"><div id=block style="height:7px"></div>
            <tr><td style="width:222px"><td id=second></table><div id=end></div>
            """);
        doc.Layout(text, new Size(320, 160));
        Check(doc.GetBoundingClientRect("second").Width == 240 && doc.GetBoundingClientRect("block").Top == 23, "first-row widths or vertical alignment");
        doc.Layout(text, new Size(400, 160));
        Check(doc.GetBoundingClientRect("second").Width == 300, "percentage resize");
        var before = doc.Metrics;
        doc.SetText("left", "b");
        Check(doc.GetBoundingClientRect("left").Width == 100 && doc.Metrics.Layouts - before.Layouts == 1, "fixed-grid text fast path");
        before = doc.Metrics;
        _ = doc.GetBoundingClientRect("end");
        Check(before == doc.Metrics, "second read triggered a layout");
        doc.SetText("left", string.Concat(Enumerable.Repeat("long words ", 20)));
        Check(doc.GetBoundingClientRect("end").Top > 60, "wrapped content failed to grow row");
        doc.SetText("left", "a");
        Check(doc.GetBoundingClientRect("end").Top == 60, "wrapped content failed to shrink row");

        using var baseline = HtmlDocument.Parse("""
            <style>body{margin:0}td{vertical-align:baseline;padding:0}</style>
            <table cellspacing=0><tr><td><div id=short style="height:10px"></div><td><div id=tall style="height:28px"></div></table>
            """);
        baseline.Layout(text, new Size(400, 160));
        Check(baseline.GetBoundingClientRect("short").Bottom == 28 && baseline.GetBoundingClientRect("tall").Top == 0,
            "bottom edge synthesizes baseline for cells without line boxes");
        using var auto = HtmlDocument.Parse("<style>body{margin:0}</style><table id=t><tr><td id=a>A<td id=b>B</table>");
        auto.Layout(text, new Size(400, 160));
        float width = auto.GetBoundingClientRect("t").Width;
        Check(auto.GetBoundingClientRect("a").Left == 2 && auto.Metrics.Paragraphs == 2, "UA defaults or duplicate shaping");
        auto.SetText("a", "AAAAAAAAA");
        var wider = auto.GetBoundingClientRect("t");
        Check(wider.Width > width && auto.Metrics.Paragraphs == 3, "auto cell text dependency");
        auto.SetAttribute("t", "cellpadding", "4");
        Check(auto.GetBoundingClientRect("t").Width == wider.Width + 12, "cellpadding hint");
        auto.SetAttribute("t", "cellspacing", "5");
        Check(auto.GetBoundingClientRect("a").Left == 5, "cellspacing hint");
        auto.SetAttribute("t", "style", "border-spacing:3px;border-spacing:-1px");
        Check(auto.GetBoundingClientRect("a").Left == 3, "invalid spacing won the cascade");
        auto.SetInnerHtml("a", "<table style='width:110px;table-layout:fixed'><tr><td id=nested></table>");
        Check(auto.GetBoundingClientRect("nested").Width == 106, "nested grid sizing");
        auto.SetAttribute("nested", "style", "height:47px");
        var nested = auto.GetBoundingClientRect("t");
        auto.RecalculateForComparison();
        Check(nested.Height >= 47 && auto.GetBoundingClientRect("t") == nested, "nested grid propagation");
    }

    private static void CheckLimits()
    {
        using var doc = HtmlDocument.Parse("<table><tr>" + string.Concat(Enumerable.Repeat("<td colspan=1000>", 17)) + "</table>");
        try { doc.Layout(new TestTextEngine(), new Size(400, 160)); throw new InvalidOperationException("missing column limit"); }
        catch (InvalidOperationException e) when (e.Message.Contains("column budget", StringComparison.Ordinal)) { }
        Check(!doc.Initialized && !doc.NeedsFrame, "failed session still active");
        using var trusted = HtmlDocument.ParseTrusted("<table id=t><td></table><script>const saved=document.getElementById('t').rows</script>");
        trusted.Layout(new TestTextEngine(), new Size(400, 160));
        trusted.Dispose();
        Check(!trusted.Initialized && !trusted.NeedsFrame, "disposed session still active");
        try { trusted.Evaluate("saved.length"); throw new InvalidOperationException("disposed realm accessed"); }
        catch (ObjectDisposedException) { }
    }
}
