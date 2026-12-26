using AwAUI;
using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    private static void BindBitmaps(JsEngine engine, PageCanvas canvas, Dictionary<JsValue, (int Id, bool Canvas)> images)
    {
        int nextId = 0;
        engine.SetFunction<string, bool>("__page_imageType", canvas.SupportsImageType);
        engine.SetFunction("__page_closeBitmap", (ref JsCallContext c) =>
        {
            if (images.TryGetValue(c.This, out var item) && item.Id < 0)
            {
                images.Remove(c.This);
                canvas.CloseSnapshot(item.Id);
            }
            return default;
        });
        engine.SetFunction("__page_frameBytes", (ref JsCallContext c) =>
        {
            if (!images.TryGetValue(c.This, out var item) || item.Id >= 0 ||
                canvas.ReadSource(item.Id, false) is not { } frame) throw c.TypeError("Closed frame.");
            return Convert.ToBase64String(frame.Pixels);
        });
        engine.SetFunction("__page_bitmapNew", (ref JsCallContext c) =>
        {
            CanvasFrame? frame;
            int width = c.GetInt32(2), height = c.GetInt32(3);
            int transfer = -1;
            if (images.TryGetValue(c[1], out var source))
            {
                frame = canvas.ReadSource(source.Id, source.Canvas);
                if (source.Canvas && c.GetBoolean(14)) transfer = source.Id;
            }
            else
            {
                string input = c.GetString(1)!;
                if (input.Length > 5_592_408) throw c.TypeError("Image input exceeds 4 MiB.");
                byte[] bytes = Convert.FromBase64String(input);
                if (width > 0)
                {
                    if (height <= 0 || (long)width * height > PageCanvas.MaxPixelsPerCall || bytes.Length != width * height * 4)
                        throw c.TypeError("Invalid image dimensions.");
                    if (c.GetString(4) == "display-p3") ConvertCanvasGamut(bytes, false);
                    frame = new CanvasFrame(new(width, height), bytes);
                }
                else frame = canvas.DecodeFrame(c.GetString(4)!, bytes, c.GetInt32(5));
            }
            if (frame is not { } value) return default;
            if (c.GetBoolean(6) || c.GetBoolean(11) || c.GetInt32(12) != 0 || c.GetInt32(13) != 0)
            {
                var rect = c.GetBoolean(6) ? new PixelRect(c.GetInt32(7), c.GetInt32(8), c.GetInt32(9), c.GetInt32(10)) :
                    new PixelRect(0, 0, value.Size.Width, value.Size.Height);
                value = ScaleSnapshot(value, rect, c.GetBoolean(11), c.GetInt32(12), c.GetInt32(13), c.GetBoolean(15));
            }
            int id = checked(--nextId);
            if (!canvas.StoreSnapshot(id, value)) throw c.TypeError("Image snapshot budget exceeded.");
            images.Add(c[0], (id, false));
            if (transfer >= 0) canvas.TransferCanvas(transfer);
            return c.CreateArray([value.Size.Width, value.Size.Height, value.Count, value.Loops, value.Timestamp, value.Duration]);
        });
    }

    private static CanvasFrame ScaleSnapshot(CanvasFrame source, PixelRect area, bool flip, int width, int height, bool nearest)
    {
        if (area.Width <= 0 || area.Height <= 0 || width < 0 || height < 0) throw new ArgumentOutOfRangeException(nameof(area));
        if (width == 0) width = height == 0 ? area.Width : checked((int)Math.Ceiling((double)area.Width * height / area.Height));
        if (height == 0) height = checked((int)Math.Ceiling((double)area.Height * width / area.Width));
        if (width is <= 0 or > 8192 || height is <= 0 or > 8192 || (long)width * height > PageCanvas.MaxPixelsPerCall)
            throw new ArgumentOutOfRangeException(nameof(width));
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            double py = ((flip ? height - y - 1 : y) + .5) * area.Height / height - .5;
            for (int x = 0; x < width; x++)
            {
                double px = (x + .5) * area.Width / width - .5;
                int dest = (y * width + x) * 4;
                if (nearest || width == area.Width && height == area.Height)
                {
                    int input = Index((int)(px + .5), (int)(py + .5));
                    if (input >= 0) source.Pixels.AsSpan(input, 4).CopyTo(pixels.AsSpan(dest, 4));
                    continue;
                }
                // Sample in premultiplied space, keeping the transparent margin outside the source.
                int ix = (int)Math.Floor(px), iy = (int)Math.Floor(py);
                double dx = px - ix, dy = py - iy;
                double r = 0, g = 0, b = 0, a = 0;
                for (int j = 0; j < 2; j++)
                for (int i = 0; i < 2; i++)
                {
                    int input = Index(ix + i, iy + j);
                    if (input < 0) continue;
                    double alpha = source.Pixels[input + 3] * (i == 0 ? 1 - dx : dx) * (j == 0 ? 1 - dy : dy);
                    a += alpha;
                    r += source.Pixels[input] * alpha;
                    g += source.Pixels[input + 1] * alpha;
                    b += source.Pixels[input + 2] * alpha;
                }
                if (a == 0) continue;
                pixels[dest] = (byte)Math.Round(r / a);
                pixels[dest + 1] = (byte)Math.Round(g / a);
                pixels[dest + 2] = (byte)Math.Round(b / a);
                pixels[dest + 3] = (byte)Math.Round(a);
            }
        }
        return source with { Size = new(width, height), Pixels = pixels };

        int Index(int x, int y)
        {
            long sx = (long)area.X + Math.Clamp(x, 0, area.Width - 1);
            long sy = (long)area.Y + Math.Clamp(y, 0, area.Height - 1);
            return sx < 0 || sx >= source.Size.Width || sy < 0 || sy >= source.Size.Height ? -1 :
                (int)(sy * source.Size.Width + sx) * 4;
        }
    }

    // The host bitmap uses 8-bit sRGB. Convert pixel transfers in linear light and clip on output.
    private static void ConvertCanvasGamut(Span<byte> rgba, bool toP3)
    {
        Span<float> linear = stackalloc float[256];
        for (int i = 0; i < 256; i++)
        {
            float v = i / 255f;
            linear[i] = v < .04045f ? v / 12.92f : MathF.Pow((v + .055f) / 1.055f, 2.4f);
        }
        static byte Pack(float v) => (byte)Math.Clamp(MathF.Round(255 * (v <= .0031308f ? 12.92f * v :
            1.055f * MathF.Pow(v, 1 / 2.4f) - .055f)), 0, 255);
        for (int i = 0; i < rgba.Length; i += 4)
        {
            float r = linear[rgba[i]], g = linear[rgba[i + 1]], b = linear[rgba[i + 2]];
            rgba[i] = Pack(toP3 ? .822462f * r + .177538f * g : 1.22494f * r - .22494f * g);
            rgba[i + 1] = Pack(toP3 ? .033194f * r + .966806f * g : -.042057f * r + 1.042057f * g);
            rgba[i + 2] = Pack(toP3 ? .017083f * r + .072397f * g + .91052f * b : -.019638f * r - .078636f * g + 1.098274f * b);
        }
    }
}
