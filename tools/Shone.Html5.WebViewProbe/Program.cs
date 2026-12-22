using System.Diagnostics;
using System.Globalization;
using System.Threading.Channels;
using AwAUI;
using AwAUI.Desktop;
using AwAUI.Platform;
using AwAUI.UI;
using AwAUI.WebView;
using AwAUI.WebView.Win32;

namespace Shone.Html5;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--g2"]) ProbeApplication.G2 = new G2Probe();
        try
        {
            if (args is ["--self-test"]) return FrameCheck.SelfTest();
            if (args is not ([] or ["--inject-faults"] or ["--g2"]))
            {
                Console.Error.WriteLine("Usage: Shone.Html5.WebViewProbe [--self-test | --inject-faults | --g2]");
                return 2;
            }

            if (ProbeApplication.G2 is null)
                Console.WriteLine("G1: WebView2 CapturePreview pixels only. External presentation, display repeats, FPS, latency and GPU draws: UNVERIFIED.");
            if (!OperatingSystem.IsWindows() || !WebView2RuntimeLocator.TryLocate(out string dll, out _))
                throw new PlatformNotSupportedException("Windows with an installed WebView2 runtime is required.");
            ProbeApplication.InjectFaults = args is ["--inject-faults"];
            var version = FileVersionInfo.GetVersionInfo(dll).FileVersion;
            if (ProbeApplication.G2 is not null) G2Probe.WriteHeader(version);
            else Console.WriteLine($"OS={Environment.OSVersion} WebView2={version} inject={ProbeApplication.InjectFaults}");

            // Independent hard stop if native initialization or shutdown stalls the UI dispatcher.
            using var watchdog = new Timer(_ =>
            {
                ProbeApplication.ReportError("25s process deadline; incomplete samples.");
                ProbeApplication.G2?.Finish(2);
                Environment.Exit(2);
            }, null, TimeSpan.FromSeconds(25), Timeout.InfiniteTimeSpan);
            int exit = AwAppBuilder.Create().Run<ProbeApplication>([]);
            int result = exit != 0 ? exit : ProbeApplication.Result;
            ProbeApplication.G2?.Finish(result);
            return result;
        }
        catch (Exception ex)
        {
            ProbeApplication.ReportError(ex.Message);
            ProbeApplication.G2?.Finish(2);
            return 2;
        }
    }
}

internal sealed class ProbeApplication : Application
{
    internal static G2Probe? G2 { get; set; }
    internal static bool InjectFaults { get; set; }

    internal static void ReportError(string message)
    {
        if (G2 is not null) G2.ReportError(message);
        else Console.Error.WriteLine($"FAIL: {message}");
    }

    internal static int Result { get; private set; } = 2;
    private readonly Channel<string> _messages = Channel.CreateBounded<string>(4);

