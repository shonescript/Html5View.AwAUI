using AwAUI;

namespace Shone.Html5;

// Border widths are included in used padding, so the existing formatting contexts
// agree on the content origin. Percentage edges retain their containing-width basis.
internal sealed record BoxEdges(float Top, float Right, float Bottom, float Left, Color Ink,
    float? Pt, float? Pr, float? Pb, float? Pl, float? Mt, float? Mr, float? Mb, float? Ml)
{
    internal BoxStyle Resolve(BoxStyle style, float width) => style with
    {
        PaddingTop = Pt * width + Top ?? style.PaddingTop, PaddingRight = Pr * width + Right ?? style.PaddingRight,
        PaddingBottom = Pb * width + Bottom ?? style.PaddingBottom, PaddingLeft = Pl * width + Left ?? style.PaddingLeft,
        MarginTop = Mt * width ?? style.MarginTop, MarginRight = Mr * width ?? style.MarginRight,
        MarginBottom = Mb * width ?? style.MarginBottom, MarginLeft = Ml * width ?? style.MarginLeft
    };
}

internal sealed partial class CssCascade
{
    private static void ParseBorder(ReadOnlySpan<char> name, ReadOnlySpan<char> value, Unit wide, ulong rank, Span<Declaration> block)
    {
        Declaration width = new() { Unit = wide, Number = 3 }, style = new() { Unit = wide },
            color = new() { Unit = wide == Unit.Px ? Unit.CurrentColor : wide };
        if (wide == Unit.Px)
        {
            bool gotStyle = false, gotWidth = false, gotColor = false;
            while (!value.IsEmpty)
            {
                int end = FindTopLevel(value, Whitespace);
                var token = value[..end];
                value = value[end..].TrimStart();
                if (!gotStyle && name is not "border-color" && token is "solid" or "none" or "hidden")
                {
                    gotStyle = true;
                    style.Number = token is "solid" ? 1 : 0;
                }
                else if (!gotWidth && name is "border" && Length(token, Property.BorderTop, out width)) gotWidth = true;
                else if (!gotColor && name is not "border-style" && (token is "currentcolor" || TryColor(token, out color.Color)))
                {
                    gotColor = true;
                    color.Unit = token is "currentcolor" ? Unit.CurrentColor : Unit.Px;
                }
                else return;
            }
            if (!gotWidth) width.Number = 3;
        }
        if (name is "border")
            for (var side = Property.BorderTop; side <= Property.BorderLeft; side++) Put(block, side, rank, width);
        if (name is not "border-color") Put(block, Property.BorderStyle, rank, style);
        if (name is not "border-style") Put(block, Property.BorderColor, rank, color);
    }

    private bool _hasBorder;
    private float _dpr = 1;
    private float SnapBorder(float width) => width <= 0 ? 0 : Math.Max(1, MathF.Floor(width * _dpr)) / _dpr;

    private BoxEdges? Edges(ReadOnlySpan<Declaration> values, BoxEdges? parent, float em, Color foreground)
    {
        bool solid = Flag(values, Property.BorderStyle, parent is { Top: > 0 } or { Left: > 0 });
        _hasBorder |= solid;
        if (!solid)
        {
            var side = Property.PaddingTop;
            for (; side <= Property.MarginLeft; side++) if (values[(int)side].Unit == Unit.Fraction) break;
            if (side > Property.MarginLeft) return null;
        }
        var color = values[(int)Property.BorderColor];
        Color ink = color.Rank == 0 || color.Unit is Unit.CurrentColor or Unit.Initial ? foreground :
            color.Unit == Unit.Inherit ? parent?.Ink ?? foreground : color.Color;
        static float? Percent(Declaration value) => value.Unit == Unit.Fraction ? value.Number : null;
        return new(
            solid ? SnapBorder(Scalar(values, Property.BorderTop, 3, parent?.Top ?? 3, 3, em)) : 0,
            solid ? SnapBorder(Scalar(values, Property.BorderRight, 3, parent?.Right ?? 3, 3, em)) : 0,
            solid ? SnapBorder(Scalar(values, Property.BorderBottom, 3, parent?.Bottom ?? 3, 3, em)) : 0,
            solid ? SnapBorder(Scalar(values, Property.BorderLeft, 3, parent?.Left ?? 3, 3, em)) : 0, ink,
            Percent(values[(int)Property.PaddingTop]), Percent(values[(int)Property.PaddingRight]),
            Percent(values[(int)Property.PaddingBottom]), Percent(values[(int)Property.PaddingLeft]),
            Percent(values[(int)Property.MarginTop]), Percent(values[(int)Property.MarginRight]),
            Percent(values[(int)Property.MarginBottom]), Percent(values[(int)Property.MarginLeft]));
    }
}
