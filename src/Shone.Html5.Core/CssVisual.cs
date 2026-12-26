using AwAUI;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Text;

namespace Shone.Html5;

internal sealed partial class CssCascade
{
    // Keep infrequently used properties out of each box's hot layout fields.
    // Individual declarations still participate in the ordinary cascade.
    private readonly Dictionary<string, int> _visualIds = new(StringComparer.Ordinal);
    private readonly List<string> _visualTokens = [];

    private static Property VisualProperty(ReadOnlySpan<char> name) => name switch
    {
        "mix-blend-mode" => Property.Blend,
        "background-blend-mode" => Property.BackBlend,
        "isolation" => Property.Isolation,
        "mask-composite" => Property.MaskComposite,
        "background-clip" or "-webkit-background-clip" => Property.ClipText,
        "shape-outside" => Property.ShapeOutside,
        "line-clamp" or "-webkit-line-clamp" => Property.ClampLines,
        "text-overflow" => Property.TextOverflow,
        "text-transform" => Property.TextTransform,
        "initial-letter" => Property.InitialLetter,
        "text-decoration-thickness" => Property.Thickness,
        "text-wrap" or "text-wrap-style" => Property.WrapStyle,
        "hyphens" => Property.Hyphens,
        "text-underline-offset" => Property.UnderlineOffset,
        "text-decoration-skip-ink" => Property.SkipInk,
        "text-emphasis" or "text-emphasis-style" => Property.Emphasis,
        "text-indent" => Property.IndentFlags,
        "-webkit-text-stroke" => Property.TextStroke,
        "font-variation-settings" => Property.FontVariation,
        "font-optical-sizing" => Property.FontOptical,
        "font-variant-numeric" => Property.FontNumeric,
        "font-feature-settings" => Property.FontFeatures,
        "font-synthesis" => Property.FontSynthesis,
        "font-size-adjust" => Property.FontAdjust,
        "font-palette" => Property.FontPalette,
        "tab-size" => Property.Tabs,
        "image-rendering" => Property.ImageRendering,
        "paint-order" => Property.PaintOrder,
        "color-interpolation-filters" => Property.FilterSpace,
        "writing-mode" => Property.WritingMode,
        "text-orientation" => Property.TextOrientation,
        "text-box-trim" => Property.TextBoxTrim,
        _ => Property.Count
    };

    private static BlendMode Blend(ReadOnlySpan<char> text) => text switch
    {
        "normal" => BlendMode.SrcOver,
        "multiply" => BlendMode.Multiply,
        "screen" => BlendMode.Screen,
        "overlay" => BlendMode.Overlay,
        "darken" => BlendMode.Darken,
        "lighten" => BlendMode.Lighten,
        "color-dodge" => BlendMode.ColorDodge,
        "color-burn" => BlendMode.ColorBurn,
        "hard-light" => BlendMode.HardLight,
        "soft-light" => BlendMode.SoftLight,
        "difference" => BlendMode.Difference,
        "exclusion" => BlendMode.Exclusion,
        "hue" => BlendMode.Hue,
        "saturation" => BlendMode.Saturation,
        "color" => BlendMode.Color,
        "luminosity" => BlendMode.Luminosity,
        "plus-lighter" => BlendMode.Plus,
        _ => (BlendMode)255
    };

    private static string? NumericTag(ReadOnlySpan<char> text) => text switch
    {
        "lining-nums" => "lnum", "oldstyle-nums" => "onum",
        "proportional-nums" => "pnum", "tabular-nums" => "tnum",
        "diagonal-fractions" => "frac", "stacked-fractions" => "afrc",
        "ordinal" => "ordn", "slashed-zero" => "zero", _ => null
    };

    private static bool OpenTypeSettings(ReadOnlySpan<char> text, bool axes,
        List<VariationSetting>? variations = null, List<FontFeature>? features = null)
    {
        int count = 0;
        while (true)
        {
            int comma = FindTopLevel(text, ",");
            var item = text[..comma].Trim();
            if (++count > 32 || item.Length < 6 || item[0] is not ('"' or '\'') || item[5] != item[0]) return false;
            uint tag = 0;
            foreach (char c in item[1..5])
            {
                if (c is < ' ' or > '~' || c == item[0]) return false;
                tag = (tag << 8) | c;
            }
            var value = item[6..].Trim();
            if (axes)
            {
                if (!Number(value, out float axis)) return false;
                variations?.Add(new(tag, axis));
            }
            else
            {
                int feature = 1;
                if (value is "off") feature = 0;
                else if (value is not ("" or "on") && (!Integer(value, out feature) || feature < 0)) return false;
                features?.Add(new(tag, (uint)feature));
            }
            if (comma == text.Length) return true;
            text = text[(comma + 1)..];
        }
    }

