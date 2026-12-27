using System.Numerics;
using AwAUI;

namespace Shone.Html5;

internal sealed record DocumentColors(bool Dark, Color Canvas, Color CanvasText, Color GrayText, Color ButtonBorder, Color LinkText)
{
    private static readonly DocumentColors Light = new(false, Color.White, Color.Black,
        Color.FromRgb(109, 109, 109), Color.FromRgb(118, 118, 118), Color.FromRgb(0, 0, 238));
    private static readonly DocumentColors Night = new(true, Color.FromRgb(18, 18, 18), Color.White,
        Color.FromRgb(142, 142, 142), Color.FromRgb(107, 107, 107), Color.FromRgb(158, 158, 255));

    internal static DocumentColors Default(bool dark) => dark ? Night : Light;
}

public sealed partial class CssCascade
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
        bool oklab = text.StartsWith("oklab(") || text.StartsWith("oklch(");
        bool polar = text.StartsWith("oklch(") || text.StartsWith("lch(");
        if (text.Length <= (oklab ? 7 : 5)) return false;
        var args = text[(oklab ? 6 : 4)..^1].Trim();
        float alpha = 1;
        if (!ColorArguments(args, out var values, out alpha) || values.Length != 3) return false;
        if (!oklab)
        {
            if (!Axis(values[0], 1, out float light)) return false;
            light = Math.Clamp(light, 0, 100);
            if (polar)
            {
                if (!Number(values[1].AsSpan().TrimEnd('%'), out float chroma)) return false;
                if (values[1].EndsWith('%')) chroma *= 1.5f;
                if (!Angle(values[2], out float angle)) return false;
                float radians = angle * (MathF.PI / 180);
                var lab = new Vector3(light, chroma * MathF.Cos(radians), chroma * MathF.Sin(radians));
                color = Srgb(FromCieLab(lab), alpha);
                return true;
            }
            if (!Axis(values[1], 1.25f, out float a) || !Axis(values[2], 1.25f, out float b)) return false;
            color = Srgb(FromCieLab(new(light, a, b)), alpha);
            return true;
        }

        if (!Channel(values[0], 1, out float oklight)) return false;
        if (polar)
        {
            if (!Number(values[1].AsSpan().TrimEnd('%'), out float chroma)) return false;
            if (values[1].EndsWith('%')) chroma *= .004f;
            if (!Angle(values[2], out float angle)) return false;
            float radians = angle * (MathF.PI / 180);
            color = Srgb(FromLab(new(oklight, chroma * MathF.Cos(radians), chroma * MathF.Sin(radians))), alpha);
            return true;
        }
        if (!Axis(values[1], .004f, out float oa) || !Axis(values[2], .004f, out float ob)) return false;
        color = Srgb(FromLab(new(oklight, oa, ob)), alpha);
        return true;

        static bool Axis(string token, float percentScale, out float channel)
        {
            if (!token.EndsWith('%')) return Number(token, out channel);
            if (!Number(token.AsSpan(0, token.Length - 1), out channel)) return false;
            channel *= percentScale;
            return true;
        }
    }

    private static Vector3 ToCieLab(Vector3 rgb)
    {
        static float Axis(float v)
        {
            const float delta = 6f / 29;
            return v > delta * delta * delta ? MathF.Cbrt(v) : v / (3 * delta * delta) + 4f / 29;
        }
        // Inverse of FromCieLab. Convert linear sRGB to XYZ D65, then
        // Bradford-adapt to the D50 reference white required by CSS Lab.
        var linear = ToLinear(rgb);
        float x = Vector3.Dot(linear, new(.4123908f, .3575843f, .1804808f));
        float y = Vector3.Dot(linear, new(.2126390f, .7151687f, .0721923f));
        float z = Vector3.Dot(linear, new(.0193308f, .1191948f, .9505322f));
        float fx = Axis((1.0478112f*x + .0228866f*y - .0501270f*z) / .96422f);
        float fy = Axis(.0295424f*x + .9904844f*y - .0170491f*z);
        float fz = Axis((-.0092345f*x + .0150436f*y + .7521316f*z) / .82521f);
        return new(116*fy - 16, 500*(fx - fy), 200*(fy - fz));
    }

    private static Vector3 FromCieLab(Vector3 lab)
    {
        static float Inverse(float value)
        {
            const float delta = 6f / 29;
            return value > delta ? value * value * value : 3 * delta * delta * (value - 4f / 29);
        }
        float fy = (lab.X + 16) / 116, fx = fy + lab.Y / 500, fz = fy - lab.Z / 200;
        float x = .96422f * Inverse(fx), y = Inverse(fy), z = .82521f * Inverse(fz);
        // Bradford-adapt D50 to the D65 white point used by sRGB.
        float d65x = .9555766f*x - .0230393f*y + .0631636f*z;
        float d65y = -.0282895f*x + 1.0099416f*y + .0210077f*z;
        float d65z = .0122982f*x - .0204830f*y + 1.3299098f*z;
        return ToSrgb(new(3.2409699f*d65x - 1.5373832f*d65y - .4986108f*d65z,
            -.9692436f*d65x + 1.8759675f*d65y + .0415551f*d65z,
            .0556301f*d65x - .2039770f*d65y + 1.0569715f*d65z));
    }

    private static bool HwbColor(ReadOnlySpan<char> text, out Color color)
    {
        color = default;
        if (text.Length < 7 || text[^1] != ')' || !ColorArguments(text[4..^1], out var values, out float alpha) || values.Length != 3 ||
            !Angle(values[0], out float hue) || !Percent(values[1], out float white) || !Percent(values[2], out float black)) return false;
        float sum = white + black;
        if (sum >= 1)
        {
            float gray = sum == 0 ? 0 : white / sum;
            color = Srgb(new(gray, gray, gray), alpha);
            return true;
        }
        float h = ((hue % 360) + 360) % 360 / 60;
        float chroma = 1 - white - black;
        float x = chroma * (1 - MathF.Abs(h % 2 - 1));
        Vector3 rgb = h switch
        {
            < 1 => new(chroma, x, 0), < 2 => new(x, chroma, 0), < 3 => new(0, chroma, x),
            < 4 => new(0, x, chroma), < 5 => new(x, 0, chroma), _ => new(chroma, 0, x)
        };
        color = Srgb(rgb + new Vector3(white), alpha);
        return true;
    }

    private static bool ColorFunction(ReadOnlySpan<char> text, out Color color)
    {
        color = default;
        if (text.Length < 8 || text[^1] != ')' || !ColorArguments(text[6..^1], out var values, out float alpha) || values.Length != 4)
            return false;
        string space = values[0];
        Span<float> channels = stackalloc float[3];
        for (int i = 0; i < channels.Length; i++)
        {
            if (!Number(values[i + 1].AsSpan().TrimEnd('%'), out channels[i])) return false;
            if (values[i + 1].EndsWith('%')) channels[i] *= .01f;
        }
        Vector3 linear;
        if (space is "srgb")
        {
            color = Srgb(new(channels[0], channels[1], channels[2]), alpha);
            return true;
        }
        if (space is "srgb-linear") linear = new(channels[0], channels[1], channels[2]);
        else if (space is "display-p3")
        {
            Vector3 p3 = new(DecodeSrgb(channels[0]), DecodeSrgb(channels[1]), DecodeSrgb(channels[2]));
            float x = .48657095f*p3.X + .26566769f*p3.Y + .19821729f*p3.Z;
            float y = .22897456f*p3.X + .69173852f*p3.Y + .07928691f*p3.Z;
            float z = .04511338f*p3.Y + 1.04394437f*p3.Z;
            linear = new(3.2409699f*x - 1.5373832f*y - .4986108f*z,
                -.9692436f*x + 1.8759675f*y + .0415551f*z,
                .0556301f*x - .2039770f*y + 1.0569715f*z);
        }
        else return false;
        color = Srgb(ToSrgb(linear), alpha);
        return true;
    }

    private static float DecodeSrgb(float value) => value <= .04045f ? value / 12.92f : MathF.Pow((value + .055f) / 1.055f, 2.4f);

    private static bool ColorArguments(ReadOnlySpan<char> args, out string[] values, out float alpha)
    {
        alpha = 1;
        int slash = args.IndexOf('/');
        if (slash >= 0)
        {
            if (args[(slash + 1)..].Contains('/') || !Channel(args[(slash + 1)..].Trim(), 1, out alpha))
            { values = []; return false; }
            args = args[..slash];
        }
        values = args.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return true;
    }

    private static bool Percent(string text, out float value)
    {
        value = 0;
        if (!text.EndsWith('%') || !Number(text.AsSpan(0, text.Length - 1), out float raw)) return false;
        value = Math.Clamp(raw / 100, 0, 1);
        return true;
    }

    private static bool Angle(string text, out float degrees)
    {
        degrees = 0;
        float scale = 1;
        if (text.EndsWith("deg")) text = text[..^3];
        else if (text.EndsWith("turn")) { text = text[..^4]; scale = 360; }
        else if (text.EndsWith("grad")) { text = text[..^4]; scale = .9f; }
        else if (text.EndsWith("rad")) { text = text[..^3]; scale = 180 / MathF.PI; }
        if (!Number(text, out float value)) return false;
        degrees = value * scale;
        return true;
    }

    private List<string>? _currentColors;
    private bool _usesColorScheme, _darkInk;
    internal DocumentColors ColorsFor(bool dark) =>
        _viewport.Colors is { } colors && colors.Dark == dark ? colors : DocumentColors.Default(dark);

    internal bool DarkScheme(string? scheme) => scheme switch
    {
        "dark" or "only dark" => true, "light" or "only light" => false, _ => _viewport.Dark
    };

    // Relative luminance at which black and white have equal WCAG contrast.
    private static bool IsLight(Color color) =>
        Vector3.Dot(ToLinear(new(color.R, color.G, color.B)), new(.2126f, .7152f, .0722f)) > .179f;

    private static bool ParseInk(ReadOnlySpan<char> text, CssCascade? owner, out Declaration result)
    {
        result = default;
        if (text is "currentcolor") { result.Unit = Unit.CurrentColor; return true; }
        bool usesScheme = false;
        if (!TryColor(text, out result.Color, Color.Black, DocumentColors.Default(false), 0, ref usesScheme)) return false;
        if (owner != null && (usesScheme || text.Contains("currentcolor", StringComparison.Ordinal)))
        {
            owner._usesColorScheme |= usesScheme;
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
        return value.FractionX > 0 && TryColor(_currentColors![(int)value.FractionX - 1], out var color, foreground, ColorsFor(_darkInk))
            ? color : value.Color;
    }

    private static bool MixColors(ReadOnlySpan<char> text, int depth, out Color result, Color? current, DocumentColors colors, ref bool usesScheme)
    {
        result = default;
        if (text[^1] != ')') return false;
        var args = text[10..^1].Trim();
        int comma = FindTopLevel(args, ",");
        if (comma == args.Length) return false;
        var mode = args[..comma].Trim();
        if (mode is not ("in srgb" or "in srgb-linear" or "in oklab" or "in oklch" or "in lab" or "in lch")) return false;
        args = args[(comma + 1)..].Trim();
        comma = FindTopLevel(args, ",");
        if (comma == args.Length || !Stop(args[..comma].Trim(), out var a, out float x, ref usesScheme) ||
            !Stop(args[(comma + 1)..].Trim(), out var b, out float y, ref usesScheme)) return false;
        if (x < 0) x = y < 0 ? .5f : 1 - y;
        if (y < 0) y = 1 - x;
        float total = x + y;
        if (total <= 0) return false;
        x *= a.A;
        y *= b.A;
        if (x + y <= 0) return true;
        result = InterpolateColor(mode[3..], a, b, y / (x + y), (x + y) / Math.Max(1, total));
        return true;

        bool Stop(ReadOnlySpan<char> text, out Color color, out float weight, ref bool dependsOnScheme)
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
            return TryColor(text, out color, current, colors, depth + 1, ref dependsOnScheme);
        }
    }

    private static Vector3 ToPolar(Vector3 lab) =>
        new(lab.X, float.Hypot(lab.Y, lab.Z), (MathF.Atan2(lab.Z, lab.Y) * 180 / MathF.PI + 360) % 360);

    private static Vector3 FromPolar(Vector3 lch)
    {
        var (s, c) = MathF.SinCos(lch.Z * MathF.PI / 180);
        return new(lch.X, lch.Y * c, lch.Y * s);
    }

    // AwAUI interpolates stops in RGB. Use the same premultiplied weights for
    // gradient subdivisions and color-mix, unwrapping the shorter hue arc first.
    private static Color InterpolateColor(ReadOnlySpan<char> mode, Color a, Color b, float t, float alpha)
    {
        Vector3 left = new(a.R, a.G, a.B), right = new(b.R, b.G, b.B);
        if (mode is "oklab" or "oklch" or "lab" or "lch")
        {
            bool cie = mode is "lab" or "lch";
            bool polar = mode is "oklch" or "lch";
            left = cie ? ToCieLab(left) : ToLab(left);
            right = cie ? ToCieLab(right) : ToLab(right);
            if (polar)
            {
                left = ToPolar(left);
                right = ToPolar(right);
                if (left.Y < 1e-6f || a.R == a.G && a.G == a.B) left.Z = right.Z;
                if (right.Y < 1e-6f || b.R == b.G && b.G == b.B) right.Z = left.Z;
                if (left.Z - right.Z > 180) right.Z += 360;
                else if (right.Z - left.Z > 180) left.Z += 360;
            }
            var lab = Vector3.Lerp(left, right, t);
            if (polar) lab = FromPolar(lab);
            return Srgb(cie ? FromCieLab(lab) : FromLab(lab), alpha);
        }
        return Srgb(mode is "srgb-linear" ? ToSrgb(Vector3.Lerp(ToLinear(left), ToLinear(right), t)) :
            Vector3.Lerp(left, right, t), alpha);
    }

    private static bool RelativeColor(ReadOnlySpan<char> s, int depth, Color? current, DocumentColors colors, out Color color, ref bool usesScheme)
    {
        color = default;
        if (!s.EndsWith(")")) return false;
        bool polar = s.StartsWith("oklch("), rgb = s.StartsWith("rgb(");
        var rest = s[(rgb ? 9 : 11)..^1].Trim();
        int split = FindTopLevel(rest, Whitespace);
        if (split == rest.Length || !TryColor(rest[..split], out var source, current, colors, depth + 1, ref usesScheme)) return false;
        rest = rest[split..].Trim();
        Vector3 original = new(source.R, source.G, source.B);
        original = rgb ? original * 255 : polar ? ToPolar(ToLab(original)) : ToLab(original);
        string channels = rgb ? "rgb" : polar ? "lch" : "lab";
        Span<float> components = stackalloc float[4];
        components[3] = source.A;
        for (int i = 0; i < 4; i++)
        {
            if (i == 3)
            {
                if (rest.IsEmpty) break;
                if (rest[0] != '/') return false;
                rest = rest[1..].TrimStart();
            }
            int end = FindTopLevel(rest, Whitespace + "/");
            var token = rest[..end];
            rest = rest[end..].TrimStart();
            float scale = i == 3 ? 1 : rgb ? 255 : i == 0 ? 1 : polar && i == 2 ? 360 : .4f;
            if (token.StartsWith("calc(") && token.EndsWith(")"))
            {
                var args = token[5..^1].Trim().ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (args.Length != 3 || !Read(args[0], scale, out float lhs) || !Read(args[2], scale, out float rhs)) return false;
                components[i] = args[1] switch
                {
                    "+" => lhs + rhs, "-" => lhs - rhs, "*" => lhs * rhs, "/" when rhs != 0 => lhs / rhs, _ => float.NaN
                };
                if (!float.IsFinite(components[i])) return false;
            }
            else if (!Read(token, scale, out components[i])) return false;
        }
        if (!rest.IsEmpty) return false;
        Vector3 target = new(components[0], components[1], components[2]);
        color = Srgb(rgb ? target / 255 : FromLab(polar ? FromPolar(target) : target), Math.Clamp(components[3], 0, 1));
        return true;

        bool Read(ReadOnlySpan<char> token, float scale, out float v)
        {
            if (token is "alpha") { v = source.A; return true; }
            if (token is "none") { v = 0; return true; }
            if (token.Length == 1 && channels.IndexOf(token[0]) is int index && index >= 0)
            { v = original[index]; return true; }
            if (!token.EndsWith("%")) return Number(token, out v);
            if (!Number(token[..^1], out v)) return false;
            v *= scale / 100;
            return true;
        }
    }
}
