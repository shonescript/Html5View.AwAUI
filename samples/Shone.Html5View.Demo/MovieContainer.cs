using System.Buffers.Binary;
using SharpH26X;
using SharpMP4.Common;

namespace Shone.Html5;

// The host only needs a file type and a provisional display size. A future
// SharpMP4 track reader can replace Inspect without taking over HTTP or playback.
internal readonly record struct MovieContainer(string MediaType, int Width, int Height)
{
    internal static MovieContainer? Inspect(ReadOnlySpan<byte> file)
    {
        // Bounded, fixed-depth ISO BMFF walk. Skip samples without copying them.
        // An initialization segment or a lone media fragment is not a movie.
        int budget = 4096;
        bool media = false, quickTime = false, brand = false;
        ReadOnlySpan<byte> movie = default;
        while (!file.IsEmpty)
        {
            if (!Take(ref file, ref budget, out var tag, out var body)) return null;
            if (tag.SequenceEqual("ftyp"u8))
            {
                if (brand || body.Length < 8 || body.Length % 4 != 0) return null;
                brand = true;
                quickTime = body[..4].SequenceEqual("qt  "u8);
                var major = body[..4];
                if (major.SequenceEqual("avif"u8) || major.SequenceEqual("avis"u8) ||
                    major.SequenceEqual("heic"u8) || major.SequenceEqual("mif1"u8))
                    return null;
            }
            else if (tag.SequenceEqual("mdat"u8)) media |= !body.IsEmpty;
            else if (tag.SequenceEqual("moov"u8))
            {
                if (!movie.IsEmpty) return null;
                movie = body;
            }
        }
        if (!media || movie.IsEmpty) return null;
        bool audio = false;
        while (Take(ref movie, ref budget, out var tag, out var track))
        {
            if (!tag.SequenceEqual("trak"u8)) continue;
            var mdia = Find(track, "mdia"u8, ref budget);
            var handler = Find(mdia, "hdlr"u8, ref budget);
            if (handler.Length < 12) continue;
            var minf = Find(mdia, "minf"u8, ref budget);
            var stbl = Find(minf, "stbl"u8, ref budget);
            var stsd = Find(stbl, "stsd"u8, ref budget);
            if (stsd.Length < 8 || BinaryPrimitives.ReadUInt32BigEndian(stsd[4..]) == 0) continue;
            var entries = stsd[8..];
            if (!Take(ref entries, ref budget, out var codec, out var entry)) continue;
            if (handler.Slice(8, 4).SequenceEqual("soun"u8))
            {
                audio |= entry.Length >= 28;
                continue;
            }
            if (!handler.Slice(8, 4).SequenceEqual("vide"u8) || entry.Length < 78) continue;
            int width = BinaryPrimitives.ReadUInt16BigEndian(entry[24..]);
            int height = BinaryPrimitives.ReadUInt16BigEndian(entry[26..]);
            if (width is 0 or > 16384 || height is 0 or > 16384) continue;
            // avc3 and hev1 may carry the parameter sets in the samples.
            if (codec.SequenceEqual("avc1"u8) && !AvcConfig(Find(entry[78..], "avcC"u8, ref budget))) return null;
            if (codec.SequenceEqual("hvc1"u8) && !HevcConfig(Find(entry[78..], "hvcC"u8, ref budget))) return null;
            return new(quickTime || !brand ? "video/quicktime" : "video/mp4", width, height);
        }
        return audio ? new MovieContainer(quickTime ? "video/quicktime" : "audio/mp4", 0, 0) : null;
    }

    private static bool AvcConfig(ReadOnlySpan<byte> data) =>
        data.Length >= 8 && data[0] == 1 && (data[5] & 31) > 0 && IsSequenceHeader(data[6..], hevc: false);

    private static bool HevcConfig(ReadOnlySpan<byte> data)
    {
        if (data.Length < 23 || data[0] != 1) return false;
        int arrays = data[22];
        data = data[23..];
        int budget = 256;
        while (arrays-- > 0 && data.Length >= 3)
        {
            bool sps = (data[0] & 63) == 33;
            int count = BinaryPrimitives.ReadUInt16BigEndian(data[1..]);
            data = data[3..];
            while (count-- > 0)
            {
                if (--budget < 0 || data.Length < 2) return false;
                if (sps) return IsSequenceHeader(data, hevc: true);
                int length = BinaryPrimitives.ReadUInt16BigEndian(data);
                if (length > data.Length - 2) return false;
                data = data[(length + 2)..];
            }
        }
        return false;
    }

    private static bool IsSequenceHeader(ReadOnlySpan<byte> data, bool hevc)
    {
        if (data.Length < 2) return false;
        int length = BinaryPrimitives.ReadUInt16BigEndian(data);
        if (length < 4 || length > data.Length - 2) return false;
        // Only the NAL header goes through the RBSP bit reader, never a box
        // length or a whole downloaded sample.
        using var bits = new ItuStream(data.Slice(2, 2).ToArray(), 0, 2, NullMp4Logger.Instance);
        bits.ReadUnsignedInt(16, 1, out byte forbidden, "forbidden_zero_bit");
        if (forbidden != 0) return false;
        if (!hevc)
        {
            bits.ReadUnsignedInt(15, 2, out byte reference, "nal_ref_idc");
            bits.ReadUnsignedInt(13, 5, out byte kind, "nal_unit_type");
            return reference != 0 && kind == 7;
        }
        bits.ReadUnsignedInt(15, 6, out byte type, "nal_unit_type");
        bits.ReadUnsignedInt(9, 6, out byte _, "nuh_layer_id");
        bits.ReadUnsignedInt(3, 3, out byte temporal, "nuh_temporal_id_plus1");
        return type == 33 && temporal != 0;
    }

    private static ReadOnlySpan<byte> Find(ReadOnlySpan<byte> boxes, ReadOnlySpan<byte> name, ref int budget)
    {
        while (Take(ref boxes, ref budget, out var tag, out var body))
            if (tag.SequenceEqual(name)) return body;
        return default;
    }

    private static bool Take(scoped ref ReadOnlySpan<byte> boxes, scoped ref int budget,
        out ReadOnlySpan<byte> tag, out ReadOnlySpan<byte> body)
    {
        tag = body = default;
        if (boxes.Length < 8 || --budget < 0) return false;
        ulong size = BinaryPrimitives.ReadUInt32BigEndian(boxes);
        int header = 8;
        if (size == 1)
        {
            if (boxes.Length < 16) return false;
            size = BinaryPrimitives.ReadUInt64BigEndian(boxes[8..]);
            header = 16;
        }
        else if (size == 0) size = (ulong)boxes.Length;
        if (size < (ulong)header || size > (ulong)boxes.Length) return false;
        tag = boxes.Slice(4, 4);
        body = boxes[header..(int)size];
        boxes = boxes[(int)size..];
        return true;
    }
}
