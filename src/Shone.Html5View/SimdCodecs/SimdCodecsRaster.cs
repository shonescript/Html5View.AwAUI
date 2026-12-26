using System.Runtime.InteropServices;
using AwAUI;
using Bitmap = AwAUI.Graphics.Bitmap;
using Sdcb.SimdCodecs.Abstractions;
using Sdcb.SimdCodecs.Jpeg2000;
using Sdcb.SimdCodecs.Pnm;
using Sdcb.SimdCodecs.Qoi;
using Sdcb.SimdCodecs.Tiff;

namespace Shone.Html5;

// Only formats outside AwAUI's built-in decoders reach this path. A document
// image uses the first page of a TIFF, never a stack of full-size rasters.
internal static class SimdCodecsRaster
{
    private static readonly DecodeOptions Options = new() { ApplyOrientation = true };

    internal static string? Detect(ReadOnlySpan<byte> bytes)
    {
        if (TiffImageDecoder.CanDecode(bytes)) return "image/tiff";
        if (Jpeg2000ImageDecoder.CanDecode(bytes)) return "image/jp2";
        if (QoiImageDecoder.CanDecode(bytes)) return "image/qoi";
        if (PnmImageDecoder.CanDecode(bytes)) return "image/x-portable-anymap";
        return null;
    }

    private static ImageDecoderRegistration? ReadHeader(ReadOnlySpan<byte> bytes, string type,
        int maxPixels, out PixelSize size)
    {
        size = default;
        var decoder = type switch
        {
            "image/tiff" => TiffImageDecoder.Registration,
            "image/jp2" => Jpeg2000ImageDecoder.Registration,
            "image/qoi" => QoiImageDecoder.Registration,
            "image/x-portable-anymap" => PnmImageDecoder.Registration,
            _ => null
        };
        if (decoder == null || maxPixels <= 0 || !decoder.TryReadInfo(bytes, out var info) ||
            info.Width is <= 0 or > 4096 || info.Height is <= 0 or > 4096 ||
            (long)info.Width * info.Height > maxPixels) return null;

        var (width, height) = Options.GetOutputSize(info);
        size = new(width, height);
        return decoder;
    }

    // WebCodecs uses straight alpha. Keep the original channel values even for
    // nearly transparent pixels and avoid a temporary display bitmap.
    internal static CanvasFrame? DecodeFrame(ReadOnlySpan<byte> bytes, string type, int maxPixels)
    {
        if (ReadHeader(bytes, type, maxPixels, out var size) is not { } decoder) return null;
        var pixels = new byte[checked(size.Width * size.Height * 4)];
        return decoder.TryDecodeInto(bytes, pixels, size.Width * 4, PixelFormat.Rgba32, Options, default)
            ? new CanvasFrame(size, pixels) : null;
    }

    internal static Bitmap? Decode(ReadOnlySpan<byte> bytes, string type, int maxPixels)
    {
        if (ReadHeader(bytes, type, maxPixels, out var size) is not { } decoder) return null;
        var bitmap = new Bitmap(size);
        bool decoded = false;
        try
        {
            // An owned AwAUI bitmap allocates one contiguous RowBytes * Height
            // buffer. Only expose it for the synchronous decode into this new bitmap.
            var pixels = MemoryMarshal.CreateSpan(ref bitmap.GetRow(0)[0], checked(bitmap.RowBytes * bitmap.Height));
            decoded = decoder.TryDecodeInto(bytes, pixels, bitmap.RowBytes, PixelFormat.Rgba32Premultiplied,
                Options, default);
            return decoded ? bitmap : null;
        }
        finally { if (!decoded) bitmap.Dispose(); }
    }
}