    private static bool TextLength(ReadOnlySpan<char> text, float em, out float result)
    {
        result = 0;
        if (!Length(text, Property.TextIndent, out var length)) return false;
        // Token-backed paint options are also parsed before a font face and
        // line box exist. Keep their nominal metrics in this fallback path.
        result = length.Number * (length.Unit switch
        {
            Unit.Px => 1,
            Unit.Em or Unit.Fraction => em,
            Unit.Lh => em * 1.25f,
            Unit.Rlh => 20,
            Unit.Cap => em * .7f,
            _ => float.NaN
        });
        return float.IsFinite(result);
    }

    private static bool Stroke(ReadOnlySpan<char> text, float font, out float width, out Color? ink)
    {
        width = 0;
        ink = null;
        int split = FindTopLevel(text, Whitespace);
        if (!TextLength(text[..split], font, out width) || width < 0) return false;
        var rest = text[split..].Trim();
        if (rest is "" or "currentcolor") return true;
        if (!TryColor(rest, out var color)) return false;
        ink = color;
        return true;
    }

    private static bool ParseVisualDeclaration(ReadOnlySpan<char> name, ReadOnlySpan<char> text,
        ulong rank, Span<Declaration> block, CssCascade? owner)
    {
        var key = VisualProperty(name);
        if (key == Property.Count) return false;
        if (text.Length is 0 or > 512) return true;
        if (text is "inherit" or "initial" or "unset")
        {
            var unit = text is "inherit" || text is "unset" && key >= Property.WrapStyle ? Unit.Inherit : Unit.Initial;
            Put(block, key, rank, new() { Unit = unit });
            return key != Property.IndentFlags;
        }
        if (key == Property.IndentFlags)
        {
            int end = FindTopLevel(text, Whitespace);
            if (!Length(text[..end], Property.TextIndent, out var length, owner)) return true;
            text = text[end..].Trim();
            if (text is not ("" or "hanging" or "each-line" or "hanging each-line" or "each-line hanging")) return true;
            Put(block, Property.TextIndent, rank, length);
            if (text.IsEmpty) { Put(block, key, rank, new() { Unit = Unit.Initial }); return true; }
        }
        bool valid = key switch
        {
            Property.Blend or Property.BackBlend => Blend(text) != (BlendMode)255,
            Property.Isolation => text is "auto" or "isolate",
            Property.MaskComposite => text is "add" or "subtract" or "intersect" or "exclude",
            Property.ClipText => text is "text" or "border-box" or "content-box" or "padding-box",
            Property.ShapeOutside => text is "none" || ClipShape(text, out _),
            Property.ClampLines => text is "none" || Integer(text, out int n) && n > 0,
            Property.TextOverflow => text is "clip" or "ellipsis",
            Property.TextTransform => text is "none" or "uppercase" or "lowercase" or "capitalize",
            Property.InitialLetter => text is "normal" || Number(text, out float scale) && scale >= 1,
            Property.Thickness => text is "auto" or "from-font" || TextLength(text, 1, out float t) && t >= 0,
            Property.WrapStyle => text is "auto" or "balance" or "pretty" or "stable" or "wrap" or "nowrap",
            Property.Hyphens => text is "none" or "auto" or "manual",
            Property.UnderlineOffset => text is "auto" || TextLength(text, 1, out _),
            Property.SkipInk => text is "auto" or "none" or "all",
            Property.Emphasis => text is "none" or "filled" or "open" or "dot" or "circle" or "filled dot" or "open circle",
            Property.IndentFlags => true,
            Property.TextStroke => Stroke(text, 1, out _, out _),
            Property.FontVariation or Property.FontFeatures => text is "normal" || OpenTypeSettings(text, key == Property.FontVariation),
            Property.FontOptical => text is "auto" or "none",
            Property.FontNumeric => text is "normal" || NumericTag(text) != null,
            Property.FontSynthesis => text is "none" or "weight" or "style" or "weight style" or "small-caps",
            Property.FontAdjust => text is "none" || Number(text, out float ratio) && ratio >= 0,
            Property.FontPalette => text is "normal" or "light" or "dark",
            Property.Tabs => (Number(text, out float tabs) || TextLength(text, 1, out tabs)) && tabs >= 0,
            Property.ImageRendering => text is "auto" or "pixelated" or "crisp-edges" or "smooth",
            Property.PaintOrder => text is "normal" or "fill" or "stroke" or "stroke fill" or "fill stroke",
            Property.FilterSpace => text is "srgb" or "linearrgb" or "auto",
            Property.WritingMode => text is "horizontal-tb" or "vertical-rl" or "vertical-lr",
            Property.TextOrientation => text is "mixed" or "upright" or "sideways",
            Property.TextBoxTrim => text is "none" or "trim-start" or "trim-end" or "trim-both",
            _ => false
        };
        if (!valid) return true;
        int id = 0;
        if (owner != null)
        {
            string token = text.ToString();
            if (!owner._visualIds.TryGetValue(token, out id))
            {
                if (owner._visualTokens.Count >= 4096) return true;
                owner._visualTokens.Add(token);
                owner._visualIds[token] = id = owner._visualTokens.Count;
            }
        }
        Put(block, key, rank, new() { Number = id });
        return true;
    }

