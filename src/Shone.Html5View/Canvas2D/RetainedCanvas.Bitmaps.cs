using System.Buffers.Binary;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Imaging;

namespace Shone.Html5;

internal sealed partial class RetainedCanvas
{
    // A snapshot is independent of the source element, including its future resizes and draws.
    // Once published, a snapshot can outlive close() and the document in a renderer display list.
    private readonly HashSet<Bitmap> _snapshots = [], _publishedSnapshots = [], _closedSnapshots = [];
    private readonly List<(WeakReference<Bitmap> Image, int Pixels)> _retiredSnapshots = [];
    private int _snapshotPixels;

    internal override CanvasFrame? ReadSource(int id, bool canvas)
    {
        if (canvas)
        {
            var size = Get(id).Size;
            if ((long)size.Width * size.Height is <= 0 or > MaxPixelsPerCall) return null;
            return Read(id, 0, 0, size.Width, size.Height) is { } pixels ? new(size, pixels) : null;
        }
        if (!_images.TryGetValue(id, out var image) || (long)image.Width * image.Height > MaxPixelsPerCall) return null;
        return new(image.Size, image.ToRgbaUnpremultiplied());
    }

    internal override bool StoreSnapshot(int id, CanvasFrame frame)
    {
        ReleaseSnapshots(disposing: false);
        int pixels = frame.Size.Width * frame.Size.Height;
        if (id >= 0 || !AcceptsImage(id) || _snapshots.Count + _retiredSnapshots.Count >= MaxSources ||
            pixels is <= 0 or > MaxPixelsPerCall || _snapshotPixels + pixels > 8 * MaxPixelsPerCall) return false;
        var image = Bitmap.FromRgbaUnpremultiplied(frame.Pixels, frame.Size);
        _images.Add(id, image);
        _snapshots.Add(image);
        _snapshotPixels += pixels;
        return true;
    }

    internal override void CloseSnapshot(int id)
    {
        if (id >= 0 || !_images.Remove(id, out var image)) return;
        _closedSnapshots.Add(image);
        ReleaseSnapshots(disposing: false);
    }

    private void ReleaseSnapshots(bool disposing)
    {
        if (disposing)
        {
            foreach (var image in _snapshots)
                if (!_publishedSnapshots.Contains(image)) image.Dispose();
            _snapshots.Clear();
            _closedSnapshots.Clear();
            _publishedSnapshots.Clear();
            _retiredSnapshots.Clear();
            return;
        }
        for (int i = _retiredSnapshots.Count - 1; i >= 0; i--)
            if (!_retiredSnapshots[i].Image.TryGetTarget(out _))
            {
                _snapshotPixels -= _retiredSnapshots[i].Pixels;
                _retiredSnapshots.RemoveAt(i);
            }
        if (_closedSnapshots.Count == 0) return;
        foreach (var image in _closedSnapshots.ToArray())
        {
            if (Borrows(image)) continue;
            _closedSnapshots.Remove(image);
            _snapshots.Remove(image);
            if (_publishedSnapshots.Remove(image))
                _retiredSnapshots.Add((new(image), image.Width * image.Height));
            else
            {
                _snapshotPixels -= image.Width * image.Height;
                image.Dispose();
            }
        }
    }

    internal override bool SupportsImageType(string type) => ImageMediaType.Canonical(type) switch
    {
        "image/png" or "image/tiff" or "image/qoi" or "image/x-portable-anymap" or "image/jp2" => true,
        "image/jpeg" => ImagingCodecFeatures.IsJpegEnabled,
        "image/gif" => ImagingCodecFeatures.IsGifEnabled,
        "image/webp" => ImagingCodecFeatures.IsWebPEnabled,
        "image/bmp" or "image/x-icon" => ImagingCodecFeatures.IsBmpIcoEnabled,
        _ => false
    };

    internal override CanvasFrame? DecodeFrame(string type, byte[] bytes, int index)
    {
        if (index is < 0 or >= 128 || bytes.Length is 0 or > 4_194_304) return null;
        var format = ImageDecoder.DetectFormat(bytes);
        if (format != ImageFormat.Unknown && bytes.Length < 12) return null;
        string? actual = HtmlDocument.DetectRasterType(format, bytes);
        if (actual == null || type != "" && actual != ImageMediaType.Canonical(type)) return null;
        try
        {
            bool animated = format == ImageFormat.Gif;
            if (animated && !HtmlDocument.ValidGif(bytes)) return null;
            if (format == ImageFormat.WebP)
            {
                var info = WebPCodec.ReadInfo(bytes);
                long pixels = (long)info.Width * info.Height;
                if (pixels is <= 0 or > MaxPixelsPerCall || info.FrameCount > 128 || pixels * info.FrameCount > 4_194_304) return null;
                animated = info.IsAnimated;
            }
            if (!animated)
            {
                if (index != 0) return null;
                if (format == ImageFormat.Png && bytes.Length >= 33 && LowBitDepthPng.IsLowBit(bytes))
                {
                    int w = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16));
                    int h = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20));
                    if (w <= 0 || h <= 0 || (long)w * h > MaxPixelsPerCall) return null;
                    using var low = LowBitDepthPng.Decode(bytes, w, h, MaxPixelsPerCall);
                    return low == null ? null : new(low.Size, low.ToRgbaUnpremultiplied());
                }

#if UseSimdCodecs
                if (format == ImageFormat.Unknown) return SimdCodecsRaster.DecodeFrame(bytes, actual, MaxPixelsPerCall);
#endif

                using var still = ImageDecoder.Decode(bytes, MaxPixelsPerCall);
                return new(still.Size, still.ToRgbaUnpremultiplied());
            }
            var frames = ImageDecoder.DecodeAnimation(bytes);
            if (index >= frames.FrameCount || (long)frames.Width * frames.Height > MaxPixelsPerCall) return null;
            double timestamp = 0;
            for (int i = 0; i < index; i++) timestamp += frames.Frames[i].Duration.TotalMicroseconds;
            using var frame = frames.RenderFrame(index);
            return new(frame.Size, frame.ToRgbaUnpremultiplied(), frames.FrameCount, frames.LoopCount, timestamp,
                frames.Frames[index].Duration.TotalMicroseconds);
        }
        catch (IndexOutOfRangeException) when (format == ImageFormat.Ico) { return null; } // damaged embedded PNG
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or NotSupportedException or OverflowException)
        {
            return null;
        }
    }
}
