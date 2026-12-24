using System.Numerics;
using AwAUI;

namespace Shone.Html5;

// Percentage translations are vectors: after rotation, a percentage of the
// border-box width can affect Y. Resolve them only once the box has been sized.
internal readonly record struct CssTransform(Matrix3x2 Pixels, Vector2 Width, Vector2 Height, float Rotation = 0)
{
    internal static CssTransform Identity => new(Matrix3x2.Identity, default, default);
    internal bool IsTranslation => Pixels.M11 == 1 && Pixels.M22 == 1 && Pixels.M12 == 0 &&
        Pixels.M21 == 0 && Width.Y == 0 && Height.X == 0;
    internal static CssTransform Translation(float x, float y, float fx, float fy) =>
        new(Matrix3x2.CreateTranslation(x, y), new(fx, 0), new(0, fy));

    internal CssTransform Then(in CssTransform next)
    {
        var m = Pixels * next.Pixels;
        var width = Vector2.TransformNormal(Width, next.Pixels) + next.Width;
        var height = Vector2.TransformNormal(Height, next.Pixels) + next.Height;
        // Repeated transform:inherit plus large individual scales can overflow
        // despite each declaration being finite. A singular result is skipped
        // by both drawing and hit testing and keeps infinities out of indices.
        if (!float.IsFinite(m.M11) || !float.IsFinite(m.M12) || !float.IsFinite(m.M21) || !float.IsFinite(m.M22) ||
            !float.IsFinite(m.M31) || !float.IsFinite(m.M32) || !float.IsFinite(width.X) || !float.IsFinite(width.Y) ||
            !float.IsFinite(height.X) || !float.IsFinite(height.Y)) return default;
        return new(m, width, height, Rotation + next.Rotation);
    }

    internal Matrix3x2 Resolve(Rect rect)
    {
        var m = Pixels;
        m.Translation += Width * rect.Width + Height * rect.Height;
        return m;
    }

    internal static CssTransform Interpolate(in CssTransform a, in CssTransform b, float t)
    {
        if (t == 0 || a == b) return a;
        if (t == 1) return b;
        var x = a.Pixels;
        var y = b.Pixels;
        var result = Matrix3x2.Lerp(x, y, t);
        // Keep rotation separate from scale so a half-turn does not collapse
        // the box to a point at its midpoint.
        if (a.Rotation != 0 || b.Rotation != 0)
        {
            float angle = a.Rotation + (b.Rotation - a.Rotation) * t;
            var linear = Matrix3x2.Lerp(x * Matrix3x2.CreateRotation(-a.Rotation), y * Matrix3x2.CreateRotation(-b.Rotation), t)
                * Matrix3x2.CreateRotation(angle);
            linear.Translation = result.Translation;
            return new(linear, Vector2.Lerp(a.Width, b.Width, t), Vector2.Lerp(a.Height, b.Height, t), angle);
        }
        if (x.GetDeterminant() > 0 && y.GetDeterminant() > 0 &&
            (x.M12 != y.M12 || x.M21 != y.M21 || x.M11 * y.M11 < 0))
        {
            float first = MathF.Atan2(x.M12, x.M11), last = MathF.Atan2(y.M12, y.M11);
            float delta = MathF.IEEERemainder(last - first, MathF.Tau);
            var linear = Matrix3x2.Lerp(x * Matrix3x2.CreateRotation(-first), y * Matrix3x2.CreateRotation(-last), t)
                * Matrix3x2.CreateRotation(first + delta * t);
            linear.Translation = result.Translation;
            result = linear;
        }
        return new(result, Vector2.Lerp(a.Width, b.Width, t), Vector2.Lerp(a.Height, b.Height, t));
    }
}

internal sealed partial class CssCascade
{
    private readonly Dictionary<CssTransform,int> _transformIndex = [];
    private readonly List<CssTransform> _transforms = [];

    private bool RememberTransform(in CssTransform transform, ref Declaration value)
    {
        if (transform.IsTranslation && transform.Rotation == 0)
        {
            value.Number = transform.Pixels.M31;
            value.Y = transform.Pixels.M32;
            value.FractionX = transform.Width.X;
            value.FractionY = transform.Height.Y;
            return true;
        }
        if (!_transformIndex.TryGetValue(transform, out int index))
        {
            if (_transforms.Count >= 4096) return false;
            index = _transforms.Count;
            _transforms.Add(transform);
            _transformIndex.Add(transform, index);
        }
        value.Unit = Unit.Multiple;
        value.Number = index;
        return true;
    }

    private CssTransform TransformValue(Declaration d, in CssTransform inherited) => d.Unit switch
    {
        Unit.Inherit => inherited,
        Unit.Multiple => _transforms[(int)d.Number],
        _ => CssTransform.Translation(d.Number, d.Y, d.FractionX, d.FractionY)
    };

