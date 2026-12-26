using System.Globalization;
using AwAUI.Graphics.Text;

namespace Shone.Html5;

internal sealed record CssWebFont(string Family, string Source, int Weight, FontStyle Style,
    (int Low, int High)[] Ranges, string Display = "auto", string? LocalFamily = null)
{
    internal bool Covers(int scalar)
    {
        if (Ranges.Length == 0) return true;
        foreach (var (low, high) in Ranges)
            if (scalar >= low && scalar <= high) return true;
        return false;
    }
}

internal sealed partial class CssCascade
{
    private List<(CssWebFont Font, Guard? Condition)>? _fontRules;
    internal IReadOnlyList<CssWebFont> ActiveFonts { get; private set; } = Array.Empty<CssWebFont>();

    private void ReadFontFace(ReadOnlySpan<char> css)
    {
        if ((_fontRules?.Count ?? 0) >= 64) return;
        if (ParseFontFace(css) is { } font) (_fontRules ??= []).Add((font, _guard));
    }

    internal static CssWebFont? ParseScriptFont(string descriptors, string source) =>
        FindTopLevel(source, ";{}") == source.Length ? ParseFontFace(descriptors + "src:" + source + ";") : null;

    private static CssWebFont? ParseFontFace(ReadOnlySpan<char> css)
    {
        string? family = null, source = null, local = null;
        string display = "auto";
        int weight = 400;
        FontStyle style = FontStyle.Normal;
        List<(int, int)>? ranges = null;
        while (Next(ref css, out var key, out var value))
        {
            if (key.Length > 20 || value.IsEmpty) continue;
            switch (key.ToString().ToLowerInvariant())
            {
                case "font-family":
                    if (value.Length > 128 || value.Contains(',')) return null;
                    family = UnquoteFace(value).ToString();
                    break;
                case "font-weight":
                    if (value is "normal") weight = 400;
                    else if (value is "bold") weight = 700;
                    else if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out weight) || weight is < 1 or > 1000) return null;
                    break;
                case "font-style":
                    if (value is not ("normal" or "italic" or "oblique")) return null;
                    style = value is "italic" ? FontStyle.Italic : value is "oblique" ? FontStyle.Oblique : FontStyle.Normal;
                    break;
                case "font-display":
                    if (value.Length > 8) break;
                    var mode = value.ToString().ToLowerInvariant();
                    if (mode is "auto" or "block" or "swap" or "fallback" or "optional") display = mode;
                    break;
                case "src":
                    source = local = null;
                    while (!value.IsEmpty)
                    {
                        int comma = FindTopLevel(value, ",");
                        var part = value[..comma].Trim();
                        value = value[comma..].TrimStart(',').TrimStart();
                        if (part.Length is > 7 and <= 136 && part.StartsWith("local(", StringComparison.OrdinalIgnoreCase) && part[^1] == ')')
                        {
                            local ??= UnquoteFace(part[6..^1].Trim()).ToString();
                            continue;
                        }
                        if (!part.StartsWith("url(", StringComparison.OrdinalIgnoreCase)) continue;
                        part = part[4..];
                        int close = FindTopLevel(part, ")");
                        if (close == part.Length || close > 1_500_000) continue;
                        var raw = UnquoteFace(part[..close].Trim());
                        if (raw.IsEmpty || raw.StartsWith("#")) continue;
                        if (!SupportedFontSource(raw, part[(close + 1)..].Trim())) continue;
                        source = raw.ToString();
                        break;
                    }
                    break;
                case "unicode-range":
                    ranges = [];
                    foreach (var segment in value.Split(','))
                    {
                        var token = value[segment].Trim();
                        if (ranges.Count >= 64 || token.Length is < 3 or > 15 ||
                            !token.StartsWith("U+", StringComparison.OrdinalIgnoreCase)) return null;
                        var digits = token[2..];
                        int dash = digits.IndexOf('-');
                        int low, high;
                        if (digits.Contains('?'))
                        {
                            if (digits.Length > 6 || !digits[digits.IndexOf('?')..].Trim('?').IsEmpty ||
                                !Hex(digits.ToString().Replace('?', '0'), out low) ||
                                !Hex(digits.ToString().Replace('?', 'F'), out high)) return null;
                        }
                        else
                        {
                            if (!Hex(dash < 0 ? digits : digits[..dash], out low)) return null;
                            high = low;
                            if (dash >= 0 && !Hex(digits[(dash + 1)..], out high)) return null;
                        }
                        if (high > 0x10ffff || low > high) return null;
                        ranges.Add((low, high));
                    }
                    break;
            }
        }
        if (string.IsNullOrWhiteSpace(family) || source == null && string.IsNullOrEmpty(local)) return null;
        return new(family, source ?? "", weight, style, ranges?.ToArray() ?? [], display, local);

        static bool Hex(ReadOnlySpan<char> number, out int result) =>
            int.TryParse(number, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out result) &&
                number.Length <= 6 && result >= 0;

        static ReadOnlySpan<char> UnquoteFace(ReadOnlySpan<char> token) =>
            token.Length > 1 && token[0] is '"' or '\'' && token[^1] == token[0] ? token[1..^1].Trim() : token;

        static bool SupportedFontSource(ReadOnlySpan<char> url, ReadOnlySpan<char> hint)
        {
            // The font provider accepts sfnt and WOFF 1. Match whole format
            // identifiers so legacy embedded-opentype cannot mask a later WOFF.
            if (!hint.IsEmpty)
            {
                if (!hint.StartsWith("format(", StringComparison.OrdinalIgnoreCase) || hint[^1] != ')') return false;
                var name = UnquoteFace(hint[7..^1].Trim());
                return name.Equals("truetype", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("opentype", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("woff", StringComparison.OrdinalIgnoreCase);
            }
            int suffix = url.IndexOfAny('?', '#');
            var path = suffix < 0 ? url : url[..suffix];
            return !path.EndsWith(".eot", StringComparison.OrdinalIgnoreCase) &&
                !path.EndsWith(".woff2", StringComparison.OrdinalIgnoreCase) &&
                !path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase);
        }
    }

    private void RefreshFonts()
    {
        if (_fontRules == null) return;
        List<CssWebFont> active = [];
        foreach (var (font, condition) in _fontRules)
        {
            var guard = condition;
            while (guard != null && guard.Container == null && guard.Media is not { Active: false }) guard = guard.Outer;
            if (guard == null) active.Add(font);
        }
        ActiveFonts = active;
    }
}

