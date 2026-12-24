using System.Net;
using AwAUI;
using AwAUI.Headless;
using AwAUI.Imaging;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;

namespace Shone.Html5;

internal static class BrowserShellChecks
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
        var viewer = new ShoneBrowser();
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
        ClickPage("change");
        Check(viewer.Document.GetText("count") == "01", "pointer click below toolbar");
        ClickUi("browser-engine");
        Check(viewer.UsesWebView, "switch to WebView");
        ClickUi("g3-demo-page");
        Check(!viewer.UsesWebView && viewer.Document!.GetText("count") == "00", "demo returns to custom engine");
        for (int i = 0; i < 3; i++)
        {
            var previous = viewer.Document;
            ClickUi("demo-page");
            Check(!ReferenceEquals(previous, viewer.Document) && viewer.Address == "demo:DemoPage", "replace document");
            ClickPage("next");
            Check(viewer.Document!.GetText("details").Contains("1"), "G2 pointer interaction after replacement");
            ClickUi("g3-demo-page");
            ClickPage("change");
            Check(viewer.Document!.GetText("count") == "01", "G3 pointer interaction after replacement");
        }
        var current = viewer.Document;
        ClickUi("common-sites");
        Check(Find(host.Root.RootElement, "browser-sites-menu") != null, "open sites");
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
        Check(viewer.Address == "about:blank" && !ReferenceEquals(current, viewer.Document) &&
            Find(host.Root.RootElement, "browser-sites-menu") == null, "select site and close menu");
        var blank = viewer.Document;
        Element("address-bar").Focus();
        window.SendKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.KeyA, KeyModifiers.Control, false, 0, TimeSpan.FromMilliseconds(timestamp += 20)));
        host.Root.Input.DispatchTextInput("about:blank");
        platform.RunFrame();
        window.SendKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.Enter, KeyModifiers.None, false, 0, TimeSpan.FromMilliseconds(timestamp += 20)));
        platform.RunFrame();
        Check(viewer.Address == "about:blank" && !ReferenceEquals(blank, viewer.Document), "editable address submits with Enter");
        ClickUi("g3-demo-page");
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
        ClickPage("change");
        Check(viewer.Document.GetText("count") == "02", "wrapped toolbar and scrolled page interaction");
        PngCodec.Save(window.Framebuffer!, Path.Combine(output, "narrow.png"));
        viewer.LoadUntrustedHtml("<body><div id='external'>inert</div><script>document.getElementById('external').textContent='executed'</script></body>");
        platform.RunFrame();
        Check(viewer.Document!.GetText("external") == "inert", "external scripts remain disabled");
        TransportChecks();
        HostNavigationChecks();
        Console.WriteLine("Browser shell PASS. Pointer input, engine and document switching, toolbar wrapping, sites, zoom, scrolling and navigation policy.");
    }

    private static void HostNavigationChecks()
    {
        var platform = new HeadlessPlatform();
        using var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Size = new Size(980, 720) });
        using var backend = new SoftwareRenderBackend();
        using var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher);
        using var handler = new DelayedHandler();
        var viewer = new ShoneBrowser(new HttpClient(handler));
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
            Content = new StringContent("<div id='external'>" + text + "</div><script>document.getElementById('external').textContent='executed'</script>")
        });
        Submit("first");
        Complete(0, "first");
        var original = viewer.Document;
        Pump(() => !ReferenceEquals(original, viewer.Document));
        Check(viewer.Document!.GetText("external") == "first", "host loads external HTML without scripts");
        Submit("stale");
        Submit("latest");
        Complete(2, "latest");
        original = viewer.Document;
        Pump(() => !ReferenceEquals(original, viewer.Document));
        Check(viewer.Document!.GetText("external") == "latest", "latest navigation wins");
        Complete(1, "stale");
        for (int i = 0; i < 20; i++) { platform.RunFrame(); Thread.Sleep(1); }
        Check(viewer.Document.GetText("external") == "latest", "late response ignored");
        Submit("cancelled");
        host.Root.Input.DispatchClick(Find(host.Root.RootElement, "g3-demo-page")!);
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
        Check(ShoneBrowser.FetchPageAsync(http, address, CancellationToken.None).GetAwaiter().GetResult() == "<p>fixture</p>", "bounded HTTP response");
        handler.Mode = "redirect";
        Check(ShoneBrowser.FetchPageAsync(http, address, CancellationToken.None).GetAwaiter().GetResult() == "<p>fixture</p>", "relative redirect");
        foreach (string mode in new[] { "unsafe", "loop", "large", "failure" })
        {
            handler.Mode = mode;
            bool rejected = false;
            try { ShoneBrowser.FetchPageAsync(http, address, CancellationToken.None).GetAwaiter().GetResult(); }
            catch (Exception error) when (error is InvalidOperationException or HttpRequestException) { rejected = true; }
            Check(rejected, "reject response " + mode);
        }
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        bool cancelled = false;
        try { ShoneBrowser.FetchPageAsync(http, address, cancellation.Token).GetAwaiter().GetResult(); }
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
            var response = new HttpResponseMessage(Mode == "failure" ? HttpStatusCode.Forbidden : HttpStatusCode.OK)
            {
                Content = Mode == "large" ? new ByteArrayContent(new byte[2_000_001]) : new StringContent("<p>fixture</p>")
            };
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