    private const int VisualStart = (int)Property.Blend;
    private const int VisualCount = (int)Property.FilterSpace - VisualStart + 1;
    private const int VisualInherited = (int)Property.WrapStyle - VisualStart;

    internal sealed class VisualStyle : IEquatable<VisualStyle>
    {
        internal readonly string?[] Tokens;
        private readonly float _font;
        internal readonly BlendMode Mix, Background, Mask;
        internal readonly bool Isolated, ClipText, Pixelated, Hanging, EachLine, LengthTabs;
        internal readonly bool Vertical, RightToLeft, TrimTop, TrimBottom;
        internal readonly CssClip? ShapeOutside;
        internal readonly TextWrapStyle Wrap;
        internal readonly TextTransform Casing;
        internal readonly bool Ellipsis;
        internal readonly int MaxLines;
        internal readonly float StrokeWidth, TabSize, FontAdjust, InitialLetter;
        internal readonly Color? StrokeColor;
        internal readonly float? Underline, Thickness;
        internal readonly FontVariation Axes;
        internal readonly FontFeature[]? Features;
        internal readonly string? Emphasis;
        internal readonly bool OnlyInherited, HasInherited;
        internal string? Get(string name)
        {
            Property key = VisualProperty(name);
            return key == Property.Count ? null : Tokens[(int)key - VisualStart];
        }

        public bool Equals(VisualStyle? other) => ReferenceEquals(this, other) ||
            other != null && _font == other._font && Tokens.AsSpan().SequenceEqual(other.Tokens);
        public override bool Equals(object? obj) => obj is VisualStyle other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(_font, Mix, MaxLines, Wrap, ClipText);