    internal static bool ParseTransform(ReadOnlySpan<char> text, out CssTransform value)
    {
        value = CssTransform.Identity;
        if (text is "none") return true;
        if (text.IsEmpty || text.Length > 512) return false;
        Span<Range> parts = stackalloc Range[7];
        Span<float> numbers = stackalloc float[6];
        for (int count = 0; !text.IsEmpty; count++)
        {
            int open = text.IndexOf('('), close = text.IndexOf(')');
            if (count >= 32 || open <= 0 || close <= open) return false;
            var function = text[..open];
            var args = text[(open + 1)..close].Trim();
            text = text[(close + 1)..].TrimStart();
            int n = args.Split(parts, ',', StringSplitOptions.TrimEntries);
            if (n is 0 or > 6) return false;
            var a = args[parts[0]];
            var b = n > 1 ? args[parts[1]] : default;
            Matrix3x2 m;
            float rotation = 0;
            switch (function)
            {
                case "translate" or "translatex" or "translatey" or "translate3d":
                    if (function is "translate3d" && (n != 3 || args[parts[2]] is not ("0" or "0px")) ||
                        function is "translate" && n > 2 || function is "translatex" or "translatey" && n != 1) return false;
                    float y = 0, fy = 0;
                    if (!Displacement(a, out float x, out float fx) || n > 1 && !Displacement(b, out y, out fy)) return false;
                    var move = function is "translatey" ? CssTransform.Translation(0, x, 0, fx) : CssTransform.Translation(x, y, fx, fy);
                    value = move.Then(value);
                    continue;
                case "scale" or "scalex" or "scaley":
                    if (n > (function is "scale" ? 2 : 1) || !ScaleNumber(a, out float sx)) return false;
                    float sy = sx;
                    if (n == 2 && !ScaleNumber(b, out sy)) return false;
                    m = Matrix3x2.CreateScale(function is "scaley" ? 1 : sx, function is "scalex" ? 1 : sy);
                    break;
                case "rotate" or "rotatez":
                    if (n != 1 || !RotationAngle(a, out float angle)) return false;
                    rotation = angle;
                    m = Matrix3x2.CreateRotation(angle);
                    break;
                case "skew" or "skewx" or "skewy":
                    if (n > (function is "skew" ? 2 : 1) || !RotationAngle(a, out float ax)) return false;
                    float ay = 0;
                    if (n == 2 && !RotationAngle(b, out ay)) return false;
                    m = function is "skewy" ? Matrix3x2.CreateSkew(0, ax) : Matrix3x2.CreateSkew(ax, ay);
                    break;
                case "matrix":
                    if (n != 6) return false;
                    for (int i = 0; i < n; i++) if (!Number(args[parts[i]], out numbers[i])) return false;
                    m = new(numbers[0], numbers[1], numbers[2], numbers[3], numbers[4], numbers[5]);
                    break;
                default: return false;
            }
            value = new CssTransform(m, default, default, rotation).Then(value);
            if (!(Math.Abs(value.Pixels.M11) <= 10000 && Math.Abs(value.Pixels.M12) <= 10000 &&
                  Math.Abs(value.Pixels.M21) <= 10000 && Math.Abs(value.Pixels.M22) <= 10000)) return false;
        }
        return true;
    }

    private static bool IndividualTransform(Property key, ReadOnlySpan<char> s, out CssTransform transform)
    {
        transform = CssTransform.Identity;
        if (s is "none") return true;
        int split = FindTopLevel(s, Whitespace);
        var a = s[..split];
        var b = s[split..].Trim();
        if (key == Property.Rotate)
        {
            if (!b.IsEmpty || !RotationAngle(a, out float angle)) return false;
            transform = new(Matrix3x2.CreateRotation(angle), default, default, angle);
        }
        else if (key == Property.Scale)
        {
            if (!ScaleNumber(a, out float sx)) return false;
            float sy = sx;
            if (!b.IsEmpty && !ScaleNumber(b, out sy)) return false;
            transform = new(Matrix3x2.CreateScale(sx, sy), default, default);
        }
        else
        {
            float y = 0, fy = 0;
            if (!Displacement(a, out float x, out float fx) || !b.IsEmpty && !Displacement(b, out y, out fy)) return false;
            transform = CssTransform.Translation(x, y, fx, fy);
        }
        return true;
    }

    private static bool Displacement(ReadOnlySpan<char> token, out float offset, out float fraction)
    {
        offset = fraction = 0;
        if (token.EndsWith("%") && Number(token[..^1], out float percent))
        {
            fraction = Math.Clamp(percent / 100, -10000, 10000);
            return true;
        }
        return token.EndsWith("px") ? Number(token[..^2], out offset) : Number(token, out offset) && offset == 0;
    }

    private static bool ScaleNumber(ReadOnlySpan<char> token, out float value)
    {
        bool percent = token.EndsWith("%");
        if (!Number(percent ? token[..^1] : token, out value)) return false;
        if (percent) value /= 100;
        return Math.Abs(value) <= 10000;
    }

    private static bool RotationAngle(ReadOnlySpan<char> token, out float angle)
    {
        angle = 0;
        if (token is "0") return true;
        if (token.EndsWith("turn") && Number(token[..^4], out float turns)) angle = turns * MathF.Tau;
        else if (token.EndsWith("grad") && Number(token[..^4], out float grads)) angle = grads * MathF.PI / 200;
        else if (token.EndsWith("deg") && Number(token[..^3], out float degrees)) angle = degrees * MathF.PI / 180;
        else if (!token.EndsWith("rad") || !Number(token[..^3], out angle)) return false;
        return true;
    }
}
