using System.Globalization;

namespace Shone.Html5;

// Deliberately small: one physical inline-size threshold in px. Invalid syntax is false,
// including inside a negated condition (negation is not part of this grammar).
internal readonly record struct ContainerQuery(bool Minimum, float Width, bool Valid)
{
    internal static ContainerQuery Parse(ReadOnlySpan<char> text)
    {
        text = text.Trim();
        if (text.Length < 5 || text[0] != '(' || text[^1] != ')') return default;
        text = text[1..^1].Trim();
        int colon = text.IndexOf(':');
        if (colon <= 0) return default;
        var name = text[..colon].Trim();
        var value = text[(colon + 1)..].Trim();
        bool minimum = name.Equals("min-width", StringComparison.OrdinalIgnoreCase);
        if (!minimum && !name.Equals("max-width", StringComparison.OrdinalIgnoreCase)) return default;
        if (!value.EndsWith("px", StringComparison.OrdinalIgnoreCase)) return default;
        value = value[..^2].Trim();
        const NumberStyles styles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
        if (!double.TryParse(value, styles, CultureInfo.InvariantCulture, out double width) ||
            !double.IsFinite(width) || width < 0 || width > 16_777_216) return default;
        return new(minimum, (float)width, true);
    }

    internal bool Matches(float width) => Valid && float.IsFinite(width) && (Minimum ? width >= Width : width <= Width);
}
