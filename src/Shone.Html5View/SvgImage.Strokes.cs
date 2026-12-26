using System.Globalization;
using System.Numerics;
using System.Text;

namespace Shone.Html5;

internal sealed partial class SvgImage
{
    // For solid straight segments, construct the two offset edges in SVG user
    // space. Intersecting the offsets preserves acute corners under scaling.
    // Same-winding subpaths give the entire stroke one fill and one opacity.
    private static string? MiterOutline(string? coordinates, string? width, string? limit, bool closed)
    {
        if (coordinates is not { Length: > 0 and <= 8192 }) return null;
        var size = width.AsSpan().Trim();
        if (size.EndsWith("px", StringComparison.OrdinalIgnoreCase)) size = size[..^2];
        if (!Number(size, out float thickness) || thickness is <= 0 or > 4096) return null;
        float miter = 4;
        if (limit != null && (!Number(limit, out miter) || miter is < 1 or > 4096)) return null;
        Span<Vector2> points = stackalloc Vector2[128];
        int count = 0;
        float? x = null;
        foreach (var part in coordinates.AsSpan().SplitAny(" \r\n\t,"))
        {
            if (part.Start.Value == part.End.Value) continue;
            if (!Number(coordinates.AsSpan(part), out float v) || Math.Abs(v) > 1_000_000) return null;
            if (x == null) { x = v; continue; }
            var p = new Vector2(x.Value, v);
            x = null;
            if (count > 0 && points[count - 1] == p) continue;
            if (count == points.Length) return null;
            points[count++] = p;
        }
        if (closed && count > 1 && points[0] == points[count - 1]) count--;
        if (count < 3 || x.HasValue) return null;

        float radius = thickness / 2;
        var path = new StringBuilder();
        Vector2 previous = closed ? Vector2.Normalize(points[0] - points[count - 1]) : default;
        for (int i = 0; i < (closed ? count : count - 1); i++)
        {
            var a = points[i];
            var b = points[(i + 1) % count];
            var direction = Vector2.Normalize(b - a);
            if (!float.IsFinite(direction.X) || !float.IsFinite(direction.Y)) return null;
            var normal = Normal(direction);
            Vertex('M', a - normal);
            Vertex('L', b - normal);
            Vertex('L', b + normal);
            Vertex('L', a + normal);
            path.Append('Z');
            float turn = previous.X * direction.Y - previous.Y * direction.X;
            if (Math.Abs(turn) > 1e-6f)
            {
                var start = turn > 0 ? -Normal(previous) : normal;
                var end = turn > 0 ? -normal : Normal(previous);
                Vertex('M', a);
                Vertex('L', a + start);
                // The angle between forward directions is supplementary to
                // the interior angle. Beyond the miter limit use a bevel.
                float denom = 1 + Vector2.Dot(previous, direction);
                if (denom * miter * miter >= 2) Vertex('L', a + (start + end) / denom);
                Vertex('L', a + end);
                path.Append('Z');
            }
            previous = direction;
        }
        return path.ToString();

        static bool Number(ReadOnlySpan<char> text, out float value) =>
            float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);
        Vector2 Normal(Vector2 unit) => new(-unit.Y * radius, unit.X * radius);
        void Vertex(char command, Vector2 p) => path.Append(CultureInfo.InvariantCulture, $"{command}{p.X} {p.Y}");
    }
}