internal sealed partial class LayoutTree
{
    internal IReadOnlyList<CssWebFont> ActiveFonts => _css.ActiveFonts;
    internal Action? FontsChanged;
    private IReadOnlyList<CssWebFont> _lastFonts = Array.Empty<CssWebFont>();

    private void RefreshFontSelection()
    {
        if (FontsChanged == null || ReferenceEquals(ActiveFonts, _lastFonts)) return;
        var previous = _lastFonts;
        _lastFonts = ActiveFonts;
        if (previous.SequenceEqual(ActiveFonts)) return;
        _inlineMetrics = default;
        _lastFormat = null;
        _probes.Clear();
        _alt.Clear();
        _markerCache.Clear();
        foreach (var pseudo in _generatedBoxes.Values) pseudo.Layout = null;
        _controlText.Clear();
        FontsChanged();
    }

    internal void FontsAvailable(HashSet<string> families)
    {
        if (families.Count == 0) return;
        _inlineMetrics = default;
        _lastFormat = null;
        // These layouts retain shaped glyph runs independently of the text
        // engine's cache. The style may compare equal after a face arrives.
        foreach (var (id, probe) in _probes)
            if (Uses(probe.Style)) _probes.Remove(id);
        foreach (var (id, alt) in _alt)
            if (Uses(alt.Style)) _alt.Remove(id);
        foreach (var (key, pseudo) in _generatedBoxes)
        {
            if (pseudo.Layout == null || !Uses(pseudo.Style)) continue;
            bool visible = !_all && _dom.ComposedConnected(key.Id);
            if (visible) DamagePseudoBox(key.Id, pseudo);
            pseudo.Layout = null;
            if (visible) DamagePseudoBox(key.Id, pseudo);
        }
        _markerCache.Clear();
        if (_all) _controlText.Clear();
        if (_all) return;
        // Walk once for all families affected by one font transfer. Include
        // generated runs, which do not have a dedicated DOM text node.
        for (int id = 1; id < Math.Min(_boxes.Length, _dom.Count); id++)
        {
            if (!_dom.ComposedConnected(id)) continue;
            ref var box = ref _boxes[id];
            if (box.Style.Display == BoxDisplay.None) continue;
            var css = CascadeAt(id);
            if (!Uses(box.Style) && !(css.HasPseudoRules && _dom.IsElement(id) &&
                (Pseudo(true, id, css) || Pseudo(false, id, css)))) continue;
            _controlText.Remove(id);
            Invalidate(id);
            ChangedPixels(id);
        }

        bool Uses(in BoxStyle style)
        {
            if (style.FontList is not { } list) return false;
            foreach (var name in list.Names)
                if (families.Contains(name)) return true;
            return false;
        }
        bool Pseudo(bool before, int node, CssCascade cascade) => cascade.PseudoContent(node, before) != null &&
            Uses(cascade.PseudoStyle(node, before, _boxes[node].Style, out _, out _));
    }
}
