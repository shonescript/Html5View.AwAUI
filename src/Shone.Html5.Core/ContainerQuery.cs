using System.Globalization;

namespace Shone.Html5;

[Flags]
internal enum ScrollState
{
    None = 0, Left = 1, Right = 2, Top = 4, Bottom = 8, StuckTop = 16, StuckBottom = 32,
    StuckLeft = 64, StuckRight = 128, SnappedX = 256, SnappedY = 512
}

internal sealed record ContainerQuery(string? Name, float Minimum, float Maximum,
    ScrollState State = ScrollState.None, bool Negate = false)
{
    internal static ContainerQuery? Parse(ReadOnlySpan<char> text)
    {
        int first = text.IndexOf('(');
        if (first < 0) return null;
        string name = text[..first].Trim().ToString();
        if (name.EndsWith("scroll-state", StringComparison.OrdinalIgnoreCase))
        {
            if (first < 12 || text[first - 1] != 'e' && text[first - 1] != 'E' ||
                name.Length > 12 && !char.IsWhiteSpace(name[^13]) || !text.EndsWith(")")) return null;
            name = name[..^12].TrimEnd();
            var expression = text[(first + 1)..^1].Trim().ToString().ToLowerInvariant().AsSpan();
            int colon = expression.IndexOf(':');
            var feature = colon < 0 ? expression : expression[..colon].TrimEnd();
            var direction = colon < 0 ? "" : expression[(colon + 1)..].TrimStart().ToString();
            bool negate = direction == "none";
            var state = feature switch
            {
                "scrollable" => direction switch
                {
                    "top" or "block-start" => ScrollState.Top, "bottom" or "block-end" => ScrollState.Bottom,
                    "left" or "inline-start" => ScrollState.Left, "right" or "inline-end" => ScrollState.Right,
                    "x" or "inline" => ScrollState.Left | ScrollState.Right,
                    "y" or "block" => ScrollState.Top | ScrollState.Bottom,
                    "none" or "" => ScrollState.Left | ScrollState.Right | ScrollState.Top | ScrollState.Bottom,
                    _ => ScrollState.None
                },
                "stuck" => direction switch
                {
                    "top" or "block-start" => ScrollState.StuckTop, "bottom" or "block-end" => ScrollState.StuckBottom,
                    "left" or "inline-start" => ScrollState.StuckLeft, "right" or "inline-end" => ScrollState.StuckRight,
                    "none" or "" => ScrollState.StuckTop | ScrollState.StuckBottom | ScrollState.StuckLeft | ScrollState.StuckRight,
                    _ => ScrollState.None
                },
                "snapped" => direction switch
                {
                    "x" or "inline" => ScrollState.SnappedX, "y" or "block" => ScrollState.SnappedY,
                    "both" or "none" or "" => ScrollState.SnappedX | ScrollState.SnappedY, _ => ScrollState.None
                },
                _ => ScrollState.None
            };
            if (state == ScrollState.None || colon >= 0 && direction == "") return null;
            return new(name.Length == 0 ? null : name, 0, 0, state, negate);
        }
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
