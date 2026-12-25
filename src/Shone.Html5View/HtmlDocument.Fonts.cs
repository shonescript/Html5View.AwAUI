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
            Find(query, -1) ?? fallback.Match(query);

        public override FontFace? Fallback(int codePoint, in FontQuery baseQuery, string? locale) =>
            Find(baseQuery, codePoint) ?? fallback.Fallback(codePoint, baseQuery, locale);

        private FontFace? Find(in FontQuery query, int codePoint)
        {
            if (document._layout?.ActiveFonts is not { Count: > 0 } rules || document._disposed) return null;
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
                if (best == null) continue;
                var face = document.FontFor(best);
                if (face != null && (codePoint < 0 || face.TryGetGlyph(codePoint, out _))) return face;
            }
            return null;
        }
    }

    private sealed class RangeFace(FontFace original, CssWebFont rule) : FontFace
    {
        public override FontDescriptor Descriptor => new(rule.Family, new FontWeight(rule.Weight), rule.Style);
        public override FontMetrics Metrics => original.Metrics;
        public override int GlyphCount => original.GlyphCount;
        public override OutlineFormat OutlineFormat => original.OutlineFormat;
        public override IReadOnlyList<VariationAxis> Axes => original.Axes;
        public override ReadOnlyMemory<byte> GetTable(uint tag) => original.GetTable(tag);
        public override bool TryGetGlyph(int codePoint, out ushort glyph)
        {
            glyph = 0;
            return rule.Covers(codePoint) && original.TryGetGlyph(codePoint, out glyph);
        }
        public override int GetAdvance(ushort glyph) => original.GetAdvance(glyph);
        public override int GetKerning(ushort left, ushort right) => original.GetKerning(left, right);
        public override bool TryGetGlyphBounds(ushort glyph, out Rect bounds) => original.TryGetGlyphBounds(glyph, out bounds);
        public override bool GetOutline(ushort glyph, in FontVariation variation, PathBuilder sink, in Matrix3x2 transform) =>
            original.GetOutline(glyph, variation, sink, transform);
        public override GlyphImage? GetColorGlyph(ushort glyph, float size) => original.GetColorGlyph(glyph, size);
    }

    private readonly Dictionary<string, FontFace?> _fontAssets = new(StringComparer.Ordinal);
    private readonly Dictionary<CssWebFont, FontFace> _fontFaces = new(ReferenceEqualityComparer.Instance);
    private sealed class FontTransfer { internal HtmlHostRequestToken? Token; }
    private readonly Dictionary<string, FontTransfer> _fontLoads = new(StringComparer.Ordinal);
    private int _fontBytes, _fontRequests;
    private bool _scheduleFonts;
    private TextEngine? _documentText;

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

    private FontFace? FontFor(CssWebFont rule)
    {
        if (_fontFaces.TryGetValue(rule, out var cached)) return cached;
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
                _fontLoads.Add(key, new());
                _scheduleFonts = true;
                return null;
            }
            int comma = key.IndexOf(',');
            if (comma < 0 || key[..comma].ToLowerInvariant() is not ("data:font/ttf;base64" or "data:font/otf;base64" or
                "data:application/x-font-ttf;base64" or "data:application/font-sfnt;base64")) return null;
            try { face = _fontAssets[key] = DecodeFont(Convert.FromBase64String(key[(comma + 1)..])); }
            catch (FormatException) { return null; }
        }
        if (face == null) return null;
        if (_fontFaces.Count >= 128) _fontFaces.Clear();
        return _fontFaces[rule] = rule.Ranges.Length == 0 ? face : new RangeFace(face, rule);
    }

    private FontFace? DecodeFont(ReadOnlyMemory<byte> bytes)
    {
        _fontBytes += bytes.Length;
        if (bytes.Length is < 12 or > 1_048_576 || _fontBytes > 4_000_000 ||
            !bytes.Span.StartsWith("OTTO"u8) && !bytes.Span.StartsWith("\0\x01\0\0"u8)) return null;
        try { return OpenTypeFace.Load(bytes); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    private void RefreshWebFonts()
    {
        _documentText?.ClearCaches();
        _fontFaces.Clear();
        if (_fontLoads.Count == 0) return;
        foreach (var (key, transfer) in _fontLoads.ToArray())
        {
            if (Tree.ActiveFonts.Any(rule => StyleAddress(rule.Source, out string active) && active == key)) continue;
            _fontLoads.Remove(key);
            _fontAssets.Remove(key);
            if (transfer.Token != null) CancelHostRequest(transfer.Token);
        }
    }

    private void SuspendFonts()
    {
        if (_disposed) _fontLoads.Clear();
        else foreach (string key in _fontLoads.Keys) _fontLoads[key] = new();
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
                continue;
            }
            try
            {
                _fontRequests++;
                var token = StartScriptFetch("GET", key, default, [new("Accept", "font/ttf, font/otf")],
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
                if (_fontLoads.GetValueOrDefault(key) == transfer) _fontLoads.Remove(key);
            }
        }
    }

    private void CompleteFont(string key, HtmlHostResponse? response)
    {
        if (!_fontLoads.Remove(key) || _disposed || response == null) return;
        if (response.StatusCode is < 200 or >= 300 || !FontPolicyAllows(response.FinalUrl?.AbsoluteUri ?? key))
        {
            _fontBytes += response.Body.Length;
            return;
        }
        if ((_fontAssets[key] = DecodeFont(response.Body)) == null) return;
        _documentText?.ClearCaches();
        HashSet<string> refreshed = new(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in Tree.ActiveFonts)
            if (StyleAddress(rule.Source, out string address) && address == key && refreshed.Add(rule.Family))
                Tree.FontAvailable(rule.Family);
        Request();
    }
}
