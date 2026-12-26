using System.Buffers.Binary;
using AwAUI.Graphics;
using AwAUI.Imaging;

namespace Shone.Html5;

public sealed partial class HtmlDocument
{
    // Frozen frames can be referenced by canvas and in-flight display lists. Charge every
    // version once per document, including the versions which are not currently visible.
    private sealed class Playback(string key, Bitmap[] frames, int[] ends, int plays, double start)
    {
        internal readonly string Key = key;
        internal readonly Bitmap[] Frames = frames;
        internal readonly int[] Ends = ends;
        internal readonly int Plays = plays;
        internal readonly double Start = start;
        internal readonly HashSet<int> Consumers = [];
        internal int Index;
        internal bool Finished;
    }

    private readonly HashSet<Playback> _playbacks = [];
    private readonly Dictionary<int, Playback> _animatedSources = [];
    private int _animationFrames, _playingImages;

    private static readonly string ImageAccept = "image/png" +
        (ImagingCodecFeatures.IsJpegEnabled ? ",image/jpeg" : "") +
        (ImagingCodecFeatures.IsGifEnabled ? ",image/gif" : "") +
        (ImagingCodecFeatures.IsWebPEnabled ? ",image/webp" : "") +
        ",image/svg+xml" +
        (ImagingCodecFeatures.IsBmpIcoEnabled ? ",image/bmp,image/x-icon,image/vnd.microsoft.icon" : "") +
        ",image/tiff,image/qoi,image/x-portable-anymap,image/jp2";

    private static bool TryImageContentType(HtmlHostResponse response, out string? mime)
    {
        mime = null;
        foreach (var header in response.Headers)
        {
            if (!header.Name.Equals("content-type", StringComparison.OrdinalIgnoreCase)) continue;
            if (mime != null) return false;
            mime = header.Value.Split(';', 2)[0].Trim().ToLowerInvariant();
        }
        return true;
    }

    // Some servers label every resource as HTML or generic binary data.
    // Only trusted network image consumers may fall back to the bounded
    // raster decoder's signature checks. SVG still requires its own MIME.
    private bool AcceptNetworkRaster(ReadOnlySpan<byte> bytes, string? media) =>
        media == null || _trusted && media is ("" or "text/html" or "text/plain" or "application/octet-stream") ||
        MatchesMedia(bytes, media);

    private static bool MatchesMedia(ReadOnlySpan<byte> bytes, string media) =>
        ImageMediaType.Canonical(media) is { } expected && DetectRasterType(ImageDecoder.DetectFormat(bytes), bytes) == expected;

    internal static string? DetectRasterType(ImageFormat format, ReadOnlySpan<byte> bytes) => format switch
    {
        ImageFormat.Png => "image/png",
        ImageFormat.Gif => "image/gif",
        ImageFormat.Jpeg => "image/jpeg",
        ImageFormat.WebP => "image/webp",
        ImageFormat.Bmp => "image/bmp",
        ImageFormat.Ico => "image/x-icon",
#if UseSimdCodecs
        ImageFormat.Unknown => SimdCodecsRaster.Detect(bytes),
#endif
        _ => null
    };

