using System.Globalization;
using System.Text;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Imaging;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.Text.Testing;
using Shone.Html5;

namespace Shone.Html5.Tools;

internal static class StaticPageRenderer
{
    internal sealed record Result(int Width, int Height, byte[] Rgb, int Nodes, float ContentHeight, long Styles, long Layouts);
    internal sealed record Difference(long ChangedPixels, double ChangedRatio, double MeanAbsoluteChannelError, int MaximumChannelError);

    internal static TextEngine CreateTextEngine()
    {
        var directories = OperatingSystem.IsWindows()
            ? new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts"),
                      Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Fonts") }
            : new[] { "/usr/share/fonts", "/usr/local/share/fonts", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".fonts") };
        var fonts = new FontCollection { SystemFonts = new DirectorySystemFontProvider(directories.Where(Directory.Exists)) };
        return new DefaultTextEngine(fonts, BasicTextShaper.Instance,
            ["Segoe UI", "Microsoft YaHei", "Arial", "sans-serif"], 4096);
    }

    internal static Result Render(string html, int width, int height, string? evaluate = null, string? baseUrl = null,
        TextEngine? textEngine = null) =>
        Render(html, width, height, out _, evaluate, baseUrl, textEngine);

    internal static Result Render(string html, int width, int height, out string? evaluation, string? evaluate = null,
        string? baseUrl = null, TextEngine? textEngine = null)
    {
        evaluation = null;
        using var readback = new SoftwareRenderBackend();
        using var document = HtmlDocument.Parse(html);
        document.SetCanvasReadbackBackend(readback);
        if (baseUrl is not null && Uri.TryCreate(baseUrl, UriKind.Absolute, out var address)) document.Address = address;
        document.Layout(textEngine ?? new TestTextEngine(), new Size(width, height));
        document.AdvanceFrame(0);
        return Paint(document, width, height, evaluate, out evaluation);
    }

    /// <summary>Renders with host-supplied network, cookies and script/subresource loading on one owner thread.</summary>
    internal static (Result Result, string? Evaluation) RenderLive(string html, int width, int height,
        Action<HtmlDocument> configure, Func<HtmlDocument, HtmlDocument> pump, string? evaluate = null,
        Action<HtmlDocument>? onCreate = null, TextEngine? textEngine = null, Action<HtmlDocument, TextEngine>? inspect = null)
    {
        using var readback = new SoftwareRenderBackend();
        HtmlDocument initial = HtmlDocument.Parse(html);
        HtmlDocument active = initial;
        try
        {
            active.SetCanvasReadbackBackend(readback);
            configure(active);
            onCreate?.Invoke(active);
            var viewport = new Size(width, height);
            active.Layout(textEngine ?? new TestTextEngine(), viewport);
            var visited = new List<string>();
            var navigationCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            if (active.Address is { } initialAddress) navigationCounts[initialAddress.AbsoluteUri] = 1;
            for (int navigation = 0; navigation <= 16; navigation++)
            {
                HtmlDocument next = pump(active);
                if (ReferenceEquals(next, active)) break;
                string address = next.Address?.AbsoluteUri ?? "(unset)";
                if (visited.Count < 8) visited.Add(address);
                if (navigationCounts.TryGetValue(address, out int repeats) && repeats >= 2)
                {
                    // A page that reloads the same URL on every parser run cannot
                    // make progress. Allow one same-URL replacement, then keep the
                    // latest completed document instead of failing the site render.
                    next.Dispose();
                    break;
                }
                navigationCounts[address] = repeats + 1;
                if (navigation == 16)
                {
                    next.Dispose();
                    throw new InvalidOperationException("Document navigation limit exceeded: " + string.Join(" -> ", visited));
                }
                active.Detach();
                active.Dispose();
                active = next;
                active.SetCanvasReadbackBackend(readback);
                configure(active);
                onCreate?.Invoke(active);
                active.Layout(textEngine ?? new TestTextEngine(), viewport);
            }
            var painted = Paint(active, width, height, evaluate, out string? evaluation);
            inspect?.Invoke(active, textEngine ??= new TestTextEngine());
            return (painted, evaluation);
        }
        finally
        {
            if (!ReferenceEquals(active, initial)) active.Dispose();
            initial.Dispose();
        }
    }

    private static Result Paint(HtmlDocument document, int width, int height, string? evaluate, out string? evaluation)
    {
        evaluation = null;
        if (evaluate is not null)
        {
            document.Evaluate("(()=>{let e=document.createElement('div');e.id='__eval';e.textContent=String(" + evaluate + ");document.body.appendChild(e)})()");
            evaluation = document.GetText("__eval");
        }
        return PaintArea(document, width, height, height);
    }

    private static Result PaintArea(HtmlDocument document, int width, int height, int paintHeight)
    {
        using var backend = new SoftwareRenderBackend();
        using var target = backend.CreateOffscreenTarget(new PixelSize(width, paintHeight), 1);
        using var drawing = new DrawingContext();
        document.Paint(drawing, new Rect(0, 0, width, paintHeight));
        target.Render(drawing.Finish(), new RenderOptions(Color.White));
        byte[] rgba = new byte[checked(width * paintHeight * 4)];
        target.ReadPixels(new PixelRect(0, 0, width, paintHeight), rgba, PixelFormat.Rgba8888);
        byte[] rgb = new byte[checked(width * paintHeight * 3)];
        for (int source = 0, destination = 0; destination < rgb.Length; source += 4, destination += 3)
        {
            rgb[destination] = rgba[source];
            rgb[destination + 1] = rgba[source + 1];
            rgb[destination + 2] = rgba[source + 2];
        }
        var metrics = document.Metrics;
        return new(width, paintHeight, rgb, document.NodeCount, document.ContentHeight, metrics.Styles, metrics.Layouts);
    }

    /// <summary>Renders a self-testing page: pumps frames so timers publish their report,
    /// optionally paints the whole document and extracts a report element's text.</summary>
    internal static (Result Result, string? Report) RenderPage(string html, int width, int height,
        string? reportId = null, int settleMs = 0, bool fullPage = false, TextEngine? textEngine = null,
        Action<HtmlDocument>? onCreate = null)
    {
        using var readback = new SoftwareRenderBackend();
        using var document = HtmlDocument.Parse(html);
        document.SetCanvasReadbackBackend(readback);
        onCreate?.Invoke(document);
        document.Layout(textEngine ?? new TestTextEngine(), new Size(width, height));
        if (settleMs > 0)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            double timestamp = 0;
            while (clock.ElapsedMilliseconds < settleMs)
            {
                document.AdvanceFrame(timestamp);
                timestamp += 16;
                Thread.Sleep(4);
            }
        }
        else document.AdvanceFrame(0);
        string? report = reportId is null ? null : document.GetText(reportId);
        int paintHeight = fullPage
            ? Math.Clamp((int)Math.Ceiling(document.ContentHeight), height, 32_000)
            : height;
        return (PaintArea(document, width, height, paintHeight), report);
    }

    internal static void WritePpm(string path, int width, int height, ReadOnlySpan<byte> rgb)
    {
        if (rgb.Length != checked(width * height * 3)) throw new ArgumentException("RGB byte count does not match dimensions.");
        using var stream = File.Create(path);
        byte[] header = Encoding.ASCII.GetBytes($"P6\n{width} {height}\n255\n");
        stream.Write(header);
        stream.Write(rgb);
    }

    internal static (int Width, int Height, byte[] Rgb) ReadPpm(string path, int maxHeight = 8192)
    {
        byte[] data = File.ReadAllBytes(path);
        int cursor = 0;
        string Token()
        {
            while (cursor < data.Length)
            {
                if (data[cursor] == '#')
                {
                    while (cursor < data.Length && data[cursor++] != '\n') { }
                    continue;
                }
                if (!char.IsWhiteSpace((char)data[cursor])) break;
                cursor++;
            }
            int start = cursor;
            while (cursor < data.Length && !char.IsWhiteSpace((char)data[cursor]) && data[cursor] != '#') cursor++;
            if (start == cursor) throw new InvalidDataException("Invalid PPM header.");
            return Encoding.ASCII.GetString(data, start, cursor - start);
        }
        if (Token() != "P6") throw new InvalidDataException("Only binary P6 PPM baselines are supported.");
        int width = int.Parse(Token(), CultureInfo.InvariantCulture);
        int height = int.Parse(Token(), CultureInfo.InvariantCulture);
        if (Token() != "255" || width is < 1 or > 8192 || height < 1 || height > maxHeight) throw new InvalidDataException("Unsupported PPM dimensions or channel depth.");
        if (cursor >= data.Length || !char.IsWhiteSpace((char)data[cursor])) throw new InvalidDataException("Missing PPM pixel separator.");
        cursor++;
        int count = checked(width * height * 3);
        if (data.Length - cursor != count) throw new InvalidDataException("PPM pixel data length does not match its dimensions.");
        return (width, height, data.AsSpan(cursor).ToArray());
    }

    internal static (int Width, int Height, byte[] Rgb) ReadPng(string path)
    {
        using Bitmap bitmap = PngCodec.Decode(File.ReadAllBytes(path));
        var pixels = new byte[checked(bitmap.Width * bitmap.Height * 3)];
        for (int y = 0; y < bitmap.Height; y++)
        for (int x = 0; x < bitmap.Width; x++)
        {
            Color color = bitmap.GetPixel(x, y);
            int offset = (y * bitmap.Width + x) * 3;
            pixels[offset] = (byte)Math.Clamp(MathF.Round(color.R * 255), 0, 255);
            pixels[offset + 1] = (byte)Math.Clamp(MathF.Round(color.G * 255), 0, 255);
            pixels[offset + 2] = (byte)Math.Clamp(MathF.Round(color.B * 255), 0, 255);
        }
        return (bitmap.Width, bitmap.Height, pixels);
    }

    internal static Difference Compare(ReadOnlySpan<byte> actual, ReadOnlySpan<byte> reference, Span<byte> diff)
    {
        if (actual.Length != reference.Length || diff.Length != actual.Length) throw new ArgumentException("Image dimensions differ.");
        long changed = 0, totalError = 0;
        int max = 0;
        for (int i = 0; i < actual.Length; i += 3)
        {
            bool pixelChanged = false;
            for (int channel = 0; channel < 3; channel++)
            {
                int error = Math.Abs(actual[i + channel] - reference[i + channel]);
                pixelChanged |= error != 0;
                totalError += error;
                max = Math.Max(max, error);
                diff[i + channel] = (byte)Math.Min(255, error * 3);
            }
            if (pixelChanged) changed++;
        }
        long pixels = actual.Length / 3;
        return new(changed, (double)changed / pixels, (double)totalError / actual.Length, max);
    }
}
