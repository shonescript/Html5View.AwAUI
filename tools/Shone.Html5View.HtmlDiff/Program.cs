using System.Text.Json;
using Shone.Html5.Tools;

namespace Shone.Html5View.HtmlDiff;

internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            string html = Path.Combine(AppContext.BaseDirectory, "conformance.html");
            string output = Path.Combine(Environment.CurrentDirectory, "artifacts", "htmldiff");
            string? baseline = null, baselineReport = null, inputReport = null;
            double? baselineDpr = null;
            int width = 1280, height = 900;
            bool realFonts = false, fullPage = false;
            int? requestedSettle = null;
            string? reportId = null;
            for (int i = 0; i < args.Length; i++)
            {
                string Value() => ++i < args.Length ? args[i] : throw new ArgumentException($"Missing value for {args[i - 1]}.");
                switch (args[i])
                {
                    case "--html": html = Value(); break;
                    case "--baseline": baseline = Value(); break;
                    case "--baseline-report": baselineReport = Value(); break;
                    case "--input-report": inputReport = Value(); break;
                    case "--baseline-dpr": baselineDpr = double.Parse(Value(), System.Globalization.CultureInfo.InvariantCulture); break;
                    case "--output": output = Value(); break;
                    case "--width": width = int.Parse(Value()); break;
                    case "--height": height = int.Parse(Value()); break;
                    case "--real-fonts": realFonts = true; break;
                    case "--full-page": fullPage = true; break;
                    case "--settle-ms": requestedSettle = int.Parse(Value()); break;
                    case "--report-id": reportId = Value(); break;
                    case "--help": Usage(); return 0;
                    default: throw new ArgumentException($"Unknown option {args[i]}.");
                }
            }
            if (width is < 1 or > 8192 || height is < 1 or > 8192) throw new ArgumentOutOfRangeException(nameof(width), "Viewport must be between 1 and 8192 pixels.");
            int settleMs = requestedSettle ?? (baselineReport != null ? 1500 : 0);
            if (settleMs is < 0 or > 60_000) throw new ArgumentOutOfRangeException(nameof(settleMs), "Settle window must be between 0 and 60000 milliseconds.");
            if (baselineDpr.HasValue && (!(baselineDpr > 0) || !double.IsFinite(baselineDpr.Value)))
                throw new ArgumentException("Expected a positive finite --baseline-dpr.");
            if (baselineReport == null && (baselineDpr != null || inputReport != null))
                throw new ArgumentException("--input-report and --baseline-dpr require --baseline-report.");
            if (baselineReport != null)
            {
                if (baseline != null) throw new ArgumentException("Choose either --baseline or --baseline-report.");
                if (inputReport != null)
                {
                    var result = CaseComparison.CompareExisting(inputReport, baselineReport, baselineDpr, output);
                    Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
                    return 0;
                }
                reportId ??= "report";
                fullPage = true;
            }
            string source = File.ReadAllText(html);
            var scriptErrors = new List<string>();
            var (rendered, report) = StaticPageRenderer.RenderPage(source, width, height, reportId, settleMs, fullPage,
                realFonts ? StaticPageRenderer.CreateTextEngine() : null,
                document => document.ScriptError += (_, failure) => scriptErrors.Add(failure.GetBaseException().Message));
            Directory.CreateDirectory(output);
            string ownPath = Path.Combine(output, "html5view.ppm");
            StaticPageRenderer.WritePpm(ownPath, rendered.Width, rendered.Height, rendered.Rgb);
            var report0 = new Dictionary<string, object?>
            {
                ["input"] = Path.GetFullPath(html), ["viewport"] = new { width, height },
                ["renderedSize"] = new { width = rendered.Width, height = rendered.Height },
                ["nodes"] = rendered.Nodes, ["contentHeight"] = rendered.ContentHeight,
                ["styles"] = rendered.Styles, ["layouts"] = rendered.Layouts,
                ["textEngine"] = realFonts ? "AwAUI.Text.DefaultTextEngine (system fonts)" : "AwAUI.Text.Testing.TestTextEngine (placeholder glyphs)",
                ["settleMs"] = settleMs, ["fullPage"] = fullPage,
                ["html5ViewImage"] = Path.GetFullPath(ownPath), ["comparison"] = "reference image not supplied"
            };
            if (scriptErrors.Count > 0) report0["scriptErrors"] = scriptErrors.Take(16).ToArray();
            if (report is not null)
            {
                string elementReportPath = Path.Combine(output, (reportId ?? "report") + ".element.json");
                File.WriteAllText(elementReportPath, report);
                report0["reportElement"] = reportId;
                report0["reportFile"] = Path.GetFullPath(elementReportPath);
                report0["reportLength"] = report.Length;
            }
            if (baselineReport != null)
            {
                if (string.IsNullOrWhiteSpace(report)) throw new InvalidDataException("The page did not publish its case report.");
                report0["caseComparison"] = CaseComparison.Compare(rendered.Rgb, rendered.Width, rendered.Height,
                    report, baselineReport, baselineDpr, output);
                report0["comparison"] = "case bounds with viewport reference";
            }
            if (baseline is not null)
            {
                var baselineImage = Path.GetExtension(baseline).Equals(".png", StringComparison.OrdinalIgnoreCase)
                    ? StaticPageRenderer.ReadPng(baseline) : StaticPageRenderer.ReadPpm(baseline);
                var (baselineWidth, baselineHeight, reference) = baselineImage;
                if (baselineWidth != rendered.Width || baselineHeight != rendered.Height)
                    throw new InvalidDataException($"Baseline is {baselineWidth}x{baselineHeight}, expected {rendered.Width}x{rendered.Height}.");
                byte[] diff = new byte[reference.Length];
                var metrics = StaticPageRenderer.Compare(rendered.Rgb, reference, diff);
                string diffPath = Path.Combine(output, "pixel-diff.ppm");
                StaticPageRenderer.WritePpm(diffPath, rendered.Width, rendered.Height, diff);
                report0["referenceImage"] = Path.GetFullPath(baseline);
                report0["diffImage"] = Path.GetFullPath(diffPath);
                report0["pixelDifference"] = metrics;
                report0["comparison"] = "completed";
            }
            string reportPath = Path.Combine(output, "report.json");
            File.WriteAllText(reportPath, JsonSerializer.Serialize(report0, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine(JsonSerializer.Serialize(report0, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"HtmlDiff failed: {error.GetBaseException().Message}");
            return 2;
        }
    }

    private static void Usage() => Console.WriteLine("""
        Shone.Html5View.HtmlDiff [--html file] [--baseline browser.ppm|png] [--output directory]
            [--width px] [--height px] [--real-fonts] [--full-page] [--settle-ms n] [--report-id elementId]
        --baseline-report WebViewProbe/report.json compares case captures and enables full-page rendering with a default 1500 ms wait.
        --input-report HtmlDiff/report.json reuses a saved full-page image and element report without rendering.
        --baseline-dpr number supplies the WebView DPR when the capture was already scaled to CSS pixels.
        """);
}