    private Bitmap? DecodeAsset(int id, byte[] bytes, string source)
    {
        // A one-pixel Netpbm image can be smaller than the usual 12-byte header.
        if (bytes.Length is 0 or > MaxBytes) return null;
        var format = ImageDecoder.DetectFormat(bytes);
        if (format == ImageFormat.Png) return Decode(bytes);
        if (format != ImageFormat.Unknown && bytes.Length < 12) return null;
        bool share = format is ImageFormat.Gif or ImageFormat.WebP &&
            (id < 0 || _dom.Tag(id) == "img") && source.StartsWith("data:", StringComparison.OrdinalIgnoreCase);
        if (share)
            foreach (var existing in _playbacks)
                if (existing.Key == source) return Join(existing);

        try
        {
            if (format is ImageFormat.Bmp or ImageFormat.Ico or ImageFormat.Unknown)
            {
#if UseSimdCodecs
                string? extended = format == ImageFormat.Unknown ? SimdCodecsRaster.Detect(bytes) : null;
                if (format == ImageFormat.Unknown && extended == null) return null;
#else
                if (format == ImageFormat.Unknown) return null;
#endif
                // These decoders enforce a caller-provided pixel limit before allocating.
                // Reclaim retired versions before calculating the space left for this image.
                if (!ReserveVersion((int)MaxPixelsPerImage) && !ReserveVersion(1)) return null;
                int limit = (int)Math.Min(MaxPixelsPerImage, MaxPixels - _pixels);
#if UseSimdCodecs
                var still = extended != null ? SimdCodecsRaster.Decode(bytes, extended, limit) : ImageDecoder.Decode(bytes, limit);
#else
                var still = ImageDecoder.Decode(bytes, limit);
#endif
                if (still == null || CanLoad(still.Width, still.Height)) return still;
                still.Dispose();
                return null;
            }
            if (format == ImageFormat.Jpeg)
            {
                var header = JpegCodec.ReadInfo(bytes);
                if (!header.IsDecodable || !CanLoad(header.Width, header.Height)) return null;
                return ImageDecoder.Decode(bytes, (long)header.Width * header.Height);
            }
            if (format == ImageFormat.WebP)
            {
                var header = WebPCodec.ReadInfo(bytes);
                if (!CanLoad(header.Width, header.Height) || header.FrameCount > 128) return null;
                if (!header.IsAnimated) return ImageDecoder.Decode(bytes, (long)header.Width * header.Height);
                if (header.FrameCount is < 1 or > 128 ||
                    (long)header.Width * header.Height * header.FrameCount > 4_194_304) return null;
            }
            else if (format != ImageFormat.Gif || !CheckGif(bytes)) return null;

            var animation = ImageDecoder.DecodeAnimation(bytes);
            int count = animation.FrameCount;
            if (count is < 1 or > 128 || !CanLoad(animation.Width, animation.Height)) return null;
            if (count == 1 || _playingImages >= 8 || id >= 0 && _dom.Tag(id) == "video") return animation.RenderFrame(0);
            long pixels = (long)animation.Width * animation.Height * count;
            if (pixels > 4_194_304 || !ReserveVersion((int)pixels, count)) return null;
            var ends = new int[count];
            int total = 0;
            for (int i = 0; i < count; i++)
            {
                double delay = animation.Frames[i].Duration.TotalMilliseconds;
                if (delay > 600_000) return null;
                total += delay < 20 ? 100 : (int)delay;
                if (total > 600_000) return null;
                ends[i] = total;
            }
            var frames = new Bitmap[count];
            try
            {
                for (int i = 0; i < count; i++) frames[i] = animation.RenderFrame(i);
            }
            catch
            {
                foreach (var frame in frames) frame?.Dispose();
                throw;
            }
            // AwAUI exposes GIF loop count as zero for both an omitted loop
            // extension and an explicit infinite loop on some decoder paths.
            // The file-level extension is authoritative for the HTML behavior.
            int plays = format == ImageFormat.Gif && !HasGifLoopExtension(bytes) ? 1 : animation.LoopCount;
            var playback = new Playback(share ? source : "", frames, ends, plays, PageTime);
            _playbacks.Add(playback);
            _animationFrames += count;
            _pixels += pixels;
            _playingImages++;
            return Join(playback);
        }
        catch (IndexOutOfRangeException) when (format == ImageFormat.Ico) { return null; } // damaged embedded PNG
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IOException or ArgumentException or OverflowException)
        {
            return null;
        }

