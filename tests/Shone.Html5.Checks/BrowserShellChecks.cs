using System.Net;
using AwAUI;
using AwAUI.Headless;
using AwAUI.Imaging;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;
using AwAUI.WebView;

namespace Shone.Html5;

internal static partial class BrowserShellChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Browser shell " + message);
    }

    internal static void Run()
    {
        var platform = new HeadlessPlatform();
        using var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Size = new Size(980, 720) });
        using var backend = new SoftwareRenderBackend();
        using var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher);
        using var handler = new DelayedHandler();
        var viewer = new DemoBrowser(new HttpClient(handler));
        window.Show();
        host.Mount(viewer);
        platform.RunFrame();
        var output = Path.Combine("artifacts", "browser-shell");
        Directory.CreateDirectory(output);
        PngCodec.Save(window.Framebuffer!, Path.Combine(output, "wide.png"));
        int timestamp = 0;
        Element Element(string id) => Find(host.Root.RootElement, id) ?? throw new InvalidOperationException("Missing " + id);
        void Click(Point point)
        {
            window.SendPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1, point,
                PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, TimeSpan.FromMilliseconds(timestamp += 20)));
            window.SendPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1, point,
                PointerButtons.Left, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(timestamp += 20)));
            platform.RunFrame();
        }
        void ClickUi(string id)
        {
            var bounds = Element(id).GetBoundingClientRect();
            Check(bounds.Width > 0 && bounds.Height > 0, id + " is visible");
            Click(new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2));
        }
        void ClickPage(string id)
        {
            var surface = Element("html5-viewport").GetBoundingClientRect();
            var rect = viewer.Document!.GetBoundingClientRect(id);
            var point = new Point(surface.X + (rect.X + 8) * viewer.Document.Zoom, surface.Y + (rect.Y + 8) * viewer.Document.Zoom);
            Check(host.Pipeline.HitTest(point)?.Id == "html5-viewport", "page hit testing");
            Click(point);
        }
        void AssertLayout()
        {
            var toolbar = Element("browser-toolbar").GetBoundingClientRect();
            var surface = Element("html5-viewport").GetBoundingClientRect();
            Check(surface.Y >= toolbar.Bottom && surface.Height > 100 && surface.Bottom <= window.ClientSize.Height, "content below toolbar");
            var address = Element("address-bar").GetBoundingClientRect();
            var sites = Element("common-sites").GetBoundingClientRect();
            Check(sites.X >= address.Right && Math.Abs(sites.Y - address.Y) <= 2, "site list to the right of address");
            var back = Element("browser-back").GetBoundingClientRect();
            var forward = Element("browser-forward").GetBoundingClientRect();
            Check(forward.X > back.X && forward.Y == back.Y, "horizontal navigation buttons");
        }
        AssertLayout();
        Check(viewer.Document!.GetText("count") == "00", "initial G3 page");
        Check(viewer.Sites.Count == 40 && viewer.Sites.Count == viewer.SiteLabels.Count &&
            viewer.Sites.Distinct(StringComparer.Ordinal).Count() == viewer.Sites.Count &&
            viewer.Sites[0] == "https://www.cnblogs.com/" &&
            viewer.Sites[1] == "https://awaui.com/" && viewer.Sites[^1] == "https://www.aliyun.com/" &&
            viewer.Sites.Contains("https://www.vben.pro/") &&
            viewer.Sites.Contains("https://www.shadcn.com.cn/docs/components") &&
            viewer.Sites.Contains("https://etax.hainan.chinatax.gov.cn:8443/") &&
            viewer.SiteLabels[0] == "技术 · 博客园",
            "complete site catalog");
        ClickPage("change");
        Check(viewer.Document.GetText("count") == "01", "pointer click below toolbar");
        ClickUi("browser-engine");
        Check(viewer.UsesWebView, "switch to WebView");
        ClickUi("demo-page1");
        Check(!viewer.UsesWebView && viewer.Document!.GetText("count") == "00", "demo returns to custom engine");
        for (int i = 0; i < 3; i++)
        {
            var previous = viewer.Document;
            ClickUi("demo-page3");
            Check(!ReferenceEquals(previous, viewer.Document) && viewer.Address == "demo:DemoPage3", "replace document");
            var demo = viewer.Document!;
            Check(demo.GetText("dyn-bubble") == "1", "DemoPage initial event");
            demo.ScrollTo(demo.ScrollY + demo.GetBoundingClientRect("dyn-btn").Y - 100);
            platform.RunFrame();
            ClickPage("dyn-btn");
            Check(demo.GetText("dyn-bubble") == "2" && demo.GetText("dyn-btn") == "点击次数：2",
                "DemoPage pointer interaction after replacement");
            ClickUi("demo-page1");
            ClickPage("change");
            Check(viewer.Document!.GetText("count") == "01", "G3 pointer interaction after replacement");
        }
        var current = viewer.Document;
        ClickUi("common-sites");
        Check(Find(host.Root.RootElement, "browser-sites-menu") != null &&
            Find(host.Root.RootElement, $"browser-site-{viewer.Sites.Count - 1}") != null, "open complete sites menu");
        PngCodec.Save(window.Framebuffer!, Path.Combine(output, "sites.png"));
        ClickUi("common-sites");
        Check(Find(host.Root.RootElement, "browser-sites-menu") == null && ReferenceEquals(current, viewer.Document), "close without navigation");
        Check(!viewer.Navigate("javascript:alert(1)") && !viewer.Navigate("file:///C:/test.html") &&
            !viewer.Navigate("https://user:pass@example.invalid/") && ReferenceEquals(current, viewer.Document), "reject unsafe addresses");
        ClickUi("common-sites");
        Element("common-sites").Focus();
        window.SendKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.Escape, KeyModifiers.None, false, 0, TimeSpan.FromMilliseconds(timestamp += 20)));
        platform.RunFrame();
        Check(Find(host.Root.RootElement, "browser-sites-menu") == null, "Escape dismisses sites");
        ClickUi("common-sites");
        ClickUi("browser-site-0");
        Check(viewer.Address == "https://www.cnblogs.com/" && ReferenceEquals(current, viewer.Document) &&
            Find(host.Root.RootElement, "browser-sites-menu") == null, "select catalog site and close menu");
        var blank = viewer.Document;
        Element("address-bar").Focus();
        window.SendKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.KeyA, KeyModifiers.Control, false, 0, TimeSpan.FromMilliseconds(timestamp += 20)));
        host.Root.Input.DispatchTextInput("about:blank");
        platform.RunFrame();
        window.SendKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.Enter, KeyModifiers.None, false, 0, TimeSpan.FromMilliseconds(timestamp += 20)));
        platform.RunFrame();
        Check(viewer.Address == "about:blank" && !ReferenceEquals(blank, viewer.Document), "editable address submits with Enter");
        ClickUi("demo-page1");
        viewer.Document!.Zoom = 1.25f;
        platform.RunFrame();
        ClickPage("change");
        Check(viewer.Document.GetText("count") == "01", "zoomed pointer mapping");
        viewer.Document.Zoom = 1;
        platform.RunFrame();
        window.Resize(new Size(600, 720), 1);
        platform.RunFrame();
        AssertLayout();
        viewer.Document.ScrollTo(100);
        platform.RunFrame();
        var scrollTrack = Element("html5-scroll-track").GetBoundingClientRect();
        var scrollThumb = Element("html5-scroll-thumb").GetBoundingClientRect();
        Check(viewer.Document.ScrollY > 0 && scrollTrack.Height > 0 && scrollThumb.Height > 0 && scrollThumb.Y > scrollTrack.Y,
            "vertical scrollbar appears and tracks document scrolling");
        ClickPage("change");
        Check(viewer.Document.GetText("count") == "02", "wrapped toolbar and scrolled page interaction");
        PngCodec.Save(window.Framebuffer!, Path.Combine(output, "narrow.png"));
        viewer.LoadUntrustedHtml("<body><div id='external'>inert</div><script>document.getElementById('external').textContent='executed'</script></body>");
        platform.RunFrame();
        Check(viewer.Document!.GetText("external") == "inert", "external scripts remain disabled");
        TransportChecks();
        HostNavigationChecks();
        WebViewControllerChecks();
        ThemeChecks();
        Console.WriteLine("Browser shell PASS. Pointer input, engine and document switching, toolbar wrapping, sites, zoom, scrolling and navigation policy.");
    }

    private static void HostNavigationChecks()
    {
        var platform = new HeadlessPlatform();
        using var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Size = new Size(980, 720) });
        using var backend = new SoftwareRenderBackend();
        using var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher);
        using var handler = new DelayedHandler();
        var viewer = new DemoBrowser(new HttpClient(handler));
        window.Show();
        host.Mount(viewer);
        platform.RunFrame();
        void Pump(Func<bool> complete)
        {
            var deadline = Environment.TickCount64 + 3000;
            while (!complete() && Environment.TickCount64 < deadline)
            {
                platform.RunFrame();
                Thread.Sleep(1);
            }
            platform.RunFrame();
            Check(complete(), "async navigation completed");
        }
        void Submit(string target)
        {
            Check(viewer.Navigate("https://example.invalid/" + target), "navigation accepted");
            platform.RunFrame();
        }
        void Complete(int index, string text) => handler.Pending[index].SetResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<div id='external'>" + text + "</div><script>document.getElementById('external').textContent+=':executed'</script>")
        });
        Submit("first");
        Complete(0, "first");
        var original = viewer.Document;
        Pump(() => !ReferenceEquals(original, viewer.Document));
        Check(viewer.Document!.GetText("external") == "first:executed", "trusted network document runs scripts");
        Submit("stale");
        Submit("latest");
        Complete(2, "latest");
        original = viewer.Document;
        Pump(() => !ReferenceEquals(original, viewer.Document));
        Check(viewer.Document!.GetText("external") == "latest:executed", "latest navigation wins");
        Complete(1, "stale");
        for (int i = 0; i < 20; i++) { platform.RunFrame(); Thread.Sleep(1); }
        Check(viewer.Document.GetText("external") == "latest:executed", "late response ignored");
        Submit("cancelled");
        host.Root.Input.DispatchClick(Find(host.Root.RootElement, "demo-page1")!);
        platform.RunFrame();
        Complete(3, "cancelled");
        for (int i = 0; i < 20; i++) { platform.RunFrame(); Thread.Sleep(1); }
        Check(viewer.Document!.GetText("count") == "00", "local fixture cancels external request");
        Submit("unmount");
        host.Dispose();
        Complete(4, "unmount");
        for (int i = 0; i < 20; i++) { platform.RunFrame(); Thread.Sleep(1); }
        Check(viewer.Document == null, "unmount releases document and ignores late response");
    }

    private static void WebViewControllerChecks()
    {
        var previousBackend = WebViewRegistry.DefaultBackend;
        var backend = new HeadlessWebViewBackend();
        WebViewRegistry.RegisterDefault(backend);
        try
        {
            var platform = new HeadlessPlatform();
            using var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Size = new Size(980, 720) });
            window.NativeViewHostManager.Enabled = true;
            using var renderBackend = new SoftwareRenderBackend();
            using var host = new UIHost(window, renderBackend, new TestTextEngine(), platform.Dispatcher);
            Element Element(string id) => Find(host.Root.RootElement, id) ?? throw new InvalidOperationException("Missing " + id);
            void Click(string id)
            {
                host.Root.Input.DispatchClick(Element(id));
                platform.RunFrame();
            }
            using var handler = new DelayedHandler();
            using var latestHandler = new DelayedHandler();
            var viewer = new DemoBrowser(new HttpClient(handler));
            window.Show();
            host.Mount(viewer);
            platform.RunFrame();

            void Pump(Func<bool> complete)
            {
                var deadline = Environment.TickCount64 + 3000;
                while (!complete() && Environment.TickCount64 < deadline)
                {
                    platform.RunFrame();
                    Thread.Sleep(1);
                }
                platform.RunFrame();
                Check(complete(), "WebView async state completed");
            }

            viewer.SwitchRenderingEngine();
            platform.RunFrame();
            Check(viewer.UsesWebView && viewer.WebViewController.State == WebViewState.Ready,
                "WebView attaches and initializes");
            var initialInstance = backend.Instances[^1];
            Check(initialInstance.LoadedHtml.Any(page => page.Html == DemoPage1.Content),
                "switch loads current local HTML into WebView");
            var webViewElement = Find(host.Root.RootElement, "browser-webview") as NativeViewHostElement
                ?? throw new InvalidOperationException("Missing browser WebView native host.");
            Check(webViewElement.Snapshot is null, "WebView starts with native presentation");
            Click("common-sites");
            Pump(() => webViewElement.Snapshot is not null && webViewElement.IsOccludedByOverlay &&
                webViewElement.LastSubmittedLayout is { IsVisible: false });
            var anchor = Element("common-sites").GetBoundingClientRect();
            var menuBounds = (Find(host.Root.RootElement, "browser-sites-menu") ??
                throw new InvalidOperationException("Missing sites menu.")).GetBoundingClientRect();
            Check(Math.Abs(menuBounds.Right - anchor.Right) <= 2 && Math.Abs(menuBounds.Y - anchor.Bottom) <= 2,
                "sites menu aligns to the right of anchor");
            window.Resize(new Size(760, 720), 1);
            platform.RunFrame();
            anchor = Element("common-sites").GetBoundingClientRect();
            menuBounds = (Find(host.Root.RootElement, "browser-sites-menu") ??
                throw new InvalidOperationException("Missing sites menu after resize.")).GetBoundingClientRect();
            Check(Math.Abs(menuBounds.Right - anchor.Right) <= 2 && Math.Abs(menuBounds.Y - anchor.Bottom) <= 2,
                "sites menu remains aligned after resize");
            Click("common-sites");
            Pump(() => webViewElement.Snapshot is null && !webViewElement.IsOccludedByOverlay &&
                webViewElement.LastSubmittedLayout is { IsVisible: true });

            var local = viewer.Document;
            Click("browser-engine");
            Check(!viewer.UsesWebView && viewer.Document == local && Element("html5-scroll-track").GetBoundingClientRect().Height > 0,
                "restoring a local page rebuilds its scrollbar");

            backend = new HeadlessWebViewBackend { DeferInitialization = true };
            WebViewRegistry.RegisterDefault(backend);
            host.Root.Unmount();
            viewer = new DemoBrowser(new HttpClient(latestHandler));
            host.Mount(viewer);
            platform.RunFrame();
            viewer.SwitchRenderingEngine();
            platform.RunFrame();
            Check(viewer.UsesWebView && backend.PendingInitializationCount == 1,
                "WebView attaches and defers initialization");
            ClickSite("common-sites");
            ClickSite("browser-site-0");
            Check(viewer.Address == "https://www.cnblogs.com/" && viewer.WebViewController.State == WebViewState.Initializing,
                "site selection queues navigation while initializing");
            Check(viewer.Navigate("https://example.invalid/latest"), "latest pending URL accepted");
            var addressBar = Element("address-bar");
            addressBar.Focus();
            platform.RunFrame();
            window.SendKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.KeyA, KeyModifiers.Control, false, 0,
                TimeSpan.FromMilliseconds(20)));
            host.Root.Input.DispatchTextInput("javascript:alert(1)");
            platform.RunFrame();
            backend.CompleteNextInitialization();
            Pump(() => viewer.WebViewController.State == WebViewState.Ready);
            var instance = backend.Instances[^1];
            Check(instance.NavigatedUris.Count == 1 && instance.NavigatedUris[0].AbsoluteUri == "https://example.invalid/latest",
                "latest pending navigation wins");

            Check(viewer.Navigate("about:blank") && viewer.UsesWebView, "about blank retains system engine");
            platform.RunFrame();
            Check(instance.LoadedHtml.Any(page => page.Html.Contains("<!doctype html>", StringComparison.Ordinal)),
                "about blank loads local HTML in WebView");
            viewer.SwitchRenderingEngine();
            platform.RunFrame();
            using var expectedBlank = HtmlDocument.Parse("<!doctype html><html><body></body></html>");
            Check(!viewer.UsesWebView && viewer.Address == "about:blank" &&
                viewer.Document?.NodeCount == expectedBlank.NodeCount, "blank page remains blank after switching to custom engine");
            viewer.SwitchRenderingEngine();
            platform.RunFrame();

            Check(viewer.Navigate("https://example.invalid/cancel"), "system engine navigation accepted");
            Check(viewer.UsesWebView, "system engine remains selected for navigation");
            Element("address-bar").Focus();
            window.SendKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.KeyA, KeyModifiers.Control, false, 0,
                TimeSpan.FromMilliseconds(40)));
            host.Root.Input.DispatchTextInput("javascript:alert(1)");
            platform.RunFrame();
            Check(viewer.Address == "javascript:alert(1)", "unsubmitted address draft is editable");
            viewer.SwitchRenderingEngine();
            platform.RunFrame();
            Check(!viewer.UsesWebView, "switch returns to custom engine");
            Check(viewer.Address == "https://example.invalid/cancel" && latestHandler.Pending.Count == 1,
                "switch to custom engine loads current URL");
            Check(viewer.Navigate("about:blank") && !viewer.UsesWebView, "local blank page cancels custom-engine GET");
            var blankDocument = viewer.Document;
            latestHandler.Pending[0].SetResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<div id='external'>late</div>")
            });
            for (int i = 0; i < 20; i++) { platform.RunFrame(); Thread.Sleep(1); }
            Check(ReferenceEquals(blankDocument, viewer.Document) && viewer.Address == "about:blank",
                "cancelled GET ignores late response");

            host.Dispose();

            var failedBackend = new HeadlessWebViewBackend
            {
                SimulatedFailure = WebViewFailureReason.RuntimeNotFound,
                SimulatedFailureMessage = "fixture runtime missing"
            };
            WebViewRegistry.RegisterDefault(failedBackend);
            var failedPlatform = new HeadlessPlatform();
            using var failedWindow = (HeadlessWindow)failedPlatform.CreateWindow(new WindowOptions { Size = new Size(980, 720) });
            failedWindow.NativeViewHostManager.Enabled = true;
            using var failedRenderBackend = new SoftwareRenderBackend();
            using var failedHost = new UIHost(failedWindow, failedRenderBackend, new TestTextEngine(), failedPlatform.Dispatcher);
            using var failedHandler = new DelayedHandler();
            var failedViewer = new WebBrowser(new HttpClient(failedHandler));
            failedWindow.Show();
            failedHost.Mount(failedViewer);
            failedPlatform.RunFrame();
            failedViewer.SwitchRenderingEngine();
            PumpOn(failedPlatform, () => failedViewer.WebViewController.State == WebViewState.Failed);
            var status = Find(failedHost.Root.RootElement, "browser-status");
            Check(status?.TextContent.Contains("fixture runtime missing", StringComparison.Ordinal) == true,
                "initialization failure is exposed in status text");

            void ClickSite(string id)
            {
                var target = Find(host.Root.RootElement, id) ?? throw new InvalidOperationException("Missing " + id);
                host.Root.Input.DispatchClick(target);
                platform.RunFrame();
            }

            void PumpOn(HeadlessPlatform targetPlatform, Func<bool> complete)
            {
                var deadline = Environment.TickCount64 + 3000;
                while (!complete() && Environment.TickCount64 < deadline)
                {
                    targetPlatform.RunFrame();
                    Thread.Sleep(1);
                }
                targetPlatform.RunFrame();
                Check(complete(), "WebView initialization failure completed");
            }
        }
        finally
        {
            WebViewRegistry.Reset();
            if (previousBackend is not null) WebViewRegistry.RegisterDefault(previousBackend);
        }
    }

    private sealed class DelayedHandler : HttpMessageHandler
    {
        internal readonly List<TaskCompletionSource<HttpResponseMessage>> Pending = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var completion = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            Pending.Add(completion);
            return completion.Task;
        }
    }

    private static void TransportChecks()
    {
        using var handler = new FixtureHandler();
        using var http = new HttpClient(handler);
        var address = new Uri("https://example.invalid/");
        Check(WebBrowser.FetchPageAsync(http, address, CancellationToken.None).GetAwaiter().GetResult() == "<p>fixture</p>", "bounded HTTP response");
        handler.Mode = "redirect";
        Check(WebBrowser.FetchPageAsync(http, address, CancellationToken.None).GetAwaiter().GetResult() == "<p>fixture</p>", "relative redirect");
        handler.Mode = "forbidden";
        Check(WebBrowser.FetchPageAsync(http, address, CancellationToken.None).GetAwaiter().GetResult() == "<p>403</p>",
            "HTTP error pages keep their document body");
        foreach (string mode in new[] { "unsafe", "loop", "large", "failure" })
        {
            handler.Mode = mode;
            bool rejected = false;
            try { WebBrowser.FetchPageAsync(http, address, CancellationToken.None).GetAwaiter().GetResult(); }
            catch (Exception error) when (error is InvalidOperationException or HttpRequestException) { rejected = true; }
            Check(rejected, "reject response " + mode);
        }
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        bool cancelled = false;
        try { WebBrowser.FetchPageAsync(http, address, cancellation.Token).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { cancelled = true; }
        Check(cancelled, "cancelled request");
    }

    private sealed class FixtureHandler : HttpMessageHandler
    {
        internal string Mode = "ok";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Mode is "loop" or "unsafe" || Mode == "redirect" && request.RequestUri!.AbsolutePath == "/")
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri(Mode == "unsafe" ? "file:///C:/blocked" : Mode == "loop" ? "/" : "/next", UriKind.RelativeOrAbsolute);
                return Task.FromResult(redirect);
            }
            if (Mode == "failure") throw new HttpRequestException("Fixture transport failure");
            var response = new HttpResponseMessage(Mode == "forbidden" ? HttpStatusCode.Forbidden : HttpStatusCode.OK)
            {
                Content = new StringContent(Mode == "forbidden" ? "<p>403</p>" : "<p>fixture</p>")
            };
            // Exercise the host's current header limit without allocating a 64 MiB payload.
            if (Mode == "large") response.Content.Headers.ContentLength = HtmlHostResponse.MaxResourceBytes + 1L;
            return Task.FromResult(response);
        }
    }

    internal static Element? Find(Element parent, string id)
    {
        if (parent.Id == id) return parent;
        foreach (var child in parent.Children)
            if (Find(child, id) is { } found) return found;
        return null;
    }
}
