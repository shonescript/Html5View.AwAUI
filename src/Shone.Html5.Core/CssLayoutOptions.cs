using AwAUI;

namespace Shone.Html5;

internal sealed partial class CssCascade
{
    private static Property LayoutKey(ReadOnlySpan<char> name) => name switch
    {
        "scrollbar-gutter" => Property.ScrollbarGutter, "scrollbar-width" => Property.ScrollbarWidth,
        "scrollbar-color" => Property.ScrollbarColor, "scroll-snap-type" => Property.SnapType,
        "scroll-snap-align" => Property.SnapAlign, "scroll-behavior" => Property.ScrollBehavior,
        "scroll-margin" => Property.ScrollMargin, "scroll-padding" => Property.ScrollPadding,
        "scroll-margin-top" => Property.ScrollMarginTop, "scroll-margin-right" => Property.ScrollMarginRight,
        "scroll-margin-bottom" => Property.ScrollMarginBottom, "scroll-margin-left" => Property.ScrollMarginLeft,
        "scroll-padding-top" => Property.ScrollPaddingTop, "scroll-padding-right" => Property.ScrollPaddingRight,
        "scroll-padding-bottom" => Property.ScrollPaddingBottom, "scroll-padding-left" => Property.ScrollPaddingLeft,
        "overscroll-behavior" => Property.Overscroll, "content-visibility" => Property.ContentVisibility,
        "contain" => Property.Contain, "contain-intrinsic-size" => Property.IntrinsicSize,
        "anchor-name" => Property.AnchorName, "position-anchor" => Property.PositionAnchor,
        "position-area" => Property.PositionArea, "top" => Property.AnchorTop, "right" => Property.AnchorRight,
        "bottom" => Property.AnchorBottom, "left" => Property.AnchorLeft, "direction" => Property.Direction,
        "field-sizing" => Property.FieldSizing, "interpolate-size" => Property.InterpolateSize,
        "margin-trim" => Property.MarginTrim, "zoom" => Property.Zoom,
        "appearance" or "-webkit-appearance" or "-moz-appearance" => Property.Appearance,
        "accent-color" => Property.Accent, "caret-color" => Property.Caret,
        "color-scheme" => Property.Scheme, "forced-color-adjust" => Property.ForcedAdjust,
        "will-change" => Property.WillChange, "touch-action" => Property.TouchAction,
        "user-select" or "-webkit-user-select" => Property.UserSelect, "view-transition-name" => Property.ViewName,
        "reading-flow" => Property.ReadingFlow, "perspective" => Property.Perspective,
        "transform-style" => Property.TransformStyle, "backface-visibility" => Property.Backface,
        "transition-behavior" => Property.TransitionBehavior, "animation-timeline" => Property.Timeline,
        "animation-range" => Property.TimelineRange, "animation-composition" => Property.Composition,
        _ => Property.Count
    };

