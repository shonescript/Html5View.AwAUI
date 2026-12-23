using System.Globalization;

namespace Shone.Html5;

internal enum FlexDirection : byte { Row, RowReverse, Column, ColumnReverse }
internal enum FlexWrap : byte { NoWrap, Wrap, WrapReverse }

// Flex and Grid share the order, gap and box alignment cascade. Only declarations
// specific to Flex require this additional (immutable, shared) style record.
internal sealed record FlexStyle(FlexDirection Direction = FlexDirection.Row, FlexWrap Wrap = FlexWrap.NoWrap,
    float Grow = 0, float Shrink = 1, GridBreadth Basis = default, bool Content = false)
{
    internal static FlexStyle Default { get; } = new();
    internal bool Column => Direction is FlexDirection.Column or FlexDirection.ColumnReverse;
    internal bool Reverse => Direction is FlexDirection.RowReverse or FlexDirection.ColumnReverse;
}

internal sealed partial class CssCascade
{
    private static bool FlexValue(GridKey key, string text, out GridValue value)
    {
        value = default;
        object? data;
        switch (key)
        {
            case GridKey.FlexDirection:
                data = text.ToLowerInvariant() switch
                {
                    "row" => FlexDirection.Row, "row-reverse" => FlexDirection.RowReverse,
                    "column" => FlexDirection.Column, "column-reverse" => FlexDirection.ColumnReverse, _ => null
                };
                break;
            case GridKey.FlexWrap:
                data = text.ToLowerInvariant() switch
                {
                    "nowrap" => FlexWrap.NoWrap, "wrap" => FlexWrap.Wrap, "wrap-reverse" => FlexWrap.WrapReverse, _ => null
                };
                break;
            case GridKey.FlexBasis:
                bool content = text.Equals("content", StringComparison.OrdinalIgnoreCase);
                GridBreadth basis = default;
                if (!content && (!GridBreadth.Parse(text, out basis) || basis.Unit == GridUnit.Fr)) return false;
                data = (basis, content);
                break;
            default:
                if (!FlexFactor(text, out float number)) return false;
                data = number;
                break;
        }
        if (data == null) return false;
        value = new(key, text, data);
        return true;
    }

    private static bool FlexFactor(ReadOnlySpan<char> text, out float number)
    {
        return float.TryParse(text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign | NumberStyles.AllowExponent,
            CultureInfo.InvariantCulture, out number) && number is >= 0 and <= 16_777_216 && text[^1] != '.';
    }

    private static GridValue[] FlexShorthand(GridKey key, ReadOnlySpan<char> text)
    {
        if (key == GridKey.FlexFlow)
        {
            GridValue direction = new(GridKey.FlexDirection, "row", FlexDirection.Row);
            GridValue wrap = new(GridKey.FlexWrap, "nowrap", FlexWrap.NoWrap);
            bool hasDirection = false, hasWrap = false;
            foreach (var range in text.SplitAny(Whitespace))
            {
                if (text[range].IsEmpty) continue;
                string token = text[range].ToString();
                if (!hasDirection && FlexValue(GridKey.FlexDirection, token, out var d)) { direction = d; hasDirection = true; }
                else if (!hasWrap && FlexValue(GridKey.FlexWrap, token, out var w)) { wrap = w; hasWrap = true; }
                else return [];
            }
            return hasDirection || hasWrap ? [direction, wrap] : [];
        }

        // flex: <grow> <shrink>? || <basis>. A single number is grow, not
        // basis. The implicit basis is 0% (indefinite columns use content).
        string? grow = null, shrink = null, basis = null;
        bool basisFirst = false;
        if (text.Equals("none", StringComparison.OrdinalIgnoreCase)) { grow = shrink = "0"; basis = "auto"; }
        else foreach (var range in text.SplitAny(Whitespace))
        {
            var token = text[range];
            if (token.IsEmpty) continue;
            if (shrink == null && FlexFactor(token, out _))
            {
                if (grow == null) grow = token.ToString();
                else if (basis == null || basisFirst) shrink = token.ToString();
                else return [];
            }
            else if (basis == null) { basis = token.ToString(); basisFirst = grow == null; }
            else return [];
        }
        if (grow == null && basis == null || !FlexValue(GridKey.FlexBasis, basis ?? "0%", out var b) ||
            !FlexValue(GridKey.FlexGrow, grow ?? "1", out var g) || !FlexValue(GridKey.FlexShrink, shrink ?? "1", out var s)) return [];
        return [g, s, b];
    }
}
