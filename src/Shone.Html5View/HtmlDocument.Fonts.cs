using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Text;
using AwAUI.Text.OpenType;

namespace Shone.Html5;

public sealed partial class HtmlDocument
{
    // The host font collection may be shared between views. Keep web fonts
    // and shape cache private to this document, including its Canvas text.
    private sealed class DocumentFonts(HtmlDocument document, FontManager fallback) : FontManager
    {
        public override FontRegistration Register(FontSource source, in FontDescriptor? overrideDescriptor = null) =>
            throw new NotSupportedException("Document fonts are selected through CSS.");
        public override IReadOnlyList<string> FamilyNames => fallback.FamilyNames;

        public override FontFace? Match(in FontQuery query) =>
            Find(query, -1, null) ?? fallback.Match(query);

        public override FontFace? Fallback(int codePoint, in FontQuery baseQuery, string? locale) =>
            Find(baseQuery, codePoint, locale) ?? fallback.Fallback(codePoint, baseQuery, locale);

        private FontFace? Find(in FontQuery query, int codePoint, string? locale)
        {
            if (document._disposed || document._layout?.ActiveFonts is not { } rules ||
                rules.Count == 0 && document._scriptFonts.Count == 0) return null;
            foreach (var name in query.Families)
            {
                CssWebFont? best = null;
                int score = int.MaxValue;
                foreach (var rule in rules)
                {
                    if (!name.Equals(rule.Family, StringComparison.OrdinalIgnoreCase) || codePoint >= 0 && !rule.Covers(codePoint)) continue;
                    int distance = (query.Style == rule.Style ? 0 : 2000) + Math.Abs(query.Weight.Value - rule.Weight);
                    if (distance > score) continue;
                    best = rule;
                    score = distance;
                }
                foreach (var rule in document._scriptFonts.Values)
                {
                    if (!name.Equals(rule.Family, StringComparison.OrdinalIgnoreCase) || codePoint >= 0 && !rule.Covers(codePoint)) continue;
                    int distance = (query.Style == rule.Style ? 0 : 2000) + Math.Abs(query.Weight.Value - rule.Weight);
                    if (distance > score) continue;
                    best = rule;
                    score = distance;
                }
                if (best == null) continue;
                var face = document.FontFor(best);
                if (face is RangeFace local && query.Weight.Value >= 600 && best.Weight < 600 && best.LocalFamily != null)
                    face = local.BoldVariant(fallback);
                if (face != null && (codePoint < 0 || face.TryGetGlyph(codePoint, out _))) return face;
                if (face == null && document._fontBlocks.TryGetValue(best, out var block))
                {
                    // Shape with the actual fallback metrics while suppressing
                    // its ink only during this particular face's block period.
                    var substitute = codePoint < 0 ? fallback.Match(query) ??
                        fallback.Match(new FontQuery(document._embeddedText!.DefaultFontFamilies,
                            query.Weight, query.Style, query.Stretch)) : fallback.Fallback(codePoint, query, locale);
                    if (substitute == null) continue;
                    if (!block.Faces.TryGetValue(substitute, out var invisible))
                    {
                        if (block.Faces.Count >= 16) block.Faces.Clear();
                        block.Faces.Add(substitute, invisible = new RangeFace(substitute, best, hidden: true));
                    }
                    return invisible;
                }
            }
            return null;
        }
    }

    private sealed class RangeFace(FontFace original, CssWebFont rule, bool hidden = false) : FontFace
    {
        private FontFace? _bold;

        // A local() fallback family can have a real bold face even when the
        // alias declares only a regular face. Prefer that to offsetting ink.
        internal FontFace BoldVariant(FontManager fonts)
        {
            if (_bold != null) return _bold;
            var bold = fonts.Match(new FontQuery(rule.LocalFamily!, new FontWeight(700), rule.Style));
            return _bold = bold != null && bold.Descriptor.Weight.Value >= 600 &&
                bold.Descriptor.FamilyName.Equals(original.Descriptor.FamilyName, StringComparison.OrdinalIgnoreCase)
                ? new RangeFace(bold, rule with { Weight = bold.Descriptor.Weight.Value }) : this;
        }

