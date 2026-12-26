using AwAUI;
using AwAUI.Desktop;
using AwAUI.Platform;
using AwAUI.UI;
using AwAUI.WebView.Desktop;
using AwAUI.WebView.Win32;
using Shone.Html5;

namespace Shone;

internal static class DemoBrowserApp
{
    [STAThread]
    private static int Main(string[] args)
    {
        DemoApplication.Calibration = args.Contains("--g1");
        DemoApplication.LegacyPage = args.Contains("--g2");
        bool smoke = args is ["--smoke"];
        bool webViewSmoke = args is ["--webview-smoke"];
        using var fixture = webViewSmoke ? new DemoWebViewSmoke() : null;
        DemoApplication.WebViewSmoke = fixture;
        using var deadline = smoke || webViewSmoke
            ? new Timer(_ => Environment.Exit(2), null, TimeSpan.FromSeconds(webViewSmoke ? 35 : 25), Timeout.InfiniteTimeSpan) : null;
        var app = AwAppBuilder.Create()
            .UseWebView(options => options.CustomBackend = new Win32WebViewBackend())
            .UseGpuRenderer(!args.Contains("--software"))
            .ConfigureHost(WinCanvas.ConfigureHost);
        if (smoke) app.ConfigureHost(DemoApplication.ConfigureSmoke);
        int exitCode = app.Run<DemoApplication>(smoke || webViewSmoke ? [] : args);
        return smoke && !DemoApplication.SmokePassed || webViewSmoke && fixture?.Passed != true ? 2 : exitCode;
    }
}

internal sealed class DemoApplication : Application
{
    internal static bool Calibration { get; set; }
    internal static bool LegacyPage { get; set; }
    internal static DemoWebViewSmoke? WebViewSmoke { get; set; }
    private static WebBrowser? _browser;
    internal static bool SmokePassed { get; private set; }

    // Run the published executable itself, including platform, fonts, script and
    // window teardown. A closed or blank window must not count as a smoke pass.
    internal static void ConfigureSmoke(UIHost host, DesktopHostContext context)
    {
        var window = host.TopLevel ?? throw new InvalidOperationException("Missing demo window.");
        var dispatcher = host.Dispatcher ?? throw new InvalidOperationException("Missing dispatcher.");
        int stage = 0;
        int timestamp = 0;
        host.FrameCompleted += Completed;
        window.Closed += _ => host.FrameCompleted -= Completed;
        void Completed(UIHost current)
        {
            if (!current.LastFrame.Rendered || current.LastDamage is { IsEmpty: true }) return;
            current.FrameCompleted -= Completed;
            dispatcher.Post(() =>
            {
                if (window.IsClosed) return;
                var page = _browser?.Document;
                var surface = Find(current.Root.RootElement, "html5-viewport");
                if (page == null || surface == null) { window.Close(); return; }
                Point point;
                if (stage is 0 or 5 && page.GetText("count") == "00")
                {
                    var button = page.GetBoundingClientRect("change");
                    var bounds = surface.GetBoundingClientRect();
                    point = new Point(bounds.X + button.X + 8, bounds.Y + button.Y + 8);
                }
                else if (stage == 1 && page.GetText("count") == "01") point = Center("demo-page");
                else if (stage == 2 && _browser!.Address == "demo:DemoPage")
                {
                    // The current DemoPage dispatches one synthetic click during setup.
                    // Scroll the event example into view before testing a real pointer.
                    var button = page.GetBoundingClientRect("dyn-btn");
                    stage++;
                    current.FrameCompleted += Completed;
                    page.ScrollTo(page.ScrollY + button.Y - 100);
                    return;
                }
                else if (stage == 3 && page.GetText("dyn-bubble") == "1")
                {
                    var button = page.GetBoundingClientRect("dyn-btn");
                    var bounds = surface.GetBoundingClientRect();
                    point = new Point(bounds.X + (button.X + button.Width / 2) * page.Zoom,
                        bounds.Y + (button.Y + button.Height / 2) * page.Zoom);
                }
                else if (stage == 4 && page.GetText("dyn-bubble") == "2" && page.GetText("dyn-btn") == "点击次数：2")
                    point = Center("g3-demo-page");
                else
                {
                    SmokePassed = stage == 6 && page.GetText("count") == "01" && page.GetText("log").Contains("26 cm");
                    window.Close();
                    return;
                }
                stage++;
                current.FrameCompleted += Completed;
                current.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1, point,
                    PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, TimeSpan.FromMilliseconds(timestamp += 20)));
                current.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1, point,
                    PointerButtons.Left, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(timestamp += 20)));
                Point Center(string id)
                {
                    var bounds = Find(current.Root.RootElement, id)?.GetBoundingClientRect() ?? Rect.Empty;
                    return new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
                }
            });
        }
    }

    private static Element? Find(Element element, string id)
    {
        if (element.Id == id) return element;
        foreach (var child in element.Children)
            if (Find(child, id) is { } found) return found;
        return null;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (Lifetime is not DesktopApplicationLifetime desktop)
            throw new PlatformNotSupportedException("The demo requires a desktop host.");

        if (!Calibration)
        {
            var browser = WebViewSmoke?.CreateBrowser() ?? new DemoBrowser(LegacyPage);
            var main = new Window(new WindowOptions
            {
                Title = LegacyPage ? "轻量化渲染引擎 Html5View.AwAUI" : "轻量化浏览器 ShoneBrowser.AwAUI",
                Size = new Size(1280, 900)
            }) { Content = browser };
            _browser = browser;
            if (WebViewSmoke is { } fixture) main.Opened += opened => _ = fixture.RunAsync(browser, opened);
            main.Closed += _ => _browser = null;
            desktop.MainWindow = main;
            return;
        }

        int sequence = 0;
        var turn = TrustedJauntSession.CompileTrusted("Promise.resolve().then(() => writeProbe(readProbe() + 1))");
        var session = new TrustedJauntSession(() => sequence, value => sequence = value);
        void Advance()
        {
            if (!session.TryPost(session.Generation, turn))
                throw new InvalidOperationException("Calibration task rejected.");
            session.RunNext();
        }
        Advance();
        var window = new Window(new WindowOptions
        {
            Title = "轻量化渲染引擎 Html5View.AwAUI",
            Size = new Size(1280, 900)
        })
        {
            Content = new Html5View
            {
                AdvanceScene = Advance,
                RecordScene = (commands, size) => CalibrationScene.Draw(commands, size, sequence)
            }
        };
        window.Closed += _ => session.Dispose();
        desktop.MainWindow = window;
    }
}
