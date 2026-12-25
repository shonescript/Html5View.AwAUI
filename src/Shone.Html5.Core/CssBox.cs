using AwAUI;

namespace Shone.Html5;

// Border widths are included in used padding, so the existing formatting contexts
// agree on the content origin. Percentage edges retain their containing-width basis.
internal sealed record BoxEdges(float Top, float Right, float Bottom, float Left, Color Ink,
    float? Pt, float? Pr, float? Pb, float? Pl, float? Mt, float? Mr, float? Mb, float? Ml)
{
    internal Color RightInk { get; init; } = Ink;
    internal Color BottomInk { get; init; } = Ink;
    internal Color LeftInk { get; init; } = Ink;
    internal byte HiddenSides { get; init; }
    internal byte TopStyle { get; init; }
    internal byte RightStyle { get; init; }
    internal byte BottomStyle { get; init; }
    internal byte LeftStyle { get; init; }
    internal bool Hidden(int side) => (HiddenSides & (1 << side)) != 0;
    internal float InsetScale { get; init; } = 1;
    internal BoxStyle Resolve(BoxStyle style, float width) => style with
    {
        PaddingTop = Pt * width + Top * InsetScale ?? style.PaddingTop, PaddingRight = Pr * width + Right * InsetScale ?? style.PaddingRight,
        PaddingBottom = Pb * width + Bottom * InsetScale ?? style.PaddingBottom, PaddingLeft = Pl * width + Left * InsetScale ?? style.PaddingLeft,
        MarginTop = Mt * width ?? style.MarginTop, MarginRight = Mr * width ?? style.MarginRight,
        MarginBottom = Mb * width ?? style.MarginBottom, MarginLeft = Ml * width ?? style.MarginLeft
    };
}

internal sealed partial class CssCascade
{
    private static Property SideStyle(int side) => side == 0 ? Property.BorderStyle : (Property)((int)Property.BorderRightStyle + side - 1);
    private static Property SideColor(int side) => side == 0 ? Property.BorderColor : (Property)((int)Property.BorderRightColor + side - 1);
    private static float BorderStyleCode(ReadOnlySpan<char> token) => token switch
    {
        "solid" => 1, "dashed" => 2, "dotted" => 3, "double" => 4,
        "groove" => 5, "ridge" => 6, "inset" => 7, "outset" => 8, _ => 0
    };

    private static void ParseBorder(ReadOnlySpan<char> name, ReadOnlySpan<char> value, Unit wide, ulong rank, Span<Declaration> block, CssCascade? owner, int single = -1)
    {
        Declaration width = new() { Unit = wide, Number = 3 }, style = new() { Unit = wide },
            color = new() { Unit = wide == Unit.Px ? Unit.CurrentColor : wide };
        Span<Declaration> inks = stackalloc Declaration[4];
        int colors = 0;
        bool outline = name.StartsWith("outline");
        if (name is "border-style" && wide == Unit.Px)
        {
            int count = 0;
            foreach (var range in value.SplitAny(Whitespace))
            {
                var token = value[range];
                if (token.IsEmpty) continue;
                if (count >= (single >= 0 ? 1 : 4) || token is not ("solid" or "dashed" or "dotted" or "double" or "groove" or "ridge" or "inset" or "outset" or "none" or "hidden")) return;
                inks[count++] = new() { Number = BorderStyleCode(token), Y = token is "hidden" ? 1 : 0 };
            }
            if (count == 0) return;
            if (single >= 0) { Put(block, SideStyle(single), rank, inks[0]); return; }
            if (count < 2) inks[1] = inks[0];
            if (count < 3) inks[2] = inks[0];
            if (count < 4) inks[3] = inks[1];
            for (int i = 0; i < 4; i++) Put(block, SideStyle(i), rank, inks[i]);
            return;
        }
        if (wide == Unit.Px)
        {
            bool gotStyle = false, gotWidth = false;
            while (!value.IsEmpty)
            {
                int end = FindTopLevel(value, Whitespace);
                var token = value[..end];
                value = value[end..].TrimStart();
                if (!gotStyle && name is not ("border-color" or "outline-width") &&
                    (token is "solid" or "dashed" or "dotted" or "double" or "none" or "hidden" ||
                     (!outline && token is ("groove" or "ridge" or "inset" or "outset"))))
                {
                    gotStyle = true;
                    style.Number = BorderStyleCode(token);
                    style.Y = token is "hidden" ? 1 : 0;
                }
                else if (!gotWidth && name is "border" or "outline" or "outline-width" && Length(token, Property.BorderTop, out width)) gotWidth = true;
                else if (colors < (name is "border-color" ? 4 : 1) && name is "outline" or "border" or "border-color" && ParseInk(token, owner, out color))
                    inks[colors++] = color;
                else return;
            }
            if (!gotWidth) width = new() { Number = 3 };
        }
        if (outline)
        {
            if (name is not "outline-style") Put(block, Property.OutlineWidth, rank, width);
            if (name is not "outline-width") Put(block, Property.OutlineStyle, rank, style);
            if (name is "outline") Put(block, Property.OutlineColor, rank, color);
            return;
        }
        if (single >= 0)
        {
            Put(block, SideStyle(single), rank, style);
            if (name is "border")
            {
                Put(block, (Property)((int)Property.BorderTop + single), rank, width);
                Put(block, SideColor(single), rank, color);
            }
            return;
        }
        if (name is "border")
            for (var side = Property.BorderTop; side <= Property.BorderLeft; side++) Put(block, side, rank, width);
        if (name is not "border-color")
            for (int i = 0; i < 4; i++) Put(block, SideStyle(i), rank, style);
        if (name is "border-style") return;
        if (colors == 0) inks[0] = color;
        if (colors < 2) inks[1] = inks[0];
        if (colors < 3) inks[2] = inks[0];
        if (colors < 4) inks[3] = inks[1];
        Put(block, Property.BorderColor, rank, inks[0]);
        Put(block, Property.BorderRightColor, rank, inks[1]);
        Put(block, Property.BorderBottomColor, rank, inks[2]);
        Put(block, Property.BorderLeftColor, rank, inks[3]);
    }
    private bool _hasBorder;
    private float _dpr = 1;
    private float SnapBorder(float width) => width <= 0 ? 0 : Math.Max(1, MathF.Floor(width * _dpr)) / _dpr;