        public override FontDescriptor Descriptor => new(rule.Family, new FontWeight(rule.Weight), rule.Style);
        public override FontMetrics Metrics => original.Metrics;
        public override int GlyphCount => original.GlyphCount;
        public override OutlineFormat OutlineFormat => original.OutlineFormat;
        public override IReadOnlyList<VariationAxis> Axes => original.Axes;
        public override ReadOnlyMemory<byte> GetTable(uint tag)
        {
            const uint colr = 0x434f4c52, cpal = 0x4350414c, cbdt = 0x43424454, sbix = 0x73626978, svg = 0x53564720;
            return hidden && tag is colr or cpal or cbdt or sbix or svg ? default : original.GetTable(tag);
        }
        public override bool TryGetGlyph(int codePoint, out ushort glyph)
        {
            glyph = 0;
            return rule.Covers(codePoint) && original.TryGetGlyph(codePoint, out glyph);
        }
        public override int GetAdvance(ushort glyph) => original.GetAdvance(glyph);
        public override int GetKerning(ushort left, ushort right) => original.GetKerning(left, right);
        public override bool TryGetGlyphBounds(ushort glyph, out Rect bounds) => original.TryGetGlyphBounds(glyph, out bounds);
        public override bool GetOutline(ushort glyph, in FontVariation variation, PathBuilder sink, in Matrix3x2 transform) =>
            hidden || original.GetOutline(glyph, variation, sink, transform);
        public override GlyphImage? GetColorGlyph(ushort glyph, float size) => hidden ? null : original.GetColorGlyph(glyph, size);
    }

    private readonly Dictionary<string, FontFace?> _fontAssets = new(StringComparer.Ordinal);
    private readonly Dictionary<CssWebFont, FontFace> _fontFaces = new(ReferenceEqualityComparer.Instance);
    private sealed class FontTransfer(double started)
    {
        internal readonly double Started = started;
        internal HtmlHostRequestToken? Token;
        internal bool Explicit;
    }
    private readonly Dictionary<string, FontTransfer> _fontLoads = new(StringComparer.Ordinal);
    private sealed class FontBlock(string source, double until)
    {
        internal readonly string Source = source;
        internal readonly double Until = until;
        internal readonly Dictionary<FontFace, FontFace> Faces = new(ReferenceEqualityComparer.Instance);
    }
    private readonly Dictionary<CssWebFont, FontBlock> _fontBlocks = new(ReferenceEqualityComparer.Instance);
    private double? _fontBlockDue;
    private readonly Dictionary<string, double> _fontDurations = new(StringComparer.Ordinal);
    private readonly Dictionary<int, CssWebFont> _scriptFonts = [];
    private int _fontBytes, _fontRequests;
    private bool _scheduleFonts;
    private TextEngine? _documentText;

    private void BindScriptFonts(PageScript runtime)
    {
        runtime.FontStatus = (rule, start) =>
        {
            if (_fontFaces.ContainsKey(rule)) return 2;
            if (start && FontFor(rule, explicitLoad: true) != null) return 2;
            string key = rule.Source;
            if (!key.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && !StyleAddress(key, out key))
                return start ? 3 : 0;
            if (_fontLoads.TryGetValue(key, out var transfer))
            {
                if (start) transfer.Explicit = true;
                return 1;
            }
            return _fontAssets.TryGetValue(key, out var face) ? face == null ? 3 : 2 : start ? 3 : 0;
        };
        runtime.FontSelection = (id, rule) =>
        {
            HashSet<string> changed = new(StringComparer.OrdinalIgnoreCase);
            if (_scriptFonts.Remove(id, out var previous))
            {
                _fontFaces.Remove(previous);
                if (_fontBlocks.Remove(previous)) ScheduleFontBlocks();
                changed.Add(previous.Family);
            }
            if (rule != null)
            {
                _scriptFonts[id] = rule;
                changed.Add(rule.Family);
            }
            _documentText?.ClearCaches();
            Tree.FontsAvailable(changed);
            Request();
        };
    }

