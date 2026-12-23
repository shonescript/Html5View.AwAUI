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
        ProbeApplication.G3 = args is ["--g3"];
        ProbeApplication.Scenario = G3ProbeCase.Select(args);
        ProbeApplication.Tables = args is ["--g4"];
        ProbeApplication.Grid = args is ["--g4-grid"];
        ProbeApplication.Flow = args is ["--g4-flow"];
        ProbeApplication.Nesting = args is ["--g4-nesting"];
        try
        {
            if (args is ["--self-test"]) return FrameCheck.SelfTest();
            if (ProbeApplication.Scenario == null && args is not ([] or ["--inject-faults"] or ["--g2"] or ["--g3"] or ["--g4"] or ["--g4-grid"] or ["--g4-flow"] or ["--g4-nesting"]))
            {
                Console.Error.WriteLine("Usage: Shone.Html5.WebViewProbe [--self-test | --inject-faults | --g2 | --g3 | --g3-tasks | --g3-semantics | --g3-responsive | --g4 | --g4-grid | --g4-flow | --g4-nesting]");
                return 2;
            }

            if (ProbeApplication.G2 is null && !ProbeApplication.G3 && ProbeApplication.Scenario == null && !ProbeApplication.G4)
                Console.WriteLine("G1: WebView2 CapturePreview pixels only. External presentation, display repeats, FPS, latency and GPU draws: UNVERIFIED.");
            if (!OperatingSystem.IsWindows() || !WebView2RuntimeLocator.TryLocate(out string dll, out _))
                throw new PlatformNotSupportedException("Windows with an installed WebView2 runtime is required.");
            ProbeApplication.InjectFaults = args is ["--inject-faults"];
            var version = FileVersionInfo.GetVersionInfo(dll).FileVersion;
            if (ProbeApplication.G2 is not null) G2Probe.WriteHeader(version);
            else if (ProbeApplication.G4) Console.WriteLine($"G4: {ProbeApplication.G4Feature} semantics and geometry. OS={Environment.OSVersion} WebView2={version}");
            else if (ProbeApplication.Scenario != null) Console.WriteLine($"G3 {ProbeApplication.Scenario.Name}: viewport, DOM and pixels. OS={Environment.OSVersion} WebView2={version}");
            else if (ProbeApplication.G3) Console.WriteLine($"G3: DOM semantics only. OS={Environment.OSVersion} WebView2={version}");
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
    internal static bool G3 { get; set; }
    internal static G3ProbeCase? Scenario { get; set; }
    internal static bool Tables { get; set; }
    internal static bool Grid { get; set; }
    internal static bool Flow { get; set; }
    internal static bool Nesting { get; set; }
    internal static bool G4 => Tables || Grid || Flow || Nesting;
    internal static string G4Feature => Grid ? "Grid" : Flow ? "flow" : Nesting ? "nesting" : "table";
    private static string Stage => Grid ? "G4 Grid" : Flow ? "G4 flow" : Nesting ? "G4 nesting" : Tables ? "G4" : Scenario != null ? $"G3 {Scenario.Name}" : "G3";
    internal static bool InjectFaults { get; set; }

    internal static void ReportError(string message)
    {
        if (G2 is not null) G2.ReportError(message);
        else Console.Error.WriteLine($"FAIL: {message}");
    }

    internal static int Result { get; private set; } = 2;
    private readonly Channel<string> _messages = Channel.CreateBounded<string>(4);
    private readonly TaskCompletionSource _navigationReady = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public override void OnFrameworkInitializationCompleted()
    {
        if (Lifetime is not DesktopApplicationLifetime desktop)
            throw new PlatformNotSupportedException("Desktop host unavailable.");

        var (html, title) = (G3, G2) switch
        {
            _ when Scenario != null => (Scenario.Html, $"G3 {Scenario.Name} · WebView2"),
            _ when Grid => (G4GridFixture.Html, "G4 · WebView2 Grid"),
            _ when Flow => (G4FlowFixture.Html, "G4 · WebView2 flow"),
            _ when Nesting => (G4NestingFixture.Html, "G4 · WebView2 nesting"),
            _ when Tables => (G4Fixture.Html, "G4 · WebView2 tables"),
            (true, _) => (G3Fixture.Html, "G3 · WebView2 semantics"),
            (_, not null) => (G2Fixture.Html, "G2 · WebView2 preflight"),
            _ => (ProbePage.Create(InjectFaults), "G1 · WebView2 pixel probe")
        };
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
                if (!e.IsSuccess)
                {
                    var error = new InvalidOperationException($"Navigation failed: {e.PlatformErrorCode} {e.ErrorMessage}");
                    _navigationReady.TrySetException(error);
                    Fail(error.Message);
                    return;
                }
                if (Scenario != null) Console.WriteLine($"{Stage} NavigationCompleted IsSuccess=true");
                _navigationReady.TrySetResult();
            },
            OnWebMessageReceived = e =>
            {
                if (G3 || Scenario != null || G4) Fail($"Unexpected web message from the {Stage} fixture.");
                else if (!_messages.Writer.TryWrite(e.Message)) Fail("Unexpected message overflow.");
            }
        };
        if (G2 is not null)
            view.OnNavigationCompleted += e =>
            {
                if (e.IsSuccess) _ = G2Probe.InstallBridgeAsync(view.EffectiveController, Fail);
            };
        if (G3 || G4)
            view.OnNavigationCompleted += e =>
            {
                if (e.IsSuccess) _ = ReadFixtureResultAsync(view.EffectiveController);
            };
        var window = new Window(new WindowOptions
        {
            Title = title, Size = new Size(1280, 900),
            Resizable = false, ShowActivated = false,
            // Match G2Window: do not shrink the logical client to the work area at high DPI.
            Decorations = WindowDecorations.None, MinWidth = 1280, MinHeight = 900
        }) { Content = view };
        window.Opened += opened => _ = RunAsync(opened, view);
        window.Closed += _ => Fail("Probe window closed.");
        desktop.MainWindow = window;
    }

    private void Fail(string reason) => _messages.Writer.TryComplete(new InvalidOperationException(reason));

    // Read the result after navigation on the WebView thread, without modifying the shared page.
    private async Task ReadFixtureResultAsync(WebViewController controller)
    {
        try
        {
            string expression = Nesting
                ? "[document.getElementById('card').getBoundingClientRect().width,document.getElementById('label').getBoundingClientRect().width,document.getElementById('direct').getBoundingClientRect().width,innerWidth,innerHeight,devicePixelRatio]"
                : G4 ? "[document.getElementById('out').textContent,innerWidth,innerHeight,devicePixelRatio]"
                : "document.getElementById('out').textContent";
            for (int attempt = 0; attempt < (G4 ? 240 : 1); attempt++)
            {
                var result = await controller.EvaluateScriptAsync(expression).ConfigureAwait(false);
                if (!result.Succeeded || result.JsonResult is null)
                {
                    Fail($"{Stage} result unavailable: {result.ErrorMessage}");
                    return;
                }
                bool ready = true;
                if (G4)
                {
                    using var json = System.Text.Json.JsonDocument.Parse(result.JsonResult);
                    var data = json.RootElement;
                    int widthIndex = Nesting ? 3 : 1, heightIndex = Nesting ? 4 : 2;
                    ready = data[widthIndex].GetInt32() == 1280 && data[heightIndex].GetInt32() == 900;
                }
                if (ready)
                {
                    if (!_messages.Writer.TryWrite(result.JsonResult)) Fail($"Could not deliver {Stage} result.");
                    return;
                }
                await Task.Delay(50).ConfigureAwait(false);
            }
            Fail($"{Stage} CSS viewport did not reach 1280x900 within bounded navigation window.");
        }
        catch (Exception ex) { Fail(ex.Message); }
    }

    private static async Task<string> PollTasksResultAsync(WebViewController controller, Action<Action> post, CancellationToken ct)
    {
        for (int attempt = 0; attempt < 240; attempt++)
        {
            var completion = new TaskCompletionSource<(bool Succeeded, string? Json, string? Error)>(TaskCreationOptions.RunContinuationsAsynchronously);
            post(async () =>
            {
                try
                {
                    var result = await controller.EvaluateScriptAsync("document.getElementById('out').textContent").ConfigureAwait(true);
                    completion.TrySetResult((result.Succeeded, result.JsonResult, result.ErrorMessage));
                }
                catch (Exception error) { completion.TrySetException(error); }
            });
            var observed = await completion.Task.WaitAsync(ct).ConfigureAwait(false);
            if (!observed.Succeeded || observed.Json is null)
                throw new InvalidDataException($"{Stage} EvaluateScript failed after navigation: {observed.Error ?? "unknown ExecuteScript failure"}.");
            using var value = System.Text.Json.JsonDocument.Parse(observed.Json);
            string? text = value.RootElement.GetString();
            if (text is not null && text != "pending") return text;
            await Task.Delay(50, ct).ConfigureAwait(false);
        }
        throw new InvalidDataException($"{Stage} did not settle within the 12s task bound.");
    }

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
            if (Scenario != null)
            {
                await _navigationReady.Task.WaitAsync(ct).ConfigureAwait(false);
                await G3Probe.RunAsync(controller, action => dispatcher.Post(action), ct, Scenario).ConfigureAwait(false);
                Result = 0;
                return;
            }
            if (G3 || G4)
            {
                string observed = await _messages.Reader.ReadAsync(ct).ConfigureAwait(false);
                if (!G4 && observed != "\"PASS\"") throw new InvalidDataException($"{Stage} #out: expected PASS, observed {observed}.");
                if (G4)
                {
                    using var message = System.Text.Json.JsonDocument.Parse(observed);
                    var data = message.RootElement;
                    if (Nesting)
                    {
                        if (data[0].GetDouble() != 100 || data[1].GetDouble() != 50 || data[2].GetDouble() != 40)
                            throw new InvalidDataException($"{Stage} nested geometry mismatch: {observed}");
                    }
                    else if (data[0].GetString() != "PASS") throw new InvalidDataException($"{Stage} #out: expected PASS, observed {observed}.");
                    int dprIndex = Nesting ? 5 : 3;
                    double dpr = data[dprIndex].GetDouble();
                    using var bitmap = await controller.CaptureSnapshotAsync(ct).ConfigureAwait(false)
                        ?? throw new InvalidDataException($"Missing WebView2 {G4Feature} snapshot.");
                    int widthIndex = Nesting ? 3 : 1, heightIndex = Nesting ? 4 : 2;
                    Console.WriteLine($"{Stage} viewport={data[widthIndex]}x{data[heightIndex]} DPR={dpr} snapshot={bitmap.Width}x{bitmap.Height}");
                    if (data[widthIndex].GetInt32() != 1280 || data[heightIndex].GetInt32() != 900 || !(dpr > 0) ||
                        Math.Abs(bitmap.Width - 1280 * dpr) > 1 || Math.Abs(bitmap.Height - 900 * dpr) > 1)
                        throw new InvalidDataException($"{Stage} snapshot and CSS viewport must match at the observed DPR.");
                    Color Sample(int x, int y) => bitmap.GetPixel(x * bitmap.Width / 1280, y * bitmap.Height / 900);
                    if (Grid) G4GridFixture.CheckPixels(Sample);
                    else if (Flow) G4FlowFixture.CheckPixels(Sample);
                    else if (Nesting) G4NestingFixture.CheckPixels(Sample);
                    else G4Fixture.CheckPixels(Sample);
                    Console.WriteLine($"G4 WebView2 {G4Feature} pixels PASS ({bitmap.Width}x{bitmap.Height}, not presentation).");
                }
                Console.WriteLine($"PASS: {Stage} WebView2 DOM semantics and synchronous geometry.");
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
