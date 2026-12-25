using System.Globalization;
using System.Text.Json;
using AwAUI;
using AwAUI.Desktop;
using AwAUI.Imaging;
using AwAUI.Platform;
using AwAUI.UI;
using AwAUI.WebView;
using AwAUI.WebView.Win32;

namespace Shone.Html5;

internal sealed record SiteProbeEntry(string Name, string Url);

internal sealed record SiteProbeResult(string Name, string Url, string? FinalUrl, string? Title,
    int? Elements, int? Images, int? Scripts, int? Stylesheets, float? ContentHeight,
    int? VisibleTextLength, string? DataResult, string? Error, string? Snapshot, string? ReportText = null);

internal sealed record ScrollStep(string Name, float Y);

/// <summary>Captures WebView2 baselines for the same site list used by SiteCompare.</summary>
internal static class SitesProbe
{
    internal static string? ListPath, Output;
    internal static List<ScrollStep> ScrollPlan = [];
    internal static int WaitMs = 2500, NavTimeoutMs = 12000;
    private static TaskCompletionSource? _initialReady;

    internal static (WebView View, Window Window)? Create()
    {
        if (ListPath is null) return null;
        Directory.CreateDirectory(Output ?? Path.Combine(Environment.CurrentDirectory, "artifacts", "webview-sites"));
        _initialReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var view = new WebView
        {
            Backend = new Win32WebViewBackend(),
            Width = 1280, Height = 900,
            CreationOptions = new WebViewCreationOptions
            {
                ProfileDirectory = Path.Combine(AppContext.BaseDirectory, "SitesProbe.WebView2"),
                IsIncognito = true, EnableDevTools = false
            },
            Html = "<!doctype html><html><body></body></html>",
            OnNavigationCompleted = e => _initialReady?.TrySetResult(),
            OnNewWindowRequested = e => e.Handled = true,
            OnPermissionRequested = e => e.Decision = WebPermissionDecision.Deny,
            OnDownloadRequested = e => e.Cancel = true,
            OnInitializationFailed = e => Fail($"WebView2 initialization: {e.Reason} {e.Message}")
        };
        var window = new Window(new WindowOptions
        {
            Title = "Shone.Html5View · WebView2 site baseline",
            Size = new Size(1280, 900), Resizable = false, ShowActivated = false,
            Decorations = WindowDecorations.None, MinWidth = 1280, MinHeight = 900
        }) { Content = view };
        return (view, window);
    }

    private static void Fail(string message) => Console.Error.WriteLine("WebView2 sites probe: " + message);

