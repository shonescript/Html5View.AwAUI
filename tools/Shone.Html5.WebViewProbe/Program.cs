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
        try
        {
            if (args is ["--self-test"]) return FrameCheck.SelfTest();
            if (args is not ([] or ["--inject-faults"]))
            {
                Console.Error.WriteLine("Usage: Shone.Html5.WebViewProbe [--self-test | --inject-faults]");
                return 2;
            }

            Console.WriteLine("G1: WebView2 CapturePreview pixels only. External presentation, display repeats, FPS, latency and GPU draws: UNVERIFIED.");
            if (!OperatingSystem.IsWindows() || !WebView2RuntimeLocator.TryLocate(out string dll, out _))
                throw new PlatformNotSupportedException("Windows with an installed WebView2 runtime is required.");
            ProbeApplication.InjectFaults = args.Length != 0;
            Console.WriteLine($"OS={Environment.OSVersion} WebView2={FileVersionInfo.GetVersionInfo(dll).FileVersion} inject={ProbeApplication.InjectFaults}");

            // Independent hard stop if native initialization or shutdown stalls the UI dispatcher.
            using var watchdog = new Timer(_ =>
            {
                Console.Error.WriteLine("FAIL: 25s process deadline; incomplete samples.");
                Environment.Exit(2);
            }, null, TimeSpan.FromSeconds(25), Timeout.InfiniteTimeSpan);
            int exit = AwAppBuilder.Create().Run<ProbeApplication>([]);
            return exit != 0 ? exit : ProbeApplication.Result;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"FAIL: {ex.Message}");
            return 2;
        }
    }
}

internal sealed class ProbeApplication : Application
{
    internal static bool InjectFaults { get; set; }
    internal static int Result { get; private set; } = 2;
    private readonly Channel<string> _messages = Channel.CreateBounded<string>(4);

    public override void OnFrameworkInitializationCompleted()
    {
        if (Lifetime is not DesktopApplicationLifetime desktop)
            throw new PlatformNotSupportedException("Desktop host unavailable.");

        string html = ProbePage.Create(InjectFaults);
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
                MaxWebMessageBytes = 128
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
        var window = new Window(new WindowOptions
        {
            Title = "G1 · WebView2 pixel probe", Size = new Size(1280, 900),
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
            Console.Error.WriteLine("FAIL: desktop dispatcher unavailable.");
            window.Close();
            return;
        }
        int step = 1;
        try
        {
            var controller = view.EffectiveController;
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
        catch (OperationCanceledException) { Console.Error.WriteLine($"FAIL: 18s deadline at step {step}."); }
        catch (Exception ex) { Console.Error.WriteLine($"FAIL: step {step}: {ex.GetBaseException().Message}"); }
        finally { dispatcher.Post(window.Close); }
    }
}
