using System.Numerics;
using AwAUI;

namespace Shone.Html5;

internal sealed partial class CssCascade
{
    // CSS Color 4, D65. Retain floating point channels throughout a nested mix.
    private static Vector3 ToLinear(Vector3 rgb)
    {
        static float Decode(float c) => c <= .04045f ? c / 12.92f : MathF.Pow((c + .055f) / 1.055f, 2.4f);
        return new(Decode(rgb.X), Decode(rgb.Y), Decode(rgb.Z));
    }

    private static Vector3 ToSrgb(Vector3 linear)
    {
        static float Encode(float c) => c <= .0031308f ? 12.92f * c : 1.055f * MathF.Pow(c, 1 / 2.4f) - .055f;
        return new(Encode(linear.X), Encode(linear.Y), Encode(linear.Z));
    }

    private static Vector3 ToLab(Vector3 rgb)
    {
        var v = ToLinear(rgb);
        float l = MathF.Cbrt(Vector3.Dot(v, new(.41222147f, .53633254f, .05144599f)));
        float m = MathF.Cbrt(Vector3.Dot(v, new(.21190350f, .68069955f, .10739696f)));
        float s = MathF.Cbrt(Vector3.Dot(v, new(.08830246f, .28171884f, .62997870f)));
        return new(.21045426f*l + .79361779f*m - .00407205f*s,
            1.9779985f*l - 2.4285922f*m + .45059371f*s,
            .02590404f*l + .78277177f*m - .80867577f*s);
    }

    private static Vector3 FromLab(Vector3 lab)
    {
        float l = lab.X + .39633778f * lab.Y + .21580376f * lab.Z;
        float m = lab.X - .10556135f * lab.Y - .06385417f * lab.Z;
        float s = lab.X - .08948418f * lab.Y - 1.29148555f * lab.Z;
        l *= l*l; m *= m*m; s *= s*s;
        return ToSrgb(new(4.07674166f*l - 3.30771159f*m + .23096993f*s,
            -1.26843800f*l + 2.60975740f*m - .34131940f*s,
            -.00419609f*l - .70341861f*m + 1.70761470f*s));
    }

    private static Color Srgb(Vector3 v, float alpha) => new(Math.Clamp(v.X, 0, 1),
        Math.Clamp(v.Y, 0, 1), Math.Clamp(v.Z, 0, 1), alpha);

    private static bool LabColor(ReadOnlySpan<char> text, out Color color)
    {
        color = default;
        if (text[^1] != ')') return false;
        bool polar = text.StartsWith("oklch(");
        var args = text[6..^1].Trim();
        float alpha = 1;
        int slash = args.IndexOf('/');
        if (slash >= 0)
        {
            if (!Channel(args[(slash + 1)..].Trim(), 1, out alpha)) return false;
            args = args[..slash].TrimEnd();
        }
        int space = args.IndexOfAny(Whitespace);
        if (space < 1 || !Channel(args[..space], 1, out float light)) return false;
        args = args[space..].TrimStart();
        space = args.IndexOfAny(Whitespace);
        if (space < 1 || !Axis(args[..space], out float a)) return false;
        args = args[space..].Trim();
        float b;
        if (polar)
        {
            float factor = MathF.PI / 180;
            if (args.EndsWith("deg")) args = args[..^3];
            else if (args.EndsWith("turn")) { args = args[..^4]; factor = MathF.Tau; }
            else if (args.EndsWith("grad")) { args = args[..^4]; factor = MathF.PI / 200; }
            else if (args.EndsWith("rad")) { args = args[..^3]; factor = 1; }
            if (!Number(args, out float angle)) return false;
            var (sin, cos) = MathF.SinCos(angle * factor);
            a = Math.Max(0, a);
            b = a * sin;
            a *= cos;
        }
        else if (!Axis(args, out b)) return false;
        color = Srgb(FromLab(new(light, a, b)), alpha);
        return true;

        static bool Axis(ReadOnlySpan<char> token, out float channel)
        {
            if (!token.EndsWith("%")) return Number(token, out channel);
            if (!Number(token[..^1], out channel)) return false;
            channel *= .004f;
            return true;
        }
    }

    private List<string>? _currentColors;
    private static bool ParseInk(ReadOnlySpan<char> text, CssCascade? owner, out Declaration result)
    {
        result = default;
        if (text is "currentcolor") { result.Unit = Unit.CurrentColor; return true; }
        if (!TryColor(text, out result.Color, current: Color.Black)) return false;
        if (owner != null && text.Contains("currentcolor", StringComparison.Ordinal))
        {
            var expressions = owner._currentColors ??= [];
            string key = text.ToString();
            int slot = expressions.IndexOf(key);
            if (slot < 0)
            {
                if (expressions.Count >= 1024) return false;
                slot = expressions.Count;
                expressions.Add(key);
            }
            result.FractionX = slot + 1;
        }
        return true;
    }

    private Color Ink(Declaration value, Color foreground)
    {
        if (value.Unit == Unit.CurrentColor) return foreground;
        return value.FractionX > 0 && TryColor(_currentColors![(int)value.FractionX - 1], out var color, current: foreground)
            ? color : value.Color;
    }

    private static bool MixColors(ReadOnlySpan<char> text, int depth, out Color result, Color? current)
    {
        result = default;
        if (text[^1] != ')') return false;
        var args = text[10..^1].Trim();
        int comma = FindTopLevel(args, ",");
        if (comma == args.Length) return false;
        var mode = args[..comma].Trim();
        if (mode is not ("in srgb" or "in srgb-linear" or "in oklab")) return false;
        args = args[(comma + 1)..].Trim();
        comma = FindTopLevel(args, ",");
        if (comma == args.Length || !Stop(args[..comma].Trim(), depth, out var a, out float x) ||
            !Stop(args[(comma + 1)..].Trim(), depth, out var b, out float y)) return false;
        if (x < 0) x = y < 0 ? .5f : 1 - y;
        if (y < 0) y = 1 - x;
        float total = x + y;
        if (total <= 0) return false;
        x *= a.A;
        y *= b.A;
        if (x + y <= 0) return true;
        Vector3 left = new(a.R, a.G, a.B), right = new(b.R, b.G, b.B);
        if (mode is "in oklab") { left = ToLab(left); right = ToLab(right); }
        if (mode is "in srgb-linear") { left = ToLinear(left); right = ToLinear(right); }
        var mixed = (left * x + right * y) / (x + y);
        if (mode is "in oklab") mixed = FromLab(mixed);
        if (mode is "in srgb-linear") mixed = ToSrgb(mixed);
        result = Srgb(mixed, (x + y) / Math.Max(1, total));
        return true;

        bool Stop(ReadOnlySpan<char> text, int depth, out Color color, out float weight)
        {
            color = default;
            weight = -1;
            int at = FindTopLevel(text, Whitespace);
            if (at != text.Length)
            {
                var percent = text[at..].Trim();
                if (percent.Length < 2 || percent[^1] != '%' || !Number(percent[..^1], out weight) ||
                    weight is < 0 or > 100) return false;
                weight /= 100;
                text = text[..at];
            }
            return TryColor(text, out color, depth + 1, current);
        }
    }
}
