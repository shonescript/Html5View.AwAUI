using AwAUI;
using AwAUI.Graphics;

namespace Shone.Html5;

internal enum CssGradientKind { Linear, Circle, Ellipse, Conic }

internal sealed class CssGradient(float angle, CssGradientKind kind, GradientStop[] stops, float period)
{
    private Rect _bounds;
    private Brush? _brush;

    internal Brush BrushFor(Rect rect)
    {
        if (_brush != null && _bounds == rect) return _brush;
        _bounds = rect;
        float x = rect.X + rect.Width / 2, y = rect.Y + rect.Height / 2;
        var spread = period > 0 ? SpreadMode.Repeat : SpreadMode.Pad;
        float length = period > 0 ? period : 1;
        if (kind == CssGradientKind.Conic)
            return _brush = new ConicGradientBrush(new(x,y), (angle-90)*MathF.PI/180, stops.AsSpan(), spread, 0, length);
        if (kind == CssGradientKind.Circle)
            return _brush = new RadialGradientBrush(new(x,y), MathF.Sqrt(rect.Width * rect.Width + rect.Height * rect.Height) * length / 2, stops.AsSpan(), spread);
        if (kind == CssGradientKind.Ellipse)
        {
            var transform = System.Numerics.Matrix3x2.CreateScale(1, rect.Height / rect.Width, new System.Numerics.Vector2(x,y));
            return _brush = new RadialGradientBrush(new(x,y), rect.Width * length / MathF.Sqrt(2), stops.AsSpan(), spread, transform);
        }
        var (dx, cos) = MathF.SinCos(angle * MathF.PI / 180);
        float extent = (Math.Abs(dx) * rect.Width + Math.Abs(cos) * rect.Height) / 2;
        return _brush = new LinearGradientBrush(new(x - dx * extent, y + cos * extent),
            new(x + dx * extent * (2*length-1), y - cos * extent * (2*length-1)), stops.AsSpan(), spread);
    }
}

internal sealed partial class CssCascade
{
    private readonly List<CssGradient> _gradients = [];
    private readonly Dictionary<string,int> _gradientIds = new(StringComparer.Ordinal);

    private static bool ParseImage(ReadOnlySpan<char> value, ulong rank, Span<Declaration> block, CssCascade? owner, Property property = Property.Image)
    {
        if (value is "none" or "initial" or "unset" or "inherit")
        {
            Put(block, property, rank, new() { Unit = value is "inherit" ? Unit.Inherit : Unit.Initial });
            return true;
        }
        if (!value.EndsWith(")")) return false;
        bool repeat = value.StartsWith("repeating-");
        var function = repeat ? value[10..] : value;
        bool radial = function.StartsWith("radial-gradient("), conic = function.StartsWith("conic-gradient(");
        if (!radial && !conic && !function.StartsWith("linear-gradient(")) return false;
        string key = value.ToString();
        if (owner == null || !owner._gradientIds.TryGetValue(key, out int id))
        {
            if (owner?._gradients.Count >= 1024) return false;
            var args = function[(conic ? 15 : 16)..^1];
            float angle = conic ? 0 : 180;
            var kind = radial ? CssGradientKind.Ellipse : conic ? CssGradientKind.Conic : CssGradientKind.Linear;
            Span<GradientStop> stops = stackalloc GradientStop[32];
            int count = 0, anchor = -1;
            bool first = true;
            while (true)
            {
                int comma = FindTopLevel(args, ",");
                var part = args[..comma].Trim();
                bool last = comma == args.Length;
                if (part.IsEmpty || count == stops.Length) return false;
                if (first && !last && radial && part is "circle" or "ellipse")
                    kind = part is "circle" ? CssGradientKind.Circle : CssGradientKind.Ellipse;
                else if (first && !last && conic && part.StartsWith("from ") && part.EndsWith("deg"))
                {
                    if (!Number(part[5..^3], out angle)) return false;
                    angle %= 360;
                }
                else if (first && !last && !radial && !conic && part.StartsWith("to "))
                {
                    angle = part switch { "to top" => 0, "to right" => 90, "to bottom" => 180, "to left" => 270, _ => -1 };
                    if (angle < 0) return false;
                }
                else if (first && !last && !radial && !conic && part.EndsWith("deg"))
                {
                    if (!Number(part[..^3], out angle)) return false;
                    angle %= 360;
                }
                else
                {
                    float offset = last ? 1 : count == 0 ? 0 : -1;
                    if (conic && part.EndsWith("deg"))
                    {
                        int space = part.LastIndexOf(' ');
                        if (space < 0 || !Number(part[(space+1)..^3], out float degrees) || degrees is < 0 or > 360) return false;
                        offset = degrees / 360;
                        part = part[..space].TrimEnd();
                    }
                    else if (part.EndsWith("%"))
                    {
                        int space = part.LastIndexOf(' ');
                        if (space < 0 || !Number(part[(space+1)..^1], out float percent) || percent is < 0 or > 100) return false;
                        offset = percent / 100;
                        part = part[..space].TrimEnd();
                    }
                    if (!TryColor(part, out var color)) return false;
                    if (offset >= 0 && anchor >= 0)
                    {
                        float start = stops[anchor].Offset;
                        offset = Math.Max(start, offset);
                        for (int i = anchor + 1; i < count; i++)
                            stops[i] = new(start + (offset-start)*(i-anchor)/(count-anchor), stops[i].Color);
                    }
                    if (offset >= 0) anchor = count;
                    stops[count++] = new(offset, color);
                }
                if (last) break;
                first = false;
                args = args[(comma+1)..];
            }
            if (count < 2) return false;
            float period = 0;
            if (repeat)
            {
                period = stops[count-1].Offset;
                if (period <= 0 || stops[0].Offset != 0) return false;
                for (int i = 0; i < count; i++) stops[i] = new(stops[i].Offset / period, stops[i].Color);
            }
            if (owner == null) return true;
            owner._gradients.Add(new(angle, kind, stops[..count].ToArray(), period));
            owner._gradientIds.Add(key, id = owner._gradients.Count);
        }
        Put(block, property, rank, new() { Number = id });
        return true;
    }
}
