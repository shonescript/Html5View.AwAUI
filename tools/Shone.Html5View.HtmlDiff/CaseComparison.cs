using System.Text.Json;
using Shone.Html5.Tools;

namespace Shone.Html5View.HtmlDiff;

internal static class CaseComparison
{
    private sealed record Bounds(double X, double Y, double W, double H);
    private sealed record Section(string Id, string Cat, string Title, Bounds? Rect);
    private sealed record Page(Section[] Cases, int ViewportWidth, int ViewportHeight, double? DevicePixelRatio);
    private sealed record Pixels(int Width, int Height, double ChangedRatio, double MeanChannelError);
    private sealed record Row(string Id, string Category, string Title, Bounds? Actual, Bounds? Reference,
        Pixels? CaseBounds, Pixels? Window900, int ReferenceOffset, string? Missing);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    internal static object CompareExisting(string inputReport, string baseline, double? dpr, string output)
    {
        using var metadata = JsonDocument.Parse(File.ReadAllText(inputReport));
        var root = metadata.RootElement;
        if (!root.GetProperty("fullPage").GetBoolean()) throw new InvalidDataException("A full-page HtmlDiff report is required.");
        // Reports can be moved together with their sibling files.
        string Sibling(string key) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(inputReport))!,
            Path.GetFileName(root.GetProperty(key).GetString() ?? throw new InvalidDataException($"Missing {key}.")));
        var (w, h, rgb) = StaticPageRenderer.ReadPpm(Sibling("html5ViewImage"), maxHeight: 32_000);
        return Compare(rgb, w, h, File.ReadAllText(Sibling("reportFile")), baseline, dpr, output);
    }

    private static Page Parse(string text)
    {
        var page = JsonSerializer.Deserialize<Page>(text, Json);
        if (page?.Cases is not { Length: > 0 and <= 4096 } || page.ViewportWidth is < 1 or > 8192 ||
            page.ViewportHeight is < 1 or > 8192) throw new InvalidDataException("Expected case rectangles and CSS viewport dimensions.");
        return page;
    }

    // WebViewProbe names each scroll capture <site>-<case>.png.
    private static string SafeName(string name) =>
        string.Concat(name.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_'));

    private static int Pixel(double value) => checked((int)Math.Floor(value + .5));

    internal static object Compare(byte[] page, int width, int height, string report,
        string baseline, double? baselineDpr, string output)
    {
        var actual = Parse(report);
        using var metadata = JsonDocument.Parse(File.ReadAllText(baseline));
        var sites = metadata.RootElement.GetProperty("sites");
        if (sites.GetArrayLength() != 1) throw new InvalidDataException("Expected one WebViewProbe site for the case captures.");
        var site = sites[0];
        if (site.TryGetProperty("Error", out var error) && error.ValueKind == JsonValueKind.String)
            throw new InvalidDataException("WebViewProbe did not complete successfully. " + error.GetString());
        double? observedDpr = site.TryGetProperty("DevicePixelRatio", out var dpr) && dpr.ValueKind == JsonValueKind.Number
            ? dpr.GetDouble() : null;
        site.TryGetProperty("CapturedScrollY", out var scrolls);
        var reference = Parse(site.GetProperty("ReportText").GetString() ?? throw new InvalidDataException("Missing WebView report text."));
        if (width != actual.ViewportWidth || width != reference.ViewportWidth)
            throw new InvalidDataException("Use matching CSS viewport widths for both case reports.");
        int viewHeight = reference.ViewportHeight;
        int maxScroll = Math.Max(0, Pixel(site.GetProperty("ContentHeight").GetDouble()) - viewHeight);
        string directory = Path.GetDirectoryName(Path.GetFullPath(baseline))!;
        string prefix = SafeName(site.GetProperty("Name").GetString()!) + "-";
        var refs = reference.Cases.ToDictionary(s => s.Id, StringComparer.Ordinal);
        List<Row> rows = [];
        double? captureScale = null;
        foreach (var section in actual.Cases)
        {
            refs.Remove(section.Id, out var other);
            string file = Path.Combine(directory, prefix + SafeName(section.Id) + ".png");
            void Missing(string reason) => rows.Add(new(section.Id, section.Cat, section.Title, section.Rect, other?.Rect, null, null, 0, reason));
            if (section.Rect is not { } a || other?.Rect is not { } b) { Missing("case bounds"); continue; }
            if (!File.Exists(file)) { Missing("reference capture"); continue; }

            int ax = Pixel(a.X), ay = Pixel(a.Y), bx = Pixel(b.X);
            // The final captures stop scrolling at document bottom, so the case
            // can begin below the top of the screenshot even after scrollTo.
            int offsetY = Math.Max(0, Pixel(b.Y) - maxScroll);
            if (scrolls.ValueKind == JsonValueKind.Object)
            {
                if (!scrolls.TryGetProperty(section.Id, out var scroll)) { Missing("scroll capture not recorded"); continue; }
                offsetY = Pixel(b.Y - scroll.GetDouble());
            }
            int by = Math.Max(0, offsetY), trim = Math.Max(0, -offsetY);
            int w = Math.Min(Math.Min(Pixel(a.W), Pixel(b.W)), width - Math.Max(ax, bx));
            int h = Math.Min(Math.Min(Pixel(a.H), Pixel(b.H)) - trim, Math.Min(height - ay - trim, viewHeight - by));
            if (ax < 0 || ay < 0 || bx < 0 || w <= 0 || h <= 0) { Missing("no shared visible area"); continue; }
            var (sw, sh, rgb) = StaticPageRenderer.ReadPng(file);
            double scale = (double)sw / width;
            captureScale ??= scale;
            if (Math.Abs(scale - captureScale.Value) > .001 || Math.Abs(sh - scale * viewHeight) > 1)
                throw new InvalidDataException($"Unexpected screenshot size for {section.Id}.");
            var primary = CompareArea(ax, ay + trim, bx, by, w, h);
            // Preserve the historical viewport metric with the screenshot at
            // its original top, including any scroll clamping at the page end.
            var window = CompareArea(0, ay, 0, 0, width, Math.Min(900, Math.Min(viewHeight, height - ay)));
            rows.Add(new(section.Id, section.Cat, section.Title, a, b, primary, window, offsetY, null));

            Pixels CompareArea(int x, int y, int rx, int ry, int columns, int lines)
            {
                long changed = 0, sum = 0;
                for (int row = 0; row < lines; row++)
                {
                    int start = ((y + row) * width + x) * 3;
                    int source = (ry + row) * sh / viewHeight * sw;
                    for (int col = 0; col < columns; col++, start += 3)
                    {
                        // Nearest-neighbor sampling in CSS pixels, matching the original case reports.
                        int offset = (source + (rx + col) * sw / width) * 3;
                        int error = Math.Abs(page[start] - rgb[offset]) + Math.Abs(page[start + 1] - rgb[offset + 1]) +
                            Math.Abs(page[start + 2] - rgb[offset + 2]);
                        if (error > 30) changed++;
                        sum += error;
                    }
                }
                int count = columns * lines;
                return new(columns, lines, (double)changed / count, sum / (3d * count));
            }
        }
        foreach (var s in refs.Values)
            rows.Add(new(s.Id, s.Cat, s.Title, null, s.Rect, null, null, 0, "actual case"));
        double actualDpr = actual.DevicePixelRatio ?? 1;
        double? referenceDpr = baselineDpr ?? observedDpr ?? reference.DevicePixelRatio ?? captureScale;
        bool inferred = baselineDpr == null && observedDpr == null && reference.DevicePixelRatio == null;
        var included = rows.Where(r => r.CaseBounds != null).ToArray();
        if (included.Length == 0) throw new InvalidDataException("No comparable case captures found next to the WebViewProbe report.");
        static object Average(IEnumerable<Pixels> samples) => new
        {
            changedRatio = samples.Average(p => p.ChangedRatio),
            meanChannelError = samples.Average(p => p.MeanChannelError)
        };
        var summary = new
        {
            primary = "caseBounds", reference = "window900", compared = included.Length, missing = rows.Count - included.Length,
            changedWhen = "sum of absolute RGB differences exceeds 30", caseBounds = Average(included.Select(r => r.CaseBounds!)),
            window900 = Average(included.Select(r => r.Window900!)),
            actualDpr, referenceDpr, captureScale,
            dprInferred = inferred,
            dprWarning = referenceDpr != actualDpr
                ? "Different DPRs can change border widths, outlines, canvas sizes and text rasterization."
                : inferred ? "DPR inferred from capture dimensions. For resized captures supply the original --baseline-dpr." : null
        };
        var categories = included.GroupBy(r => r.Category).Select(g => new
        {
            category = g.Key, compared = g.Count(), caseBounds = Average(g.Select(r => r.CaseBounds!)),
            window900 = Average(g.Select(r => r.Window900!))
        });
        Directory.CreateDirectory(output);
        string path = Path.GetFullPath(Path.Combine(output, "case-comparison.json"));
        File.WriteAllText(path, JsonSerializer.Serialize(new { summary, categories, rows }, Json));
        return new { summary, file = path, baseline = Path.GetFullPath(baseline) };
    }
}
