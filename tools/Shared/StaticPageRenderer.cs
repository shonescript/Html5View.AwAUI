using System.Globalization;
using System.Text;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Imaging;
using AwAUI.Render;
using AwAUI.Text.Testing;
using Shone.Html5;

namespace Shone.Html5.Tools;

internal static class StaticPageRenderer
{
    internal sealed record Result(int Width, int Height, byte[] Rgb, int Nodes, float ContentHeight, long Styles, long Layouts);
    internal sealed record Difference(long ChangedPixels, double ChangedRatio, double MeanAbsoluteChannelError, int MaximumChannelError);

    internal static Result Render(string html, int width, int height, string? evaluate = null, string? baseUrl = null) =>
        Render(html, width, height, out _, evaluate, baseUrl);

    internal static Result Render(string html, int width, int height, out string? evaluation, string? evaluate = null, string? baseUrl = null)
    {
        evaluation = null;
        using var document = HtmlDocument.Parse(html);
        if (baseUrl is not null && Uri.TryCreate(baseUrl, UriKind.Absolute, out var address)) document.Address = address;
        document.Layout(new TestTextEngine(), new Size(width, height));
        document.AdvanceFrame(0);
        return Paint(document, width, height, evaluate, out evaluation);
    }

    /// <summary>Renders with host-supplied network, cookies and script/subresource loading on one owner thread.</summary>
    internal static (Result Result, string? Evaluation) RenderLive(string html, int width, int height,
        Action<HtmlDocument> configure, Func<HtmlDocument, HtmlDocument> pump, string? evaluate = null, Action<HtmlDocument>? onCreate = null)
    {
        HtmlDocument initial = HtmlDocument.Parse(html);
        HtmlDocument active = initial;
        try
        {
            configure(active);
            onCreate?.Invoke(active);
            var viewport = new Size(width, height);
            active.Layout(new TestTextEngine(), viewport);
            for (int navigation = 0; navigation <= 16; navigation++)
            {
                HtmlDocument next = pump(active);
                if (ReferenceEquals(next, active)) break;
                if (navigation == 16)
                {
                    next.Dispose();
                    throw new InvalidOperationException("Document navigation limit exceeded.");
                }
                active.Detach();
                active.Dispose();
                active = next;
                configure(active);
                onCreate?.Invoke(active);
                active.Layout(new TestTextEngine(), viewport);
            }
            return (Paint(active, width, height, evaluate, out string? evaluation), evaluation);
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
        using var backend = new SoftwareRenderBackend();
        using var target = backend.CreateOffscreenTarget(new PixelSize(width, height), 1);
        using var drawing = new DrawingContext();
        document.Paint(drawing, new Rect(0, 0, width, height));
        target.Render(drawing.Finish(), new RenderOptions(Color.White));
        byte[] rgba = new byte[checked(width * height * 4)];
        target.ReadPixels(new PixelRect(0, 0, width, height), rgba, PixelFormat.Rgba8888);
        byte[] rgb = new byte[checked(width * height * 3)];
        for (int source = 0, destination = 0; destination < rgb.Length; source += 4, destination += 3)
        {
            rgb[destination] = rgba[source];
            rgb[destination + 1] = rgba[source + 1];
            rgb[destination + 2] = rgba[source + 2];
        }
        var metrics = document.Metrics;
        return new(width, height, rgb, document.NodeCount, document.ContentHeight, metrics.Styles, metrics.Layouts);
    }

    internal static void WritePpm(string path, int width, int height, ReadOnlySpan<byte> rgb)
    {
        if (rgb.Length != checked(width * height * 3)) throw new ArgumentException("RGB byte count does not match dimensions.");
        using var stream = File.Create(path);
        byte[] header = Encoding.ASCII.GetBytes($"P6\n{width} {height}\n255\n");
        stream.Write(header);
        stream.Write(rgb);
    }

    internal static (int Width, int Height, byte[] Rgb) ReadPpm(string path)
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
        if (Token() != "255" || width is < 1 or > 8192 || height is < 1 or > 8192) throw new InvalidDataException("Unsupported PPM dimensions or channel depth.");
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
