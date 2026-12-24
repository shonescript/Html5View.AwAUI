using AwAUI;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static partial class Program
{
    private const int Width = 160, Height = 100;
    private static int _passed, _failed;

    private static void Case(string id, Action test,
        [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(test))] string name = "") =>
        Run($"{id} {name}", test);

    private static string? _filter;

    // An exact branch runs by itself. A method id selects all its registered parameters.
    private static void Main(string[] args)
    {
        if (args.Length != 0)
        {
            if (args is not ["--case", var id] || string.IsNullOrWhiteSpace(id))
            {
                Console.Error.WriteLine("Usage: --case <method-id or branch-id>");
                Environment.ExitCode = 2;
                return;
            }
            _filter = id;
        }
        RenderingCases();
        SvgParityCases();
        SvgIconCases();
        Run("initial paint and background pixel", InitialPaint);
        Run("incremental DOM repaint", IncrementalPaint);
        Run("clip and scroll repaint", ClipAndScroll);
        Run("dynamic CSS paint and layout", DynamicCss);
        Run("safe empty and invalid source", SafeInput);
        Console.WriteLine($"AwAUI: {_passed} passed, {_failed} failed");
        if (_passed + _failed == 0)
        {
            Console.Error.WriteLine($"No matching test for {_filter}");
            Environment.ExitCode = 2;
        }
        else Environment.ExitCode = _failed == 0 ? 0 : 1;
    }

    private static void Run(string name, Action test)
    {
        if (_filter != null && !name.StartsWith(_filter + " ", StringComparison.Ordinal) &&
            !name.StartsWith(_filter + "[", StringComparison.Ordinal)) return;
        try { test(); }
        catch (Exception e)
        {
            _failed++;
            Console.Error.WriteLine($"FAIL {name} {e}");
            return;
        }
        _passed++;
        Console.WriteLine($"PASS {name}");
    }

    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidDataException(message);
    }

    private static byte[] Snapshot(HtmlDocument document)
    {
        using var backend = new SoftwareRenderBackend();
        using var target = backend.CreateOffscreenTarget(new PixelSize(Width, Height), 1);
        using var context = new DrawingContext();
        document.Paint(context, new Rect(0, 0, Width, Height));
        target.Render(context.Finish(), new RenderOptions(Color.White));
        var pixels = new byte[Width * Height * 4];
        target.ReadPixels(new PixelRect(0, 0, Width, Height), pixels, PixelFormat.Rgba8888);
        return pixels;
    }

    private static Color Pixel(byte[] pixels, int x, int y)
    {
        int offset = (y * Width + x) * 4;
        return Color.FromRgba(pixels[offset], pixels[offset + 1], pixels[offset + 2], pixels[offset + 3]);
    }

    private static HtmlDocument Create(string html)
    {
        var document = HtmlDocument.Parse(html);
        document.Layout(new TestTextEngine(), new Size(Width, Height));
        document.AdvanceFrame(0);
        return document;
    }

    private static void InitialPaint()
    {
        using var document = Create("<body style='margin:0'><div id='tile' style='width:40px;height:30px;background:#123456'></div></body>");
        var pixels = Snapshot(document);
        Require(Pixel(pixels, 10, 10) == Color.Parse("#123456"), "expected background pixel missing");
        Require(Pixel(pixels, 60, 50) == Color.White, "empty background was painted");
        Require(document.GetBoundingClientRect("tile") == new Rect(0, 0, 40, 30), "initial geometry mismatch");
    }

    private static void IncrementalPaint()
    {
        using var document = Create("<body style='margin:0'><div id='tile' style='width:40px;height:30px;background:#ff0000'></div></body>");
        var before = Snapshot(document);
        document.SetAttribute("tile", "style", "width:40px;height:30px;background:#00aa00");
        document.AdvanceFrame(16);
        var changed = Snapshot(document);
        Require(Pixel(before, 8, 8) == Color.Parse("#ff0000") && Pixel(changed, 8, 8) == Color.Parse("#00aa00"), "dynamic color was not repainted");
        Require(changed.AsSpan().SequenceEqual(Snapshot(document)), "repeated paint was unstable");
    }

    private static void ClipAndScroll()
    {
        using var document = Create("<body style='margin:0'><div style='height:30px;overflow:hidden'><div id='tall' style='height:100px;background:#0000ff'></div></div></body>");
        var first = Snapshot(document);
        Require(Pixel(first, 5, 20) == Color.Parse("#0000ff") && Pixel(first, 5, 40) == Color.White, "overflow clip failed");
        document.ScrollTo(10);
        var scrolled = Snapshot(document);
        Require(Pixel(scrolled, 5, 5) == Color.Parse("#0000ff"), "scroll paint missing");
        document.RecalculateForComparison();
        Require(scrolled.AsSpan().SequenceEqual(Snapshot(document)), "incremental/full paint mismatch");
    }

    private static void DynamicCss()
    {
        using var document = Create("<style>body{margin:0}#tile{width:20px;height:20px;background:#aa0000}</style><div id='tile'></div>");
        var before = document.GetBoundingClientRect("tile");
        document.SetText("tile", "text");
        document.SetAttribute("tile", "style", "width:50px;height:25px;background:#00aa00");
        document.AdvanceFrame(16);
        var after = document.GetBoundingClientRect("tile");
        Require(before.Width == 20 && after.Width == 50 && after.Height == 25, "dynamic layout mismatch");
        Color pixel = Pixel(Snapshot(document), 48, 23);
        Require(pixel == Color.Parse("#00aa00"), $"updated extent pixel missing, observed {pixel}");
    }

    private static void SafeInput()
    {
        using var inert = CreateUntrusted("<div id='x' style='width:20px;height:20px;background:#aabbcc'></div><script>document.getElementById('x').remove()</script>");
        Require(inert.GetBoundingClientRect("x").Width == 20, "untrusted script ran");
        var painted = Snapshot(inert);
        Require(Pixel(painted, 10, 10) == Color.Parse("#aabbcc"), "safe page paint missing");
        RequireThrows<ArgumentOutOfRangeException>(() => inert.Zoom = 9, "invalid zoom accepted");
    }

    private static HtmlDocument CreateUntrusted(string html)
    {
        var document = HtmlDocument.ParseUntrusted(html);
        document.Layout(new TestTextEngine(), new Size(Width, Height));
        document.AdvanceFrame(0);
        return document;
    }

    private static void RequireThrows<T>(Action action, string message) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidDataException(message);
    }
}