    public override void OnFrameworkInitializationCompleted()
    {
        if (Lifetime is not DesktopApplicationLifetime desktop)
            throw new PlatformNotSupportedException("Desktop host unavailable.");

        string html = G2 is null ? ProbePage.Create(InjectFaults) : G2Fixture.Html;
        // WebView2 represents NavigateToString as a data URL during NavigationStarting.
        string localUri = "data:text/html;charset=utf-8;base64," + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(html));
        var view = new WebView
        {
            Backend = new Win32WebViewBackend(),
            Width = 1280, Height = 900,
            CreationOptions = new WebViewCreationOptions
            {
                ProfileDirectory = Path.Combine(AppContext.BaseDirectory, "Probe.WebView2"),
                IsIncognito = true,
                EnableDevTools = false,
                MaxWebMessageBytes = G2 is null ? 128 : 512
            },
            Html = html,
            OnNavigationStarting = e => e.Cancel = e.Uri.OriginalString != localUri && e.Uri.AbsoluteUri != "about:blank",
            OnNewWindowRequested = e => e.Handled = true,
            OnPermissionRequested = e => e.Decision = WebPermissionDecision.Deny,
            OnDownloadRequested = e => e.Cancel = true,
            OnInitializationFailed = e => Fail($"WebView2 initialization: {e.Reason} {e.Message}"),
            OnProcessTerminated = e => Fail($"WebView2 terminated: {e.Kind}"),
            OnNavigationCompleted = e =>
            {
                if (!e.IsSuccess) Fail($"Navigation failed: {e.PlatformErrorCode} {e.ErrorMessage}");
            },
            OnWebMessageReceived = e =>
            {
                if (!_messages.Writer.TryWrite(e.Message)) Fail("Unexpected message overflow.");
            }
        };
        if (G2 is not null)
            view.OnNavigationCompleted += e =>
            {
                if (e.IsSuccess) _ = G2Probe.InstallBridgeAsync(view.EffectiveController, Fail);
            };
        var window = new Window(new WindowOptions
        {
            Title = G2 is null ? "G1 · WebView2 pixel probe" : "G2 · WebView2 preflight", Size = new Size(1280, 900),
            Resizable = false, ShowActivated = false
        }) { Content = view };
        window.Opened += opened => _ = RunAsync(opened, view);
        window.Closed += _ => Fail("Probe window closed.");
        desktop.MainWindow = window;
    }

    private void Fail(string reason) => _messages.Writer.TryComplete(new InvalidOperationException(reason));

    private async Task RunAsync(Window window, WebView view)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        var ct = deadline.Token;
        if (window.Host?.Dispatcher is not { } dispatcher)
        {
            ReportError("desktop dispatcher unavailable.");
            window.Close();
            return;
        }
        int step = 1;
        try
        {
            var controller = view.EffectiveController;
            if (G2 is not null)
            {
                await G2.RunAsync(controller, _messages.Reader, next => dispatcher.Post(() => controller.PostWebMessage(next)), ct).ConfigureAwait(false);
                Result = 0;
                return;
            }
            var viewport = await _messages.Reader.ReadAsync(ct).ConfigureAwait(false);
            if (!viewport.StartsWith("viewport:", StringComparison.Ordinal))
                throw new InvalidDataException("Missing viewport handshake.");
            Console.WriteLine(viewport);
            int? previous = null;
            for (; step <= ProbePage.Count; step++)
            {
                string ack = await _messages.Reader.ReadAsync(ct).ConfigureAwait(false);
                if (ack != $"ready:{step}") throw new InvalidDataException($"Out-of-order acknowledgement at {step}.");
                using var bitmap = await controller.CaptureSnapshotAsync(ct).ConfigureAwait(false)
                    ?? throw new InvalidDataException("WebView2 did not return a snapshot.");
                var check = FrameCheck.Inspect(bitmap, step, previous);
                Console.WriteLine($"requested={step} pixels={bitmap.Width}x{bitmap.Height} {check}");
                var expected = ProbePage.Expected(step, InjectFaults);
                bool mismatch = check.Verdict != expected.Verdict || check.Id != expected.Id;
                if (mismatch || check.Verdict != FrameVerdict.Normal)
                    await FrameCheck.SaveFailureAsync(bitmap, step, InjectFaults, ct).ConfigureAwait(false);
                if (mismatch)
                {
                    Result = 1;
                    Console.Error.WriteLine($"FAIL: expected {expected.Verdict} ID={expected.Id}.");
                    return;
                }
                previous = check.Id;
                if (step < ProbePage.Count)
                {
                    string next = (step + 1).ToString(CultureInfo.InvariantCulture);
                    dispatcher.Post(() => controller.PostWebMessage(next));
                }
            }
            Result = 0;
            Console.WriteLine($"PASS: {ProbePage.Count} WebView2 pixel checks; inject={InjectFaults}.");
        }
        catch (OperationCanceledException) { ReportError($"18s deadline at step {G2?.Step ?? step}."); }
        catch (Exception ex) { ReportError($"step {G2?.Step ?? step}: {ex.GetBaseException().Message}"); }
        finally { dispatcher.Post(window.Close); }
    }
}
