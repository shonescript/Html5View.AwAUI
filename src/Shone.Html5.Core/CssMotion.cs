using AwAUI;
using System.Numerics;

namespace Shone.Html5;

// A closed shape is flattened only when its reference dimensions change.
// Prefix lengths give distance-paced motion even for eccentric ellipses.
internal sealed class CssTrajectory(CssClip? shape, string? pathData = null)
{
    internal readonly CssClip? Shape = shape;
    internal readonly string? PathData = pathData;
    private const int Steps = 64;
    private readonly Vector2[] _points = new Vector2[pathData == null ? 4 * Steps + 5 : 1024];
    private readonly float[] _lengths = new float[pathData == null ? 4 * Steps + 5 : 1024];
    private RoundRect _previous;
    private int _count;
    private bool _truncated;
    internal bool Valid => !_truncated && _count > 0;
    internal void AddPoint(Vector2 p, bool move)
    {
        if (_count == _points.Length || !float.IsFinite(p.X + p.Y)) { _truncated = true; return; }
        if (!move) { Append(p.X, p.Y); return; }
        if (_count > 0) _lengths[_count] = _lengths[_count - 1];
        _points[_count++] = p;
    }

    private void Append(float x, float y)
    {
        var point = new Vector2(x, y);
        if (_count > 0)
        {
            float d = Vector2.Distance(_points[_count - 1], point);
            if (!(d > 0) || !float.IsFinite(d)) return;
            _lengths[_count] = _lengths[_count - 1] + d;
        }
        _points[_count++] = point;
    }

    private void Flatten(RoundRect outline)
    {
        _previous = outline;
        _count = 0;
        float rx = outline.TopLeft.Width, ry = outline.TopLeft.Height;
        var rect = outline.Rect;
        if (Shape?.Ellipse == true)
        {
            for (int i = 0; i <= 4 * Steps; i++)
            {
                var (sin, cos) = MathF.SinCos(i * MathF.Tau / (4 * Steps));
                Append(rect.X + rx * (1 + cos), rect.Y + ry * (1 + sin));
            }
            return;
        }
        Append(rect.Left + rx, rect.Top);
        for (int i = 0; i < 4; i++)
        {
            float x = i < 2 ? rect.Right - rx : rect.Left + rx;
            float y = i is 1 or 2 ? rect.Bottom - ry : rect.Top + ry;
            if (rx == 0 || ry == 0) { Append(x, y); continue; }
            for (int j = 0; j <= Steps; j++)
            {
                var (sin, cos) = MathF.SinCos((i - 1 + j / (float)Steps) * (MathF.PI / 2));
                Append(x + rx * cos, y + ry * sin);
            }
        }
    }

    internal Matrix3x2 Matrix(Rect reference, BoxSize radius, Rect box, CssMotion motion)
    {
        var local = new Rect(0, 0, reference.Width, reference.Height);
        var outline = Shape?.Resolve(local) ?? CssMotion.RoundBox(local, radius);
        if (PathData == null && (_count == 0 || !_previous.Equals(outline))) Flatten(outline);
        if (_count < 2 || _lengths[_count - 1] <= 0) return Matrix3x2.Identity;
        float total = _lengths[_count - 1];
        float distance = motion.Distance.Resolve(total) ?? 0;
        if (PathData == null || PathData[^1] is 'z' or 'Z')
        {
            distance %= total;
            if (distance < 0) distance += total;
        }
        else distance = Math.Clamp(distance, 0, total);
        int lo = 0, hi = _count - 1;
        while (lo + 1 < hi)
        {
            int mid = (lo + hi) / 2;
            if (_lengths[mid] <= distance) lo = mid;
            else hi = mid;
        }
        Vector2 edge = _points[hi] - _points[lo];
        float length = _lengths[hi] - _lengths[lo];
        float fraction = length == 0 ? 0 : (distance - _lengths[lo]) / length;
        var position = _points[lo] + edge * fraction;
        if (Shape?.Ellipse == true && _count == 4 * Steps + 1)
        {
            var (sin, cos) = MathF.SinCos((lo + fraction) * (MathF.Tau / (4 * Steps)));
            var r = outline.TopLeft;
            position = new(outline.Rect.X + r.Width * (1 + cos), outline.Rect.Y + r.Height * (1 + sin));
            edge = new(-r.Width * sin, r.Height * cos);
        }
        float angle = motion.Angle + (motion.AutoRotate ? MathF.Atan2(edge.Y, edge.X) : 0);
        var anchor = new Vector2(box.Left + box.Width * motion.Anchor.Fx + motion.Anchor.X,
            box.Top + box.Height * motion.Anchor.Fy + motion.Anchor.Y);
        return Matrix3x2.CreateTranslation(-anchor) * Matrix3x2.CreateRotation(angle) *
            Matrix3x2.CreateTranslation(reference.X + position.X, reference.Y + position.Y);
    }
}

