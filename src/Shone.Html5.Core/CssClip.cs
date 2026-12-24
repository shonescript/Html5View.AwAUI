using AwAUI;

namespace Shone.Html5;

internal sealed record CssClip(BoxSize Top, BoxSize Right, BoxSize Bottom, BoxSize Left, BoxSize Radius,
    bool Ellipse = false, bool Circle = false)
{
    internal static CssClip? Blend(CssClip? from, CssClip? to, float t)
    {
        if (t <= 0 || from == to) return from;
        if (t >= 1) return to;
        if (from == null || to == null || from.Ellipse != to.Ellipse || from.Circle != to.Circle) return t < .5f ? from : to;
        BoxSize Mix(BoxSize a, BoxSize b)
        {
            if (a.Unit == SizeUnit.Auto || b.Unit == SizeUnit.Auto) return t < .5f ? a : b;
            float ap = a.Unit == SizeUnit.Fraction ? a.Value : 0, bp = b.Unit == SizeUnit.Fraction ? b.Value : 0;
            return new(ap + (bp - ap) * t, SizeUnit.Fraction, a.Resolve(0)!.Value * (1 - t) + b.Resolve(0)!.Value * t);
        }
        return new(Mix(from.Top, to.Top), Mix(from.Right, to.Right), Mix(from.Bottom, to.Bottom),
            Mix(from.Left, to.Left), Mix(from.Radius, to.Radius), from.Ellipse, from.Circle);
    }

    internal RoundRect Resolve(Rect box)
    {
        float w = box.Width, h = box.Height;
        if (Ellipse)
        {
            float cx = Left.Resolve(w) ?? w / 2, cy = Top.Resolve(h) ?? h / 2;
            float rx = Right.Resolve(Circle ? MathF.Sqrt((w * w + h * h) / 2) : w) ?? Math.Min(Math.Abs(cx), Math.Abs(w - cx));
            float ry = Bottom.Resolve(h) ?? Math.Min(Math.Abs(cy), Math.Abs(h - cy));
            if (Circle) ry = rx = Right.Unit == SizeUnit.Auto ? Math.Min(rx, ry) : rx;
            return RoundRect.FromEllipse(new(box.X + cx - rx, box.Y + cy - ry, 2 * rx, 2 * ry));
        }
        float l = Left.Resolve(w) ?? 0, t = Top.Resolve(h) ?? 0;
        var rect = new Rect(box.X + l, box.Y + t, Math.Max(0, w - l - (Right.Resolve(w) ?? 0)),
            Math.Max(0, h - t - (Bottom.Resolve(h) ?? 0)));
        var radius = new Size(Radius.Resolve(rect.Width) ?? 0, Radius.Resolve(rect.Height) ?? 0);
        return new(rect, radius, radius, radius, radius);
    }

    internal bool Contains(Rect box, Point p) => Contains(Resolve(box), p);

    internal static bool Contains(RoundRect shape, Point p)
    {
        var rect = shape.Rect;
        if (rect.IsEmpty || !rect.Contains(p)) return false;
        var r = shape.TopLeft;
        if (r.IsEmpty) return true;
        float x = 1 - Math.Min(p.X - rect.Left, rect.Right - p.X) / r.Width;
        float y = 1 - Math.Min(p.Y - rect.Top, rect.Bottom - p.Y) / r.Height;
        return x <= 0 || y <= 0 || x * x + y * y <= 1;
    }
}

internal sealed partial class CssCascade
{
    private readonly List<CssClip> _clips = [];

    private static bool ClipLength(ReadOnlySpan<char> token, out BoxSize size, bool positive = false)
    {
        size = default;
        if (!Displacement(token, out float px, out float fraction) || positive && (px < 0 || fraction < 0)) return false;
        size = token.EndsWith("%") ? new(fraction, SizeUnit.Fraction) : new(px, SizeUnit.Pixels);
        return true;
    }

    private static bool ClipShape(ReadOnlySpan<char> text, out CssClip shape)
    {
        shape = null!;
        int open = text.IndexOf('(');
        if (open <= 0 || !text.EndsWith(")")) return false;
        var name = text[..open];
        var args = text[(open + 1)..^1].Trim();
        Span<Range> parts = stackalloc Range[7];
        int count = args.SplitAny(parts, " \t\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (name is "inset")
        {
            BoxSize radius = new(0, SizeUnit.Pixels);
            if (count >= 3 && args[parts[count - 2]] is "round")
            {
                if (!ClipLength(args[parts[count - 1]], out radius, true)) return false;
                count -= 2;
            }
            if (count is < 1 or > 4) return false;
            Span<BoxSize> values = stackalloc BoxSize[4];
            for (int i = 0; i < count; i++) if (!ClipLength(args[parts[i]], out values[i])) return false;
            shape = new(values[0], count >= 2 ? values[1] : values[0], count >= 3 ? values[2] : values[0],
                count == 4 ? values[3] : count >= 2 ? values[1] : values[0], radius);
            return true;
        }
        if (name is not ("circle" or "ellipse")) return false;
        BoxSize x = new(.5f, SizeUnit.Fraction), y = x, rx = default, ry = default;
        if (count >= 2 && args[parts[count - 2]] is "at" && args[parts[count - 1]] is "center")
            count -= 2;
        else if (count >= 3 && args[parts[count - 3]] is "at")
        {
            var a = args[parts[count - 2]];
            var b = args[parts[count - 1]];
            if (!ClipLength(a switch { "left" => "0%", "right" => "100%", "center" => "50%", _ => a }, out x) ||
                !ClipLength(b switch { "top" => "0%", "bottom" => "100%", "center" => "50%", _ => b }, out y)) return false;
            count -= 3;
        }
        if (count != 0 && (count != (name is "circle" ? 1 : 2) || !ClipLength(args[parts[0]], out rx, true) ||
            count == 2 && !ClipLength(args[parts[1]], out ry, true))) return false;
        shape = new(y, rx, ry, x, default, true, name is "circle");
        return true;
    }
}
