using AwAUI;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static class G4NestingChecks
{
    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException("G4 nesting: " + label);
    }

    internal static void Run()
    {
        using var page = HtmlDocument.ParseTrusted(G4NestingFixture.Html);
        page.Layout(new TestTextEngine(), new Size(320, 160));
        using var backend = new SoftwareRenderBackend();
        using var target = backend.CreateOffscreenTarget(new PixelSize(320, 160), 1);
        byte[] Snapshot()
        {
            using var dc = new DrawingContext();
            page.Paint(dc, new Rect(0, 0, 320, 160));
            target.Render(dc.Finish(), new RenderOptions(Color.White));
            var bytes = new byte[320 * 160 * 4];
            target.ReadPixels(new PixelRect(0, 0, 320, 160), bytes, PixelFormat.Rgba8888);
            return bytes;
        }
        static Color Pixel(byte[] p, int x, int y)
        {
            int i = (y * 320 + x) * 4;
            return Color.FromRgb(p[i], p[i + 1], p[i + 2]);
        }
        void VerifyPixels()
        {
            var pixels = Snapshot();
            G4NestingFixture.CheckPixels((x, y) => Pixel(pixels, x, y));
            var geometry = new[] { page.GetBoundingClientRect("card"), page.GetBoundingClientRect("label"), page.GetBoundingClientRect("direct") };
            page.RecalculateForComparison();
            Check(geometry.SequenceEqual(new[] { page.GetBoundingClientRect("card"), page.GetBoundingClientRect("label"), page.GetBoundingClientRect("direct") }), "full geometry equality");
            Check(pixels.AsSpan().SequenceEqual(Snapshot()), "full pixel equality");
        }

        VerifyPixels();
        page.Evaluate("document.getElementById('label').onclick=()=>document.getElementById('out').textContent='label';");
        var labelBox = page.GetBoundingClientRect("label");
        page.Click(new Point(labelBox.Left + 2, labelBox.Top + 2));
        Check(page.GetText("out") == "label", "nested child hit target");
        Check(page.GetBoundingClientRect("label").Width == 50 && page.GetBoundingClientRect("direct").Width == 40 &&
            page.GetBoundingClientRect("outsider").Width == 7, $"implicit descendant, selector list, explicit child and nonmatch geometry: {page.GetBoundingClientRect("label")} {page.GetBoundingClientRect("direct")} {page.GetBoundingClientRect("outsider")}");

        // Live class changes must re-evaluate nested selectors without stale match caches.
        page.SetAttribute("label", "class", "not-label");
        var removed = Snapshot();
        Check(Pixel(removed, 15, 15) == Color.Parse("#008000"), "parent important declaration remains");
        page.SetAttribute("label", "class", "label");
        VerifyPixels();

        // Reparenting by replacing the parent's children detaches old matches and attaches new ones.
        page.SetInnerHtml("card", "<i class=label id=label></i><b class=direct id=direct></b>");
        VerifyPixels();

        // A connected style element replacement rebuilds the cascade and its indexes.
        page.SetText("sheet", "body{margin:0}.card{position:absolute;left:10px;top:10px;width:100px;height:60px;background:blue;.label{display:block;width:50px;height:20px;background:red}} .outsider{width:20px;height:20px;background:yellow}");
        Check(page.GetBoundingClientRect("label").Width == 50, "replacement style nested geometry");
        var replacement = Snapshot();
        Check(Pixel(replacement, 15, 15) == Color.Parse("#ff0000") && Pixel(replacement, 15, 45) == Color.Parse("#0000ff"), "replacement stylesheet pixels");
        page.RecalculateForComparison();
        Check(replacement.AsSpan().SequenceEqual(Snapshot()), "replacement full pixel equality");

        using var recovery = HtmlDocument.Parse("<style>.parent{.child{background:red}.bad:unsupported{color:blue}} .safe{width:30px;height:12px;background:green}</style><div class=safe id=safe></div>");
        recovery.Layout(new TestTextEngine(), new Size(320, 160));
        Check(recovery.GetBoundingClientRect("safe").Width == 30, "unsupported nested selector and recovery to following rule");
        using var braces = HtmlDocument.Parse("<style>.parent{.child{content:'}';width:22px}} .safe{height:9px}</style><div class=parent><div class=child id=child></div></div><div class=safe id=safe></div>");
        braces.Layout(new TestTextEngine(), new Size(320, 160));
        Check(braces.GetBoundingClientRect("child").Width == 22 && braces.GetBoundingClientRect("safe").Height == 9,
            "braces in strings do not break nested/top-level recovery");
        Console.WriteLine("G4 nesting PASS: nested/list/&/child cascade, dynamic class/reparent/sheet replacement, invalid recovery and incremental/full geometry/pixels");
    }
}