        bool CanLoad(int width, int height) => width is > 0 and <= 4096 && height is > 0 and <= 4096 &&
            (long)width * height <= MaxPixelsPerImage && ReserveVersion(width * height);
        Bitmap Join(Playback playback)
        {
            _animatedSources.Add(id, playback);
            playback.Consumers.Add(id);
            return playback.Frames[playback.Index];
        }
    }

    private static bool HasGifLoopExtension(ReadOnlySpan<byte> data) => data.IndexOf("NETSCAPE2.0"u8) >= 0 ||
        data.IndexOf("ANIMEXTS1.0"u8) >= 0;

    // Reject oversized canvas or local image descriptors before the GIF compositor allocates.
    private bool CheckGif(ReadOnlySpan<byte> data)
    {
        if (!ValidGif(data)) return false;
        return ReserveVersion(BinaryPrimitives.ReadUInt16LittleEndian(data[6..]) * BinaryPrimitives.ReadUInt16LittleEndian(data[8..]));
    }

    internal static bool ValidGif(ReadOnlySpan<byte> data)
    {
        if (data.Length < 14) return false;
        int width = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]);
        int height = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]);
        if (width is < 1 or > 4096 || height is < 1 or > 4096 || (long)width * height > MaxPixelsPerImage) return false;
        int cursor = 13 + Palette(data[10]), count = 0;
        while (cursor < data.Length)
        {
            switch (data[cursor++])
            {
                case 0x3b: return count != 0 && cursor == data.Length && (long)width * height * count <= 4_194_304;
                case 0x21: cursor++; break;
                case 0x2c:
                    if (++count > 128 || cursor + 9 > data.Length) return false;
                    int x = BinaryPrimitives.ReadUInt16LittleEndian(data[cursor..]);
                    int y = BinaryPrimitives.ReadUInt16LittleEndian(data[(cursor + 2)..]);
                    int w = BinaryPrimitives.ReadUInt16LittleEndian(data[(cursor + 4)..]);
                    int h = BinaryPrimitives.ReadUInt16LittleEndian(data[(cursor + 6)..]);
                    if (w == 0 || h == 0 || x + w > width || y + h > height) return false;
                    cursor += 9 + Palette(data[cursor + 8]);
                    if (cursor >= data.Length || data[cursor++] is < 2 or > 8) return false;
                    break;
                default: return false;
            }
            while (cursor < data.Length && data[cursor] != 0) cursor += 1 + data[cursor];
            cursor++;
        }
        return false;
        static int Palette(byte flags) => (flags & 128) != 0 ? 6 << (flags & 7) : 0;
    }

    private bool SampleImages()
    {
        if (_playingImages == 0) return false;
        bool changed = false;
        foreach (var playback in _playbacks)
        {
            if (playback.Finished) continue;
            double elapsed = Math.Max(0, PageTime - playback.Start);
            int cycle = playback.Ends[^1], next = playback.Ends.Length - 1;
            if (playback.Plays > 0 && elapsed >= cycle * (double)playback.Plays)
            {
                playback.Finished = true;
                _playingImages--;
            }
            else
            {
                double offset = elapsed % cycle;
                next = 0;
                while (next < playback.Ends.Length - 1 && offset >= playback.Ends[next]) next++;
            }
            if (next == playback.Index) continue;
            changed = true;
            playback.Index = next;
            foreach (var id in playback.Consumers)
            {
                var image = playback.Frames[next];
                if (id < 0)
                {
                    var owner = _backgroundIds[id];
                    owner.Picture = image;
                    PublishBackground(owner);
                    continue;
                }
                _canvas!.SetImage(id, image);
                Tree.AnimateImage(id, image);
            }
        }
        return changed;
    }

    private void StopAnimation(int id)
    {
        if (!_animatedSources.Remove(id, out var playback)) return;
        if (id >= 0) _canvas!.RemoveImage(id);
        playback.Consumers.Remove(id);
        if (playback.Consumers.Count != 0) return;
        if (!playback.Finished) _playingImages--;
        _animationFrames -= playback.Frames.Length;
        _playbacks.Remove(playback);
        foreach (var image in playback.Frames)
            if (_canvas!.Borrows(image)) _borrowed.Add(image);
            else Release(image);
    }
}
