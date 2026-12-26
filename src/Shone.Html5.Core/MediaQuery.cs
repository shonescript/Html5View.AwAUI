using System.Globalization;

namespace Shone.Html5;

internal readonly record struct MediaViewport(float Width, float Height, float Dpr,
    bool ReducedMotion = false, bool Dark = false, bool ForcedColors = false);

// Shared immutable query plan. Unsupported or malformed branches never become true under `not`.
internal sealed class MediaQuery
{
    private enum Axis { Width, Height, Dpr, Orientation, Print, ReducedMotion, Dark, ForcedColors, Browser, Srgb, AspectRatio }
    private enum Comparison { Equal, Min, Max, Above, Below }
    private readonly record struct Feature(Axis Axis, Comparison Comparison, float Value);
    private readonly record struct Clause(Feature[] Features, bool Negate);
    private readonly Clause[] _alternatives;
    private MediaQuery(Clause[] alternatives) => _alternatives = alternatives;
    private static readonly MediaQuery Never = new([]);

    internal static MediaQuery Parse(string query)
    {
        if (query.Length > 4096) return Never;
        if (string.IsNullOrWhiteSpace(query)) return new([new Clause([], false)]);
        var alternatives = new List<Clause>();
        int branches = 0;
        foreach (var raw in query.ToLowerInvariant().Split(','))
        {
            if (++branches > 32) return Never;
            if (TryClause(raw.AsSpan().Trim(), out var clause)) alternatives.Add(clause);
        }
        return alternatives.Count == 0 ? Never : new(alternatives.ToArray());
    }

    private static bool TryClause(ReadOnlySpan<char> part, out Clause clause)
    {
        clause = default;
        bool negate = TakeWord(ref part, "not");
        bool only = !negate && TakeWord(ref part, "only");
        var features = new List<Feature>();
        bool typed = TakeWord(ref part, "screen") || TakeWord(ref part, "all");
        if (!typed && TakeWord(ref part, "print"))
        {
            typed = true;
            features.Add(new(Axis.Print, Comparison.Equal, 1));
        }
        if (!typed && (only || part.IsEmpty)) return false;
        while (!part.IsEmpty)
        {
            if ((typed || features.Count > 0) && !TakeWord(ref part, "and")) return false;
            int close = part.IndexOf(')');
            if (features.Count >= 32 || close <= 1 || part[0] != '(' || !TryFeature(part[1..close].Trim(), out var feature)) return false;
            features.Add(feature);
            part = part[(close + 1)..].TrimStart();
        }
        clause = new(features.ToArray(), negate);
        return true;
    }

    private static bool TakeWord(ref ReadOnlySpan<char> text, string word)
    {
        if (!text.StartsWith(word, StringComparison.Ordinal) || text.Length > word.Length && !char.IsWhiteSpace(text[word.Length])) return false;
        text = text[word.Length..].TrimStart();
        return true;
    }

    internal bool Matches(MediaViewport viewport)
    {
        if (!float.IsFinite(viewport.Width) || !float.IsFinite(viewport.Height) || !float.IsFinite(viewport.Dpr) ||
            viewport.Width < 0 || viewport.Height < 0 || viewport.Dpr <= 0) return false;
        foreach (var clause in _alternatives)
        {
            bool match = true;
            foreach (var f in clause.Features)
            {
                float value = f.Axis switch
                {
                    Axis.Width => viewport.Width,
                    Axis.Height => viewport.Height,
                    Axis.Dpr => viewport.Dpr,
                    Axis.ReducedMotion => viewport.ReducedMotion ? 1 : 0,
                    Axis.Dark => viewport.Dark ? 1 : 0,
                    Axis.ForcedColors => viewport.ForcedColors ? 1 : 0,
                    Axis.Browser or Axis.Srgb => 1,
                    Axis.AspectRatio => viewport.Height > 0 ? viewport.Width / viewport.Height : 0,
                    Axis.Orientation => viewport.Width > viewport.Height ? 1 : 0,
                    _ => 0 // print
                };
                match = f.Comparison switch
                {
                    Comparison.Min => value >= f.Value,
                    Comparison.Max => value <= f.Value,
                    Comparison.Above => value > f.Value,
                    Comparison.Below => value < f.Value,
                    _ => value == f.Value
                };
                if (!match) break;
            }
            if (match != clause.Negate) return true;
        }
        return false;
    }