    internal static async Task RunAsync(Window window, WebView view, CancellationToken ct)
    {
        var output = Output ?? Path.Combine(Environment.CurrentDirectory, "artifacts", "webview-sites");
        var sites = JsonSerializer.Deserialize<SiteProbeEntry[]>(await File.ReadAllTextAsync(ListPath!, ct),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
        await _initialReady!.Task.WaitAsync(TimeSpan.FromSeconds(15), ct);
        var dispatcher = window.Host?.Dispatcher;
        var controller = view.EffectiveController;
        var results = new List<SiteProbeResult>(sites.Length);
        string metrics = """
            (()=>{try{return JSON.stringify({
              url: location.href, title: document.title,
              elements: document.querySelectorAll('*').length,
              images: document.images.length,
              scripts: document.scripts.length,
              stylesheets: document.styleSheets.length,
              contentHeight: Math.max(document.body? document.body.scrollHeight : 0, document.documentElement? document.documentElement.scrollHeight : 0),
              visibleTextLength: (document.body?.innerText || '').trim().length,
              dataResult: document.body? document.body.getAttribute('data-result') : null,
              reportText: (document.getElementById('report')||document.getElementById('report-escaped')||{}).textContent || null
            })}catch(e){return JSON.stringify({error:String(e)})}})()
            """;
        foreach (var site in sites)
        {
            string? error = null, snapshot = null, finalUrl = null, title = null;
            int? elements = null, images = null, scripts = null, stylesheets = null, visibleText = null;
            string? dataResult = null, reportText = null;
            float? height = null;
            try
            {
                var attempt = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
                view.OnNavigationCompleted += onDone;
                void onDone(WebNavigationCompletedEventArgs e) =>
                    attempt.TrySetResult(e.IsSuccess ? null : $"Navigation failed: {e.PlatformErrorCode} {e.ErrorMessage}");
                try
                {
                    void start() => controller.Navigate(new Uri(site.Url));
                    if (dispatcher is not null) dispatcher.Post(start);
                    else start();
                    error = await attempt.Task.WaitAsync(TimeSpan.FromMilliseconds(NavTimeoutMs), ct);
                    if (error is null)
                    {
                        await Task.Delay(WaitMs, ct);
                        using var bitmap = await controller.CaptureSnapshotAsync(ct).ConfigureAwait(false);
                        if (bitmap is not null)
                        {
                            snapshot = Path.GetFullPath(Path.Combine(output, SafeName(site.Name) + ".png"));
                            PngCodec.Save(bitmap, snapshot);
                        }
                        if (ScrollPlan is { Count: > 0 })
                        {
                            foreach (var step in ScrollPlan)
                            {
                                string script = "window.scrollTo(0," + step.Y.ToString(CultureInfo.InvariantCulture) + ")";
                                await EvaluateAsync(window, controller, script, ct).ConfigureAwait(false);
                                await Task.Delay(120, ct);
                                using var shot = await controller.CaptureSnapshotAsync(ct).ConfigureAwait(false);
                                if (shot is null) continue;
                                string path = Path.Combine(output, SafeName(site.Name) + "-" + SafeName(step.Name) + ".png");
                                PngCodec.Save(shot, Path.GetFullPath(path));
                            }
                        }
                        var eval = await EvaluateAsync(window, controller, metrics, ct).ConfigureAwait(false);
                        if (eval.Ok && eval.Json is not null)
                        {
                            using var outer = JsonDocument.Parse(eval.Json);
                            using var doc = outer.RootElement.ValueKind == JsonValueKind.String
                                ? JsonDocument.Parse(outer.RootElement.GetString()!)
                                : outer;
                            var root = doc.RootElement;
                            finalUrl = root.TryGetProperty("url", out var u) ? u.GetString() : null;
                            title = root.TryGetProperty("title", out var t) ? t.GetString() : null;
                            elements = root.TryGetProperty("elements", out var n) && n.TryGetInt32(out var nv) ? nv : null;
                            images = root.TryGetProperty("images", out var i) && i.TryGetInt32(out var iv) ? iv : null;
                            scripts = root.TryGetProperty("scripts", out var s) && s.TryGetInt32(out var sv) ? sv : null;
                            stylesheets = root.TryGetProperty("stylesheets", out var st) && st.TryGetInt32(out var stv) ? stv : null;
                            height = root.TryGetProperty("contentHeight", out var h) && h.TryGetSingle(out var hv) ? hv : null;
                            visibleText = root.TryGetProperty("visibleTextLength", out var v) && v.TryGetInt32(out var vv) ? vv : null;
                            dataResult = root.TryGetProperty("dataResult", out var dr) ? dr.GetString() : null;
                            reportText = root.TryGetProperty("reportText", out var rt) ? rt.GetString() : null;
                        }
                        else error = "EvaluateScript failed: " + eval.Error;
                    }
                }
                catch (TimeoutException) { error = "Navigation timeout (12s)"; }
                catch (OperationCanceledException) { error = "Cancelled"; }
                catch (Exception ex) { error = ex.GetBaseException().Message; }
                finally
                {
                    view.OnNavigationCompleted -= onDone;
                    if (error is not null)
                    {
                        var reset = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        void onReset(WebNavigationCompletedEventArgs _) => reset.TrySetResult();
                        view.OnNavigationCompleted += onReset;
                        dispatcher?.Post(() => controller.Navigate(new Uri("about:blank")));
                        await reset.Task.WaitAsync(TimeSpan.FromSeconds(3), CancellationToken.None);
                        view.OnNavigationCompleted -= onReset;
                    }
                }
            }
            catch (Exception ex) { error = ex.GetBaseException().Message; }
            results.Add(new(site.Name, site.Url, finalUrl, title, elements, images, scripts, stylesheets, height, visibleText, dataResult, error, snapshot, reportText));
            Console.WriteLine($"{site.Name,-12} {error ?? "ok"} final={finalUrl} elements={elements} text={visibleText} h={height} report={reportText?.Length ?? 0} snapshot={snapshot}");
        }
        string report = Path.Combine(output, "report.json");
        await File.WriteAllTextAsync(report, JsonSerializer.Serialize(new
        {
            createdUtc = DateTimeOffset.UtcNow,
            viewport = new { width = 1280, height = 900 },
            waitMs = WaitMs,
            sites = results
        }, new JsonSerializerOptions { WriteIndented = true }), ct);
        Console.WriteLine("WebView2 report: " + Path.GetFullPath(report));
        window.Close();
    }

    private static async Task<(bool Ok, string? Json, string? Error)> EvaluateAsync(Window window, WebViewController controller, string expression, CancellationToken ct)
    {
        var result = new TaskCompletionSource<(bool, string?, string?)>(TaskCreationOptions.RunContinuationsAsynchronously);
        void run() => _ = EvaluateOnUiAsync();
        async Task EvaluateOnUiAsync()
        {
            try
            {
                var eval = await controller.EvaluateScriptAsync(expression).ConfigureAwait(false);
                result.TrySetResult((eval.Succeeded, eval.JsonResult, eval.ErrorMessage));
            }
            catch (Exception ex) { result.TrySetException(ex); }
        }
        if (window.Host?.Dispatcher is { } dispatcher) dispatcher.Post(run);
        else run();
        return await result.Task.WaitAsync(ct);
    }

    private static string SafeName(string value) =>
        string.Concat(value.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
}
