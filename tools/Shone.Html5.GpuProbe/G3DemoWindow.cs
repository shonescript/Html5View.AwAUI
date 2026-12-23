using System.Runtime.InteropServices;
using AwAUI;
using AwAUI.Desktop;
using AwAUI.Graphics;
using AwAUI.Imaging;
using AwAUI.Platform;
using AwAUI.Rhi.D3D11;
using AwAUI.Text;
using AwAUI.UI;

namespace Shone.Html5;

internal sealed class G3DemoWindow(HtmlDocument doc, CancellationToken deadline) : Application
{
    private const int Width = 980, Height = 720;
    private const float NarrowZoom = 1.6f;
    private enum Stage { Normal, Narrow, Restored, Clicked, Done }
    private Stage _stage;
    private readonly List<(string Name, Bitmap Image)> _snapshots = [];
    private readonly List<string> _log = ["G3 demo: hardware D3D11 window counters before UIHost.CaptureSnapshot; pixels=offscreen-replay presentation=unverified"];
    private string? _error, _beforeClick;

    internal static int Run()
    {
        using var watchdog = new Timer(_ =>
        {
            Console.Error.WriteLine("G3 demo: 25s process deadline.");
            Environment.Exit(2);
        }, null, TimeSpan.FromSeconds(25), Timeout.InfiniteTimeSpan);
        try
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows D3D11 required.");
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root != null && !File.Exists(Path.Combine(root.FullName, "Html5View.slnx"))) root = root.Parent;
            string output = Path.Combine(root?.FullName ?? Environment.CurrentDirectory, "artifacts", $"g3-demo-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(output);
            Console.WriteLine($"G3 demo artifacts: {output}");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(18));
            using var document = HtmlDocument.ParseTrusted(G3DemoPage.Content);
            var app = new G3DemoWindow(document, timeout.Token);
            try
            {
                int exit = AwAppBuilder.Create().UseGpuRenderer().ConfigureHost(app.Configure).RunApplication(app, []);
                if (exit != 0 || app._stage != Stage.Done) app._error ??= $"Window closed at {app._stage}, exit={exit}.";
            }
            catch (Exception ex) { app._error = ex.GetBaseException().Message; }
            finally
            {
                // No PNG encoding or disk writes on the live window's frame path.
                try
                {
                    foreach (var (name, bitmap) in app._snapshots) PngCodec.Save(bitmap, Path.Combine(output, name));
                }
                finally { foreach (var (_, bitmap) in app._snapshots) bitmap.Dispose(); }
            }
            app._log.Add(app._error == null ? "G3 demo PASS" : $"G3 demo FAIL at {app._stage}: {app._error}");
            File.WriteAllLines(Path.Combine(output, "window.log"), app._log);
            foreach (string line in app._log) Console.WriteLine(line);
            return app._error == null ? 0 : 2;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"G3 demo failed: {ex}");
            return 2;
        }
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (Lifetime is not DesktopApplicationLifetime desktop) throw new PlatformNotSupportedException("Desktop required.");
        desktop.MainWindow = new Window(new WindowOptions
        {
            Title = "G3 · Html5View demo D3D11", Size = new Size(Width, Height), Resizable = false, ShowActivated = false,
            Decorations = WindowDecorations.None, MinWidth = Width, MinHeight = Height
        }) { Content = new Shone.Html5View { Document = doc } };
    }

    private void Configure(UIHost host, DesktopHostContext context)
    {
        var window = host.TopLevel ?? throw new InvalidOperationException("Missing demo window.");
        var dispatcher = host.Dispatcher ?? throw new InvalidOperationException("Missing UI dispatcher.");
        if (context.Renderer is not D3D11RenderBackend d3d || Program.ClassifyAdapter(d3d.Device.Name) != "hardware")
            throw new InvalidOperationException($"Hardware D3D11 required; got {host.BackendName}.");
        if (context.TextEngine is not DefaultTextEngine) throw new InvalidOperationException("System font engine required.");
        _log.Add($"adapter={d3d.Device.Name} text=DefaultTextEngine");
        deadline.Register(() => dispatcher.Post(() =>
        {
            if (window.IsClosed) return;
            _error = "18s window deadline.";
            window.Close();
        }));
        host.FrameCompleted += Completed;
        window.Closed += _ => host.FrameCompleted -= Completed;

        void Completed(UIHost current)
        {
            if (!current.LastFrame.Rendered || current.LastDamage is { IsEmpty: true }) return;
            current.FrameCompleted -= Completed;
            try { Capture(current, d3d); }
            catch (Exception ex) { _error = ex.GetBaseException().Message; }
            dispatcher.Post(() =>
            {
                if (window.IsClosed) return;
                if (_error == null)
                {
                    try
                    {
                        switch (_stage)
                        {
                            case Stage.Normal: doc.Zoom = NarrowZoom; break;
                            case Stage.Narrow: doc.Zoom = 1; break;
                            case Stage.Restored: ClickChange(); break;
                        }
                        if (++_stage != Stage.Done)
                        {
                            current.FrameCompleted += Completed;
                            return;
                        }
                    }
                    catch (Exception ex) { _error = ex.GetBaseException().Message; }
                }
                window.Close();
            });
        }
    }

    private void ClickChange()
    {
        var button = doc.GetBoundingClientRect("change");
        var point = new Point(button.X + button.Width / 2, button.Y + button.Height / 2);
        if (!button.IsFinite || button.IsEmpty || !new Rect(0, 0, Width, Height).Contains(point))
            throw new InvalidDataException($"#change not in viewport: {button}.");
        _beforeClick = doc.GetText("period");
        _log.Add($"click #change at {point}");
        doc.Click(point);
    }

    private void Capture(UIHost host, D3D11RenderBackend d3d)
    {
        if (d3d.IsSoftwareFallback) throw new InvalidOperationException(d3d.FallbackReason);
        if (d3d.LastFrameStats is not { DrawCalls: > 0, Instances: > 0, RenderPasses: > 0 } stats)
            throw new InvalidOperationException("Missing D3D11 window counters.");
        // CaptureSnapshot performs another render and can replace the backend's most recent counters.
        _log.Add($"{_stage} frame={host.LastFrame.Frame} fallback=false draws={stats.DrawCalls} instances={stats.Instances} passes={stats.RenderPasses} dstCopies={stats.DstCopies} uploadBytes={stats.UploadBytes} recordUs={stats.RecordTime.TotalMicroseconds} encodeUs={stats.EncodeTime.TotalMicroseconds} gpuUs={stats.GpuTime?.TotalMicroseconds.ToString() ?? "unknown"}");
        float scale = host.Pipeline.Scale;
        if (host.Pipeline.Viewport != new Size(Width, Height) || !float.IsFinite(scale) || scale <= 0)
            throw new InvalidDataException($"Unexpected viewport {host.Pipeline.Viewport} at scale {scale}.");
        float zoom = _stage == Stage.Narrow ? NarrowZoom : 1;
        if (doc.Zoom != zoom) throw new InvalidDataException($"Unexpected zoom {doc.Zoom}.");
        int cssWidth = (int)(Width / zoom + .5f), cssHeight = (int)(Height / zoom + .5f);
        doc.Evaluate($"if (innerWidth !== {cssWidth} || innerHeight !== {cssHeight}) throw Error('Unexpected CSS viewport '+innerWidth+'x'+innerHeight)");
        string period = doc.GetText("period");
        string name = _stage.ToString().ToLowerInvariant() + ".png";
        var image = host.CaptureSnapshot(scale) ?? throw new InvalidDataException("No demo snapshot.");
        _snapshots.Add((name, image));
        if (d3d.IsSoftwareFallback) throw new InvalidOperationException(d3d.FallbackReason);
        if (Math.Abs(image.Width - Width * scale) > 1 || Math.Abs(image.Height - Height * scale) > 1)
            throw new InvalidDataException($"Unexpected snapshot {image.Width}x{image.Height} at scale {scale}.");
        var previous = _snapshots.Count > 1 ? _snapshots[^2].Image : null;
        if (previous != null && previous.Size != image.Size) throw new InvalidDataException("Window pixel size changed.");
        int changed = 0, nonUniform = 0;
        uint first = MemoryMarshal.Read<uint>(image.GetRow(0));
        for (int y = 0; y < image.Height; y++)
        {
            var row = MemoryMarshal.Cast<byte, uint>(image.GetRow(y));
            var prior = previous == null ? row : MemoryMarshal.Cast<byte, uint>(previous.GetRow(y));
            for (int x = 0; x < row.Length; x++)
            {
                if (row[x] != first) nonUniform++;
                if (row[x] != prior[x]) changed++;
            }
        }
        _log.Add($"{name} pixels={image.Width}x{image.Height} scale={scale} zoom={zoom} css={cssWidth}x{cssHeight} nonUniform={nonUniform} changed={changed} #period={period}");
        if (nonUniform == 0 || (previous != null && changed == 0)) throw new InvalidDataException("Blank or stale snapshot.");
        if (string.IsNullOrWhiteSpace(period) || (_stage == Stage.Clicked && period == _beforeClick))
            throw new InvalidDataException("Missing or unchanged #period text.");
    }
}