    private void ScheduleFontBlocks()
    {
        double? next = null;
        foreach (var block in _fontBlocks.Values)
            if (next == null || block.Until < next) next = block.Until;
        if (next == _fontBlockDue) return;
        _fontBlockDue = next;
        RequestTask(_script?.NextTaskDue);
    }

    private static bool CanSwap(CssWebFont rule, double duration) =>
        rule.Display switch { "optional" => duration <= 100, "fallback" => duration <= 3100, _ => true };

    private void ReleaseFontBlocks(string? source = null, double? duration = null)
    {
        if (_fontBlocks.Count == 0 && duration == null) return;
        HashSet<string>? changed = null;
        foreach (var (rule, block) in _fontBlocks)
        {
            if (source != null ? block.Source != source : block.Until > PageTime) continue;
            _fontBlocks.Remove(rule);
            (changed ??= new(StringComparer.OrdinalIgnoreCase)).Add(rule.Family);
        }
        ScheduleFontBlocks();
        if (duration is { } elapsed)
        {
            foreach (var rule in Tree.ActiveFonts.Concat(_scriptFonts.Values))
                if (CanSwap(rule, elapsed) && StyleAddress(rule.Source, out string address) && address == source)
                    (changed ??= new(StringComparer.OrdinalIgnoreCase)).Add(rule.Family);
        }
        if (changed == null) return;
        _documentText?.ClearCaches();
        Tree.FontsAvailable(changed);
        Request();
    }

