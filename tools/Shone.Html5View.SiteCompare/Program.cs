using System.Net;
using System.Text.Json;
using Jaunt;

namespace Shone.Html5.SiteCompare;

internal sealed record Site(string Name, string Url, string? SharedInterstitial = null);
internal sealed record SiteResult(string Name, string Url, string Status, int? HttpStatus, long ElapsedMs,
    int? Nodes, float? ContentHeight, string? Error, string? Html5ViewImage, string? DifferenceImage,
    StaticPageRenderer.Difference? PixelDifference, string? Evaluation = null,
    int? ResourceRequests = null, long? ResourceBytes = null, string? ScriptErrors = null,
    IReadOnlyList<LiveHost.LoadReport>? Loads = null, string? SharedInterstitial = null, string? HeightDiagnostic = null,
    string[]? SkippedShadowSheets = null);

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        string? listPath = null, baselineDirectory = null;
        bool dumpHtml = false;
        string? evaluate = null;
        bool setAddress = false, live = false, realFonts = false, profile = false;
        string output = Path.Combine(Environment.CurrentDirectory, "artifacts", "sitecompare");
        int width = 1280, height = 900;
        for (int i = 0; i < args.Length; i++)
        {
            string Value() => ++i < args.Length ? args[i] : throw new ArgumentException($"Missing value for {args[i - 1]}.");
            switch (args[i])
            {
                case "--sites": listPath = Value(); break;
                case "--baseline-dir": baselineDirectory = Value(); break;
                case "--output": output = Value(); break;
                case "--width": width = int.Parse(Value()); break;
                case "--height": height = int.Parse(Value()); break;
                case "--dump-html": dumpHtml = true; break;
                case "--eval": evaluate = Value(); break;
                case "--set-address": setAddress = true; break;
                case "--live": live = true; break;
                case "--real-fonts": realFonts = true; break;
                case "--profile": profile = true; break;
                case "--help": Usage(); return 0;
                default: Console.Error.WriteLine($"Unknown option {args[i]}."); Usage(); return 2;
            }
        }
        if (listPath is null) { Console.Error.WriteLine("An explicit --sites JSON file is required. Network requests are restricted to its HTTP(S) URLs."); Usage(); return 2; }
        if (width is < 1 or > 8192 || height is < 1 or > 8192) throw new ArgumentOutOfRangeException(nameof(width), "Viewport must be between 1 and 8192 pixels.");

        Site[] sites = JsonSerializer.Deserialize<Site[]>(await File.ReadAllTextAsync(listPath), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidDataException("Site list is empty or invalid.");
        if (sites.Length == 0 || sites.Length > 256) throw new InvalidDataException("Site list must contain 1 to 256 entries.");
        Directory.CreateDirectory(output);
        using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        var results = new List<SiteResult>(sites.Length);
        AwAUI.Text.TextEngine? textEngine = realFonts ? StaticPageRenderer.CreateTextEngine() : null;
        foreach (Site site in sites)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            string? image = null, diffImage = null, error = null;
            int? statusCode = null, nodes = null;
            float? contentHeight = null;
            StaticPageRenderer.Difference? difference = null;
            string status;
            string? evaluation = null;
            string? html = null;
            string? htmlPath = null;
            int? resourceRequests = null;
            string? heightDiagnostic = null;
            string[]? skippedSheets = null;
            long? resourceBytes = null;
            string? scriptErrors = null;
            IReadOnlyList<LiveHost.LoadReport>? loads = null;
            string? interstitial = string.IsNullOrWhiteSpace(site.SharedInterstitial) ? null : site.SharedInterstitial.Trim();
            string? compareAgainst = interstitial == null ? baselineDirectory : null;
            try
            {
                if (string.IsNullOrWhiteSpace(site.Name) || !Uri.TryCreate(site.Url, UriKind.Absolute, out Uri? uri) ||
                    uri.Scheme is not ("http" or "https") || uri.UserInfo.Length != 0)
                    throw new InvalidDataException("Only absolute HTTP(S) URLs without user info are allowed.");
                StaticPageRenderer.Result rendered;
                if (live)
                {
                    using var host = new LiveHost();
                    loads = host.Loads;
                    var page = await host.FetchPageAsync(uri, CancellationToken.None);
                    statusCode = page.Status;
                    html = page.Html;
                    string key = SafeName(site.Name);
                    if (dumpHtml)
                    {
                        htmlPath = Path.Combine(output, key + ".html");
                        await File.WriteAllTextAsync(htmlPath, html);
                    }
                    var errors = new List<string>();
                    (rendered, evaluation) = StaticPageRenderer.RenderLive(html, width, height,
                        doc => host.Configure(doc, doc.Address ?? page.Address, doc.Referrer),
                        doc => host.Pump(doc, CancellationToken.None),
                        evaluate, doc => doc.ScriptError += (source, failure) =>
                        {
                            if (errors.Count >= 8) return;
                            string detail = failure is JsException jsFailure
                                ? failure + "\nJS stack: " + jsFailure.JsStackTrace
                                : failure.ToString();
                            if (detail.Length > 4096) detail = detail[..4096] + "…";
                            errors.Add(source + ": " + detail);
                        }, textEngine, (doc, text) =>
                        {
                            heightDiagnostic = doc.Tree.DescribeExcessHeight();
                            skippedSheets = doc.SkippedShadowSheets.ToArray();
                            if (profile) PageProfile.Run(site.Name, doc, text, width, height);
                        });
                    resourceRequests = host.Requests;
                    resourceBytes = host.Bytes;
                    scriptErrors = errors.Count == 0 ? null : string.Join(" | ", errors.Take(8));
                    (image, diffImage, difference) = await SaveRenderAsync(site.Name, rendered, width, height, compareAgainst, output);
                    status = "rendered-live";
                }
                else
                {
                    using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead);
                    statusCode = (int)response.StatusCode;
                    if (response.StatusCode is >= HttpStatusCode.MovedPermanently and <= HttpStatusCode.TemporaryRedirect)
                        throw new InvalidDataException($"Redirect refused to preserve the explicit host allowlist. Location={response.Headers.Location}");
                    response.EnsureSuccessStatusCode();
                    if (response.Content.Headers.ContentLength is > 16 * 1024 * 1024) throw new InvalidDataException("Response exceeds the 16 MiB HTML budget.");
                    await using var stream = await response.Content.ReadAsStreamAsync();
                    using var memory = new MemoryStream();
                    byte[] buffer = new byte[32 * 1024];
                    while (true)
                    {
                        int read = await stream.ReadAsync(buffer);
                        if (read == 0) break;
                        if (memory.Length + read > 16 * 1024 * 1024) throw new InvalidDataException("Response exceeds the 16 MiB HTML budget.");
                        memory.Write(buffer, 0, read);
                    }
                    html = System.Text.Encoding.UTF8.GetString(memory.ToArray());
                    string key = SafeName(site.Name);
                    if (dumpHtml)
                    {
                        htmlPath = Path.Combine(output, key + ".html");
                        await File.WriteAllTextAsync(htmlPath, html);
                    }
                    rendered = StaticPageRenderer.Render(html, width, height, out evaluation, evaluate, setAddress ? site.Url : null, textEngine);
                    (image, diffImage, difference) = await SaveRenderAsync(site.Name, rendered, width, height, compareAgainst, output);
                    status = difference is null && compareAgainst is not null ? "baseline-missing" : "rendered-static-html";
                }
                nodes = rendered.Nodes;
                contentHeight = rendered.ContentHeight;
            }
            catch (Exception failure)
            {
                status = "failed";
                error = failure.ToString();
                if (error.Length > 8192) error = error[..8192] + "…";
                if (dumpHtml && html is not null)
                {
                    htmlPath = Path.Combine(output, SafeName(site.Name) + ".html");
                    await File.WriteAllTextAsync(htmlPath, html);
                }
            }
            timer.Stop();
            results.Add(new(site.Name, site.Url, status, statusCode, timer.ElapsedMilliseconds, nodes, contentHeight,
                error, image, diffImage, difference, evaluation, resourceRequests, resourceBytes, scriptErrors, loads, interstitial, heightDiagnostic, skippedSheets));
            if (loads is { Count: > 0 })
            {
                var final = loads[^1];
                Console.WriteLine($"load {site.Name} frames={final.Frames} stop={final.StopReason} resources={final.ResourcesComplete} stableFrames={final.StableFrames} complete={final.LoadComplete}");
            }
            Console.WriteLine($"{status} {site.Name} {site.Url} {timer.ElapsedMilliseconds}ms req={resourceRequests ?? 0} nodes={nodes} h={contentHeight?.ToString("F0")}{(evaluation is null ? "" : " eval=" + evaluation)}{(error is null ? "" : " ERR=" + error)}{(scriptErrors is null ? "" : " JS=" + scriptErrors)}");
        }

        string reportPath = Path.Combine(output, "report.json");
        var comparable = results.Where(site => site.SharedInterstitial == null && site.PixelDifference != null)
            .Select(site => site.PixelDifference!).ToArray();
        await File.WriteAllTextAsync(reportPath, JsonSerializer.Serialize(new
        {
            createdUtc = DateTimeOffset.UtcNow,
            viewport = new { width, height },
            mode = (live
                ? "Live host network: redirects, cookies, browser UA, charset detection, external scripts, stylesheets, images and fonts."
                : "static HTML source only. Scripts, redirects, cookies and external subresources are not executed or loaded.")
                + (realFonts ? " Real system fonts via AwAUI.Text.DefaultTextEngine." : " TestTextEngine placeholder glyphs."),
            browserBaselineDirectory = baselineDirectory,
            comparison = new
            {
                included = comparable.Length,
                sharedInterstitials = results.Count(site => site.SharedInterstitial != null),
                meanChangedRatio = comparable.Average(diff => (double?)diff.ChangedRatio),
                meanChannelError = comparable.Average(diff => (double?)diff.MeanAbsoluteChannelError)
            },
            sites = results
        }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"Report: {Path.GetFullPath(reportPath)}");
        return results.All(static result => result.Status != "failed") ? 0 : 1;
    }

    private static async Task<(string? Image, string? DiffImage, StaticPageRenderer.Difference? Difference)> SaveRenderAsync(
        string name, StaticPageRenderer.Result rendered, int width, int height, string? baselineDirectory, string output)
    {
        string key = SafeName(name);
        string imagePath = Path.Combine(output, key + ".ppm");
        StaticPageRenderer.WritePpm(imagePath, width, height, rendered.Rgb);
        string? diffImage = null;
        StaticPageRenderer.Difference? difference = null;
        string? baseline = baselineDirectory is null ? null : Path.Combine(baselineDirectory, key + ".ppm");
        if (baseline is not null && File.Exists(baseline))
        {
            var (bw, bh, reference) = StaticPageRenderer.ReadPpm(baseline);
            if (bw != width || bh != height) throw new InvalidDataException($"Browser baseline dimension is {bw}x{bh}, expected {width}x{height}.");
            byte[] pixels = new byte[reference.Length];
            difference = StaticPageRenderer.Compare(rendered.Rgb, reference, pixels);
            diffImage = Path.Combine(output, key + ".diff.ppm");
            StaticPageRenderer.WritePpm(diffImage, width, height, pixels);
        }
        return (Path.GetFullPath(imagePath), diffImage is null ? null : Path.GetFullPath(diffImage), difference);
    }

    private static string SafeName(string value)
    {
        string name = string.Concat(value.Select(static c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
        return name.Length is > 0 and <= 80 ? name : "site";
    }

    private static void Usage() => Console.WriteLine("Usage: Shone.Html5View.SiteCompare --sites sites.json [--baseline-dir browser-ppm-directory] [--output directory] [--width px] [--height px] [--dump-html] [--eval expression] [--set-address] [--live] [--real-fonts] [--profile]\nOptional site field SharedInterstitial names a confirmed interstitial on both sides. Its capture is kept and omitted from pixel metrics.");
}