    private BoxEdges? Edges(ReadOnlySpan<Declaration> values, BoxEdges? parent, float em, Color foreground, float insetScale)
    {
        byte hidden = 0, solid = 0;
        for (int i = 0; i < 4; i++)
        {
            var style = values[(int)SideStyle(i)];
            if (style.Rank == 0) continue;
            bool inherit = style.Unit == Unit.Inherit;
            if (inherit ? parent?.Hidden(i) == true : style.Y == 1) hidden |= (byte)(1 << i);
            else if (inherit ? (i switch { 0 => parent?.Top, 1 => parent?.Right, 2 => parent?.Bottom, _ => parent?.Left }) > 0 : style.Number != 0)
                solid |= (byte)(1 << i);
        }
        _hasBorder |= solid != 0;
        if (solid == 0 && hidden == 0)
        {
            var side = Property.PaddingTop;
            for (; side <= Property.MarginLeft; side++) if (values[(int)side].Unit == Unit.Fraction) break;
            if (side > Property.MarginLeft && values[(int)Property.BorderColor].Rank == 0 &&
                values[(int)Property.BorderRightColor].Rank == 0 && values[(int)Property.BorderBottomColor].Rank == 0 &&
                values[(int)Property.BorderLeftColor].Rank == 0) return null;
        }
        Color SideInk(Declaration value, Color? inherited) => value.Rank == 0 || value.Unit == Unit.Initial ? foreground :
            value.Unit == Unit.Inherit ? inherited ?? foreground : Ink(value, foreground);
        var ink = SideInk(values[(int)Property.BorderColor], parent?.Ink);
        static float? Percent(Declaration value) => value.Unit == Unit.Fraction ? value.Number : null;
        return new(
            (solid & 1) != 0 ? SnapBorder(Scalar(values, Property.BorderTop, 3, parent?.Top ?? 3, 3, em)) : 0,
            (solid & 2) != 0 ? SnapBorder(Scalar(values, Property.BorderRight, 3, parent?.Right ?? 3, 3, em)) : 0,
            (solid & 4) != 0 ? SnapBorder(Scalar(values, Property.BorderBottom, 3, parent?.Bottom ?? 3, 3, em)) : 0,
            (solid & 8) != 0 ? SnapBorder(Scalar(values, Property.BorderLeft, 3, parent?.Left ?? 3, 3, em)) : 0, ink,
            Percent(values[(int)Property.PaddingTop]), Percent(values[(int)Property.PaddingRight]),
            Percent(values[(int)Property.PaddingBottom]), Percent(values[(int)Property.PaddingLeft]),
            Percent(values[(int)Property.MarginTop]), Percent(values[(int)Property.MarginRight]),
            Percent(values[(int)Property.MarginBottom]), Percent(values[(int)Property.MarginLeft]))
        {
            RightInk = SideInk(values[(int)Property.BorderRightColor], parent?.RightInk),
            HiddenSides = hidden, InsetScale = insetScale,
            BottomInk = SideInk(values[(int)Property.BorderBottomColor], parent?.BottomInk),
            LeftInk = SideInk(values[(int)Property.BorderLeftColor], parent?.LeftInk),
            TopStyle = StyleCode(values[(int)Property.BorderStyle], parent?.TopStyle ?? 0),
            RightStyle = StyleCode(values[(int)Property.BorderRightStyle], parent?.RightStyle ?? 0),
            BottomStyle = StyleCode(values[(int)Property.BorderBottomStyle], parent?.BottomStyle ?? 0),
            LeftStyle = StyleCode(values[(int)Property.BorderLeftStyle], parent?.LeftStyle ?? 0)
        };

        static byte StyleCode(Declaration value, byte inherited) => value.Rank == 0 || value.Unit == Unit.Initial ? (byte)0 :
            value.Unit == Unit.Inherit ? inherited : (byte)Math.Clamp((int)value.Number, 0, 8);
    }
}
