using AwAUI;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static class G3SemanticsChecks
{
    internal static void Run()
    {
        using var page = HtmlDocument.ParseTrusted(G3SemanticsFixture.Html);
        page.Layout(new TestTextEngine(), new Size(160, 100));
        page.AdvanceFrame(0);
        Require(page.GetText("out") == "PASS", "shared dynamic semantics fixture: " + page.GetText("out"));
        using var backend = new SoftwareRenderBackend();
        using var target = backend.CreateOffscreenTarget(new PixelSize(160, 100), 1);
        using var dc = new DrawingContext();
        page.Paint(dc, new Rect(0, 0, 160, 100));
        target.Render(dc.Finish(), new RenderOptions(Color.White));
        var pixels = new byte[160 * 100 * 4];
        target.ReadPixels(new PixelRect(0, 0, 160, 100), pixels, PixelFormat.Rgba8888);
        int swatch = (24 * 160 + 48) * 4;
        Require(pixels[swatch] == 43 && pixels[swatch + 1] == 138 && pixels[swatch + 2] == 90 && pixels[swatch + 3] == 255,
            "#swatch must be #2b8a5a at (48,24)");
        Console.WriteLine("G3 semantics PASS: parser recovery, entities, contextual fragments and common reflected attributes");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("G3 semantics: " + message);
    }
}
