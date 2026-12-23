using AwAUI.Graphics;

namespace Shone.Html5;

internal sealed partial class CssCascade
{
    private readonly List<Filter> _filters = [];

    private void ParseFilter(ReadOnlySpan<char> value, ulong rank, Span<Declaration> block)
    {
        if (value is "none" or "initial" or "unset" or "inherit")
        {
            Put(block, Property.Filter, rank, new() { Unit = value is "inherit" ? Unit.Inherit : Unit.Initial });
            return;
        }
        List<FilterOperation> operations = [];
        float blur = 0;
        while (!value.IsEmpty)
        {
            int open = value.IndexOf('('), end = value.IndexOf(')');
            if (open <= 0 || end <= open || operations.Count >= 8) return;
            var name = value[..open];
            var arg = value[(open+1)..end].Trim();
            value = value[(end+1)..].TrimStart();
            if (name is "blur")
            {
                if (arg.EndsWith("px")) arg = arg[..^2];
                else if (arg is not "0") return;
                if (!Number(arg, out float radius) || radius < 0 || (blur += radius) > 64) return;
                operations.Add(FilterOperation.Blur(radius));
                continue;
            }
            if (name is "hue-rotate")
            {
                if (!arg.EndsWith("deg") || !Number(arg[..^3], out float angle)) return;
                operations.Add(FilterOperation.HueRotate(angle));
                continue;
            }
            bool percent = arg.EndsWith("%");
            if (!Number(percent ? arg[..^1] : arg, out float n) || n < 0) return;
            if (percent) n /= 100;
            if (n > 100) return;
            FilterOperation? op = name switch
            {
                "grayscale" => FilterOperation.Grayscale(Math.Min(1,n)),
                "sepia" => FilterOperation.Sepia(Math.Min(1,n)),
                "brightness" => FilterOperation.Brightness(n),
                "contrast" => FilterOperation.Contrast(n),
                "invert" => FilterOperation.Invert(Math.Min(1,n)),
                "opacity" => FilterOperation.Opacity(Math.Min(1,n)),
                "saturate" => FilterOperation.Saturate(n),
                _ => null
            };
            if (op == null) return;
            operations.Add(op);
        }
        if (operations.Count == 0) return;
        var filter = new Filter(operations);
        int index = _filters.IndexOf(filter);
        if (index < 0)
        {
            if (_filters.Count >= 512) return;
            index = _filters.Count;
            _filters.Add(filter);
        }
        Put(block, Property.Filter, rank, new() { Number = index+1 });
    }
}
