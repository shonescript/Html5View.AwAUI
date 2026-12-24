using System.Globalization;

namespace Shone.Html5;

internal sealed record ContainerQuery(string? Name, float Minimum, float Maximum)
{
    internal static ContainerQuery? Parse(ReadOnlySpan<char> text)
    {
        int first = text.IndexOf('(');
        if (first < 0) return null;
        string name = text[..first].Trim().ToString();
        text = text[first..];
        float min = 0, max = float.PositiveInfinity;
        while (true)
        {
            int close = text.IndexOf(')');
            if (text.IsEmpty || text[0] != '(' || close < 2) return null;
            var term = text[1..close].Trim().ToString().ToLowerInvariant().AsSpan();
            int split = term.IndexOfAny(":<>=");
            if (split <= 0) return null;
            var left = term[..split].Trim();
            char op = term[split];
            bool inclusive = op is ':' or '=' || term[(split + 1)..].StartsWith("=");
            var right = term[(split + (inclusive && op is '<' or '>' ? 2 : 1))..].Trim();
            if (left.EndsWith("px"))
            {
                if (op == ':') return null;
                var swap = right;
                right = left;
                left = swap;
                op = op switch { '>' => '<', '<' => '>', _ => op };
            }
            if (op == ':')
            {
                op = left.StartsWith("min-") ? '>' : left.StartsWith("max-") ? '<' : '=';
                if (op != '=') left = left[4..];
            }
            if (left is not ("width" or "inline-size") || !right.EndsWith("px") ||
                !float.TryParse(right[..^2], NumberStyles.Float, CultureInfo.InvariantCulture, out float width) ||
                !float.IsFinite(width) || width < 0) return null;
            if (op != '<') min = Math.Max(min, inclusive ? width : MathF.BitIncrement(width));
            if (op != '>') max = Math.Min(max, inclusive ? width : MathF.BitDecrement(width));
            text = text[(close + 1)..].Trim();
            if (text.IsEmpty) return new(name.Length == 0 ? null : name, min, max);
            if (!text.StartsWith("and", StringComparison.OrdinalIgnoreCase)) return null;
            text = text[3..].TrimStart();
        }
    }

    internal bool Matches(float width) => width >= Minimum && width <= Maximum;
}