    private static bool ParseLayoutDeclaration(ReadOnlySpan<char> name, ReadOnlySpan<char> text,
        ulong rank, Span<Declaration> block, CssCascade? owner)
    {
        if (name is "inset-inline" or "inset-block" or "inset-inline-start" or "inset-inline-end" or
            "inset-block-start" or "inset-block-end")
        {
            int split = FindTopLevel(text, Whitespace);
            bool shorthand = name is "inset-inline" or "inset-block";
            bool inline = name.StartsWith("inset-inline");
            if (!Inset(text[..split], owner, out var first)) return true;
            var second = first;
            if (split < text.Length && (!shorthand || !Inset(text[split..].Trim(), owner, out second))) return true;
            if (shorthand || name.EndsWith("-start"))
                Put(block, inline ? Property.InsetInlineStart : Property.InsetBlockStart, rank, first);
            if (shorthand || name.EndsWith("-end"))
                Put(block, inline ? Property.InsetInlineEnd : Property.InsetBlockEnd, rank, second);
            return true;
        }
        var key = LayoutKey(name);
        if (key == Property.Count) return false;
        if (key is >= Property.AnchorTop and <= Property.AnchorLeft)
        {
            if (!text.StartsWith("anchor(")) return false;
            if (Inset(text, owner, out var inset)) Put(block, Property.Top + (key - Property.AnchorTop), rank, inset);
            return true;
        }
        if (text.IsEmpty || text.Length > 512) return true;
        if (key is Property.ScrollMargin or Property.ScrollPadding)
        {
            if (text is not ("inherit" or "initial" or "unset") && !BoxLengths(text, key, 16, out _)) return true;
            var parts = text.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length is 0 or > 4) return true;
            var sides = key == Property.ScrollMargin ? MarginSides : PaddingSides;
            for (int i = 0; i < 4; ++i)
                ParseLayoutDeclaration(sides[i], parts[i < parts.Length ? i : i == 3 && parts.Length > 1 ? 1 : 0],
                    rank, block, owner);
        }
        if (text is "inherit" or "initial" or "unset")
        {
            Put(block, key, rank, new() { Unit = text is "inherit" || text is "unset" && key >= Property.ScrollbarColor
                ? Unit.Inherit : Unit.Initial });
            return true;
        }
        int end = FindTopLevel(text, Whitespace);
        var a = text[..end];
        var b = text[end..].Trim();
        bool valid = key switch
        {
            Property.ScrollbarWidth => text is "thin" or "auto" or "none",
            Property.ScrollbarGutter => text is "auto" or "stable" or "stable both-edges" or "both-edges stable",
            Property.ScrollbarColor => text is "auto" || TryColor(a, out _) && TryColor(b, out _),
            Property.SnapType => text is "none" || a is "x" or "y" or "block" or "inline" or "both" && b is "" or "mandatory" or "proximity",
            Property.SnapAlign => a is "none" or "start" or "center" or "end" && b is "" or "none" or "start" or "center" or "end",
            Property.ScrollBehavior => text is "auto" or "smooth",
            >= Property.ScrollMarginTop and <= Property.ScrollMarginLeft => !text.EndsWith("%") && TextLength(text, 16, out _),
            >= Property.ScrollPaddingTop and <= Property.ScrollPaddingLeft =>
                text is "auto" || TextLength(text, 16, out float insetSize) && insetSize >= 0,
            Property.ScrollMargin or Property.ScrollPadding or Property.IntrinsicSize =>
                BoxLengths(text, key, 16, out _),
            Property.Overscroll => a is "auto" or "contain" or "none" && b is "" or "auto" or "contain" or "none",
            Property.ContentVisibility => text is "visible" or "hidden" or "auto",
            Property.Contain => text is "none" or "strict" or "content" || Containment(text),
            Property.Direction => text is "ltr" or "rtl",
            Property.AnchorName => text is "none" || text.ToString().Split(',', StringSplitOptions.TrimEntries)
                .All(name => VariableName(name)),
            Property.PositionAnchor => text is "auto" || VariableName(text),
            Property.PositionArea => text is "none" or "center" || a is "top" or "bottom" && b is "" or "left" or "right" or "center"
                || a is "left" or "right" && b is "" or "top" or "bottom" or "center",
            Property.FieldSizing => text is "fixed" or "content",
            Property.InterpolateSize => text is "numeric-only" or "allow-keywords",
            Property.MarginTrim => text is "none" or "block" or "inline" or "block-start" or "block-end" or "inline-start" or "inline-end",
            Property.Zoom => text is "normal" || ScaleNumber(text, out float scale) && scale >= 0,
            Property.Appearance => text is "none" or "auto" or "textfield" or "menulist-button",
            Property.Accent or Property.Caret => text is "auto" || TryColor(text, out _),
            Property.Scheme => text is "normal" or "light" or "dark" or "light dark" or "dark light" or "only light" or "only dark",
            Property.ForcedAdjust => text is "auto" or "none" or "preserve-parent-color",
            Property.WillChange => text is "auto" || text.ToString().Split(',').All(part => Identifier(part.Trim())),
            Property.TouchAction => text is "none" or "auto" or "manipulation" or "pan-x" or "pan-y" or "pan-x pan-y" or "pinch-zoom",
            Property.UserSelect => text is "auto" or "text" or "all" or "none",
            Property.ViewName => Identifier(text),
            Property.ReadingFlow => text is "normal" or "flex-visual" or "flex-flow" or "grid-rows" or "grid-columns" or "grid-order" or "source-order",
            Property.Perspective => text is "none" || TextLength(text, 16, out var length) && length >= 0,
            Property.TransformStyle => text is "flat" or "preserve-3d",
            Property.Backface => text is "visible" or "hidden",
            Property.TransitionBehavior => text.ToString().Split(',', StringSplitOptions.TrimEntries) is { Length: <= 32 } list &&
                list.All(token => token is "normal" or "allow-discrete"),
            Property.Timeline => text is "auto" or "none" || Timeline(text) || VariableName(text),
            Property.TimelineRange => AnimationRange(text, out _, out _),
            Property.Composition => text is "replace" or "add" or "accumulate",
            _ => false
        };
        if (!valid) return true;
        int index = 0;
        if (owner != null)
        {
            string token = text.ToString();
            if (!owner._visualIds.TryGetValue(token, out index))
            {
                if (owner._visualTokens.Count >= 4096) return true;
                owner._visualTokens.Add(token);
                owner._visualIds[token] = index = owner._visualTokens.Count;
            }
        }
        Put(block, key, rank, new() { Number = index });
        return true;