        internal VisualStyle(string?[] tokens, float font)
        {
            Tokens = tokens;
            _font = font;
            OnlyInherited = !tokens.AsSpan(0, VisualInherited).ContainsAnyExcept((string?)null);
            HasInherited = tokens.AsSpan(VisualInherited).ContainsAnyExcept((string?)null);
            Mix = Blend(Token(Property.Blend) ?? "normal");
            Vertical = Token(Property.WritingMode) is "vertical-rl" or "vertical-lr";
            RightToLeft = Token(Property.WritingMode) is "vertical-rl";
            TrimTop = Token(Property.TextBoxTrim) is "trim-start" or "trim-both";
            TrimBottom = Token(Property.TextBoxTrim) is "trim-end" or "trim-both";
            Background = Blend(Token(Property.BackBlend) ?? "normal");
            Isolated = Token(Property.Isolation) is "isolate";
            ClipText = Token(Property.ClipText) is "text";
            Pixelated = Token(Property.ImageRendering) is "pixelated" or "crisp-edges";
            Mask = Token(Property.MaskComposite) switch
            {
                "subtract" => BlendMode.SrcOut, "intersect" => BlendMode.SrcIn,
                "exclude" => BlendMode.Xor, _ => BlendMode.SrcOver
            };
            if (Token(Property.ShapeOutside) is { } shape && ClipShape(shape, out var clip)) ShapeOutside = clip;
            Wrap = Token(Property.WrapStyle) switch
            {
                "balance" => TextWrapStyle.Balance, "stable" or "pretty" => TextWrapStyle.Stable,
                _ => TextWrapStyle.Auto
            };
            Integer(Token(Property.ClampLines), out MaxLines);
            Ellipsis = Token(Property.TextOverflow) == "ellipsis";
            Casing = Token(Property.TextTransform) switch
            {
                "uppercase" => TextTransform.Uppercase,
                "lowercase" => TextTransform.Lowercase,
                "capitalize" => TextTransform.Capitalize,
                _ => TextTransform.None
            };
            if (Token(Property.TextStroke) is { } stroke) Stroke(stroke, font, out StrokeWidth, out StrokeColor);
            if (Token(Property.IndentFlags) is { } indent)
            {
                Hanging = indent.Contains("hanging", StringComparison.Ordinal);
                EachLine = indent.Contains("each-line", StringComparison.Ordinal);
            }
            if (Token(Property.Thickness) is { } thickness && TextLength(thickness, font, out float t)) Thickness = t;
            if (Token(Property.UnderlineOffset) is { } offset && TextLength(offset, font, out float u)) Underline = u;
            if (Token(Property.Emphasis) is { } emphasis && emphasis != "none") Emphasis = emphasis is "open" or "circle" or "open circle" ? "○" : "•";
            if (Token(Property.Tabs) is not { } tabs) TabSize = 8;
            else if (!Number(tabs, out TabSize)) LengthTabs = TextLength(tabs, font, out TabSize);
            if (Token(Property.InitialLetter) is { } initial) Number(initial, out InitialLetter);
            if (Token(Property.FontAdjust) is not { } adjust || !Number(adjust, out FontAdjust)) FontAdjust = -1;

            if (Token(Property.FontVariation) != null || Token(Property.FontOptical) is "auto")
            {
                List<VariationSetting> list = [];
                if (Token(Property.FontVariation) is { } settings) OpenTypeSettings(settings, true, list);
                if (Token(Property.FontOptical) is "auto" && !list.Exists(static x => x.Tag == 0x6f70737a))
                    list.Add(new(0x6f70737a, font * .75f));
                if (list.Count != 0) Axes = new FontVariation(list.ToArray());
            }
            if (Token(Property.FontNumeric) != null || Token(Property.FontFeatures) != null)
            {
                List<FontFeature> list = [];
                if (NumericTag(Token(Property.FontNumeric)) is { } tag) list.Add(new(tag));
                if (Token(Property.FontFeatures) is { } features) OpenTypeSettings(features, false, features:list);
                if (list.Count != 0) Features = list.ToArray();
            }

            string? Token(Property key) => tokens[(int)key - VisualStart];
        }

        internal bool CanInherit(float font) => OnlyInherited && _font == font;
    }

    private VisualStyle? ComputeVisual(ReadOnlySpan<Declaration> values, VisualStyle? parent, float font)
    {
        if (_visualTokens.Count == 0 && parent == null) return null;
        string?[]? tokens = null;
        var declarations = values.Slice(VisualStart, VisualCount);
        bool hasValues = false;
        foreach (ref readonly var slot in declarations)
            if (slot.Rank != 0) { hasValues = true; break; }
        if (!hasValues)
        {
            if (parent == null || !parent.HasInherited) return null;
            if (parent.CanInherit(font)) return parent;
        }
        for (int i = 0; i < declarations.Length; i++)
        {
            ref readonly var slot = ref declarations[i];
            string? token = slot.Rank == 0 ? (i >= VisualInherited ? parent?.Tokens[i] : null) :
                slot.Unit == Unit.Inherit ? parent?.Tokens[i] :
                slot.Unit == Unit.Initial || slot.Number == 0 ? null : _visualTokens[(int)slot.Number - 1];
            if (token != null) (tokens ??= new string?[VisualCount])[i] = token;
        }
        return tokens == null ? null : new VisualStyle(tokens, font);
    }
}
