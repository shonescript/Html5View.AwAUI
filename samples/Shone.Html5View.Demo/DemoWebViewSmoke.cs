using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Imaging;
using AwAUI.Platform;
using AwAUI.UI;
using AwAUI.WebView;

namespace Shone.Html5;

internal sealed class DemoWebViewSmoke : IDisposable
{
    private const string Html = """
        <!doctype html><html><head><meta charset="utf-8"><title>WebView switch check</title>
        <style>html,body{margin:0;background:#ffffff}#marker{width:160px;height:120px;background:#1464b4}</style>
        </head><body><div id="marker"></div><p id="result">WebView switch PASS</p></body></html>
        """;
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _server;
    private readonly List<Task> _requests = [];
    private readonly string _address;

    internal DemoWebViewSmoke()
    {
        _listener.Start();
        _address = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/fixture";
        _server = ServeAsync();
    }

    internal bool Passed { get; private set; }

    internal ShoneBrowser CreateBrowser() => new()
    {
        Sites = [_address],
        SiteLabels = ["本地 WebView 回归页"]
    };

    internal async Task RunAsync(ShoneBrowser browser, Window window)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var ct = deadline.Token;
        var controller = browser.WebViewController;
        var navigation = Channel.CreateUnbounded<WebNavigationCompletedEventArgs>();
        var dispatcher = window.Host?.Dispatcher ?? throw new InvalidOperationException("Missing dispatcher.");
        void Navigated(WebNavigationCompletedEventArgs result) => navigation.Writer.TryWrite(result);
        void Failed(WebViewInitializationFailedEventArgs error) =>
            navigation.Writer.TryComplete(new InvalidOperationException(error.Reason + " " + error.Message));
        controller.NavigationCompleted += Navigated;
        controller.InitializationFailed += Failed;
        int timestamp = 0;

