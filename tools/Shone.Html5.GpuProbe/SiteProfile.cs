using System.Diagnostics;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Render.Gpu;
using AwAUI.Rhi.D3D11;
using Shone.Html5.Tools;
using Shone.Html5.SiteCompare;

namespace Shone.Html5;

/// <summary>Loads one live page with the SiteCompare host, then profiles CPU frames and replays each
/// composed frame on a hardware D3D11 offscreen target. No presentation and no WebView comparison.</summary>
internal static class SiteProfile
{
    internal static int Run(string url, int width = 1280, int height = 900)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            Console.Error.WriteLine("--site-profile requires an absolute HTTP(S) URL.");
            return 2;
        }
        using var renderer = D3D11Renderer.Create(preferGpu: true);
        if (renderer is not D3D11RenderBackend d3d || Program.ClassifyAdapter(d3d.Device.Name) != "hardware")
        {
            Console.Error.WriteLine("Hardware D3D11 required.");
            return 2;
        }
        using var target = d3d.Gpu.CreateOffscreenTarget(new PixelSize(width, height), 1);
        if (target is not GpuRenderTarget gpu) { Console.Error.WriteLine("No GPU target."); return 2; }
        Console.WriteLine($"adapter={d3d.Device.Name} viewport={width}x{height} scale=1");
        var options = new RenderOptions(Color.White);
        PageProfile.Replay = list =>
        {
            long start = Stopwatch.GetTimestamp();
            gpu.Render(list, options);
            double submit = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            gpu.WaitForGpu();
            var stats = gpu.LastFrameStats!;
            return (submit, stats.DrawCalls, stats.GpuTime?.TotalMicroseconds ?? -1);
        };
        using var host = new LiveHost();
        var page = host.FetchPageAsync(uri, CancellationToken.None).GetAwaiter().GetResult();
        var text = StaticPageRenderer.CreateTextEngine();
        var total = Stopwatch.StartNew();
        StaticPageRenderer.RenderLive(page.Html, width, height,
            doc => host.Configure(doc, doc.Address ?? page.Address, doc.Referrer),
            doc => host.Pump(doc, CancellationToken.None), null, null, text,
            (doc, engine) => PageProfile.Run(uri.Host, doc, engine, width, height));
        Console.WriteLine($"done in {total.ElapsedMilliseconds}ms requests={host.Requests} bytes={host.Bytes}");
        return 0;
    }
}
