using AwAUI;
using AwAUI.Graphics;

namespace Shone.Html5;

internal sealed partial class CssCascade
{
    private readonly List<Filter> _filters = [];
    private readonly List<string> _filterText = [];

    internal string? FilterText(Filter filter)
    {
        int index = _filters.IndexOf(filter);
        return index < 0 ? null : _filterText[index];
    }

    private void ParseFilter(ReadOnlySpan<char> value, ulong rank, Span<Declaration> block, Property property = Property.Filter)
    {
        if (value is "none" or "initial" or "unset" or "inherit")
        {
            Put(block, property, rank, new() { Unit = value is "inherit" ? Unit.Inherit : Unit.Initial });
            return;
        }
        if (ParseDrawingFilter(value) is not { } filter) return;
        int index = _filters.IndexOf(filter);
        if (index < 0)
        {
            if (_filters.Count >= 512) return;
            index = _filters.Count;
            _filters.Add(filter);
            _filterText.Add(value.ToString());
        }
        Put(block, property, rank, new() { Number = index+1 });
    }

    internal static Filter? ParseDrawingFilter(ReadOnlySpan<char> value)
    {
        List<FilterOperation> operations = [];
        float blur = 0;
        while (!value.IsEmpty)
        {
            int open = value.IndexOf('(');
            if (open <= 0 || operations.Count >= 8) return null;
            int end = open + 1 + FindTopLevel(value[(open+1)..], ")");
            if (end >= value.Length) return null;
            var name = value[..open];
            var arg = value[(open+1)..end].Trim();
            value = value[(end+1)..].TrimStart();
            if (name is "drop-shadow")
            {
                if (!DropShadow(arg, ref blur, out var shadow)) return null;
                operations.Add(shadow);
                continue;
            }
            if (name is "blur")
            {
                if (arg.IsEmpty) arg = "0";
                if (arg.EndsWith("px")) arg = arg[..^2];
                else if (arg is not "0") return null;
                if (!Number(arg, out float radius) || radius < 0 || (blur += radius) > 64) return null;
                operations.Add(FilterOperation.Blur(radius));
                continue;
            }
            if (name is "hue-rotate")
            {
                if (!RotationAngle(arg.IsEmpty ? "0" : arg, out float angle)) return null;
                operations.Add(FilterOperation.HueRotate(angle * (180 / MathF.PI)));
                continue;
            }
            bool percent = arg.EndsWith("%");
            if (arg.IsEmpty) arg = "1";
            if (!Number(percent ? arg[..^1] : arg, out float n) || n < 0) return null;
            if (percent) n /= 100;
            if (n > 100) return null;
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
            if (op == null) return null;
            operations.Add(op);
        }
        if (operations.Count == 0) return null;
        return new Filter(operations);
    }

    private static bool DropShadow(ReadOnlySpan<char> text, ref float blur, out FilterOperation operation)
    {
        operation = null!;
        Span<float> lengths = stackalloc float[3];
        lengths.Clear();
        int count = 0;
        Color color = Color.Black;
        bool hasColor = false;
        while (!text.IsEmpty)
        {
            int end = FindTopLevel(text, Whitespace);
            var token = text[..end];
            text = text[end..].TrimStart();
            if (count < 3 && Displacement(token, out float px, out _) && !token.EndsWith("%"))
            {
                if (Math.Abs(px) > 4096) return false;
                lengths[count++] = px;
            }
            else if (!hasColor && TryColor(token, out color)) hasColor = true;
            else return false;
        }
        if (count < 2 || lengths[2] < 0 || (blur += lengths[2]) > 64) return false;
        operation = FilterOperation.DropShadow(lengths[0], lengths[1], lengths[2], color);
        return true;
    }

    internal static Filter? BlendFilter(Filter? from, Filter? to, float t)
    {
        if (t <= 0 || Equals(from, to)) return from;
        if (t >= 1) return to;
        var a = (from ?? Filter.Empty).Operations;
        var b = (to ?? Filter.Empty).Operations;
        var operations = new FilterOperation[Math.Max(a.Count, b.Count)];
        float Mix(float x, float y) => x + (y - x) * t;
        for (int i = 0; i < operations.Length; i++)
        {
            var x = i < a.Count ? a[i] : null;
            var y = i < b.Count ? b[i] : null;
            if (x is null or BlurFilterOperation && y is null or BlurFilterOperation)
                operations[i] = FilterOperation.Blur(Mix((x as BlurFilterOperation)?.StdDeviationX ?? 0,
                    (y as BlurFilterOperation)?.StdDeviationX ?? 0));
            else if (x is null or ColorMatrixFilterOperation && y is null or ColorMatrixFilterOperation)
            {
                var m = (x as ColorMatrixFilterOperation)?.Matrix;
                var n = (y as ColorMatrixFilterOperation)?.Matrix;
                var entries = new float[20];
                for (int j = 0; j < entries.Length; j++)
                {
                    float identity = j % 6 == 0 ? 1 : 0;
                    entries[j] = Mix(m?[j] ?? identity, n?[j] ?? identity);
                }
                operations[i] = FilterOperation.ColorMatrix(entries);
            }
            else if (x is null or DropShadowFilterOperation && y is null or DropShadowFilterOperation)
            {
                var m = x as DropShadowFilterOperation;
                var n = y as DropShadowFilterOperation;
                operations[i] = FilterOperation.DropShadow(Mix(m?.OffsetX ?? 0, n?.OffsetX ?? 0), Mix(m?.OffsetY ?? 0, n?.OffsetY ?? 0),
                    Mix(m?.StdDeviationX ?? 0, n?.StdDeviationX ?? 0), Color.Lerp(m?.Color ?? Color.Transparent, n?.Color ?? Color.Transparent, t));
            }
            else return t < .5f ? from : to;
        }
        return new Filter(operations);
    }
}