        Task<T> OnUi<T>(Func<T> action)
        {
            var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            dispatcher.Post(() =>
            {
                try { completion.TrySetResult(action()); }
                catch (Exception error) { completion.TrySetException(error); }
            });
            return completion.Task.WaitAsync(ct);
        }
        async Task ClickAsync(string id)
        {
            while (!await OnUi(() =>
            {
                var element = Find(window.Host!.Root.RootElement, id);
                if (element == null) return false;
                var bounds = element.GetBoundingClientRect();
                if (bounds.Width <= 0 || bounds.Height <= 0) return false;
                var point = new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
                var hit = window.Host.Pipeline.HitTest(point);
                while (hit != null && !ReferenceEquals(hit, element)) hit = hit.Parent;
                if (hit == null) throw new InvalidOperationException("Pointer cannot reach " + id);
                window.Host.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1, point,
                    PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, TimeSpan.FromMilliseconds(timestamp += 20)));
                window.Host.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1, point,
                    PointerButtons.Left, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(timestamp += 20)));
                return true;
            }).ConfigureAwait(false))
                await Task.Delay(15, ct).ConfigureAwait(false);
        }
        async Task NativeVisibilityAsync(bool visible)
        {
            while (!await OnUi(() => Find(window.Host!.Root.RootElement, "browser-webview") is NativeViewHostElement native &&
                native.LastSubmittedLayout?.IsVisible == visible &&
                (visible ? !native.IsOccludedByOverlay && native.Snapshot == null : native.IsOccludedByOverlay && native.Snapshot != null))
                .ConfigureAwait(false))
                await Task.Delay(15, ct).ConfigureAwait(false);
        }
        async Task LoadedAsync()
        {
            var result = await navigation.Reader.ReadAsync(ct).ConfigureAwait(false);
            if (!result.IsSuccess) throw new InvalidOperationException("WebView navigation failed " + result.ErrorMessage);
        }
        async Task VerifyPageAsync(string snapshotName)
        {
            var script = await OnUi(() => controller.EvaluateScriptAsync(
                "document.getElementById('result')?.textContent", ct)).ConfigureAwait(false);
            var result = await script.ConfigureAwait(false);
            if (!result.Succeeded || result.JsonResult != "\"WebView switch PASS\"")
                throw new InvalidOperationException("WebView fixture content missing " + result.JsonResult);
            var capture = await OnUi(() => controller.CaptureSnapshotAsync(ct)).ConfigureAwait(false);
            using var bitmap = await capture.ConfigureAwait(false)
                ?? throw new InvalidOperationException("WebView returned no snapshot.");
            if (bitmap.Width < 200 || bitmap.Height < 150 ||
                !bitmap.GetPixel(20, 20).Equals(Color.Parse("#1464b4")) ||
                !bitmap.GetPixel(bitmap.Width - 10, 20).Equals(Color.White))
                throw new InvalidOperationException("WebView snapshot is blank or has incorrect fixture pixels.");
            var output = Path.Combine("artifacts", "browser-shell");
            Directory.CreateDirectory(output);
            PngCodec.Save(bitmap, Path.Combine(output, snapshotName));
        }

        try
        {
            await ClickAsync("common-sites").ConfigureAwait(false);
            await ClickAsync("browser-site-0").ConfigureAwait(false);
            await ClickAsync("browser-engine").ConfigureAwait(false);
            await LoadedAsync().ConfigureAwait(false);
            await VerifyPageAsync("webview-first.png").ConfigureAwait(false);

            await OnUi(() => browser.Navigate("about:blank")).ConfigureAwait(false);
            await LoadedAsync().ConfigureAwait(false);
            if (!await OnUi(() => browser.UsesWebView).ConfigureAwait(false))
                throw new InvalidOperationException("Blank navigation changed the selected engine.");
            await ClickAsync("common-sites").ConfigureAwait(false);
            await NativeVisibilityAsync(false).ConfigureAwait(false);
            await ClickAsync("browser-site-0").ConfigureAwait(false);
            await LoadedAsync().ConfigureAwait(false);
            await NativeVisibilityAsync(true).ConfigureAwait(false);
            await VerifyPageAsync("webview-second.png").ConfigureAwait(false);

            var previousDocument = await OnUi(() => browser.Document).ConfigureAwait(false);
            await ClickAsync("browser-engine").ConfigureAwait(false);
            while (!await OnUi(() => !browser.UsesWebView && browser.Document != null &&
                !ReferenceEquals(previousDocument, browser.Document) &&
                browser.Document.GetText("result") == "WebView switch PASS").ConfigureAwait(false))
                await Task.Delay(15, ct).ConfigureAwait(false);
            await ClickAsync("browser-engine").ConfigureAwait(false);
            await LoadedAsync().ConfigureAwait(false);
            await VerifyPageAsync("webview-remount.png").ConfigureAwait(false);
            await ClickAsync("g3-demo-page").ConfigureAwait(false);
            if (!await OnUi(() => !browser.UsesWebView && browser.Document?.GetText("count") == "00").ConfigureAwait(false))
                throw new InvalidOperationException("Local Demo page did not restore the custom engine.");
            File.WriteAllText(Path.Combine("artifacts", "browser-shell", "webview-smoke.txt"),
                "PASS. Native WebView2 initialized, pointer-selected loopback site loaded, DOM and marker pixels verified, blank navigation preserved engine, menu froze and restored native view, URL returned to custom engine, WebView remounted, local Demo restored.\n");
            Passed = true;
        }
        catch (Exception error)
        {
            var output = Path.Combine("artifacts", "browser-shell");
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, "webview-smoke.txt"), error.ToString());
        }
        finally
        {
            dispatcher.Post(() =>
            {
                controller.NavigationCompleted -= Navigated;
                controller.InitializationFailed -= Failed;
                window.Close();
            });
        }
    }

    private async Task ServeAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                _requests.Add(ServeClientAsync(client));
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (SocketException) when (_stop.IsCancellationRequested) { }
    }

    private async Task ServeClientAsync(TcpClient client)
    {
        using (client)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var ct = timeout.Token;
            try
            {
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, false, leaveOpen: true);
                int size = 0;
                while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { Length: > 0 } line)
                {
                    size += line.Length;
                    if (size > 8192) throw new InvalidDataException("Loopback request headers exceed test budget.");
                }
                byte[] body = Encoding.UTF8.GetBytes(Html);
                byte[] headers = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(headers, ct).ConfigureAwait(false);
                await stream.WriteAsync(body, ct).ConfigureAwait(false);
            }
            // Switching engines cancels the custom engine's in-flight HTTP request.
            catch (IOException) { }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }
    }

    private static Element? Find(Element element, string id)
    {
        if (element.Id == id) return element;
        foreach (var child in element.Children)
            if (Find(child, id) is { } result) return result;
        return null;
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
        _server.GetAwaiter().GetResult();
        Task.WhenAll(_requests).GetAwaiter().GetResult();
        _stop.Dispose();
    }
}
