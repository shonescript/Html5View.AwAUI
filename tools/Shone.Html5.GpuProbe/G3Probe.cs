using AwAUI;
using AwAUI.Graphics;
using AwAUI.Render.Gpu;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static class G3Probe
{
    internal static void Run(GpuRenderTarget target, G3ProbeCase scenario)
    {
        scenario.ReportInput();
        using var document = HtmlDocument.ParseTrusted(scenario.Html);
        document.Layout(new TestTextEngine(), new Size(1280, 900));
        foreach (double timestamp in new[] { 0d, 4d, 5d, 8d, 12d, 16d, 32d, 40d, 48d }) document.AdvanceFrame(timestamp);
        scenario.CheckResult(document.GetText("out"));
        if (document.NeedsFrame) throw new InvalidDataException("G3 left a frame callback queued.");
        var rect = document.GetBoundingClientRect("swatch");
        if (rect != new Rect(0, 0, 96, 48)) throw new InvalidDataException($"G3 swatch geometry mismatch: {rect}");
        using var dc = new DrawingContext();
        document.Paint(dc, new Rect(0, 0, 1280, 900));
        target.Render(dc.Finish(), new RenderOptions(Color.White));
        var pixels = new byte[1280 * 900 * 4];
        target.ReadPixels(new PixelRect(0, 0, 1280, 900), pixels, PixelFormat.Rgba8888);
        int offset = (8 * 1280 + 8) * 4;
        var actual = Color.FromRgba(pixels[offset], pixels[offset + 1], pixels[offset + 2], pixels[offset + 3]);
        var expected = Color.Parse("#2b8a5a");
        Console.WriteLine($"G3 {scenario.Name} viewport=1280x900 DPR=1 swatch=96x48 pixel=(8,8) actual={actual} expected={expected}");
        if (actual != expected) throw new InvalidDataException("G3 D3D11 swatch pixel mismatch.");
        var stats = target.LastFrameStats;
        if (stats is not { DrawCalls: > 0, RenderPasses: > 0 }) throw new InvalidDataException("G3 missing D3D11 draw statistics.");
        Console.WriteLine($"G3 draws={stats.DrawCalls} instances={stats.Instances} renderPasses={stats.RenderPasses}; backendBreak=unknown uploads={stats.UploadBytes} screen=unverified");
    }
}
