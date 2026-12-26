using System.Globalization;
using AwAUI.Graphics.Text;

namespace Shone.Html5;

internal sealed record CssWebFont(string Family, string Source, int Weight, FontStyle Style,
    (int Low, int High)[] Ranges)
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
        string? family = null, source = null;
        int weight = 400;
        FontStyle style = FontStyle.Normal;
        List<(int, int)>? ranges = null;
        while (Next(ref css, out var key, out var value))
        {
            if (key.Length > 20 || value.IsEmpty) continue;
            switch (key.ToString().ToLowerInvariant())
            {
                case "font-family":
                    if (value.Length > 128 || value.Contains(',')) return;
                    family = UnquoteFace(value).ToString();
                    break;
                case "font-weight":
                    if (value is "normal") weight = 400;
                    else if (value is "bold") weight = 700;
                    else if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out weight) || weight is < 1 or > 1000) return;
                    break;
                case "font-style":
                    if (value is not ("normal" or "italic" or "oblique")) return;
                    style = value is "italic" ? FontStyle.Italic : value is "oblique" ? FontStyle.Oblique : FontStyle.Normal;
                    break;
                case "src":
                    while (!value.IsEmpty)
                    {
                        int comma = FindTopLevel(value, ",");
                        var part = value[..comma].Trim();
                        value = value[comma..].TrimStart(',').TrimStart();
                        if (!part.StartsWith("url(", StringComparison.OrdinalIgnoreCase)) continue;
                        part = part[4..];
                        int close = FindTopLevel(part, ")");
                        if (close == part.Length || close > 1_500_000) continue;
                        var raw = UnquoteFace(part[..close].Trim());
                        if (raw.IsEmpty || raw.StartsWith("#")) continue;
                        var format = part[(close + 1)..].Trim();
                        if (!format.IsEmpty && (format.Contains("woff2", StringComparison.OrdinalIgnoreCase) ||
                            !format.Contains("truetype", StringComparison.OrdinalIgnoreCase) &&
                            !format.Contains("opentype", StringComparison.OrdinalIgnoreCase) &&
                            !format.Contains("woff", StringComparison.OrdinalIgnoreCase))) continue;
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
                            !token.StartsWith("U+", StringComparison.OrdinalIgnoreCase)) return;
                        var digits = token[2..];
                        int dash = digits.IndexOf('-');
                        int low, high;
                        if (digits.Contains('?'))
                        {
                            if (digits.Length > 6 || !digits[digits.IndexOf('?')..].Trim('?').IsEmpty ||
                                !Hex(digits.ToString().Replace('?', '0'), out low) ||
                                !Hex(digits.ToString().Replace('?', 'F'), out high)) return;
                        }
                        else
                        {
                            if (!Hex(dash < 0 ? digits : digits[..dash], out low)) return;
                            high = low;
                            if (dash >= 0 && !Hex(digits[(dash + 1)..], out high)) return;
                        }
                        if (high > 0x10ffff || low > high) return;
                        ranges.Add((low, high));
                    }
                    break;
            }
        }
        if (!string.IsNullOrWhiteSpace(family) && source != null)
            (_fontRules ??= []).Add((new(family, source, weight, style, ranges?.ToArray() ?? []), _guard));

        static bool Hex(ReadOnlySpan<char> number, out int result) =>
            int.TryParse(number, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out result) &&
                number.Length <= 6 && result >= 0;

        static ReadOnlySpan<char> UnquoteFace(ReadOnlySpan<char> token) =>
            token.Length > 1 && token[0] is '"' or '\'' && token[^1] == token[0] ? token[1..^1].Trim() : token;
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
        _controlText.Clear();
        FontsChanged();
    }

    internal void FontAvailable(string family)
    {
        _inlineMetrics = default;
        _lastFormat = null;
        // These layouts retain shaped glyph runs independently of the text
        // engine's cache. The style may compare equal after a face arrives.
        foreach (var (id, probe) in _probes)
            if (Uses(probe.Style)) _probes.Remove(id);
        foreach (var (id, alt) in _alt)
            if (Uses(alt.Style)) _alt.Remove(id);
        _markerCache.Clear();
        if (_all) _controlText.Clear();
        if (_all) return;
        // Rebuild only formatting contexts that can use this family. Include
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

        bool Uses(BoxStyle style) => style.FontList?.Names.Contains(family, StringComparer.OrdinalIgnoreCase) == true;
        bool Pseudo(bool before, int node, CssCascade cascade) => cascade.PseudoContent(node, before) != null &&
            Uses(cascade.PseudoStyle(node, before, _boxes[node].Style, out _, out _));
    }
}
