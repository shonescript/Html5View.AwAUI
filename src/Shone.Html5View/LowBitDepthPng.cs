using System.Buffers.Binary;
using System.IO.Compression;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Imaging;

namespace Shone.Html5;

// AwAUI's PNG decoder accepts 8/16-bit samples only. Indexed and grayscale PNGs may use
// 1, 2 or 4 bits per sample; expand those bounded inputs here before still decoding with
// the shared codec for every other PNG.
internal static class LowBitDepthPng
{
    private const int MaxRawBytes = 64 * 1024 * 1024;

    internal static bool IsLowBit(ReadOnlySpan<byte> png) =>
        png.Length >= 33 && png[24] is 1 or 2 or 4 && png[25] is 0 or 3;

    internal static Bitmap? Decode(byte[] png, int width, int height, long maxPixels)
    {
        int bitDepth = png[24], colorType = png[25];
        if (colorType is not (0 or 3) || png[28] != 0 || (long)width * height > maxPixels) return null;
        long strideLong = ((long)width * bitDepth + 7) / 8;
        long rawLong = (strideLong + 1) * height;
        if (strideLong <= 0 || rawLong > MaxRawBytes || rawLong > int.MaxValue) return null;
        int stride = (int)strideLong;
        byte[]? palette = null, transparency = null;
        using var idat = new MemoryStream();
        int pos = 8;
        while (pos + 8 <= png.Length)
        {
            long length = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(pos));
            if (length > png.Length - pos - 12) return null;
            int body = pos + 8, len = (int)length;
            var kind = png.AsSpan(pos + 4, 4);
            if (kind.SequenceEqual("PLTE"u8))
            {
                if (len == 0 || len % 3 != 0 || len > 768) return null;
                palette = png.AsSpan(body, len).ToArray();
            }
            else if (kind.SequenceEqual("tRNS"u8))
            {
                if (len > 256) return null;
                transparency = png.AsSpan(body, len).ToArray();
            }
            else if (kind.SequenceEqual("IDAT"u8)) idat.Write(png, body, len);
            pos = body + len + 4;
            if (kind.SequenceEqual("IEND"u8)) break;
        }
        if (colorType == 3 && palette == null) return null;
        if (idat.Length == 0 || rawLong > (idat.Length + 1) * 1032L) return null;
        byte[] raw;
        try
        {
            raw = new byte[rawLong];
            using var input = new ZLibStream(new MemoryStream(idat.GetBuffer(), 0, (int)idat.Length, false), CompressionMode.Decompress);
            int read = 0;
            while (read < raw.Length)
            {
                int count = input.Read(raw, read, raw.Length - read);
                if (count == 0) break;
                read += count;
            }
            if (read != raw.Length) return null;
        }
        catch (InvalidDataException) { return null; }
        Unfilter(raw, stride, height);
        var rgba = new byte[width * height * 4];
        int mask = (1 << bitDepth) - 1;
        int grayScale = colorType == 0 ? 255 / mask : 0;
        int transparentGray = colorType == 0 && transparency is { Length: >= 2 }
            ? (transparency[0] << 8) | transparency[1] : -1;
        for (int y = 0; y < height; y++)
        {
            int row = y * (stride + 1) + 1;
            for (int x = 0; x < width; x++)
            {
                int bit = x * bitDepth;
                int shift = 8 - bitDepth - (bit & 7);
                int sample = (raw[row + (bit >> 3)] >> shift) & mask;
                int d = (y * width + x) * 4;
                if (colorType == 3)
                {
                    if (sample * 3 + 2 >= palette!.Length) return null;
                    rgba[d] = palette[sample * 3];
                    rgba[d + 1] = palette[sample * 3 + 1];
                    rgba[d + 2] = palette[sample * 3 + 2];
                    rgba[d + 3] = transparency != null && sample < transparency.Length ? transparency[sample] : (byte)255;
                }
                else
                {
                    byte gray = (byte)(sample * grayScale);
                    rgba[d] = rgba[d + 1] = rgba[d + 2] = gray;
                    rgba[d + 3] = sample == transparentGray ? (byte)0 : (byte)255;
                }
            }
        }
        return Bitmap.FromRgbaUnpremultiplied(rgba, new PixelSize(width, height));
    }

    private static void Unfilter(byte[] raw, int stride, int height)
    {
        for (int y = 0; y < height; y++)
        {
            int row = y * (stride + 1), filter = raw[row];
            int cur = row + 1, prev = row - stride;
            for (int i = 0; i < stride; i++)
            {
                int a = i >= 1 ? raw[cur + i - 1] : 0;
                int b = y > 0 ? raw[prev + i] : 0;
                int c = y > 0 && i >= 1 ? raw[prev + i - 1] : 0;
                int pred = filter switch
                {
                    0 => 0, 1 => a, 2 => b, 3 => (a + b) >> 1, 4 => Paeth(a, b, c),
                    _ => throw new InvalidDataException("Bad PNG filter."),
                };
                raw[cur + i] = (byte)(raw[cur + i] + pred);
            }
        }
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }
}
