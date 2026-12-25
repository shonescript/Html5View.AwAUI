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
            string? baseline = null;
            int width = 1280, height = 900;
            bool realFonts = false, fullPage = false;
            int settleMs = 0;
            string? reportId = null;
            for (int i = 0; i < args.Length; i++)
            {
                string Value() => ++i < args.Length ? args[i] : throw new ArgumentException($"Missing value for {args[i - 1]}.");
                switch (args[i])
                {
                    case "--html": html = Value(); break;
                    case "--baseline": baseline = Value(); break;
                    case "--output": output = Value(); break;
                    case "--width": width = int.Parse(Value()); break;
                    case "--height": height = int.Parse(Value()); break;
                    case "--real-fonts": realFonts = true; break;
                    case "--full-page": fullPage = true; break;
                    case "--settle-ms": settleMs = int.Parse(Value()); break;
                    case "--report-id": reportId = Value(); break;
                    case "--help": Usage(); return 0;
                    default: throw new ArgumentException($"Unknown option {args[i]}.");
                }
            }
            if (width is < 1 or > 8192 || height is < 1 or > 8192) throw new ArgumentOutOfRangeException(nameof(width), "Viewport must be between 1 and 8192 pixels.");
            if (settleMs is < 0 or > 60_000) throw new ArgumentOutOfRangeException(nameof(settleMs), "Settle window must be between 0 and 60000 milliseconds.");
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

    private static void Usage() => Console.WriteLine("Usage: Shone.Html5View.HtmlDiff [--html file] [--baseline browser.ppm|png] [--output directory] [--width px] [--height px] [--real-fonts] [--full-page] [--settle-ms n] [--report-id elementId]");
}