    private bool FontPolicyAllows(string source)
    {
        bool data = source.StartsWith("data:", StringComparison.OrdinalIgnoreCase);
        if (!data && !_allowStyleResources) return false;
        for (int id = _dom.FirstChild(_dom.Head); id >= 0; id = _dom.NextSibling(id))
        {
            if (_dom.Tag(id) != "meta" || !string.Equals(_dom.Attribute(id, "http-equiv"),
                "content-security-policy", StringComparison.OrdinalIgnoreCase)) continue;
            string[]? allowed = null;
            foreach (string directive in (_dom.Attribute(id, "content") ?? "").Split(';'))
            {
                var parts = directive.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0) continue;
                if (parts[0].Equals("font-src", StringComparison.OrdinalIgnoreCase)) { allowed = parts; break; }
                if (parts[0].Equals("default-src", StringComparison.OrdinalIgnoreCase)) allowed ??= parts;
            }
            if (allowed == null) continue;
            bool permit = data ? allowed.Contains("data:", StringComparer.OrdinalIgnoreCase) :
                allowed.Contains("*") || allowed.Contains("'self'") && _address != null &&
                new Uri(source).GetLeftPart(UriPartial.Authority) == _address.GetLeftPart(UriPartial.Authority);
            if (!permit) return false;
        }
        return true;
    }

    private FontFace? FontFor(CssWebFont rule, bool explicitLoad = false)
    {
        if (_fontFaces.TryGetValue(rule, out var cached)) return cached;
        if (rule.LocalFamily is { Length: > 0 } local && _embeddedText?.Fonts.Match(
            new FontQuery(local, new FontWeight(rule.Weight), rule.Style)) is { } localFace)
        {
            if (_fontFaces.Count >= 128) _fontFaces.Clear();
            return _fontFaces[rule] = new RangeFace(localFace, rule);
        }
        bool data = rule.Source.StartsWith("data:", StringComparison.OrdinalIgnoreCase);
        string key = rule.Source;
        if (!data && !StyleAddress(rule.Source, out key)) return null;
        if (!_fontAssets.TryGetValue(key, out var face))
        {
            if (_fontAssets.Count >= 16 || _fontBytes >= 4_000_000) return null;
            _fontAssets.Add(key, null);
            if (!FontPolicyAllows(key)) return null;
            if (!data)
            {
                _fontLoads.Add(key, new(PageTime) { Explicit = explicitLoad });
                _scheduleFonts = true;
                _script?.NotifyFontFaces();
            }
            else
            {
                int comma = key.IndexOf(',');
                if (comma < 0 || key[..comma].ToLowerInvariant() is not ("data:font/ttf;base64" or "data:font/otf;base64" or
                    "data:font/woff;base64" or "data:application/x-font-ttf;base64" or "data:application/font-sfnt;base64" or
                    "data:application/font-woff;base64")) return null;
                if (key.Length - comma - 1 > 1_398_104) return null;
                try { face = _fontAssets[key] = DecodeFont(Convert.FromBase64String(key[(comma + 1)..])); }
                catch (FormatException) { return null; }
            }
        }
        if (face == null)
        {
            if (!explicitLoad && rule.Display is "block" or "fallback" or "optional" &&
                !_fontBlocks.ContainsKey(rule) && _fontLoads.TryGetValue(key, out var load))
            {
                double until = load.Started + (rule.Display == "block" ? 3000 : 100);
                if (PageTime < until)
                {
                    _fontBlocks.Add(rule, new(key, until));
                    ScheduleFontBlocks();
                }
            }
            return null;
        }
        // A late optional/fallback face remains available to FontFace.load(),
        // but must not replace text after its swap period has expired.
        if (_fontDurations.TryGetValue(key, out double elapsed) && !CanSwap(rule, elapsed))
            return explicitLoad ? face : null;
        if (_fontFaces.Count >= 128) _fontFaces.Clear();
        return _fontFaces[rule] = rule.Ranges.Length == 0 ? face : new RangeFace(face, rule);
    }

    private FontFace? DecodeFont(ReadOnlyMemory<byte> bytes)
    {
        _fontBytes += bytes.Length;
        if (bytes.Length is < 12 or > 1_048_576 || _fontBytes > 4_000_000) return null;
        try
        {
            if (bytes.Span.StartsWith("wOFF"u8))
            {
                if (!TryDecodeWoff(bytes, out byte[]? sfnt) || sfnt == null ||
                    _fontBytes > 4_000_000 - sfnt.Length) return null;
                _fontBytes += sfnt.Length;
                bytes = sfnt;
            }
            if (!bytes.Span.StartsWith("OTTO"u8) && !bytes.Span.StartsWith("\0\x01\0\0"u8)) return null;
            return OpenTypeFace.Load(bytes);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    private static bool TryDecodeWoff(ReadOnlyMemory<byte> source, out byte[]? sfnt)
    {
        sfnt = null;
        ReadOnlySpan<byte> input = source.Span;
        const int headerLength = 44, tableRecordLength = 20;
        if (input.Length < headerLength || BinaryPrimitives.ReadUInt16BigEndian(input[14..]) != 0 ||
            BinaryPrimitives.ReadUInt32BigEndian(input[8..]) != input.Length) return false;

        uint flavor = BinaryPrimitives.ReadUInt32BigEndian(input[4..]);
        if (flavor is not (0x00010000 or 0x4F54544F)) return false;
        int tableCount = BinaryPrimitives.ReadUInt16BigEndian(input[12..]);
        if (tableCount is < 1 or > 512) return false;
        int directoryEnd = headerLength + tableCount * tableRecordLength;
        if (directoryEnd > input.Length) return false;

        uint sfntSize = BinaryPrimitives.ReadUInt32BigEndian(input[16..]);
        // WOFF 1 bytes 20..23 hold the font's major/minor version. Compressed
        // lengths are recorded per table and checked against the file below.
        if (sfntSize is < 28 or > 1_048_576 || sfntSize < 12u + (uint)tableCount * 16u) return false;

        Span<WoffTable> tables = tableCount <= 128
            ? stackalloc WoffTable[tableCount]
            : new WoffTable[tableCount];
        List<(uint Start, uint End)> payloads = new(tableCount + 2);
        uint originalSfntSize = 12u + (uint)tableCount * 16u;
        uint previousTag = 0;
        for (int i = 0, position = headerLength; i < tableCount; i++, position += tableRecordLength)
        {
            uint tag = BinaryPrimitives.ReadUInt32BigEndian(input[position..]);
            uint offset = BinaryPrimitives.ReadUInt32BigEndian(input[(position + 4)..]);
            uint compressedLength = BinaryPrimitives.ReadUInt32BigEndian(input[(position + 8)..]);
            uint originalLength = BinaryPrimitives.ReadUInt32BigEndian(input[(position + 12)..]);
            uint checksum = BinaryPrimitives.ReadUInt32BigEndian(input[(position + 16)..]);
            if (i != 0 && tag <= previousTag || offset < directoryEnd || (offset & 3) != 0 ||
                compressedLength == 0 || originalLength == 0 || compressedLength > originalLength ||
                originalLength > 1_048_576 || offset > (uint)input.Length ||
                compressedLength > (uint)input.Length - offset) return false;
            previousTag = tag;
            uint alignedLength = checked((originalLength + 3u) & ~3u);
            originalSfntSize = checked(originalSfntSize + alignedLength);
            tables[i] = new(tag, offset, compressedLength, originalLength, checksum);
            payloads.Add((offset, offset + compressedLength));
        }
        if (originalSfntSize != sfntSize) return false;

        uint metadataOffset = BinaryPrimitives.ReadUInt32BigEndian(input[24..]);
        uint metadataLength = BinaryPrimitives.ReadUInt32BigEndian(input[28..]);
        uint metadataOriginalLength = BinaryPrimitives.ReadUInt32BigEndian(input[32..]);
        uint privateOffset = BinaryPrimitives.ReadUInt32BigEndian(input[36..]);
        uint privateLength = BinaryPrimitives.ReadUInt32BigEndian(input[40..]);
        if (!AddOptionalPayload(metadataOffset, metadataLength, metadataOriginalLength, directoryEnd, input.Length, payloads) ||
            !AddOptionalPayload(privateOffset, privateLength, privateLength, directoryEnd, input.Length, payloads)) return false;
        payloads.Sort(static (left, right) => left.Start.CompareTo(right.Start));
        for (int i = 0; i < payloads.Count; i++)
            if (payloads[i].Start >= payloads[i].End || i != 0 && payloads[i].Start < payloads[i - 1].End) return false;

        byte[] output = new byte[(int)sfntSize];
        BinaryPrimitives.WriteUInt32BigEndian(output, flavor);
        BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(4), (ushort)tableCount);
        int power = 1, selector = 0;
        while (power <= tableCount / 2) { power <<= 1; selector++; }
        BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(6), (ushort)(power * 16));
        BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(8), (ushort)selector);
        BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(10), (ushort)(tableCount * 16 - power * 16));

        int dataOffset = 12 + tableCount * 16;
        for (int i = 0; i < tableCount; i++)
        {
            WoffTable table = tables[i];
            int directory = 12 + i * 16;
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(directory), table.Tag);
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(directory + 4), table.Checksum);
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(directory + 8), (uint)dataOffset);
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(directory + 12), table.OriginalLength);

            Span<byte> destination = output.AsSpan(dataOffset, (int)table.OriginalLength);
            if (table.CompressedLength == table.OriginalLength)
                input.Slice((int)table.Offset, destination.Length).CopyTo(destination);
            else
            {
                using var compressed = new MemoryStream(input.Slice((int)table.Offset, (int)table.CompressedLength).ToArray(), writable: false);
                using var inflater = new ZLibStream(compressed, CompressionMode.Decompress);
                int written = 0;
                while (written < destination.Length)
                {
                    int read = inflater.Read(destination[written..]);
                    if (read == 0) return false;
                    written += read;
                }
                if (inflater.ReadByte() != -1) return false;
            }
            dataOffset = (dataOffset + destination.Length + 3) & ~3;
        }
        sfnt = output;
        return true;
    }

    private static bool AddOptionalPayload(uint offset, uint length, uint originalLength,
        int directoryEnd, int sourceLength, List<(uint Start, uint End)> payloads)
    {
        if (offset == 0) return length == 0 && originalLength == 0;
        if (length == 0 || originalLength == 0 || originalLength > 1_048_576 || offset < directoryEnd ||
            (offset & 3) != 0 || offset > (uint)sourceLength ||
            length > (uint)sourceLength - offset) return false;
        payloads.Add((offset, offset + length));
        return true;
    }

    private readonly record struct WoffTable(uint Tag, uint Offset, uint CompressedLength,
        uint OriginalLength, uint Checksum);

    private void RefreshWebFonts()
    {
        _documentText?.ClearCaches();
        _fontFaces.Clear();
        if (_fontBlocks.Count > 0)
        {
            foreach (var rule in _fontBlocks.Keys)
                if (!Tree.ActiveFonts.Contains(rule, ReferenceEqualityComparer.Instance) &&
                    !_scriptFonts.ContainsValue(rule)) _fontBlocks.Remove(rule);
            ScheduleFontBlocks();
        }
        _script?.NotifyFontFaces();
        if (_fontLoads.Count == 0) return;
        foreach (var (key, transfer) in _fontLoads.ToArray())
        {
            if (transfer.Explicit || Tree.ActiveFonts.Concat(_scriptFonts.Values).Any(rule =>
                StyleAddress(rule.Source, out string active) && active == key)) continue;
            _fontLoads.Remove(key);
            _fontAssets.Remove(key);
            if (transfer.Token != null) CancelHostRequest(transfer.Token);
        }
    }

    private void SuspendFonts()
    {
        if (_disposed)
        {
            _fontLoads.Clear();
            _fontBlocks.Clear();
            _fontBlockDue = null;
            _scriptFonts.Clear();
            _fontDurations.Clear();
        }
        else foreach (var (key, load) in _fontLoads)
            _fontLoads[key] = new(load.Started) { Explicit = load.Explicit };
        _scheduleFonts = _fontLoads.Count != 0;
    }

    private void SendFontRequests()
    {
        if (!_scheduleFonts || _layout == null) return;
        _scheduleFonts = false;
        foreach (var (key, transfer) in _fontLoads.ToArray())
        {
            if (transfer.Token != null || _fontLoads.GetValueOrDefault(key) != transfer) continue;
            if (_fontRequests >= 128 || _fontBytes >= 4_000_000 || !FontPolicyAllows(key))
            {
                _fontLoads.Remove(key);
                ReleaseFontBlocks(key);
                _script?.NotifyFontFaces();
                continue;
            }
            try
            {
                _fontRequests++;
                var token = StartScriptFetch("GET", key, default, [new("Accept", "font/ttf, font/otf, font/woff")],
                    new(false, false, "strict-origin-when-cross-origin", "same-origin"), (response, _) =>
                    {
                        if (_fontLoads.GetValueOrDefault(key) == transfer) CompleteFont(key, response);
                        else if (response != null) _fontBytes += response.Body.Length;
                    });
                if (_fontLoads.GetValueOrDefault(key) == transfer) transfer.Token = token;
                else CancelHostRequest(token);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (_fontLoads.GetValueOrDefault(key) == transfer)
                {
                    _fontLoads.Remove(key);
                    ReleaseFontBlocks(key);
                    _script?.NotifyFontFaces();
                }
            }
        }
    }

    private void CompleteFont(string key, HtmlHostResponse? response)
    {
        if (!_fontLoads.Remove(key, out var transfer) || _disposed) return;
        _script?.NotifyFontFaces();
        if (response == null || response.StatusCode is < 200 or >= 300 || !FontPolicyAllows(response.FinalUrl?.AbsoluteUri ?? key))
        {
            _fontBytes += response?.Body.Length ?? 0;
            ReleaseFontBlocks(key);
            return;
        }
        if ((_fontAssets[key] = DecodeFont(response.Body)) == null) ReleaseFontBlocks(key);
        else ReleaseFontBlocks(key, _fontDurations[key] = Math.Max(0, PageTime - transfer.Started));
    }
}