    private static bool TryFeature(ReadOnlySpan<char> text, out Feature feature)
    {
        feature = default;
        int op = text.IndexOfAny(":<>=");
        if (op <= 0) return false;
        var name = text[..op].TrimEnd();
        var value = text[(op + 1)..];
        var comparison = Comparison.Equal;
        if (text[op] == ':')
        {
            if (name.StartsWith("-webkit-", StringComparison.Ordinal) && name.EndsWith("device-pixel-ratio", StringComparison.Ordinal)) name = name[8..];
            if (name.StartsWith("min-", StringComparison.Ordinal)) { comparison = Comparison.Min; name = name[4..]; }
            else if (name.StartsWith("max-", StringComparison.Ordinal)) { comparison = Comparison.Max; name = name[4..]; }
        }
        else if (text[op] != '=')
        {
            bool inclusive = !value.IsEmpty && value[0] == '=';
            if (inclusive) value = value[1..];
            comparison = text[op] == '>' ? inclusive ? Comparison.Min : Comparison.Above : inclusive ? Comparison.Max : Comparison.Below;
        }
        value = value.TrimStart();
        if (text[op] == ':' && comparison == Comparison.Equal)
        {
            if (name is "prefers-reduced-motion" && value is "reduce" or "no-preference")
                feature = new(Axis.ReducedMotion, comparison, value is "reduce" ? 1 : 0);
            else if (name is "prefers-color-scheme" && value is "dark" or "light")
                feature = new(Axis.Dark, comparison, value is "dark" ? 1 : 0);
            else if (name is "forced-colors" && value is "active" or "none")
                feature = new(Axis.ForcedColors, comparison, value is "active" ? 1 : 0);
            else if (name is "display-mode" && value is "browser" or "fullscreen" or "standalone" or "minimal-ui")
                feature = new(Axis.Browser, comparison, value is "browser" ? 1 : 0);
            else if (name is "color-gamut" && value is "srgb" or "p3" or "rec2020")
                feature = new(Axis.Srgb, comparison, value is "srgb" ? 1 : 0);
            if (feature.Axis is Axis.ReducedMotion or Axis.Dark or Axis.ForcedColors or Axis.Browser or Axis.Srgb) return true;
        }
        if (name is "aspect-ratio")
        {
            int slash = value.IndexOf('/');
            if (!float.TryParse(slash < 0 ? value : value[..slash].Trim(), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var numerator) || !float.IsFinite(numerator)) return false;
            float denominator = 1;
            if (slash >= 0 && (!float.TryParse(value[(slash + 1)..].Trim(), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out denominator) || denominator <= 0 || !float.IsFinite(denominator))) return false;
            feature = new(Axis.AspectRatio, comparison, numerator / denominator);
            return float.IsFinite(feature.Value);
        }
        if (name is "orientation")
        {
            if (text[op] != ':' || comparison != Comparison.Equal || value is not ("portrait" or "landscape")) return false;
            feature = new(Axis.Orientation, comparison, value is "landscape" ? 1 : 0);
            return true;
        }
        int suffix = value.Length;
        while (suffix > 0 && char.IsAsciiLetter(value[suffix - 1])) suffix--;
        var number = value[..suffix];
        var unit = value[suffix..];
        const NumberStyles styles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
        if (number.IsEmpty || !char.IsAsciiDigit(number[^1]) || !double.TryParse(number, styles, CultureInfo.InvariantCulture, out double n) ||
            !double.IsFinite(n) || n < 0) return false;
        Axis axis;
        if (name is "width" or "height")
        {
            axis = name is "width" ? Axis.Width : Axis.Height;
            if (unit is "em" or "rem") n *= 16;
            else if (unit is not "px" && !(unit.IsEmpty && n == 0)) return false;
        }
        else if (name is "resolution")
        {
            axis = Axis.Dpr;
            if (unit is "dpi") n /= 96;
            else if (unit is "dpcm") n *= 2.54 / 96;
            else if (unit is not ("dppx" or "x")) return false;
        }
        else if (name is "device-pixel-ratio" && unit.IsEmpty) axis = Axis.Dpr;
        else return false;
        feature = new(axis, comparison, (float)n);
        return float.IsFinite(feature.Value);
    }
}
