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
    int? VisibleTextLength, string? DataResult, string? Error, string? Snapshot, string? ReportText,
    double? DevicePixelRatio, NavigationTrace Navigation, Dictionary<string, double>? CapturedScrollY);

internal sealed record ScrollStep(string Name, float Y);

/// <summary>Captures WebView2 baselines for the same site list used by SiteCompare.</summary>
internal static partial class SitesProbe
{
    internal static string? ListPath, Output;
    internal static List<ScrollStep> ScrollPlan = [];
    internal static int WaitMs = 2500, NavTimeoutMs = 12000;
    private static TaskCompletionSource? _initialReady;

    internal static (WebView View, Window Window)? Create()
    {
        if (ListPath is null) return null;
        if (NavTimeoutMs is < 1 or > 300_000) throw new ArgumentOutOfRangeException(nameof(NavTimeoutMs));
        if (WaitMs is < 0 or > 300_000) throw new ArgumentOutOfRangeException(nameof(WaitMs));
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
            OnNavigationCompleted = e =>
            {
                if (e.IsSuccess) _initialReady?.TrySetResult();
                else _initialReady?.TrySetException(new InvalidOperationException($"Initial navigation failed ({e.PlatformErrorCode}) {e.ErrorMessage}"));
            },
            OnNewWindowRequested = e => e.Handled = true,
            OnPermissionRequested = e => e.Decision = WebPermissionDecision.Deny,
            OnDownloadRequested = e => e.Cancel = true,
            OnInitializationFailed = e => _initialReady?.TrySetException(new InvalidOperationException($"WebView2 initialization failed ({e.Reason}) {e.Message}"))
        };
        var window = new Window(new WindowOptions
        {
            Title = "Shone.Html5View · WebView2 site baseline",
            Size = new Size(1280, 900), Resizable = false, ShowActivated = false,
            Decorations = WindowDecorations.None, MinWidth = 1280, MinHeight = 900
        }) { Content = view };
        return (view, window);
    }

    internal static async Task<int> RunAsync(Window window, WebView view, CancellationToken ct)
    {
        var controller = view.EffectiveController;
        var output = Output ?? Path.Combine(Environment.CurrentDirectory, "artifacts", "webview-sites");
        var sites = JsonSerializer.Deserialize<SiteProbeEntry[]>(await File.ReadAllTextAsync(ListPath!, ct),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
        try { await _initialReady!.Task.WaitAsync(TimeSpan.FromSeconds(15), ct); }
        catch (TimeoutException) { throw new TimeoutException($"WebView2 startup exceeded 15000 ms (state {controller.State})."); }
        var results = new List<SiteProbeResult>(sites.Length);
        string metrics = """
            (()=>{try{return JSON.stringify({
              url: location.href, title: document.title, dpr: window.devicePixelRatio,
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
            double? dpr = null;
            var navigation = new NavigationTrace();
            Dictionary<string, double>? offsets = ScrollPlan.Count == 0 ? null : [];
            string stage = "navigation";
            try
            {
                var target = new Uri(site.Url, UriKind.Absolute);
                await NavigateAsync(window, controller, target, navigation, NavTimeoutMs, ct);
                stage = "settling";
                await Task.Delay(WaitMs, ct);
                stage = "reading browser metrics";
                var eval = await EvaluateAsync(window, controller, metrics, ct);
                if (!eval.Ok || eval.Json is null) throw new InvalidOperationException(eval.Error ?? "Empty script response.");
                using var outer = JsonDocument.Parse(eval.Json);
                using var doc = outer.RootElement.ValueKind == JsonValueKind.String
                    ? JsonDocument.Parse(outer.RootElement.GetString()!)
                    : outer;
                var root = doc.RootElement;
                if (root.TryGetProperty("error", out var scriptError)) throw new InvalidDataException(scriptError.GetString());
                dpr = root.TryGetProperty("dpr", out var ratio) && ratio.TryGetDouble(out var value) ? value : null;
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
                if (target.IsFile && !SameFile(target, finalUrl))
                    throw new InvalidDataException($"Local document changed before capture ({finalUrl}).");
                stage = "capturing viewport";
                string initial = Path.GetFullPath(Path.Combine(output, SafeName(site.Name) + ".png"));
                await SaveSnapshotAsync(controller, initial, ct);
                snapshot = initial;
                foreach (var step in ScrollPlan)
                {
                    stage = "scrolling to " + step.Name;
                    string script = "window.scrollTo(0," + step.Y.ToString(CultureInfo.InvariantCulture) + ")";
                    var scrolled = await EvaluateAsync(window, controller, script, ct);
                    if (!scrolled.Ok) throw new InvalidOperationException(scrolled.Error);
                    await Task.Delay(120, ct);
                    var position = await EvaluateAsync(window, controller, "window.scrollY", ct);
                    if (!position.Ok || !double.TryParse(position.Json, NumberStyles.Float, CultureInfo.InvariantCulture, out var y) || !double.IsFinite(y))
                        throw new InvalidDataException(position.Error ?? "Failed to measure scroll position.");
                    stage = "capturing " + step.Name;
                    string path = Path.Combine(output, SafeName(site.Name) + "-" + SafeName(step.Name) + ".png");
                    await SaveSnapshotAsync(controller, path, ct);
                    offsets![step.Name] = y;
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                error = stage + " failed (" + ex.GetBaseException().Message + ")";
                try { await NavigateAsync(window, controller, new Uri("about:blank"), new NavigationTrace(), 3000, ct); }
                catch (Exception reset) when (!ct.IsCancellationRequested) { navigation.ResetError = reset.GetBaseException().Message; }
            }
            results.Add(new(site.Name, site.Url, finalUrl, title, elements, images, scripts, stylesheets, height, visibleText,
                dataResult, error, snapshot, reportText, dpr, navigation, offsets));
            Console.WriteLine($"{site.Name,-12} {error ?? "ok"} final={finalUrl} elements={elements} text={visibleText} h={height} report={reportText?.Length ?? 0} snapshot={snapshot}");
        }
        string report = Path.Combine(output, "report.json");
        await File.WriteAllTextAsync(report, JsonSerializer.Serialize(new
        {
            createdUtc = DateTimeOffset.UtcNow,
            viewport = new { width = 1280, height = 900 },
            waitMs = WaitMs,
            navigationTimeoutMs = NavTimeoutMs,
            sites = results
        }, new JsonSerializerOptions { WriteIndented = true }), ct);
        Console.WriteLine("WebView2 report: " + Path.GetFullPath(report));
        return results.Any(site => site.Error != null) ? 1 : 0;
    }

    private static async Task SaveSnapshotAsync(WebViewController controller, string path, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            using var image = await controller.CaptureSnapshotAsync(limit.Token).ConfigureAwait(false);
            if (image == null) throw new InvalidDataException("WebView2 returned no snapshot.");
            PngCodec.Save(image, Path.GetFullPath(path));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("WebView2 snapshot exceeded 10000 ms.");
        }
    }

    private static async Task<(bool Ok, string? Json, string? Error)> EvaluateAsync(Window window, WebViewController controller,
        string expression, CancellationToken ct, bool useNavigationDeadline = false)
    {
        using var limit = useNavigationDeadline ? null : CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit?.CancelAfter(TimeSpan.FromSeconds(10));
        var token = limit?.Token ?? ct;
        var result = new TaskCompletionSource<(bool, string?, string?)>(TaskCreationOptions.RunContinuationsAsynchronously);
        void run() => _ = EvaluateOnUiAsync();
        async Task EvaluateOnUiAsync()
        {
            try
            {
                token.ThrowIfCancellationRequested();
                var eval = await controller.EvaluateScriptAsync(expression, token).ConfigureAwait(false);
                result.TrySetResult((eval.Succeeded, eval.JsonResult, eval.ErrorMessage));
            }
            catch (Exception ex) { result.TrySetException(ex); }
        }
        if (window.Host?.Dispatcher is { } dispatcher) dispatcher.Post(run);
        else run();
        try { return await result.Task.WaitAsync(token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("WebView2 script evaluation exceeded 10000 ms.");
        }
    }

    private static string SafeName(string value) =>
        string.Concat(value.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
}
