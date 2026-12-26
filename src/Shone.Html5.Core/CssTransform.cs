using System.Numerics;
using AwAUI;

namespace Shone.Html5;

// Percentage translations are vectors: after rotation, a percentage of the
// border-box width can affect Y. Resolve them only once the box has been sized.
internal sealed record SpatialTransform(Matrix4x4 Matrix);

internal readonly record struct CssTransform(Matrix3x2 Pixels, Vector2 Width, Vector2 Height, float Rotation = 0, SpatialTransform? Spatial = null)
{
    internal static CssTransform Identity => new(Matrix3x2.Identity, default, default);
    internal bool IsTranslation => Spatial == null && Pixels.M11 == 1 && Pixels.M22 == 1 && Pixels.M12 == 0 &&
        Pixels.M21 == 0 && Width.Y == 0 && Height.X == 0;
    internal Matrix4x4 Full => Spatial?.Matrix ?? new Matrix4x4(Pixels);
    internal static Matrix4x4 Perspective(float distance)
    {
        var m = Matrix4x4.Identity;
        m.M34 = -1 / Math.Max(1, distance);
        return m;
    }

    // AwAUI's canvas accepts affine transforms. Use the first-order projection
    // at transform-origin for both drawing and hit testing. This is exact for
    // a plane at constant depth, approximate if opposite edges have different Z.
    internal static Matrix3x2 Project(Matrix4x4 m)
    {
        if (!(m.M44 > .0001f)) return default;
        float w = 1 / m.M44;
        float x = m.M41 * w, y = m.M42 * w;
        return new((m.M11 - m.M14 * x) * w, (m.M12 - m.M14 * y) * w,
            (m.M21 - m.M24 * x) * w, (m.M22 - m.M24 * y) * w, x, y);
    }

    internal static CssTransform InSpace(Matrix4x4 matrix, Vector2 width = default, Vector2 height = default)
    {
        for (int i = 0; i < 4; i++)
            for (int j = 0; j < 4; j++)
                if (!float.IsFinite(matrix[i, j]) || Math.Abs(matrix[i, j]) > 1e12f) return default;
        return new(Project(matrix), width, height, Spatial: new(matrix));
    }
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
        if (Spatial != null || next.Spatial != null) return InSpace(Full * next.Full, width, height);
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
        if (a.Spatial != null || b.Spatial != null)
        {
            var left = a.Full;
            var right = b.Full;
            Matrix4x4 matrix;
            if (left.M14 == 0 && left.M24 == 0 && left.M34 == 0 && right.M14 == 0 && right.M24 == 0 && right.M34 == 0 &&
                Matrix4x4.Decompose(left, out var sa, out var qa, out var ta) &&
                Matrix4x4.Decompose(right, out var sb, out var qb, out var tb))
                matrix = Matrix4x4.CreateScale(Vector3.Lerp(sa, sb, t)) *
                    Matrix4x4.CreateFromQuaternion(Quaternion.Slerp(qa, qb, t)) * Matrix4x4.CreateTranslation(Vector3.Lerp(ta, tb, t));
            else matrix = Matrix4x4.Lerp(left, right, t);
            return InSpace(matrix, Vector2.Lerp(a.Width, b.Width, t), Vector2.Lerp(a.Height, b.Height, t));
        }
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
        Span<Range> parts = stackalloc Range[17];
        Span<float> numbers = stackalloc float[16];
        for (int count = 0; !text.IsEmpty; count++)
        {
            int open = text.IndexOf('(');
            if (count >= 32 || open <= 0) return false;
            int close = open + 1 + FindTopLevel(text[(open + 1)..], ")");
            if (close == text.Length) return false;
            var function = text[..open];
            var args = text[(open + 1)..close].Trim();
            text = text[(close + 1)..].TrimStart();
            int n = args.Split(parts, ',', StringSplitOptions.TrimEntries);
            if (n is 0 or > 16) return false;
            var a = args[parts[0]];
            var b = n > 1 ? args[parts[1]] : default;
            Matrix3x2 m;
            float rotation = 0;
            switch (function)
            {
                case "matrix3d":
                    if (n != 16) return false;
                    for (int i = 0; i < n; i++) if (!Number(args[parts[i]], out numbers[i])) return false;
                    value = CssTransform.InSpace(new Matrix4x4(numbers[0], numbers[1], numbers[2], numbers[3],
                        numbers[4], numbers[5], numbers[6], numbers[7], numbers[8], numbers[9], numbers[10], numbers[11],
                        numbers[12], numbers[13], numbers[14], numbers[15])).Then(value);
                    continue;
                case "perspective" or "translatez":
                    if (n != 1 || a.Contains('%') || !Displacement(a, out float distance, out _) ||
                        function is "perspective" && distance < 0) return false;
                    value = CssTransform.InSpace(function is "perspective" ? CssTransform.Perspective(distance) :
                        Matrix4x4.CreateTranslation(0, 0, distance)).Then(value);
                    continue;
                case "scalez" or "scale3d":
                    if (function is "scalez" ? n != 1 : n != 3) return false;
                    for (int i = 0; i < n; i++) if (!ScaleNumber(args[parts[i]], out numbers[i])) return false;
                    value = CssTransform.InSpace(n == 1 ? Matrix4x4.CreateScale(1, 1, numbers[0]) :
                        Matrix4x4.CreateScale(numbers[0], numbers[1], numbers[2])).Then(value);
                    continue;
                case "rotatex" or "rotatey" or "rotate3d":
                    if (function is "rotate3d" ? n != 4 : n != 1) return false;
                    if (!RotationAngle(args[parts[n - 1]], out float radians)) return false;
                    var axis = function is "rotatex" ? Vector3.UnitX : Vector3.UnitY;
                    if (n == 4)
                    {
                        for (int i = 0; i < 3; i++) if (!Number(args[parts[i]], out numbers[i])) return false;
                        axis = new(numbers[0], numbers[1], numbers[2]);
                        if (axis.LengthSquared() <= 0) continue;
                        axis = Vector3.Normalize(axis);
                    }
                    value = CssTransform.InSpace(Matrix4x4.CreateFromAxisAngle(axis, radians)).Then(value);
                    continue;
                case "translate" or "translatex" or "translatey" or "translate3d":
                    float z = 0;
                    if (function is "translate3d" && (n != 3 || args[parts[2]].Contains('%') || !Displacement(args[parts[2]], out z, out _)) ||
                        function is "translate" && n > 2 || function is "translatex" or "translatey" && n != 1) return false;
                    float y = 0, fy = 0;
                    if (!Displacement(a, out float x, out float fx) || n > 1 && !Displacement(b, out y, out fy)) return false;
                    var move = function is "translatey" ? CssTransform.Translation(0, x, 0, fx) : CssTransform.Translation(x, y, fx, fy);
                    if (z != 0) move = CssTransform.InSpace(Matrix4x4.CreateTranslation(x, y, z), move.Width, move.Height);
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
            if (a is "x" or "y" or "z")
                return ParseTransform($"rotate{a}({b})", out transform);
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
        if (token.StartsWith("calc(") && token.EndsWith(")"))
        {
            // Translate percentages resolve against the transformed box.
            // Preserve both coefficients until its final size is known.
            var expression = token[5..^1];
            if (!Sum(ref expression, 0, out var term, null) || !expression.IsEmpty ||
                term.Scalar || term.Lengths.Y != 0 || term.Lengths.Z != 0 ||
                term.View != default || term.Container != 0 || term.Lines != default) return false;
            offset = term.Lengths.X;
            fraction = Math.Clamp(term.Lengths.W, -10000, 10000);
            return true;
        }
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
        if (token.StartsWith("calc(") && token.EndsWith(")"))
        {
            var expr = token[5..^1];
            int split = FindTopLevel(expr, "*");
            if (split == expr.Length) return false;
            var factor = expr[..split].Trim();
            var unit = expr[(split+1)..].Trim();
            if (unit.Contains('(') || !Sum(ref factor, 0, out var scalar) || !factor.IsEmpty || !scalar.Scalar ||
                !RotationAngle(unit, out float value)) return false;
            angle = value * scalar.Lengths.X;
            return float.IsFinite(angle);
        }
        if (token is "0") return true;
        if (token.EndsWith("turn") && Number(token[..^4], out float turns)) angle = turns * MathF.Tau;
        else if (token.EndsWith("grad") && Number(token[..^4], out float grads)) angle = grads * MathF.PI / 200;
        else if (token.EndsWith("deg") && Number(token[..^3], out float degrees)) angle = degrees * MathF.PI / 180;
        else if (!token.EndsWith("rad") || !Number(token[..^3], out angle)) return false;
        return true;
    }
}
