using System.Globalization;
using AwAUI;

namespace Shone.Html5;

internal sealed partial class CssCascade
{
    private enum Property : byte
    {
        Display, Width, Height, PaddingTop, PaddingRight, PaddingBottom, PaddingLeft,
        MarginTop, MarginRight, MarginBottom, MarginLeft, FontSize, LineHeight, Bold,
        Foreground, Background, Opacity, Transform, Clip, Fixed, Left, Top, BorderBox, Count
    }

    private enum Unit : byte { Px, Fraction, Em, Auto, Initial, Inherit, CurrentColor }

    private struct Declaration
    {
        internal Property Key;
        internal ulong Rank;
        internal Unit Unit;
        internal float Number, Y;
        internal Color Color;
    }

    private static void Put(Span<Declaration> block, Property key, ulong rank, Declaration value)
    {
        ref var slot = ref block[(int)key];
        if (slot.Rank > (rank | 1)) return;
        value.Key = key;
        value.Rank = rank | 1; // mark occupied, including ordinary declarations
        slot = value;
    }

    private static void ParseDeclaration(ReadOnlySpan<char> name, ReadOnlySpan<char> s, ulong rank, Span<Declaration> block)
    {
        Unit wide = s switch
        {
            "initial" => Unit.Initial,
            "inherit" => Unit.Inherit,
            "unset" => name is "font" or "font-size" or "line-height" or "font-weight" or "color" ? Unit.Inherit : Unit.Initial,
            _ => Unit.Px
        };
        if (name is "padding" or "margin")
        {
            bool padding = name is "padding";
            var first = padding ? Property.PaddingTop : Property.MarginTop;
            Span<Declaration> edges = stackalloc Declaration[4];
            int count = 0;
            if (wide != Unit.Px) edges[count++] = new() { Unit = wide };
            else foreach (var range in s.SplitAny(Whitespace))
            {
                var token = s[range];
                if (token.IsEmpty) continue;
                if (count == 4 || !Length(token, first, out edges[count])) return;
                count++;
            }
            if (count == 0) return;
            Put(block, first, rank, edges[0]);
            Put(block, first + 1, rank, edges[count > 1 ? 1 : 0]);
            Put(block, first + 2, rank, edges[count > 2 ? 2 : 0]);
            Put(block, first + 3, rank, edges[count == 4 ? 3 : count > 1 ? 1 : 0]);
            return;
        }
        if (name is "font")
        {
            Declaration size = new() { Unit = wide }, height = size, weight = size;
            if (wide == Unit.Px && !Font(s, out size, out height, out weight)) return;
            Put(block, Property.FontSize, rank, size);
            Put(block, Property.LineHeight, rank, height);
            Put(block, Property.Bold, rank, weight);
            return;
        }
        Property key = name switch
        {
            "display" => Property.Display,
            "width" => Property.Width,
            "height" => Property.Height,
            "padding-top" => Property.PaddingTop,
            "padding-right" => Property.PaddingRight,
            "padding-bottom" => Property.PaddingBottom,
            "padding-left" => Property.PaddingLeft,
            "margin-top" => Property.MarginTop,
            "margin-right" => Property.MarginRight,
            "margin-bottom" => Property.MarginBottom,
            "margin-left" => Property.MarginLeft,
            "font-size" => Property.FontSize,
            "line-height" => Property.LineHeight,
            "font-weight" => Property.Bold,
            "color" => Property.Foreground,
            "background" or "background-color" => Property.Background,
            "opacity" => Property.Opacity,
            "transform" => Property.Transform,
            "overflow" => Property.Clip,
            "position" => Property.Fixed,
            "left" => Property.Left,
            "top" => Property.Top,
            "box-sizing" => Property.BorderBox,
            _ => Property.Count
        };
        if (key == Property.Count) return;
        Declaration value = new() { Unit = wide };
        if (wide == Unit.Px)
        {
            switch (key)
            {
                case Property.Foreground or Property.Background:
                    if (s is "currentcolor") value.Unit = Unit.CurrentColor;
                    else if (!TryColor(s, out value.Color)) return;
                    break;
                case Property.Transform:
                    if (!Translate(s, out value.Number, out value.Y)) return;
                    break;
                case Property.Opacity:
                    if (!Channel(s, 1, out value.Number)) return;
                    break;
                case Property.Bold:
                    if (!Weight(s, out value.Number)) return;
                    break;
                case Property.Display or Property.Clip or Property.Fixed or Property.BorderBox:
                    int code = key switch
                    {
                        Property.Display => s switch { "none" => (int)BoxDisplay.None, "inline" => (int)BoxDisplay.Inline,
                            "block" => (int)BoxDisplay.Block, "inline-block" => (int)BoxDisplay.InlineBlock, _ => -1 },
                        Property.Clip => s switch { "hidden" or "clip" or "scroll" or "auto" => 1, "visible" => 0, _ => -1 },
                        Property.Fixed => s switch { "fixed" => 1, "static" => 0, _ => -1 },
                        _ => s switch { "border-box" => 1, "content-box" => 0, _ => -1 }
                    };
                    if (code < 0) return;
                    value.Number = code;
                    break;
                default:
                    if (!Length(s, key, out value)) return;
                    break;
            }
        }
        Put(block, key, rank, value);
    }