        static bool Identifier(ReadOnlySpan<char> value) =>
            !value.IsEmpty && !char.IsDigit(value[0]) && value.IndexOfAnyExcept("abcdefghijklmnopqrstuvwxyz0123456789-_") < 0;
        static bool Containment(ReadOnlySpan<char> value)
        {
            var words = value.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return words.Length is > 0 and <= 4 && words.Distinct().Count() == words.Length &&
                words.All(w => w is "layout" or "size" or "inline-size" or "style" or "paint") &&
                !(words.Contains("size") && words.Contains("inline-size"));
        }
    }

    private static bool Inset(ReadOnlySpan<char> text, CssCascade? owner, out Declaration result)
    {
        if (text is "inherit" or "initial" or "unset")
        {
            result = new() { Unit = text is "inherit" ? Unit.Inherit : Unit.Initial };
            return true;
        }
        if (!text.StartsWith("anchor(")) return Length(text, Property.Left, out result, owner);
        result = default;
        if (text.Length > 512 || !AnchorParts(text, out _, out _, out _)) return false;
        int index = 0;
        if (owner != null)
        {
            var token = text.ToString();
            if (!owner._visualIds.TryGetValue(token, out index))
            {
                if (owner._visualTokens.Count >= 4096) return false;
                owner._visualTokens.Add(token);
                owner._visualIds[token] = index = owner._visualTokens.Count;
            }
        }
        result = new() { Unit = Unit.Keyword, Number = index };
        return true;
    }

    private static bool Timeline(ReadOnlySpan<char> text)
    {
        bool view = text.StartsWith("view(");
        if ((!view && !text.StartsWith("scroll(")) || !text.EndsWith(")")) return false;
        bool axis = false, source = view;
        foreach (var token in text[(view ? 5 : 7)..^1].ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!axis && token is "block" or "inline" or "x" or "y") axis = true;
            else if (!source && token is "nearest" or "self" or "root") source = true;
            else return false;
        }
        return true;
    }

    internal static bool AnimationRange(ReadOnlySpan<char> text, out float start, out float end, float edge = 0)
    {
        start = 0; end = 1;
        if (text is "normal") return true;
        if (!Read(ref text, ref start, out var first)) return false;
        if (text.IsEmpty)
        {
            end = first;
            return true;
        }
        return Read(ref text, ref end, out _) && text.IsEmpty;
        bool Read(ref ReadOnlySpan<char> input, ref float number, out float high)
        {
            float low = 0;
            high = 1;
            var token = input[..FindTopLevel(input, Whitespace)];
            bool named = token is "entry" or "exit" or "cover" or "contain";
            if (named)
            {
                if (token is "entry") high = edge;
                if (token is "exit") low = 1 - edge;
                if (token is "contain") { low = edge; high = 1 - edge; }
                input = input[token.Length..].TrimStart();
                token = input[..FindTopLevel(input, Whitespace)];
            }
            if (token.EndsWith("%") && Number(token[..^1], out var percent))
            {
                number = percent / 100;
                input = input[token.Length..].TrimStart();
            }
            else if (!named) return false;
            number = low + number * (high - low);
            return true;
        }
    }

    internal static bool AnchorParts(ReadOnlySpan<char> text, out string? name, out string side, out BoxSize fallback, float em = 16)
    {
        name = null; side = ""; fallback = default;
        if (!text.StartsWith("anchor(") || !text.EndsWith(")")) return false;
        var parts = text[7..^1].Trim();
        int comma = FindTopLevel(parts, ",");
        if (comma < parts.Length)
        {
            var value = parts[(comma + 1)..].Trim();
            if (value.EndsWith("%") && Number(value[..^1], out var percent)) fallback = new(percent / 100, SizeUnit.Fraction);
            else if (TextLength(value, em, out float px)) fallback = new(px, SizeUnit.Pixels);
            else return false;
            parts = parts[..comma].Trim();
        }
        int split = parts.IndexOfAny(Whitespace);
        if (split >= 0)
        {
            if (!VariableName(parts[..split])) return false;
            name = parts[..split].ToString();
            parts = parts[split..].Trim();
        }
        side = parts.ToString();
        return parts is "top" or "bottom" or "left" or "right" or "center" or "start" or "end" or "inside" or "outside";
    }

    private static readonly string[] MarginSides = ["scroll-margin-top", "scroll-margin-right", "scroll-margin-bottom", "scroll-margin-left"];
    private static readonly string[] PaddingSides = ["scroll-padding-top", "scroll-padding-right", "scroll-padding-bottom", "scroll-padding-left"];

    private static bool BoxLengths(ReadOnlySpan<char> text, Property key, float em, out (float Top,float Right,float Bottom,float Left) result)
    {
        result = default;
        Span<float> pixels = stackalloc float[4];
        int n = 0;
        foreach (var range in text.SplitAny(Whitespace))
        {
            var token = text[range];
            if (token.IsEmpty) continue;
            if (key != Property.ScrollPadding && token.EndsWith("%")) return false;
            if (n >= (key == Property.IntrinsicSize ? 2 : 4)) return false;
            if (token is "auto" && key == Property.ScrollPadding || token is "none" && key == Property.IntrinsicSize)
                pixels[n++] = 0;
            else if (!TextLength(token, em, out float x) || x < 0 && key != Property.ScrollMargin) return false;
            else pixels[n++] = x;
        }
        if (n == 0) return false;
        result = (pixels[0], n > 1 ? pixels[1] : pixels[0], n > 2 ? pixels[2] : pixels[0],
            n == 4 ? pixels[3] : n > 1 ? pixels[1] : pixels[0]);
        return true;
    }

    private const int LayoutStart = (int)Property.ScrollbarGutter;
    internal sealed class LayoutOptions(string?[] tokens, float em) : IEquatable<LayoutOptions>
    {
        internal readonly string?[] _tokens = tokens;
        private readonly float _em = em;
        internal readonly bool ContainsLayout = tokens[(int)Property.Contain - LayoutStart] is { } contain &&
            (contain is "strict" or "content" || contain.Contains("layout", StringComparison.Ordinal) ||
                contain.Contains("paint", StringComparison.Ordinal)) ||
            tokens[(int)Property.ContentVisibility - LayoutStart] is "auto" or "hidden";
        internal readonly bool PreparesTransform = tokens[(int)Property.WillChange - LayoutStart] is { } change &&
            change.Split(',', StringSplitOptions.TrimEntries).Any(token =>
                token is "transform" or "translate" or "scale" or "rotate" or "filter" or "backdrop-filter" or
                    "perspective" or "transform-style" or "contain");
        internal readonly bool AnchorDependent = tokens[(int)Property.PositionArea - LayoutStart] is not (null or "none") ||
            tokens[(int)Property.AnchorTop - LayoutStart] != null || tokens[(int)Property.AnchorRight - LayoutStart] != null ||
            tokens[(int)Property.AnchorBottom - LayoutStart] != null || tokens[(int)Property.AnchorLeft - LayoutStart] != null;
        internal float? Perspective => Get("perspective") is { } raw && TextLength(raw, _em, out float value)
            ? Math.Max(1, value) : null;
        internal string? Get(string name)
        {
            var key = LayoutKey(name);
            return key == Property.Count ? null : _tokens[(int)key - LayoutStart];
        }
        internal Color? Ink(string name, int part = 0)
        {
            if (Get(name) is not { } raw) return null;
            var text = raw.AsSpan();
            int split = FindTopLevel(text, Whitespace);
            var token = part == 0 ? text[..split] : text[split..].Trim();
            return TryColor(token, out var ink) ? ink : null;
        }
        internal (float Top,float Right,float Bottom,float Left) Sides(string name, float width = 0, float height = 0)
        {
            if (name is not ("scroll-margin" or "scroll-padding"))
                return Get(name) is { } raw && BoxLengths(raw, LayoutKey(name), _em, out var values) ? values : default;
            var sides = name == "scroll-margin" ? MarginSides : PaddingSides;
            return (Side(0, height), Side(1, width), Side(2, height), Side(3, width));

            float Side(int index, float basis)
            {
                if (Get(sides[index]) is not { } text || text == "auto") return 0;
                if (text.EndsWith('%') && Number(text.AsSpan()[..^1], out float percent)) return basis * percent / 100;
                return TextLength(text, _em, out float length) ? length : 0;
            }
        }

        public bool Equals(LayoutOptions? other) => other != null && _em == other._em && _tokens.AsSpan().SequenceEqual(other._tokens);
        public override bool Equals(object? obj) => obj is LayoutOptions other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(_em, _tokens.Length);
    }

    private LayoutOptions? ComputeOptions(Span<Declaration> values, LayoutOptions? parent, float em, VisualStyle? visual)
    {
        string?[]? tokens = null;
        for (var key = Property.ScrollbarGutter; key < Property.Count; key++)
        {
            ref readonly var d = ref values[(int)key];
            string? token = d.Unit == Unit.Inherit || d.Rank == 0 && key >= Property.ScrollbarColor
                ? parent?._tokens[(int)key - LayoutStart] : d.Number > 0 ? _visualTokens[(int)d.Number - 1] : null;
            if (key == Property.Direction && d.Rank == 0 && _element > 0 && _dom.Attribute(_element, "dir") is { } dir)
                token = dir.Trim().ToLowerInvariant() switch { "rtl" => "rtl", "ltr" => "ltr", _ => token };
            if (token == null) continue;
            (tokens ??= new string?[(int)Property.Count - LayoutStart])[(int)key - LayoutStart] = token;
        }
        bool rtl = tokens?[(int)Property.Direction - LayoutStart] == "rtl";
        for (var logical = Property.InsetInlineStart; logical <= Property.InsetBlockEnd; logical++)
        {
            ref readonly var d = ref values[(int)logical];
            if (d.Rank == 0) continue;
            var key = PhysicalInset(logical, visual, rtl);
            ref var physical = ref values[(int)key];
            if (physical.Rank > d.Rank || physical.Rank == d.Rank && (d.LaterInsets & (1 << (key - Property.Top))) != 0) continue;
            physical = d;
            physical.Key = key;
        }
        for (var key = Property.Top; key <= Property.Left; key++)
        {
            ref readonly var d = ref values[(int)key];
            if (d.Unit != Unit.Keyword || d.Number <= 0) continue;
            (tokens ??= new string?[(int)Property.Count - LayoutStart])[(int)Property.AnchorTop - LayoutStart + (key - Property.Top)] =
                _visualTokens[(int)d.Number - 1];
        }
        return tokens == null ? null : new LayoutOptions(tokens, em);
    }

    internal static string LogicalInsetValue(in BoxStyle style, bool inline, bool end, Func<BoxSize, string> format)
    {
        var key = inline ? end ? Property.InsetInlineEnd : Property.InsetInlineStart :
            end ? Property.InsetBlockEnd : Property.InsetBlockStart;
        var side = PhysicalInset(key, style.Visual, style.Options?.Get("direction") == "rtl");
        var flow = style.Flow;
        return side switch
        {
            Property.Top => style.Options?.Get("top") ?? format(flow?.Top ?? default),
            Property.Right => style.Options?.Get("right") ?? format(flow?.Right ?? default),
            Property.Bottom => style.Options?.Get("bottom") ?? format(flow?.Bottom ?? default),
            _ => style.Options?.Get("left") ?? format(flow?.Left ?? default)
        };
    }

    private static Property PhysicalInset(Property key, VisualStyle? visual, bool rtl)
    {
        bool vertical = visual?.Vertical == true;
        if (key is Property.InsetInlineStart or Property.InsetInlineEnd)
        {
            bool start = (key == Property.InsetInlineStart) != rtl;
            return vertical ? start ? Property.Top : Property.Bottom : start ? Property.Left : Property.Right;
        }
        bool first = key == Property.InsetBlockStart;
        return vertical ? first == visual!.RightToLeft ? Property.Right : Property.Left : first ? Property.Top : Property.Bottom;
    }
}
