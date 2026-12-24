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
                    case "--help": Usage(); return 0;
                    default: throw new ArgumentException($"Unknown option {args[i]}.");
                }
            }
            if (width is < 1 or > 8192 || height is < 1 or > 8192) throw new ArgumentOutOfRangeException(nameof(width), "Viewport must be between 1 and 8192 pixels.");
            string source = File.ReadAllText(html);
            var rendered = StaticPageRenderer.Render(source, width, height);
            Directory.CreateDirectory(output);
            string ownPath = Path.Combine(output, "html5view.ppm");
            StaticPageRenderer.WritePpm(ownPath, width, height, rendered.Rgb);
            var report = new Dictionary<string, object?>
            {
                ["input"] = Path.GetFullPath(html), ["viewport"] = new { width, height },
                ["nodes"] = rendered.Nodes, ["contentHeight"] = rendered.ContentHeight,
                ["styles"] = rendered.Styles, ["layouts"] = rendered.Layouts,
                ["html5ViewImage"] = Path.GetFullPath(ownPath), ["comparison"] = "reference image not supplied"
            };
            if (baseline is not null)
            {
                var baselineImage = Path.GetExtension(baseline).Equals(".png", StringComparison.OrdinalIgnoreCase)
                    ? StaticPageRenderer.ReadPng(baseline) : StaticPageRenderer.ReadPpm(baseline);
                var (baselineWidth, baselineHeight, reference) = baselineImage;
                if (baselineWidth != width || baselineHeight != height) throw new InvalidDataException($"Baseline is {baselineWidth}x{baselineHeight}, expected {width}x{height}.");
                byte[] diff = new byte[reference.Length];
                var metrics = StaticPageRenderer.Compare(rendered.Rgb, reference, diff);
                string diffPath = Path.Combine(output, "pixel-diff.ppm");
                StaticPageRenderer.WritePpm(diffPath, width, height, diff);
                report["referenceImage"] = Path.GetFullPath(baseline);
                report["diffImage"] = Path.GetFullPath(diffPath);
                report["pixelDifference"] = metrics;
                report["comparison"] = "completed";
            }
            string reportPath = Path.Combine(output, "report.json");
            File.WriteAllText(reportPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"HtmlDiff failed: {error.GetBaseException().Message}");
            return 2;
        }
    }

    private static void Usage() => Console.WriteLine("Usage: Shone.Html5View.HtmlDiff [--html file] [--baseline browser.ppm] [--output directory] [--width px] [--height px]");
}
