using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AwAUI;
using AwAUI.Desktop;
using AwAUI.Platform;
using AwAUI.Rhi.D3D11;
using AwAUI.UI;

namespace Shone.Html5;

internal sealed class G2Window : Application
{
    private const int Width = 1280, Height = 900;
    private readonly CancellationTokenSource _deadline = new(TimeSpan.FromSeconds(18));
    private HtmlDocument? _document;
    private int _step, _checked;
    private bool _failed;

    internal static int Run()
    {
        var app = new G2Window();
        // Also bound native initialization and shutdown if the UI dispatcher itself stalls.
        using var watchdog = new Timer(_ =>
        {
            app.Error("25s process deadline; incomplete probe.");
            Environment.Exit(app.Summary(2));
        }, null, TimeSpan.FromSeconds(25), Timeout.InfiniteTimeSpan);
        int exit = 2;
        try
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows D3D11 required.");
            var bytes = Encoding.UTF8.GetBytes(G2Fixture.Html);
            string digest = Convert.ToHexString(SHA256.HashData(bytes));
            Console.WriteLine($$"""{"g2":"preflight","source":"UIHost.CaptureSnapshot","presentation":"unverified","pixelsFrom":"offscreen replay","countersFrom":"D3D11 window before snapshot","os":"{{JsonEncodedText.Encode(Environment.OSVersion.ToString())}}","runtime":"{{Environment.Version}}","htmlBytes":{{bytes.Length}},"sha256":"{{digest}}","expectedFrames":{{G2Fixture.Steps + 1}}}""");
            using var doc = HtmlDocument.ParseTrusted(G2Fixture.Html);
            app._document = doc;
            exit = AwAppBuilder.Create().UseGpuRenderer().ConfigureHost(app.Configure).RunApplication(app, []);
            if (!app._failed && app._checked != G2Fixture.Steps + 1) app.Error("Window closed before all checks completed.");
        }
        catch (Exception ex) { app.Error(ex.GetBaseException().Message); }
        finally { app._deadline.Dispose(); }
        return app.Summary(exit);
    }

    private void Error(string reason)
    {
        _failed = true;
        Console.WriteLine($$"""{"g2":"error","step":{{_step}},"message":"{{JsonEncodedText.Encode(reason)}}"}""");
    }

    private int Summary(int exit)
    {
        if (exit == 0 && (_failed || _checked != G2Fixture.Steps + 1)) exit = 2;
        string result = exit == 0 ? "pass" : "fail";
        Console.WriteLine($$"""{"g2":"summary","result":"{{result}}","checked":{{_checked}},"exitCode":{{exit}},"presentation":"unverified"}""");
        return exit;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (Lifetime is not DesktopApplicationLifetime desktop) throw new PlatformNotSupportedException("Desktop required.");
        var doc = _document!;
        desktop.MainWindow = new Window(new WindowOptions
        {
            Title = "G2 · Html5View D3D11 preflight", Size = new Size(Width, Height), Resizable = false, ShowActivated = false,
            // Keep the full logical client area even when 900 DIPs exceed the monitor at high DPI.
            Decorations = WindowDecorations.None, MinWidth = Width, MinHeight = Height
        }) { Content = new Shone.Html5View { Document = doc } };
    }

    private void Configure(UIHost host, DesktopHostContext context)
    {
        var window = host.TopLevel ?? throw new InvalidOperationException("Missing probe window.");
        var dispatcher = host.Dispatcher ?? throw new InvalidOperationException("Missing UI dispatcher.");
        if (context.Renderer is not D3D11RenderBackend d3d)
            throw new InvalidOperationException($"D3D11 required; got {host.BackendName}.");
        _deadline.Token.Register(() => dispatcher.Post(() =>
        {
            if (window.IsClosed) return;
            Error("18s probe deadline.");
            window.Close();
        }));
        host.FrameCompleted += Completed;
        window.Closed += _ => host.FrameCompleted -= Completed;

        void Completed(UIHost current)
        {
            if (!current.LastFrame.Rendered || current.LastDamage is { IsEmpty: true }) return;
            current.FrameCompleted -= Completed;
            try { CheckFrame(current, d3d, _document!, _step); }
            catch (Exception ex)
            {
                Error(ex.GetBaseException().Message);
                dispatcher.Post(window.Close);
                return;
            }

            // Leave RunFrame before starting another script turn or tearing down the native target.
            dispatcher.Post(() =>
            {
                if (window.IsClosed) return;
                if (_step < G2Fixture.Steps)
                {
                    try
                    {
                        _step++;
                        _document!.Evaluate("advance(frame + 1)");
                        current.FrameCompleted += Completed;
                        return;
                    }
                    catch (Exception ex) { Error(ex.GetBaseException().Message); }
                }
                window.Close();
            });
        }
    }

    private void CheckFrame(UIHost host, D3D11RenderBackend d3d, HtmlDocument doc, int step)
    {
        // CaptureSnapshot renders a second target and can overwrite LastFrameStats. Freeze window data first.
        if (d3d.IsSoftwareFallback) throw new InvalidOperationException(d3d.FallbackReason);
        string adapter = d3d.Device.Name;
        if (Program.ClassifyAdapter(adapter) != "hardware") throw new InvalidOperationException($"Unverified adapter: {adapter}.");
        if (d3d.LastFrameStats is not { DrawCalls: > 0, Instances: > 0, RenderPasses: > 0 } stats)
            throw new InvalidOperationException("Missing D3D11 window counters.");
        var frame = host.LastFrame;
        string gpu = $$"""{"adapter":"{{JsonEncodedText.Encode(adapter)}}","hostFrame":{{frame.Frame}},"drawCalls":{{stats.DrawCalls}},"instances":{{stats.Instances}},"renderPasses":{{stats.RenderPasses}},"dstCopies":{{stats.DstCopies}},"uploadBytes":{{stats.UploadBytes}},"recordCpuUs":{{stats.RecordTime.TotalMicroseconds}},"encodeCpuUs":{{stats.EncodeTime.TotalMicroseconds}},"gpuTimeUs":{{stats.GpuTime?.TotalMicroseconds.ToString() ?? "null"}}}""";

        var size = host.Pipeline.Viewport;
        float scale = host.Pipeline.Scale;
        if (size != new Size(Width, Height) || !float.IsFinite(scale) || scale <= 0)
            throw new InvalidDataException($"Unexpected viewport {size} at scale {scale}.");
        int clicks = step < 5 ? 0 : 1;
        doc.Evaluate($"requireResult(frame === {step} && clicks === {clicks})");
        var rect = doc.GetBoundingClientRect("probe");
        G2Fixture.CheckGeometry(step, rect.X, rect.Y, rect.Width, rect.Height);
        string text = doc.GetText("probe");
        if (text != (step < 5 ? "Ready" : "Clicked") || doc.ScrollY != 160 - rect.Y)
            throw new InvalidDataException($"Unexpected text or scroll: {text}, {doc.ScrollY}.");

        using var bitmap = host.CaptureSnapshot(scale) ?? throw new InvalidDataException("No snapshot.");
        if (d3d.IsSoftwareFallback) throw new InvalidOperationException(d3d.FallbackReason);
        if (Math.Abs(bitmap.Width - Width * scale) > 1 || Math.Abs(bitmap.Height - Height * scale) > 1)
            throw new InvalidDataException($"Unexpected snapshot {bitmap.Width}x{bitmap.Height} at scale {scale}.");
        Color Sample(int x, int y) => bitmap.GetPixel(x * bitmap.Width / Width, y * bitmap.Height / Height);
        // Keep collecting later diagnostics after a pixel mismatch, but never count it as a pass.
        int? pixelFrame = null;
        try
        {
            pixelFrame = G2Fixture.CheckAndReadFrame(step, Sample);
            _checked++;
        }
        catch (InvalidDataException ex) { Error(ex.Message); }
        string checks = pixelFrame.HasValue ? "pass" : "fail";
        string observed = $$"""{"step":{{step}},"frame":{{step}},"clicks":{{clicks}},"text":"{{text}}","left":{{rect.X}},"top":{{rect.Y}},"width":{{rect.Width}},"height":{{rect.Height}},"scrollY":{{doc.ScrollY}},"innerWidth":{{size.Width}},"innerHeight":{{size.Height}},"devicePixelRatio":{{scale}}}""";
        Console.WriteLine($$"""{"g2":"frame","observed":{{observed}},"pixelFrame":{{pixelFrame?.ToString() ?? "null"}},"probeColor":"{{Sample(128, (int)rect.Y + 48)}}","pixels":[{{bitmap.Width}},{{bitmap.Height}}],"checks":"{{checks}}","windowGpu":{{gpu}}}""");
    }
}