internal sealed record CssMotion(CssTrajectory? Path, BoxSize Distance, float Angle, bool AutoRotate, ObjectPlacement Anchor)
{
    internal static readonly CssMotion Initial = new(null, new(0, SizeUnit.Pixels), 0, true, ObjectPlacement.Center);
    internal static RoundRect RoundBox(Rect rect, BoxSize radius)
    {
        var corner = new Size(radius.Resolve(rect.Width) ?? 0, radius.Resolve(rect.Height) ?? 0);
        return new(rect, corner, corner, corner, corner);
    }
}

internal sealed partial class CssCascade
{
    private readonly List<CssTrajectory> _paths = [];

    private static bool MotionPath(ReadOnlySpan<char> text, CssCascade? owner, ref Declaration d)
    {
        if (text is "none") return true;
        CssClip? shape = null;
        string? pathData = null;
        CssTrajectory? parsed = null;
        if (text is not "border-box")
        {
            if (text.EndsWith(" border-box")) text = text[..^11].TrimEnd();
            else if (text.StartsWith("border-box ")) text = text[11..].TrimStart();
            if (text.StartsWith("path(", StringComparison.OrdinalIgnoreCase) && text.EndsWith(")"))
            {
                var args = text[5..^1].Trim();
                if (args.Length < 3 || args[0] is not ('\'' or '"') || args[^1] != args[0]) return false;
                pathData = args[1..^1].Trim().ToString();
                parsed = new CssTrajectory(null, pathData);
                if (!SvgMetrics.TraceMotion(pathData, parsed)) return false;
            }
            else if (!ClipShape(text, out shape)) return false;
        }
        if (owner == null) return true;
        int n = owner._paths.FindIndex(path => path.Shape == shape && path.PathData == pathData);
        if (n < 0)
        {
            if (owner._paths.Count >= 256) return false;
            n = owner._paths.Count;
            owner._paths.Add(parsed ?? new(shape));
        }
        d.Number = n + 1;
        return true;
    }

    private static bool MotionRotation(ReadOnlySpan<char> text, ref Declaration d)
    {
        bool seen = false, auto = false;
        foreach (var piece in text.SplitAny(Whitespace))
        {
            var word = text[piece];
            if (word.IsEmpty) continue;
            if (!auto && word is "auto" or "reverse")
            {
                auto = true;
                if (word is "reverse") d.Number += MathF.PI;
            }
            else if (!seen && RotationAngle(word, out float angle)) { seen = true; d.Number += angle; }
            else return false;
        }
        d.Y = auto ? 1 : 0;
        return seen || auto;
    }

    private CssMotion? Motion(ReadOnlySpan<Declaration> values, CssMotion? parent, float font)
    {
        var path = values[(int)Property.OffsetPath];
        var distance = values[(int)Property.OffsetDistance];
        var rotate = values[(int)Property.OffsetRotate];
        var anchor = values[(int)Property.OffsetAnchor];
        if ((path.Rank | distance.Rank | rotate.Rank | anchor.Rank) == 0) return null;
        parent ??= CssMotion.Initial;
        return new(path.Unit == Unit.Inherit ? parent.Path : path.Number > 0 ? _paths[(int)path.Number - 1] : null,
            distance.Rank == 0 || distance.Unit == Unit.Initial ? CssMotion.Initial.Distance : Size(distance, font, parent.Distance),
            rotate.Unit == Unit.Inherit ? parent.Angle : rotate.Number,
            rotate.Unit == Unit.Inherit ? parent.AutoRotate : rotate.Rank == 0 || rotate.Unit == Unit.Initial || rotate.Y != 0,
            anchor.Unit == Unit.Inherit ? parent.Anchor : anchor.Rank == 0 || anchor.Unit == Unit.Initial ? ObjectPlacement.Center :
            new(anchor.FractionX, anchor.FractionY, anchor.Number, anchor.Y));
    }
}
