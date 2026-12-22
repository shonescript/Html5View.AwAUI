using AwAUI;

namespace Shone.Html5;

internal sealed partial class CssCascade
{
    private static BoxStyle Resolve(string tag, bool hidden, BoxStyle parent, ReadOnlySpan<Declaration> values)
    {
        bool special = tag is "head" or "style" or "script" or "title" or "meta" or "link" or "base" or "template" or "noscript";
        BoxDisplay display = tag switch
        {
            "html" or "body" or "div" or "section" or "article" or "aside" or "header" or "footer" or "nav" or "main" or
            "p" or "ul" or "ol" or "li" or "dl" or "dt" or "dd" or "blockquote" or "pre" or "form" or "hr" or "address" or
            "figure" or "figcaption" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" => BoxDisplay.Block,
            "canvas" or "img" or "input" or "button" => BoxDisplay.InlineBlock,
            _ => BoxDisplay.Inline
        };
        if (hidden) display = BoxDisplay.None;
        display = (BoxDisplay)Scalar(values, Property.Display, (int)display, (int)parent.Display, (int)BoxDisplay.Inline);
        float margin = tag == "body" ? 8 : 0;
        float font = Scalar(values, Property.FontSize, parent.FontSize, parent.FontSize, 16, parent.FontSize);
        float line = Scalar(values, Property.LineHeight, font == parent.FontSize ? parent.LineHeight : font * 1.25f,
            parent.LineHeight, font * 1.25f, font);
        bool bold = Flag(values, Property.Bold, parent.Bold, parent.Bold || tag is "strong" or "b" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6");
        var fg = values[(int)Property.Foreground];
        Color foreground = fg.Rank == 0 || fg.Unit is Unit.CurrentColor or Unit.Inherit ? parent.Foreground :
            fg.Unit == Unit.Initial ? Color.Black : fg.Color;
        var bg = values[(int)Property.Background];
        Color background = bg.Unit switch
        {
            Unit.CurrentColor => foreground,
            Unit.Inherit => parent.Background,
            _ => bg.Color
        };
        var (width, widthFraction) = Size(values[(int)Property.Width], font, parent.Width, parent.WidthFraction);
        var (height, heightFraction) = Size(values[(int)Property.Height], font, parent.Height, parent.HeightFraction);
        var transform = values[(int)Property.Transform];
        return new()
        {
            Display = special ? BoxDisplay.None : display,
            Width = width, WidthFraction = widthFraction, Height = height, HeightFraction = heightFraction,
            MarginTop = Scalar(values, Property.MarginTop, margin, parent.MarginTop, em: font),
            MarginRight = Scalar(values, Property.MarginRight, margin, parent.MarginRight, em: font),
            MarginBottom = Scalar(values, Property.MarginBottom, margin, parent.MarginBottom, em: font),
            MarginLeft = Scalar(values, Property.MarginLeft, margin, parent.MarginLeft, em: font),
            PaddingTop = Scalar(values, Property.PaddingTop, 0, parent.PaddingTop, em: font),
            PaddingRight = Scalar(values, Property.PaddingRight, 0, parent.PaddingRight, em: font),
            PaddingBottom = Scalar(values, Property.PaddingBottom, 0, parent.PaddingBottom, em: font),
            PaddingLeft = Scalar(values, Property.PaddingLeft, 0, parent.PaddingLeft, em: font),
            FontSize = font, LineHeight = line, Bold = bold, Foreground = foreground, Background = background,
            Opacity = Scalar(values, Property.Opacity, 1, parent.Opacity, 1),
            TranslateX = transform.Unit == Unit.Inherit ? parent.TranslateX : transform.Number,
            TranslateY = transform.Unit == Unit.Inherit ? parent.TranslateY : transform.Y,
            Clip = Flag(values, Property.Clip, parent.Clip), Fixed = Flag(values, Property.Fixed, parent.Fixed),
            Left = Scalar(values, Property.Left, 0, parent.Left, em: font),
            Top = Scalar(values, Property.Top, 0, parent.Top, em: font),
            BorderBox = Flag(values, Property.BorderBox, parent.BorderBox)
        };
    }

    private static bool Flag(ReadOnlySpan<Declaration> values, Property key, bool parent, bool fallback = false) =>
        Scalar(values, key, fallback ? 1 : 0, parent ? 1 : 0) != 0;

    private static float Scalar(ReadOnlySpan<Declaration> values, Property key, float fallback, float parent, float initial = 0, float em = 1)
    {
        ref readonly var value = ref values[(int)key];
        if (value.Rank == 0) return fallback;
        return value.Unit switch
        {
            Unit.Inherit => parent,
            Unit.Initial => initial,
            Unit.Em or Unit.Fraction => Math.Min(16_777_216, value.Number * em),
            _ => value.Number
        };
    }

    private static (float? Pixels, float? Fraction) Size(Declaration value, float font, float? parentPixels, float? parentFraction) =>
        value.Unit switch
        {
            Unit.Inherit => (parentPixels, parentFraction),
            Unit.Fraction => (null, value.Number),
            Unit.Em => (value.Number * font, null),
            Unit.Px when value.Rank != 0 => (value.Number, null),
            _ => (null, null)
        };
}