    private static bool Number(ReadOnlySpan<char> s, out float n) =>
        float.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
            CultureInfo.InvariantCulture, out n) && float.IsFinite(n) && Math.Abs(n) <= 16_777_216;

    private static bool Length(ReadOnlySpan<char> s, Property key, out Declaration result)
    {
        result = default;
        if (s is "auto" && key is Property.Width or Property.Height or Property.Left or Property.Top or >= Property.MarginTop and <= Property.MarginLeft)
        {
            result.Unit = Unit.Auto;
            return true;
        }
        if (s is "normal" && key == Property.LineHeight)
        {
            result.Unit = Unit.Initial;
            return true;
        }
        float scale = 1;
        bool unitless = false;
        if (s.EndsWith("px")) s = s[..^2];
        else if (s.EndsWith("rem")) { scale = 16; s = s[..^3]; }
        else if (s.EndsWith("em")) { result.Unit = Unit.Em; s = s[..^2]; }
        else if (s.EndsWith("pt")) { scale = 96f / 72; s = s[..^2]; }
        else if (s.EndsWith("%") && key is Property.Width or Property.Height or Property.FontSize or Property.LineHeight)
        {
            result.Unit = Unit.Fraction;
            s = s[..^1];
        }
        else if (key == Property.LineHeight) result.Unit = Unit.Em;
        else unitless = true;
        if (!Number(s, out float raw) || (unitless && raw != 0)) return false;
        if (raw < 0 && key is not (>= Property.MarginTop and <= Property.MarginLeft or Property.Left or Property.Top)) return false;
        result.Number = result.Unit == Unit.Fraction ? raw / 100 : raw * scale;
        return true;
    }

    private static bool Weight(ReadOnlySpan<char> s, out float bold)
    {
        bold = 0;
        if (s is "normal" or "lighter") return true;
        if (s is "bold" or "bolder") { bold = 1; return true; }
        if (!Number(s, out float weight) || weight is < 1 or > 1000) return false;
        bold = weight >= 600 ? 1 : 0;
        return true;
    }

    private static bool Font(ReadOnlySpan<char> s, out Declaration size, out Declaration height, out Declaration weight)
    {
        size = weight = default;
        height = new() { Unit = Unit.Initial };
        while (!s.IsEmpty)
        {
            int end = s.IndexOfAny(" \t\n\r\f/");
            if (end < 0) return false;
            var token = s[..end];
            s = s[end..].TrimStart();
            if (token is "italic" or "normal" or "oblique") continue;
            if (Weight(token, out float bold)) { weight.Number = bold; continue; }
            if (!Length(token, Property.FontSize, out size)) return false;
            if (Take(ref s, '/'))
            {
                s = s.TrimStart();
                end = s.IndexOfAny(Whitespace);
                if (end < 0 || !Length(s[..end], Property.LineHeight, out height)) return false;
                s = s[end..].TrimStart();
            }
            return !s.IsEmpty;
        }
        return false;
    }

    private static bool Translate(ReadOnlySpan<char> s, out float x, out float y)
    {
        x = y = 0;
        if (s is "none") return true;
        while (!s.IsEmpty)
        {
            int open = s.IndexOf('('), close = s.IndexOf(')');
            if (open <= 0 || close <= open) return false;
            var function = s[..open];
            var args = s[(open + 1)..close].Trim();
            s = s[(close + 1)..].TrimStart();
            int comma = args.IndexOf(',');
            var first = comma < 0 ? args : args[..comma].TrimEnd();
            if (!Pixels(first, out float a)) return false;
            if (comma >= 0)
            {
                if (function is not "translate" || !Pixels(args[(comma + 1)..].TrimStart(), out float b)) return false;
                y += b;
            }
            if (function is "translatey") y += a;
            else if (function is "translatex" or "translate") x += a;
            else return false;
        }
        return true;

        static bool Pixels(ReadOnlySpan<char> s, out float n) => s.EndsWith("px")
            ? Number(s[..^2], out n) : Number(s, out n) && n == 0;
    }

    private static bool Channel(ReadOnlySpan<char> s, float max, out float n)
    {
        if (s.EndsWith("%")) { s = s[..^1]; max = 100; }
        if (!Number(s, out n)) return false;
        n = Math.Clamp(n / max, 0, 1);
        return true;
    }

    private static bool TryColor(ReadOnlySpan<char> s, out Color color)
    {
        color = default;
        if (s is "transparent") return true;
        if (s.StartsWith("#")) return Color.TryParse(s, out color);
        if ((s.StartsWith("rgb(") || s.StartsWith("rgba(")) && s.EndsWith(")"))
        {
            var args = s[(s.IndexOf('(') + 1)..^1];
            Span<float> rgba = stackalloc float[4];
            rgba[3] = 1;
            int count = 0;
            foreach (var range in args.SplitAny(",/ \n\t\r\f"))
            {
                var token = args[range];
                if (token.IsEmpty) continue;
                if (count == 4 || !Channel(token, count == 3 ? 1 : 255, out rgba[count])) return false;
                count++;
            }
            if (count < 3) return false;
            color = new(rgba[0], rgba[1], rgba[2], rgba[3]);
            return true;
        }
        int rgb = s switch
        {
            "black" => 0, "white" => 0xffffff, "red" => 0xff0000, "green" => 0x008000, "blue" => 0x0000ff,
            "yellow" => 0xffff00, "aqua" or "cyan" => 0x00ffff, "fuchsia" or "magenta" => 0xff00ff,
            "silver" => 0xc0c0c0, "gray" or "grey" => 0x808080, "lime" => 0x00ff00, "olive" => 0x808000,
            "purple" => 0x800080, "teal" => 0x008080, "maroon" => 0x800000, "navy" => 0x000080,
            "orange" => 0xffa500, "pink" => 0xffc0cb, "gold" => 0xffd700, "rebeccapurple" => 0x663399,
            "lightgray" or "lightgrey" => 0xd3d3d3, "darkgray" or "darkgrey" => 0xa9a9a9,
            _ => -1
        };
        if (rgb < 0) return false;
        color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        return true;
    }
}
