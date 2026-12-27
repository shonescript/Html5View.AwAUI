using System.Globalization;
using System.Text;
using AwAUI;
using AwAUI.Graphics.Text;
using AwAUI.Text;

namespace Shone.Html5;

public sealed partial class CssCascade
{
    public static string ColorText(Color color)
    {
        static int Byte(float channel) => (int)Math.Clamp(channel * 255 + .5f, 0, 255);
        string rgb = $"{Byte(color.R)}, {Byte(color.G)}, {Byte(color.B)}";
        return color.IsOpaque ? $"rgb({rgb})" : FormattableString.Invariant($"rgba({rgb}, {color.A:0.######})");
    }

    private enum Property : byte
    {
        Display, Width, Height, PaddingTop, PaddingRight, PaddingBottom, PaddingLeft,
        MarginTop, MarginRight, MarginBottom, MarginLeft, FontSize, LineHeight, Bold,
        FontStyle, Family, WhiteSpace, WordBreak, OverflowWrap, TextIndent, Decoration, Marker, Foreground, Background, Opacity, Transform, Clip, BorderBox,
        FixedTable, Collapse, SpacingX, SpacingY, Vertical, Align, CaptionBelow, Grid, ContainerType, ContainerName, AspectRatio,
        SvgFill, SvgStroke, SvgStrokeWidth, SvgDashArray, SvgDashOffset, SvgCap, SvgJoin, SvgMiterLimit, SvgFillRule, SvgFillOpacity, SvgStrokeOpacity,
        Visibility, PointerEvents,
        Float, Clear, Position, Top, Right, Bottom, Left, ColumnCount, ColumnWidth, ColumnFill, ColumnSpan,
        BreakBefore, BreakAfter, BreakInside, MinWidth, MinHeight, MaxWidth, MaxHeight,
        TransitionProperty, TransitionDuration, BorderTop, BorderRight, BorderBottom, BorderLeft, BorderStyle, BorderColor, BoxShadow,
        Image, AnimationName, AnimationDuration, AnimationIterations, AnimationFill,
        AnimationDelay, AnimationDirection, AnimationTiming, AnimationPlay, Filter, BackdropFilter, Mask, Fit, ObjectPosition,
        TransformOrigin, Translate, Rotate, Scale, TransitionDelay, TransitionTiming, TextShadow, DecorationColor,
        OutlineColor, OutlineWidth, OutlineStyle, BorderRightColor, BorderBottomColor, BorderLeftColor, ClipPath,
        BackgroundX, BackgroundY, BackgroundRepeat, BackgroundSize, BorderRightStyle, BorderBottomStyle, BorderLeftStyle,
        OffsetPath, OffsetDistance, OffsetRotate, OffsetAnchor, BorderRadius, OutlineOffset,
        DecorationStyle, LetterSpacing, WordSpacing, ClipX, Resize, ImageLayers, MaskLayers,
        InsetInlineStart, InsetInlineEnd, InsetBlockStart, InsetBlockEnd,
        Blend, BackBlend, Isolation, MaskComposite, ClipText, ShapeOutside, ClampLines, InitialLetter, Thickness, TextBoxTrim,
        TextOverflow,
        WrapStyle, TextTransform, Hyphens, UnderlineOffset, SkipInk, Emphasis, IndentFlags, TextStroke, FontVariation,
        FontOptical, FontNumeric, FontFeatures, FontSynthesis, FontAdjust, FontPalette, Tabs, ImageRendering,
        PaintOrder, WritingMode, TextOrientation, FilterSpace,
        ScrollbarGutter, ScrollbarWidth, SnapType, SnapAlign, ScrollBehavior, ScrollMargin, ScrollPadding,
        ScrollMarginTop, ScrollMarginRight, ScrollMarginBottom, ScrollMarginLeft,
        ScrollPaddingTop, ScrollPaddingRight, ScrollPaddingBottom, ScrollPaddingLeft,
        Overscroll, ContentVisibility, Contain, IntrinsicSize, AnchorName, PositionAnchor, PositionArea,
        AnchorTop, AnchorRight, AnchorBottom, AnchorLeft,
        FieldSizing, MarginTrim, Zoom, Appearance, WillChange, TouchAction, ViewName, ReadingFlow, Perspective,
        TransformStyle, Backface, TransitionBehavior, Timeline, TimelineRange, Composition,
        ScrollbarColor, InterpolateSize, Accent, Caret, Scheme, ForcedAdjust, UserSelect, Direction, Count
    }

    private enum Unit : byte { Px, Fraction, Em, Multiple, Auto, Initial, Inherit, CurrentColor, FitContent, MinContent, MaxContent, Keyword, Rem, Lh, Rlh, Cap, Vw, Vh, Vmin, Vmax, Cqi, Expression, FractionClamp }

    private struct Declaration
    {
        public ulong Rank;
        public Property Key;
        public Unit Unit;
        public byte LaterInsets;
        public float Number, Y, FractionX, FractionY;
        public Color Color;
    }

    private static void Put(Span<Declaration> block, Property key, ulong rank, Declaration value)
    {
        ref var slot = ref block[(int)key];
        if (slot.Rank > (rank | 1)) return;
        // Logical sides are mapped after writing-mode and direction have cascaded.
        // Remember same-rule physical declarations that came later.
        if (key is >= Property.Top and <= Property.Left)
            for (var logical = Property.InsetInlineStart; logical <= Property.InsetBlockEnd; logical++)
                if (block[(int)logical].Rank == (rank | 1))
                    block[(int)logical].LaterInsets |= (byte)(1 << (key - Property.Top));
        value.Key = key;
        value.Rank = rank | 1; // mark occupied, including ordinary declarations
        slot = value;
    }

    private static void ParseDeclaration(ReadOnlySpan<char> name, ReadOnlySpan<char> s, ulong rank, Span<Declaration> block, CssCascade? owner = null)
    {
        if (ParseLayoutDeclaration(name, s, rank, block, owner) || ParseVisualDeclaration(name, s, rank, block, owner)) return;
        Unit wide = s switch
        {
            "initial" => Unit.Initial,
            "inherit" => Unit.Inherit,
            "unset" => name is "font" or "font-size" or "line-height" or "font-weight" or "font-style" or "font-family" or
                "word-break" or "overflow-wrap" or "word-wrap" or "text-indent" or
                "white-space" or "pointer-events" or "visibility" or "color" or "text-shadow" or "list-style-type" or "list-style" or "border-spacing" or "border-collapse" or
                "text-align" or "caption-side" or "letter-spacing" or "word-spacing" ? Unit.Inherit : Unit.Initial,
            _ => Unit.Px
        };
        if (name is "transition")
        {
            ParseTransition(s, rank, wide, block, owner);
            return;
        }
        if (name is "overflow" or "overflow-x" or "overflow-y")
        {
            Declaration x = new() { Unit = wide }, y = x;
            if (wide == Unit.Px)
            {
                int split = name is "overflow" ? s.IndexOfAny(Whitespace) : -1;
                x.Number = Mode(split < 0 ? s : s[..split]);
                y.Number = split < 0 ? x.Number : Mode(s[split..].TrimStart());
                if (x.Number < 0 || y.Number < 0) return;
            }
            if (name is not "overflow-y") Put(block, Property.ClipX, rank, x);
            if (name is not "overflow-x") Put(block, Property.Clip, rank, y);
            return;

            static int Mode(ReadOnlySpan<char> value) => value switch
            {
                "clip" => (int)OverflowMode.Clip,
                "hidden" => (int)OverflowMode.Hidden,
                "scroll" => (int)OverflowMode.Scroll,
                "auto" or "overlay" => (int)OverflowMode.Auto,
                "visible" => (int)OverflowMode.Visible,
                _ => -1
            };
        }
        if (name is "border-spacing")
        {
            Declaration x = new() { Unit = wide }, y = x;
            if (wide == Unit.Px)
            {
                int split = s.IndexOfAny(Whitespace);
                if (!Length(split < 0 ? s : s[..split], Property.SpacingX, out x)) return;
                if (split < 0) y = x;
                else if (!Length(s[split..].TrimStart(), Property.SpacingY, out y)) return;
            }
            Put(block, Property.SpacingX, rank, x);
            Put(block, Property.SpacingY, rank, y);
            return;
        }
        if (name is "border-block" or "border-inline")
        {
            // As for the other axis shorthands in horizontal writing mode,
            // expand both opposing physical sides at the declaration's rank.
            int first = name is "border-block" ? 0 : 1;
            ParseBorder("border", s, wide, rank, block, owner, first);
            ParseBorder("border", s, wide, rank, block, owner, first + 2);
            return;
        }
        if (name is "border-top" or "border-right" or "border-bottom" or "border-left" or
            "border-top-style" or "border-right-style" or "border-bottom-style" or "border-left-style")
        {
            int index = name switch { "border-top" or "border-top-style" => 0, "border-right" or "border-right-style" => 1,
                "border-bottom" or "border-bottom-style" => 2, _ => 3 };
            ParseBorder(name.EndsWith("-style") ? "border-style" : "border", s, wide, rank, block, owner, index);
            return;
        }
        if (name is "outline-offset")
        {
            Declaration distance = new() { Unit = wide };
            if (wide != Unit.Px || Length(s, Property.OutlineOffset, out distance, owner))
                Put(block, Property.OutlineOffset, rank, distance);
            return;
        }
        if (name is "border" or "border-style" or "border-color" or "outline" or "outline-style" or "outline-width")
        {
            ParseBorder(name, s, wide, rank, block, owner);
            return;
        }
        if (name is "text-decoration")
        {
            Declaration line = new() { Unit = wide }, ink = new() { Unit = wide == Unit.Px ? Unit.CurrentColor : wide }, pattern = line;
            if (wide == Unit.Px)
            {
                bool hasColor = false, hasStyle = false, none = false;
                while (!s.IsEmpty)
                {
                    int end = FindTopLevel(s, Whitespace);
                    var token = s[..end];
                    s = s[end..].TrimStart();
                    if (!hasStyle && DecorationPattern(token, out float style)) { pattern.Number = style; hasStyle = true; }
                    else if (Decoration(token, out var bit))
                    {
                        if (none || bit == 0 && line.Number != 0 || ((int)line.Number & (int)bit) != 0) return;
                        none = bit == 0;
                        line.Number += bit;
                    }
                    else if (!hasColor && ParseInk(token, owner, out ink)) hasColor = true;
                    else return;
                }
            }
            Put(block, Property.Decoration, rank, line);
            Put(block, Property.DecorationColor, rank, ink);
            Put(block, Property.DecorationStyle, rank, pattern);
            return;
        }
        if (name is "margin-block" or "margin-inline" or "padding-block" or "padding-inline")
        {
            var start = name.StartsWith("margin") ? Property.MarginTop : Property.PaddingTop;
            bool horizontal = name.EndsWith("inline");
            Declaration a = new() { Unit = wide }, b = a;
            if (wide == Unit.Px)
            {
                int split = FindTopLevel(s, Whitespace);
                if (!Length(s[..split], start, out a, owner)) return;
                if (split == s.Length) b = a;
                else if (!Length(s[split..].Trim(), start, out b, owner)) return;
            }
            Put(block, horizontal ? start + 3 : start, rank, a);
            Put(block, horizontal ? start + 1 : start + 2, rank, b);
            return;
        }
        if (name is "padding" or "margin" or "inset" or "border-width")
        {
            var first = name switch { "padding" => Property.PaddingTop, "margin" => Property.MarginTop, "border-width" => Property.BorderTop, _ => Property.Top };
            Span<Declaration> edges = stackalloc Declaration[4];
            int count = 0;
            if (wide != Unit.Px) edges[count++] = new() { Unit = wide };
            else while (!s.IsEmpty)
            {
                int end = FindTopLevel(s, Whitespace);
                var token = s[..end];
                s = s[end..].TrimStart();
                if (token.IsEmpty) continue;
                if (count == 4 || !Length(token, first, out edges[count], owner)) return;
                count++;
            }
            if (count == 0) return;
            Put(block, first, rank, edges[0]);
            Put(block, first + 1, rank, edges[count > 1 ? 1 : 0]);
            Put(block, first + 2, rank, edges[count > 2 ? 2 : 0]);
            Put(block, first + 3, rank, edges[count == 4 ? 3 : count > 1 ? 1 : 0]);
            return;
        }
        if (name is "columns")
        {
            Declaration count = new() { Unit = wide }, width = count;
            if (wide == Unit.Px)
            {
                count = new() { Unit = Unit.Auto };
                width = count;
                int parts = 0;
                foreach (var range in s.SplitAny(Whitespace))
                {
                    var token = s[range];
                    if (token.IsEmpty) continue;
                    if (++parts > 2) return;
                    if (token is "auto") continue;
                    if (Integer(token, out int n))
                    {
                        if (n < 1 || count.Unit != Unit.Auto) return;
                        count = new() { Number = n };
                    }
                    else if (width.Unit != Unit.Auto || !Length(token, Property.ColumnWidth, out width)) return;
                }
            }
            Put(block, Property.ColumnCount, rank, count);
            Put(block, Property.ColumnWidth, rank, width);
            return;
        }
        if (name is "aspect-ratio")
        {
            if (wide != Unit.Px || s is "auto")
            {
                Put(block, Property.AspectRatio, rank, new() { Unit = wide });
                return;
            }
            int slash = s.IndexOf('/');
            float divisor = 1;
            if (slash >= 0 && (!Number(s[(slash + 1)..].Trim(), out divisor) || divisor <= 0)) return;
            if (Number(slash < 0 ? s : s[..slash].Trim(), out float ratio) && ratio > 0 && float.IsFinite(ratio / divisor))
                Put(block, Property.AspectRatio, rank, new() { Number = ratio, Y = divisor });
            return;
        }
        if (name is "container-type")
        {
            if (wide == Unit.Px && s is "inline-size" or "size" or "normal" or "scroll-state")
                Put(block, Property.ContainerType, rank, new() { Number = s switch { "normal" => 0, "scroll-state" => 2, _ => 1 }, Unit = Unit.Px });
            else if (wide != Unit.Px)
                Put(block, Property.ContainerType, rank, new() { Unit = wide });
            return;
        }
        if (name is "font")
        {
            Declaration size = new() { Unit = wide }, height = size, weight = size, style = size, family = size;
            if (wide == Unit.Px && !Font(s, out size, out height, out weight, out style, out family, owner)) return;
            Put(block, Property.FontSize, rank, size);
            Put(block, Property.LineHeight, rank, height);
            Put(block, Property.Bold, rank, weight);
            Put(block, Property.FontStyle, rank, style);
            Put(block, Property.Family, rank, family);
            return;
        }
        Property key = name switch
        {
            "display" => Property.Display,
            "width" => Property.Width,
            "height" => Property.Height,
            "container-type" => Property.ContainerType,
            "min-width" => Property.MinWidth,
            "min-height" => Property.MinHeight,
            "max-width" => Property.MaxWidth,
            "max-height" => Property.MaxHeight,
            "border-top-width" => Property.BorderTop,
            "border-right-width" => Property.BorderRight,
            "border-bottom-width" => Property.BorderBottom,
            "border-left-width" => Property.BorderLeft,
            "padding-top" => Property.PaddingTop,
            "padding-right" => Property.PaddingRight,
            "padding-bottom" => Property.PaddingBottom,
            "padding-left" => Property.PaddingLeft,
            "margin-top" or "margin-block-start" => Property.MarginTop,
            "margin-right" => Property.MarginRight,
            "margin-bottom" or "margin-block-end" => Property.MarginBottom,
            "margin-left" => Property.MarginLeft,
            "font-size" => Property.FontSize,
            "line-height" => Property.LineHeight,
            "font-weight" => Property.Bold,
            "font-style" => Property.FontStyle,
            "font-family" => Property.Family,
            "visibility" => Property.Visibility,
            "pointer-events" => Property.PointerEvents,
            "white-space" => Property.WhiteSpace,
            "word-break" => Property.WordBreak,
            "overflow-wrap" or "word-wrap" => Property.OverflowWrap,
            "text-indent" => Property.TextIndent,
            "resize" => Property.Resize,
            "text-decoration" or "text-decoration-line" => Property.Decoration,
            "list-style-type" or "list-style" => Property.Marker,
            "color" => Property.Foreground,
            "background" or "background-color" => Property.Background,
            "box-shadow" => Property.BoxShadow,
            "text-shadow" => Property.TextShadow,
            "text-decoration-color" => Property.DecorationColor,
            "text-decoration-style" => Property.DecorationStyle,
            "letter-spacing" => Property.LetterSpacing,
            "word-spacing" => Property.WordSpacing,
            "outline-color" => Property.OutlineColor,
            "border-top-color" => Property.BorderColor,
            "border-right-color" => Property.BorderRightColor,
            "border-bottom-color" => Property.BorderBottomColor,
            "border-left-color" => Property.BorderLeftColor,
            "transition-property" => Property.TransitionProperty,
            "transition-duration" => Property.TransitionDuration,
            "transition-delay" => Property.TransitionDelay,
            "transition-timing-function" => Property.TransitionTiming,
            "opacity" => Property.Opacity,
            "transform" or "-webkit-transform" or "-moz-transform" or "-ms-transform" or "-o-transform" => Property.Transform,
            "transform-origin" or "-webkit-transform-origin" or "-moz-transform-origin" or "-ms-transform-origin" or "-o-transform-origin" => Property.TransformOrigin,
            "rotate" => Property.Rotate, "scale" => Property.Scale, "translate" => Property.Translate,
            "clip-path" => Property.ClipPath,
            "offset-path" => Property.OffsetPath, "offset-distance" => Property.OffsetDistance,
            "offset-rotate" => Property.OffsetRotate, "offset-anchor" => Property.OffsetAnchor,
            "border-radius" => Property.BorderRadius,
            "float" => Property.Float,
            "clear" => Property.Clear,
            "position" => Property.Position,
            "left" => Property.Left,
            "top" => Property.Top,
            "right" => Property.Right,
            "bottom" => Property.Bottom,
            "column-count" => Property.ColumnCount,
            "column-width" => Property.ColumnWidth,
            "column-fill" => Property.ColumnFill,
            "column-span" => Property.ColumnSpan,
            "break-before" => Property.BreakBefore,
            "break-after" => Property.BreakAfter,
            "break-inside" => Property.BreakInside,
            "object-fit" => Property.Fit,
            "object-position" => Property.ObjectPosition,
            "box-sizing" => Property.BorderBox,
            "table-layout" => Property.FixedTable,
            "border-collapse" => Property.Collapse,
            "caption-side" => Property.CaptionBelow,
            "vertical-align" => Property.Vertical,
            "text-align" => Property.Align,
            _ => Property.Count
        };
        if (key == Property.Count) return;
        Declaration value = new() { Unit = wide };
        if (wide == Unit.Px)
        {
            switch (key)
            {
                case Property.Foreground or Property.Background or Property.DecorationColor or Property.OutlineColor
                    or Property.BorderColor or Property.BorderRightColor or Property.BorderBottomColor or Property.BorderLeftColor:
                    if (!ParseInk(s, owner, out value)) return;
                    break;
                case Property.Fit:
                    value.Number = s switch
                    {
                        "fill" => (int)ObjectFit.Fill, "cover" => (int)ObjectFit.Cover, "contain" => (int)ObjectFit.Contain,
                        "scale-down" => (int)ObjectFit.ScaleDown, "none" => (int)ObjectFit.None, _ => -1
                    };
                    if (value.Number < 0) return;
                    break;
                case Property.ObjectPosition or Property.TransformOrigin:
                    if (!ParseObjectPosition(s, ref value)) return;
                    break;
                case Property.OffsetPath:
                    if (!MotionPath(s, owner, ref value)) return;
                    break;
                case Property.OffsetDistance:
                    if (!Length(s, Property.Left, out value, owner) || value.Unit == Unit.Auto) return;
                    break;
                case Property.OffsetRotate:
                    if (!MotionRotation(s, ref value)) return;
                    break;
                case Property.OffsetAnchor:
                    if (s is "auto") value.Unit = Unit.Initial;
                    else if (!ParseObjectPosition(s, ref value)) return;
                    break;
                case Property.BorderRadius:
                    if (!Length(s, Property.PaddingTop, out value, owner)) return;
                    break;
                case Property.BoxShadow or Property.TextShadow:
                    if (!Shadow(s, owner, key == Property.BoxShadow, out value)) return;
                    break;
                case Property.TransitionProperty or Property.TransitionDuration or Property.TransitionDelay or Property.TransitionTiming:
                    if (!TransitionList(key, s, owner, out value)) return;
                    break;
                case Property.ClipPath:
                    if (s is "none") { value.Unit = Unit.Initial; break; }
                    if (!ClipShape(s, out var shape)) return;
                    if (owner != null)
                    {
                        int index = owner._clips.IndexOf(shape);
                        if (index < 0)
                        {
                            if (owner._clips.Count >= 512) return;
                            index = owner._clips.Count;
                            owner._clips.Add(shape);
                        }
                        value.Number = index + 1;
                    }
                    break;
                case Property.Transform:
                    if (s is "none") { value.Unit = Unit.Initial; break; }
                    if (!ParseTransform(s, out var matrix) || owner != null && !owner.RememberTransform(matrix, ref value)) return;
                    break;
                case Property.Rotate or Property.Scale or Property.Translate:
                    if (s is "none") { value.Unit = Unit.Initial; break; }
                    if (!IndividualTransform(key, s, out var individual) || owner != null && !owner.RememberTransform(individual, ref value)) return;
                    break;
                case Property.Opacity:
                    if (!Channel(s, 1, out value.Number)) return;
                    break;
                case Property.Bold:
                    if (!Weight(s, out value.Number)) return;
                    break;
                case Property.Marker:
                    MarkerType? marker = s switch
                    {
                        "none" => MarkerType.None,
                        "decimal" => MarkerType.Decimal,
                        "disc" => MarkerType.Disc,
                        "circle" => MarkerType.Circle,
                        "square" => MarkerType.Square,
                        "disclosure-open" => MarkerType.DisclosureOpen,
                        "disclosure-closed" => MarkerType.DisclosureClosed,
                        "lower-alpha" or "lower-latin" => MarkerType.LowerAlpha,
                        "upper-alpha" or "upper-latin" => MarkerType.UpperAlpha,
                        "lower-roman" => MarkerType.LowerRoman,
                        "upper-roman" => MarkerType.UpperRoman,
                        _ => null
                    };
                    if (marker == null) return;
                    value.Number = (int)marker.Value;
                    break;
                case Property.Decoration:
                    if (!Decoration(s, out value.Number)) return;
                    break;
                case Property.DecorationStyle:
                    if (!DecorationPattern(s, out value.Number)) return;
                    break;
                case Property.LetterSpacing or Property.WordSpacing:
                    if (s is "normal") value.Unit = Unit.Initial;
                    else if (!Length(s, key, out value, owner)) return;
                    break;
                case Property.Family:
                    value.Number = (int)Family(s);
                    break;
                case Property.Vertical:
                    value.Unit = Unit.Keyword;
                    value.Number = s switch
                    {
                        "top" => (int)CellAlign.Top,
                        "middle" => (int)CellAlign.Middle,
                        "bottom" => (int)CellAlign.Bottom,
                        "text-top" => (int)CellAlign.TextTop,
                        "text-bottom" => (int)CellAlign.TextBottom,
                        "sub" => (int)CellAlign.Sub,
                        "super" => (int)CellAlign.Super,
                        "baseline" => (int)CellAlign.Baseline,
                        _ => -1
                    };
                    if (value.Number < 0 && !Length(s, key, out value, owner)) return;
                    break;
                case Property.WordBreak or Property.OverflowWrap or Property.Resize:
                case Property.FixedTable or Property.Collapse or Property.CaptionBelow or Property.Align:
                case Property.PointerEvents or Property.Visibility or Property.FontStyle or Property.WhiteSpace or Property.Display or Property.Position or Property.BorderBox:
                case Property.Float or Property.Clear or Property.ColumnFill or Property.ColumnSpan or Property.BreakBefore or Property.BreakAfter or Property.BreakInside:
                    int code = key switch
                    {
                        Property.FontStyle => s switch
                        {
                            "normal" => (int)FontStyle.Normal,
                            "italic" => (int)FontStyle.Italic,
                            "oblique" => (int)FontStyle.Oblique,
                            _ => -1
                        },
                        Property.PointerEvents => s switch { "auto" or "all" => 0, "none" => 1, _ => -1 },
                        Property.Visibility => s switch { "visible" => 0, "hidden" or "collapse" => 1, _ => -1 },
                        Property.WhiteSpace => s switch
                        {
                            "normal" => (int)WhiteSpace.Normal,
                            "nowrap" => (int)WhiteSpace.NoWrap,
                            "pre" => (int)WhiteSpace.Pre,
                            "pre-wrap" => (int)WhiteSpace.PreWrap,
                            "pre-line" => (int)WhiteSpace.PreLine,
                            "break-spaces" => (int)WhiteSpace.BreakSpaces,
                            _ => -1
                        },
                        Property.Display => s switch
                        {
                            "none" => (int)BoxDisplay.None,
                            "inline" => (int)BoxDisplay.Inline,
                            "ruby" => (int)BoxDisplay.Ruby, "ruby-text" => (int)BoxDisplay.RubyText,
                            "ruby-base" => (int)BoxDisplay.Inline,
                            "block" => (int)BoxDisplay.Block,
                            "inline-block" => (int)BoxDisplay.InlineBlock,
                            "grid" => (int)BoxDisplay.Grid,
                            "inline-grid" => (int)BoxDisplay.InlineGrid,
                            "flex" => (int)BoxDisplay.Flex,
                            "inline-flex" => (int)BoxDisplay.InlineFlex,
                            "table" => (int)BoxDisplay.Table,
                            "table-caption" => (int)BoxDisplay.Caption,
                            "table-column-group" => (int)BoxDisplay.ColumnGroup,
                            "table-column" => (int)BoxDisplay.Column,
                            "table-header-group" => (int)BoxDisplay.HeaderGroup,
                            "table-row-group" => (int)BoxDisplay.RowGroup,
                            "table-footer-group" => (int)BoxDisplay.FooterGroup,
                            "table-row" => (int)BoxDisplay.Row,
                            "table-cell" => (int)BoxDisplay.Cell,
                            "flow-root" => (int)BoxDisplay.FlowRoot,
                            "contents" => (int)BoxDisplay.Contents,
                            _ => -1
                        },
                        Property.FixedTable => s switch { "auto" => 0, "fixed" => 1, _ => -1 },
                        Property.Collapse => s switch { "separate" => 0, "collapse" => 1, _ => -1 },
                        Property.CaptionBelow => s switch { "top" => 0, "bottom" => 1, _ => -1 },
                        Property.WordBreak => s switch
                        {
                            "normal" => (int)CssWordBreak.Normal,
                            "break-all" => (int)CssWordBreak.BreakAll,
                            "keep-all" => (int)CssWordBreak.KeepAll,
                            "break-word" => (int)CssWordBreak.BreakWord,
                            "auto-phrase" => (int)CssWordBreak.AutoPhrase,
                            _ => -1
                        },
                        Property.OverflowWrap => s switch
                        {
                            "normal" => (int)OverflowWrap.Normal,
                            "anywhere" => (int)OverflowWrap.Anywhere,
                            "break-word" => (int)OverflowWrap.BreakWord,
                            _ => -1
                        },
                        Property.Resize => s switch
                        {
                            "none" => (int)CssResize.None, "both" => (int)CssResize.Both,
                            "horizontal" => (int)CssResize.Horizontal, "vertical" => (int)CssResize.Vertical,
                            "block" => (int)CssResize.Block, "inline" => (int)CssResize.Inline, _ => -1
                        },
                        Property.Align => s switch
                        {
                            "start" => (int)TextAlign.Start,
                            "end" => (int)TextAlign.End,
                            "left" => (int)TextAlign.Left,
                            "right" => (int)TextAlign.Right,
                            "center" => (int)TextAlign.Center,
                            "justify" => (int)TextAlign.Justify,
                            _ => -1
                        },
                        Property.Position => s switch
                        {
                            "static" => (int)BoxPosition.Static,
                            "relative" => (int)BoxPosition.Relative,
                            "absolute" => (int)BoxPosition.Absolute,
                            "fixed" => (int)BoxPosition.Fixed,
                            "sticky" => (int)BoxPosition.Sticky,
                            _ => -1
                        },
                        Property.Float => s switch
                        {
                            "none" => (int)FloatSide.None,
                            "left" => (int)FloatSide.Left,
                            "right" => (int)FloatSide.Right,
                            _ => -1
                        },
                        Property.Clear => s switch
                        {
                            "none" => (int)FloatSide.None,
                            "left" => (int)FloatSide.Left,
                            "right" => (int)FloatSide.Right,
                            "both" => (int)FloatSide.Both,
                            _ => -1
                        },
                        Property.ColumnFill => s switch { "auto" => 1, "balance" => 0, _ => -1 },
                        Property.ColumnSpan => s switch { "none" => 0, "all" => 1, _ => -1 },
                        Property.BreakBefore or Property.BreakAfter => s switch { "auto" => 0, "column" => 1, _ => -1 },
                        Property.BreakInside => s switch { "auto" => 0, "avoid" or "avoid-column" => 1, _ => -1 },
                        _ => s switch { "border-box" => 1, "content-box" => 0, _ => -1 }
                    };
                    if (code < 0) return;
                    value.Number = code;
                    break;
                case Property.ColumnCount:
                    if (s is "auto") value.Unit = Unit.Auto;
                    else if (!Integer(s, out int columns) || columns < 1) return;
                    else value.Number = columns;
                    break;
                default:
                    if (!Length(s, key, out value, owner)) return;
                    break;
            }
        }
        Put(block, key, rank, value);
    }

    // Keep managed references out of the stack-allocated ordinary declaration buffer.
    // One sentinel addresses a packed set of independently cascaded Grid longhands.
    private GridCascade? _grid;
    public bool GridMayInherit => _grid?.MayInherit == true;
    private enum GridKey : byte
    {
        None, Columns, Rows, Areas, AutoColumns, AutoRows, Flow, RowGap, ColumnGap,
        RowStart, ColumnStart, RowEnd, ColumnEnd, AlignItems, JustifyItems, AlignSelf, JustifySelf,
        AlignContent, JustifyContent, Order, ZIndex, MinWidth, MinHeight,
        FlexDirection, FlexWrap, FlexGrow, FlexShrink, FlexBasis,
        Gap, Row, Column, Area, PlaceItems, PlaceSelf, PlaceContent, Template, Grid, Flex, FlexFlow, Count
    }

    private static GridKey GridProperty(ReadOnlySpan<char> name) => name switch
    {
        "flex" => GridKey.Flex,
        "flex-flow" => GridKey.FlexFlow,
        "flex-direction" => GridKey.FlexDirection,
        "flex-wrap" => GridKey.FlexWrap,
        "flex-grow" => GridKey.FlexGrow,
        "flex-shrink" => GridKey.FlexShrink,
        "flex-basis" => GridKey.FlexBasis,
        "grid" => GridKey.Grid,
        "grid-template" => GridKey.Template,
        "grid-template-columns" => GridKey.Columns,
        "grid-template-rows" => GridKey.Rows,
        "grid-template-areas" => GridKey.Areas,
        "grid-auto-columns" => GridKey.AutoColumns,
        "grid-auto-rows" => GridKey.AutoRows,
        "grid-auto-flow" => GridKey.Flow,
        "gap" or "grid-gap" => GridKey.Gap,
        "row-gap" or "grid-row-gap" => GridKey.RowGap,
        "column-gap" or "grid-column-gap" => GridKey.ColumnGap,
        "grid-row" => GridKey.Row,
        "grid-column" => GridKey.Column,
        "grid-area" => GridKey.Area,
        "grid-row-start" => GridKey.RowStart,
        "grid-row-end" => GridKey.RowEnd,
        "grid-column-start" => GridKey.ColumnStart,
        "grid-column-end" => GridKey.ColumnEnd,
        "align-items" => GridKey.AlignItems,
        "justify-items" => GridKey.JustifyItems,
        "align-self" => GridKey.AlignSelf,
        "justify-self" => GridKey.JustifySelf,
        "align-content" => GridKey.AlignContent,
        "justify-content" => GridKey.JustifyContent,
        "place-items" => GridKey.PlaceItems,
        "place-self" => GridKey.PlaceSelf,
        "place-content" => GridKey.PlaceContent,
        "order" => GridKey.Order,
        "z-index" => GridKey.ZIndex,
        "min-width" => GridKey.MinWidth,
        "min-height" => GridKey.MinHeight,
        _ => GridKey.None
    };

    private static ReadOnlySpan<GridKey> GridParts(GridKey key) => key switch
    {
        GridKey.Template => [GridKey.Rows, GridKey.Columns, GridKey.Areas],
        GridKey.Grid => [GridKey.Rows, GridKey.Columns, GridKey.Areas, GridKey.AutoRows, GridKey.AutoColumns, GridKey.Flow],
        GridKey.Flex => [GridKey.FlexGrow, GridKey.FlexShrink, GridKey.FlexBasis],
        GridKey.FlexFlow => [GridKey.FlexDirection, GridKey.FlexWrap],
        GridKey.Gap => [GridKey.RowGap, GridKey.ColumnGap],
        GridKey.Row => [GridKey.RowStart, GridKey.RowEnd],
        GridKey.Column => [GridKey.ColumnStart, GridKey.ColumnEnd],
        GridKey.Area => [GridKey.RowStart, GridKey.ColumnStart, GridKey.RowEnd, GridKey.ColumnEnd],
        GridKey.PlaceItems => [GridKey.AlignItems, GridKey.JustifyItems],
        GridKey.PlaceSelf => [GridKey.AlignSelf, GridKey.JustifySelf],
        GridKey.PlaceContent => [GridKey.AlignContent, GridKey.JustifyContent],
        _ => []
    };

    private readonly record struct GridValue(GridKey Key, string Text, object? Data);
    private readonly record struct GridSlot(GridValue Value, ulong Rank);

    private sealed class GridCascade(CssCascade owner)
    {
        private readonly List<GridSlot[]> _rules = [];
        private readonly GridSlot[] _buffer = new GridSlot[(int)GridKey.Gap], _winners = new GridSlot[(int)GridKey.Gap];
        private readonly Dictionary<string, GridValue[]>?[] _cache = new Dictionary<string, GridValue[]>[(int)GridKey.Count];
        private int _entries, _characters, _inlineLength;
        public bool MayInherit { get; private set; }

        public bool Compile(GridKey key, ReadOnlySpan<char> text, ulong rank, bool first)
        {
            // Key on the property value, never on the whole animated style attribute.
            var cache = _cache[(int)key] ??= new(StringComparer.Ordinal);
            if (!cache.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(text, out var values))
            {
                string token = text.ToString();
                values = ParseGrid(key, token, owner);
                if (_entries >= 256 || _characters + text.Length > 65_536)
                {
                    Array.Clear(_cache);
                    _entries = _characters = 0;
                    _cache[(int)key] = cache = new(StringComparer.Ordinal);
                }
                cache.Add(token, values);
                _entries++;
                _characters += text.Length;
            }
            if (values.Length == 0) return false;
            if (values[0].Text == "inherit") MayInherit = true;
            if (first) Array.Clear(_buffer);
            foreach (var value in values)
            {
                ref var slot = ref _buffer[(int)value.Key];
                if (slot.Rank <= (rank | 1)) slot = new(value, rank | 1);
            }
            return true;
        }

        public int Finish(bool inline)
        {
            int count = 0;
            for (int i = 0; i < _buffer.Length; i++)
                if (_buffer[i].Rank != 0) _buffer[count++] = _buffer[i];
            if (inline) { _inlineLength = count; return -1; }
            _rules.Add(_buffer[..count]);
            return _rules.Count - 1;
        }

        public void Apply(int index, ulong rank, bool first)
        {
            if (first) Array.Clear(_winners);
            ReadOnlySpan<GridSlot> values = index < 0 ? _buffer.AsSpan(0, _inlineLength) : _rules[index];
            foreach (ref readonly var source in values)
            {
                ref var current = ref _winners[(int)source.Value.Key];
                ulong priority = Priority(source.Rank, rank);
                if (priority >= current.Rank) current = new(source.Value, priority);
            }
        }

        private readonly GridValue[] _last = new GridValue[(int)GridKey.Gap];
        private GridStyle? _lastParent, _lastResult;
        private float _parentEm;
        public bool NeedsGapCap =>
            _winners[(int)GridKey.RowGap].Value.Data is Declaration row && owner.NeedsCap(row) ||
            _winners[(int)GridKey.ColumnGap].Value.Data is Declaration column && owner.NeedsCap(column);

        public GridStyle Resolve(GridStyle? inherited, float parentEm, float font, float line, float cap)
        {
            var parent = inherited ?? GridStyle.Default;
            bool same = ReferenceEquals(parent, _lastParent) && parentEm == _parentEm;
            for (int i = 1; i < _winners.Length; i++)
            {
                var value = _winners[i].Value;
                same &= ReferenceEquals(_last[i].Text, value.Text);
                _last[i] = value;
            }
            // Equal declarations can use different font, viewport or container
            // dimensions. Compare their resolved gaps before reusing the style.
            var rowGap = ResolveGap(GridKey.RowGap, parent.RowGap.Pixels(parentEm), font, line, cap);
            var columnGap = ResolveGap(GridKey.ColumnGap, parent.ColumnGap.Pixels(parentEm), font, line, cap);
            if (same && _lastResult!.RowGap == rowGap && _lastResult.ColumnGap == columnGap) return _lastResult;
            _lastParent = parent;
            _parentEm = parentEm;
            var flow = Read(GridKey.Flow, (parent.ColumnFlow, parent.Dense), (false, false));
            return _lastResult = new()
            {
                Flex = ResolveFlex(parent.Flex ?? FlexStyle.Default),
                Columns = Template(GridKey.Columns, parent.Columns),
                Rows = Template(GridKey.Rows, parent.Rows),
                Areas = Read(GridKey.Areas, parent.Areas),
                AutoColumns = AutoTracks(GridKey.AutoColumns, parent.AutoColumns),
                AutoRows = AutoTracks(GridKey.AutoRows, parent.AutoRows),
                ColumnFlow = flow.Item1,
                Dense = flow.Item2,
                RowGap = rowGap,
                ColumnGap = columnGap,
                RowStart = Read(GridKey.RowStart, parent.RowStart),
                RowEnd = Read(GridKey.RowEnd, parent.RowEnd),
                ColumnStart = Read(GridKey.ColumnStart, parent.ColumnStart),
                ColumnEnd = Read(GridKey.ColumnEnd, parent.ColumnEnd),
                AlignItems = Read(GridKey.AlignItems, parent.AlignItems),
                JustifyItems = Read(GridKey.JustifyItems, parent.JustifyItems),
                AlignSelf = Read(GridKey.AlignSelf, parent.AlignSelf, GridAlign.Auto),
                JustifySelf = Read(GridKey.JustifySelf, parent.JustifySelf, GridAlign.Auto),
                AlignContent = Read(GridKey.AlignContent, parent.AlignContent),
                JustifyContent = Read(GridKey.JustifyContent, parent.JustifyContent),
                Order = Read(GridKey.Order, parent.Order),
                ZIndex = Read(GridKey.ZIndex, parent.ZIndex),
                ZeroMinWidth = Read(GridKey.MinWidth, parent.ZeroMinWidth),
                ZeroMinHeight = Read(GridKey.MinHeight, parent.ZeroMinHeight)
            };
        }

        private GridBreadth ResolveGap(GridKey key, GridBreadth parent, float font, float line, float cap)
        {
            if (_last[(int)key].Data is not Declaration value) return Read(key, parent);
            owner.ResolveLength(ref value, font, owner._rootFont, line, owner._rootLine, cap);
            return new(GridUnit.Px, Math.Max(0, value.Number));
        }

        private FlexStyle? ResolveFlex(FlexStyle parent)
        {
            if (_last[(int)GridKey.FlexDirection].Text == null && _last[(int)GridKey.FlexWrap].Text == null &&
                _last[(int)GridKey.FlexGrow].Text == null && _last[(int)GridKey.FlexShrink].Text == null &&
                _last[(int)GridKey.FlexBasis].Text == null) return null;
            var (basis, content) = Read(GridKey.FlexBasis, (parent.Basis.Pixels(_parentEm), parent.Content));
            return new(Read(GridKey.FlexDirection, parent.Direction), Read(GridKey.FlexWrap, parent.Wrap),
                Read(GridKey.FlexGrow, parent.Grow), Read(GridKey.FlexShrink, parent.Shrink, 1f), basis, content);
        }

        private GridTemplate? Template(GridKey key, GridTemplate? parent) =>
            _last[(int)key].Text == "inherit" ? parent?.Inherited(_parentEm) : _last[(int)key].Data as GridTemplate;

        private GridTrack[]? AutoTracks(GridKey key, GridTrack[]? parent)
        {
            if (_last[(int)key].Text != "inherit") return _last[(int)key].Data as GridTrack[];
            if (parent == null) return null;
            GridTrack[]? copy = null;
            for (int i = 0; i < parent.Length; i++)
            {
                var track = parent[i];
                if (track.Min.Unit == GridUnit.Em || track.Max.Unit == GridUnit.Em)
                    (copy ??= (GridTrack[])parent.Clone())[i] = track.Pixels(_parentEm);
            }
            return copy ?? parent;
        }

        private T Read<T>(GridKey key, T parent, T initial = default!)
        {
            var value = _last[(int)key];
            return value.Text == "inherit" ? parent : value.Data is T data ? data : initial;
        }
    }

    private static GridValue[] ParseGrid(GridKey key, string text, CssCascade? owner = null)
    {
        if (text.Length is 0 or > GridTemplate.MaxLength) return [];
        const StringComparison ignore = StringComparison.OrdinalIgnoreCase;
        var keys = GridParts(key);
        bool inherit = text.Equals("inherit", ignore);
        if (inherit || text.Equals("initial", ignore) || text.Equals("unset", ignore))
        {
            string wide = text.ToLowerInvariant();
            if (keys.IsEmpty) return [new(key, wide, null)];
            var reset = new GridValue[keys.Length];
            for (int i = 0; i < reset.Length; i++) reset[i] = new(keys[i], wide, null);
            return reset;
        }
        if (keys.IsEmpty) return GridLonghand(key, text, out var item, owner) ? [item] : [];
        if (key is GridKey.Grid or GridKey.Template) return GridShorthand(key, text);
        if (key is GridKey.Flex or GridKey.FlexFlow) return FlexShorthand(key, text);
        var values = new GridValue[keys.Length];
        var input = text.AsSpan();
        if (key is GridKey.Area or GridKey.Row or GridKey.Column)
        {
            int count = 0;
            foreach (var range in input.Split('/'))
            {
                if (count >= keys.Length || !GridLonghand(keys[count], input[range].Trim().ToString(), out values[count])) return [];
                count++;
            }
            // Omitted ends copy only a bare custom-ident, never a number or span.
            for (; count < keys.Length; count++)
            {
                var start = values[count == 3 ? 1 : 0];
                values[count] = start.Data is GridLine { Name: not null, Number: 0, Span: false }
                    ? start with { Key = keys[count] } : new(keys[count], "auto", default(GridLine));
            }
        }
        else
        {
            int split = FindTopLevel(input, Whitespace);
            if (split == input.Length) split = -1;
            string first = split < 0 ? text : text[..split];
            string second = split < 0 ? text : input[split..].TrimStart().ToString();
            if (split < 0 && key == GridKey.PlaceContent && first.Equals("baseline", ignore)) second = "start";
            if (!GridLonghand(keys[0], first, out values[0], owner) || !GridLonghand(keys[1], second, out values[1], owner)) return [];
        }
        return values;
    }

    private static GridValue[] GridShorthand(GridKey key, ReadOnlySpan<char> text)
    {
        const StringComparison ignore = StringComparison.OrdinalIgnoreCase;
        string rows = "none", columns = "none", areas = "none", autoRows = "auto", autoColumns = "auto", flow = "row";
        if (!text.Equals("none", ignore))
        {
            int slash = Boundary(text, "/");
            var first = text[..slash].TrimEnd();
            var second = slash == text.Length ? default : text[(slash + 1)..].TrimStart();
            if (first.IsEmpty || slash < text.Length && second.IsEmpty) return [];
            if (first.ContainsAny('\'', '"'))
            {
                // The quoted form takes one explicit size per row (default auto).
                if (!AreaRows(first, out rows, out areas)) return [];
                if (!second.IsEmpty)
                {
                    if (second.Contains("repeat(", ignore) || second.Equals("none", ignore)) return [];
                    columns = second.ToString();
                }
            }
            else if (second.IsEmpty) return [];
            else if (key == GridKey.Grid && AutoFlowPrefix(first, out bool rowDense, out string rowSizes))
            {
                flow = rowDense ? "row dense" : "row";
                autoRows = rowSizes;
                columns = second.ToString();
            }
            else if (key == GridKey.Grid && AutoFlowPrefix(second, out bool columnDense, out string columnSizes))
            {
                flow = columnDense ? "column dense" : "column";
                autoColumns = columnSizes;
                rows = first.ToString();
            }
            else
            {
                rows = first.ToString();
                columns = second.ToString();
            }
        }
        // grid-template leaves auto tracks and flow intact. grid resets all three
        // even in its explicit-template form, but never resets gutters or placement.
        var result = new GridValue[key == GridKey.Grid ? 6 : 3];
        if (!GridLonghand(GridKey.Rows, rows, out result[0]) || !GridLonghand(GridKey.Columns, columns, out result[1]) ||
            !GridLonghand(GridKey.Areas, areas, out result[2])) return [];
        if (key == GridKey.Grid && (!GridLonghand(GridKey.AutoRows, autoRows, out result[3]) ||
            !GridLonghand(GridKey.AutoColumns, autoColumns, out result[4]) || !GridLonghand(GridKey.Flow, flow, out result[5]))) return [];
        return result;
    }

    private static bool AutoFlowPrefix(ReadOnlySpan<char> text, out bool dense, out string tracks)
    {
        const StringComparison ignore = StringComparison.OrdinalIgnoreCase;
        dense = false;
        bool flow = false;
        while (!text.IsEmpty)
        {
            int end = text.IndexOfAny(Whitespace);
            if (end < 0) end = text.Length;
            var word = text[..end];
            if (!flow && word.Equals("auto-flow", ignore)) flow = true;
            else if (!dense && word.Equals("dense", ignore)) dense = true;
            else break;
            text = text[end..].TrimStart();
        }
        tracks = !flow || text.IsEmpty ? "auto" : text.ToString();
        return flow;
    }

    private static bool AreaRows(ReadOnlySpan<char> text, out string sizes, out string areas)
    {
        sizes = areas = "";
        var tracks = new StringBuilder();
        var names = new StringBuilder();
        int rows = 0;
        while (!text.IsEmpty)
        {
            if (++rows > GridStyle.MaxTracks) return false;
            if (!LineNames(ref text, tracks) || text.IsEmpty || text[0] is not ('\'' or '"')) return false;
            int quote = text[1..].IndexOf(text[0]);
            if (quote < 0) return false;
            if (names.Length > 0) names.Append(' ');
            names.Append(text[..(quote + 2)]);
            text = text[(quote + 2)..].TrimStart();
            int next = text.IndexOfAny('[', '\'', '"');
            if (next < 0) next = text.Length;
            var size = text[..next].TrimEnd();
            if (size.IsEmpty) size = "auto";
            var remaining = size;
            if (!GridTemplate.Track(ref remaining, out _) || !remaining.IsEmpty) return false;
            if (tracks.Length > 0) tracks.Append(' ');
            tracks.Append(size);
            text = text[next..];
            if (!LineNames(ref text, tracks)) return false;
        }
        if (tracks.Length > GridTemplate.MaxLength || names.Length > GridTemplate.MaxLength) return false;
        sizes = tracks.ToString();
        areas = names.ToString();
        return true;
    }

    // Adjacent [end] [start] blocks in the quoted syntax describe the same line.
    private static bool LineNames(ref ReadOnlySpan<char> text, StringBuilder tracks)
    {
        if (text.IsEmpty || text[0] != '[') return true;
        int end = text.IndexOf(']');
        if (end < 0) return false;
        int start = 0;
        if (tracks.Length > 0)
        {
            if (tracks[^1] == ']') { tracks.Length--; start = 1; }
            tracks.Append(' ');
        }
        tracks.Append(text[start..(end + 1)]);
        text = text[(end + 1)..].TrimStart();
        return true;
    }

    private static bool GridLonghand(GridKey key, string text, out GridValue value, CssCascade? owner = null)
    {
        value = default;
        if (text.Length == 0) return false;
        const StringComparison ignore = StringComparison.OrdinalIgnoreCase;
        object? data;
        switch (key)
        {
            case GridKey.FlexDirection or GridKey.FlexWrap or GridKey.FlexGrow or GridKey.FlexShrink or GridKey.FlexBasis:
                return FlexValue(key, text, out value);
            case GridKey.Columns or GridKey.Rows or GridKey.Areas:
                data = text.Equals("none", ignore) ? null : key == GridKey.Areas ? GridAreas.Parse(text) : GridTemplate.Parse(text);
                if (data == null && !text.Equals("none", ignore)) return false;
                break;
            case GridKey.AutoColumns or GridKey.AutoRows:
                if (text.Equals("auto", ignore)) { data = null; break; }
                data = GridTemplate.ParseAuto(text);
                if (data == null) return false;
                break;
            case GridKey.RowGap or GridKey.ColumnGap:
                if (text.Equals("normal", ignore)) data = default(GridBreadth);
                else if (!text.EndsWith("rem", ignore) && GridBreadth.Parse(text, out var gap) && gap.Fixed)
                    data = gap;
                else if (text.Contains('%') && text.StartsWith("calc(", ignore) && text.EndsWith(')'))
                {
                    // Keep a pure percentage until its axis has a definite basis.
                    var expression = text.ToLowerInvariant().AsSpan(5, text.Length - 6);
                    if (!Sum(ref expression, 0, out var term) || !expression.IsEmpty || term.Scalar ||
                        !term.PurePercent || !term.Valid) return false;
                    data = new GridBreadth(GridUnit.Fraction, Math.Max(0, term.Lengths.W));
                }
                else
                {
                    // Use the shared non-negative length parser for math and
                    // relative units, retaining the compiled formula until style resolution.
                    if (!Length(text.ToLowerInvariant(), Property.ColumnWidth, out var length, owner) ||
                        length.Unit == Unit.Auto) return false;
                    if (owner != null)
                    {
                        if (length.Unit == Unit.Cqi) owner.UsesContainers = owner._usesViewport = true;
                        if (length.Unit is >= Unit.Vw and <= Unit.Vmax) owner._usesViewport = true;
                    }
                    data = length.Unit == Unit.Em ? new GridBreadth(GridUnit.Em, length.Number) : length;
                }
                break;
            case GridKey.Flow:
                bool axis = false, column = false, dense = false;
                foreach (var range in text.AsSpan().SplitAny(Whitespace))
                {
                    var word = text.AsSpan()[range];
                    if (word.IsEmpty) continue;
                    if (!dense && word.Equals("dense", ignore)) dense = true;
                    else if (!axis && (word.Equals("row", ignore) || word.Equals("column", ignore)))
                    { axis = true; column = word.Equals("column", ignore); }
                    else return false;
                }
                if (!axis && !dense) return false;
                data = (column, dense);
                break;
            case GridKey.RowStart or GridKey.RowEnd or GridKey.ColumnStart or GridKey.ColumnEnd:
                if (!ParseLine(text, out var line)) return false;
                data = line;
                break;
            case GridKey.MinWidth or GridKey.MinHeight:
                if (text.Equals("auto", ignore)) data = false;
                else if (GridBreadth.Parse(text, out var min) && (min.Fixed || min.Unit == GridUnit.Fraction)) data = min.Value == 0;
                else return false;
                break;
            case GridKey.Order or GridKey.ZIndex:
                if (key == GridKey.ZIndex && text.Equals("auto", ignore)) data = null;
                else if (int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int number)) data = number;
                else return false;
                break;
            default:
                bool content = key is GridKey.AlignContent or GridKey.JustifyContent;
                GridAlign? align = text.ToLowerInvariant() switch
                {
                    "normal" => GridAlign.Normal,
                    "stretch" => GridAlign.Stretch,
                    "center" => GridAlign.Center,
                    "start" => GridAlign.Start,
                    "end" => GridAlign.End,
                    "flex-start" => GridAlign.FlexStart,
                    "flex-end" => GridAlign.FlexEnd,
                    "flow-start" when key == GridKey.AlignItems => GridAlign.FlexStart,
                    "flow-end" when key == GridKey.AlignItems => GridAlign.FlexEnd,
                    "self-start" when !content => GridAlign.Start,
                    "self-end" when !content => GridAlign.End,
                    "auto" when key is GridKey.AlignSelf or GridKey.JustifySelf => GridAlign.Auto,
                    "baseline" when key != GridKey.JustifyContent => GridAlign.Baseline,
                    "space-between" when content => GridAlign.SpaceBetween,
                    "space-around" when content => GridAlign.SpaceAround,
                    "space-evenly" when content => GridAlign.SpaceEvenly,
                    "left" when key is GridKey.JustifyItems or GridKey.JustifyContent or GridKey.JustifySelf => GridAlign.Start,
                    "right" when key is GridKey.JustifyItems or GridKey.JustifyContent or GridKey.JustifySelf => GridAlign.End,
                    _ => null
                };
                if (!align.HasValue) return false;
                data = align.Value;
                break;
        }
        value = new(key, text, data);
        return true;
    }

    private static bool ParseLine(ReadOnlySpan<char> text, out GridLine line)
    {
        line = default;
        if (text.Equals("auto", StringComparison.OrdinalIgnoreCase)) return true;
        int number = 0;
        string? name = null;
        bool span = false, spanLast = false;
        foreach (var range in text.SplitAny(Whitespace))
        {
            var part = text[range];
            if (part.IsEmpty) continue;
            if (spanLast) return false;
            if (!span && part.Equals("span", StringComparison.OrdinalIgnoreCase))
            {
                span = true;
                spanLast = number != 0 || name != null;
            }
            else if (number == 0 && int.TryParse(part, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n))
            {
                if (n is 0 or < -GridStyle.MaxTracks - 1 or > GridStyle.MaxTracks + 1) return false;
                number = n;
            }
            else if (name == null && GridTemplate.ValidName(part)) name = part.ToString();
            else return false;
        }
        if (name == null && number == 0 || span && (number < 0 || number > GridStyle.MaxTracks)) return false;
        line = new(span && number == 0 ? 1 : number, name, span);
        return true;
    }

    private static bool Number(ReadOnlySpan<char> s, out float n) =>
        float.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
            CultureInfo.InvariantCulture, out n) && float.IsFinite(n) && Math.Abs(n) <= 16_777_216;

    private static bool Integer(ReadOnlySpan<char> s, out int value) =>
        int.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);

    private List<ShadowEffect>? _shadowEffects;
    private List<(string Text, Declaration[] Layers)>? _boxShadowLists;

    private BoxShadow ComputedShadow(Declaration value, Color foreground)
    {
        // FractionX belongs to color expressions. FractionY stores a positive
        // effect index for one layer, or a negative index for a shadow list.
        if (value.FractionY >= 0) return Resolve(value, null);
        var layers = _boxShadowLists![-(int)value.FractionY - 1].Layers;
        BoxShadow result = Resolve(layers[^1], null);
        for (int i = layers.Length - 2; i >= 0; i--) result = Resolve(layers[i], result);
        return result;

        BoxShadow Resolve(Declaration layer, BoxShadow? behind)
        {
            var effect = layer.FractionY == 0 ? null : _shadowEffects![(int)layer.FractionY - 1];
            if (behind != null) effect = new(effect?.Blur ?? 0, effect?.Spread ?? 0, effect?.Inset == true, null, behind);
            return new(layer.Number, layer.Y, Ink(layer, foreground), true, effect);
        }
    }

    private static bool Shadow(ReadOnlySpan<char> s, CssCascade? owner, bool box, out Declaration result)
    {
        result = new() { Unit = Unit.CurrentColor };
        if (s is "none") { result.Unit = Unit.Initial; return true; }
        if (box && FindTopLevel(s, ",") < s.Length)
        {
            var lists = owner?._boxShadowLists;
            if (lists != null)
            {
                for (int i = 0; i < lists.Count; i++)
                    if (s.SequenceEqual(lists[i].Text)) { result.FractionY = -i - 1; return true; }
                if (lists.Count >= 512) return false;
            }
            Span<Declaration> layers = stackalloc Declaration[16];
            var rest = s;
            int length = 0;
            while (true)
            {
                int split = FindTopLevel(rest, ",");
                if (length == layers.Length || !ShadowLayer(rest[..split].Trim(), owner, true, out layers[length++])) return false;
                if (split == rest.Length) break;
                rest = rest[(split + 1)..];
            }
            if (owner != null)
            {
                (owner._boxShadowLists ??= []).Add((s.ToString(), layers[..length].ToArray()));
                result.FractionY = -owner._boxShadowLists.Count;
            }
            return true;
        }
        return ShadowLayer(s, owner, box, out result);
    }

    private static bool ShadowLayer(ReadOnlySpan<char> s, CssCascade? owner, bool box, out Declaration result)
    {
        result = new() { Unit = Unit.CurrentColor };
        Span<float> offsets = stackalloc float[4];
        offsets.Clear();
        bool colored = false, inset = false;
        int count = 0;
        while (!s.IsEmpty)
        {
            int end = FindTopLevel(s, Whitespace);
            var token = s[..end];
            s = s[end..].TrimStart();
            if (ShadowOffset(token, out var offset))
            {
                if (count == (box ? 4 : 3) || Math.Abs(offset) > 128 || count == 2 && offset is < 0 or > 64) return false;
                offsets[count++] = offset;
            }
            else if (box && !inset && token is "inset") inset = true;
            else if (!colored && ParseInk(token, owner, out result)) colored = true;
            else return false;
        }
        if (count < 2) return false;
        result.Number = offsets[0];
        result.Y = offsets[1];
        if (owner != null && (offsets[2] != 0 || offsets[3] != 0 || inset))
        {
            var effects = owner._shadowEffects ??= [];
            float blur = offsets[2], spread = offsets[3];
            int i = 0;
            for (; i < effects.Count; i++)
            {
                var effect = effects[i];
                if (effect.Blur == blur && effect.Spread == spread && effect.Inset == inset &&
                    (effect.TextFilter != null) == !box) break;
            }
            if (i == effects.Count)
            {
                if (i >= 512) return false;
                effects.Add(new(blur, spread, inset, box ? null :
                    new AwAUI.Graphics.Filter([AwAUI.Graphics.FilterOperation.Blur(blur * .5f)])));
            }
            result.FractionY = i + 1;
        }
        return true;
    }
    private static bool ShadowOffset(ReadOnlySpan<char> token, out float value)
    {
        bool pixels = token.EndsWith("px");
        if (pixels) token = token[..^2];
        return Number(token, out value) && (pixels || value == 0);
    }

    private static bool Length(ReadOnlySpan<char> s, Property key, out Declaration result, CssCascade? owner = null)
    {
        result = default;
        if (key is Property.Width or Property.Height && s.StartsWith("calc-size("))
            return CalculateSize(s, key, owner, out result);
        if (s is "none" && key is Property.MaxWidth or Property.MaxHeight) { result.Unit = Unit.Auto; return true; }
        if (key is Property.Width or Property.Height && s is "fit-content" or "min-content" or "max-content")
        {
            result.Unit = s switch { "fit-content" => Unit.FitContent, "min-content" => Unit.MinContent, _ => Unit.MaxContent };
            return true;
        }
        if (s is "auto" && key is Property.MinWidth or Property.MinHeight or Property.Width or Property.Height or Property.Left or Property.Top or Property.Right or Property.Bottom or Property.ColumnWidth or >= Property.MarginTop and <= Property.MarginLeft)
        {
            result.Unit = Unit.Auto;
            return true;
        }
        if (s is "normal" && key == Property.LineHeight)
        {
            result.Unit = Unit.Initial;
            return true;
        }
        if (s.StartsWith("calc(") || s.StartsWith("clamp(") || s.StartsWith("max(") || s.StartsWith("min("))
            return Expression(s, key, owner, out result);
        if (s.StartsWith("round(") && s.EndsWith(")"))
        {
            var args = s[6..^1];
            int comma = FindTopLevel(args, ",");
            var strategy = args[..comma].Trim();
            if (strategy is "nearest" or "up" or "down" or "to-zero" && comma < args.Length)
            {
                args = args[(comma+1)..].TrimStart();
                comma = FindTopLevel(args, ",");
            }
            if (comma >= args.Length || args.Contains('(') ||
                !Length(args[..comma].Trim(), Property.Left, out var amount) ||
                !Length(args[(comma+1)..].Trim(), Property.Left, out var interval) ||
                amount.Unit != interval.Unit || interval.Number <= 0) return false;
            result = amount;
            float quotient = amount.Number / interval.Number;
            result.Number = interval.Number * (strategy switch
            {
                "up" => MathF.Ceiling(quotient),
                "down" => MathF.Floor(quotient),
                "to-zero" => MathF.Truncate(quotient),
                _ => MathF.Floor(quotient + .5f)
            });
            return float.IsFinite(result.Number) && (result.Number >= 0 || key is >= Property.MarginTop and <= Property.MarginLeft or >= Property.Top and <= Property.Left);
        }
        float scale = 1;
        bool unitless = false;
        if (s.EndsWith("px")) s = s[..^2];
        else if (s.EndsWith("rlh")) { result.Unit = Unit.Rlh; s = s[..^3]; }
        else if (s.EndsWith("lh")) { result.Unit = Unit.Lh; s = s[..^2]; }
        else if (s.EndsWith("cap")) { result.Unit = Unit.Cap; s = s[..^3]; }
        else if (s.EndsWith("rem")) { result.Unit = Unit.Rem; s = s[..^3]; }
        else if (s.EndsWith("em")) { result.Unit = Unit.Em; s = s[..^2]; }
        else if (s.EndsWith("pt")) { scale = 96f / 72; s = s[..^2]; }
        else if (s.EndsWith("cqw") || s.EndsWith("cqi")) { result.Unit = Unit.Cqi; s = s[..^3]; }
        else if (ViewportUnit(ref s, out var unit)) result.Unit = unit;
        else if (s.EndsWith("%") && key is >= Property.MinWidth and <= Property.MaxHeight or >= Property.PaddingTop and <= Property.MarginLeft or Property.Width or Property.Height or Property.Left or Property.Top or Property.Right or Property.Bottom or Property.FontSize or Property.LineHeight or Property.TextIndent or Property.Vertical)
        {
            result.Unit = Unit.Fraction;
            s = s[..^1];
        }
        else if (key == Property.LineHeight) result.Unit = Unit.Multiple;
        else unitless = true;
        if (!Number(s, out float raw) || (unitless && raw != 0)) return false;
        if (raw < 0 && key is not (>= Property.MarginTop and <= Property.MarginLeft or Property.Left or Property.Top or Property.Right or Property.Bottom or Property.OutlineOffset or Property.LetterSpacing or Property.WordSpacing or Property.TextIndent or Property.Vertical)) return false;
        result.Number = result.Unit == Unit.Fraction ? raw / 100 : raw * scale;
        return true;
    }

    private static bool Weight(ReadOnlySpan<char> s, out float bold)
    {
        bold = 400;
        if (s is "normal" or "lighter") return true;
        if (s is "bold" or "bolder") { bold = 700; return true; }
        if (!Number(s, out float weight) || weight is < 1 or > 1000) return false;
        bold = weight;
        return true;
    }

    private static bool DecorationPattern(ReadOnlySpan<char> s, out float value)
    {
        value = s switch
        {
            "solid" => (int)TextDecorationStyle.Solid, "dashed" => (int)TextDecorationStyle.Dashed,
            "dotted" => (int)TextDecorationStyle.Dotted, "double" => (int)TextDecorationStyle.Double,
            "wavy" => (int)TextDecorationStyle.Wavy, _ => -1
        };
        return value >= 0;
    }

    private static bool Decoration(ReadOnlySpan<char> s, out float value)
    {
        value = 0;
        if (s is "none") return true;
        TextDecorationLine lines = default;
        foreach (var range in s.SplitAny(Whitespace))
        {
            if (s[range].IsEmpty) continue;
            var line = s[range] switch
            {
                "underline" => TextDecorationLine.Underline,
                "line-through" => TextDecorationLine.LineThrough,
                "overline" => TextDecorationLine.Overline,
                _ => TextDecorationLine.None
            };
            if (line == 0 || (lines & line) != 0) return false;
            lines |= line;
        }
        value = (int)lines;
        return lines != 0;
    }

    // Keep this deliberately bounded to generic families and common installed names.
    // Unknown names are skipped so a later supported family in the list can still win.
    private static GenericFamily Family(ReadOnlySpan<char> s)
    {
        foreach (var range in s.Split(','))
        {
            var family = s[range].Trim();
            if (family.Length >= 2 && family[0] is '\'' or '"' && family[^1] == family[0]) family = family[1..^1].Trim();
            switch (family)
            {
                case "monospace" or "ui-monospace": return GenericFamily.Monospace;
                case "courier new": return GenericFamily.CourierNew;
                case "serif": return GenericFamily.Serif;
                case "sans-serif": return GenericFamily.SansSerif;
                case "system-ui": return GenericFamily.System;
                case "arial": return GenericFamily.Arial;
                case "georgia": return GenericFamily.Georgia;
                case "tahoma": return GenericFamily.Tahoma;
                case "times new roman": return GenericFamily.TimesNewRoman;
                case "verdana": return GenericFamily.Verdana;
            }
        }
        return GenericFamily.Default;
    }

    private static bool Font(ReadOnlySpan<char> s, out Declaration size, out Declaration height, out Declaration weight,
        out Declaration style, out Declaration family, CssCascade? owner)
    {
        size = weight = style = family = default;
        weight.Number = 400;
        height = new() { Unit = Unit.Initial };
        while (!s.IsEmpty)
        {
            int end = FindTopLevel(s, Whitespace + "/");
            if (end == s.Length) return false;
            var token = s[..end];
            s = s[end..].TrimStart();
            if (token is "normal") continue;
            if (token is "italic" or "oblique")
            {
                style.Number = token is "italic" ? (int)FontStyle.Italic : (int)FontStyle.Oblique;
                continue;
            }
            if (Weight(token, out float bold)) { weight.Number = bold; continue; }
            if (!Length(token, Property.FontSize, out size, owner)) return false;
            if (Take(ref s, '/'))
            {
                s = s.TrimStart();
                end = s.IndexOfAny(Whitespace);
                if (end < 0 || !Length(s[..end], Property.LineHeight, out height)) return false;
                s = s[end..].TrimStart();
            }
            family.Number = (int)Family(s);
            family.Y = s.Length;
            return !s.IsEmpty;
        }
        return false;
    }

    private static bool ParseObjectPosition(ReadOnlySpan<char> s, ref Declaration value)
    {
        int split = FindTopLevel(s, Whitespace);
        var a = s[..split];
        var b = s[split..].Trim();
        if (b.IsEmpty) b = "center";
        if (a is "top" or "bottom" || b is "left" or "right")
        {
            var temp = a;
            a = b;
            b = temp;
        }
        return Parse(a, true, out value.FractionX, out value.Number) && Parse(b, false, out value.FractionY, out value.Y);

        static bool Parse(ReadOnlySpan<char> token, bool horizontal, out float fraction, out float offset)
        {
            offset = 0;
            fraction = token switch
            {
                "center" => .5f, "left" when horizontal => 0, "top" when !horizontal => 0,
                "right" when horizontal => 1, "bottom" when !horizontal => 1, _ => -1
            };
            if (fraction >= 0) return true;
            fraction = 0;
            if (token.EndsWith("%") && Number(token[..^1], out float percent))
            {
                fraction = Math.Clamp(percent / 100, -10000, 10000);
                return true;
            }
            return token is "0" || token.EndsWith("px") && Number(token[..^2], out offset);
        }
    }

    private static bool TransitionProperties(ReadOnlySpan<char> s, out float mask)
    {
        mask = 0;
        if (s is "none") return true;
        foreach (var range in s.Split(','))
        {
            var token = s[range].Trim();
            if (token is "opacity") mask = (int)mask | 1;
            else if (token is "transform" or "translate" or "scale" or "rotate") mask = (int)mask | 2;
            else if (token is "display") mask = (int)mask | 4;
            else if (token is "visibility") mask = (int)mask | 8;
            else if (token is "width") mask = (int)mask | 16;
            else if (token is "height") mask = (int)mask | 32;
            else if (token is "all") mask = CssTransitions.All;
            else return false;
        }
        return mask != 0;
    }

    private static bool TransitionCurve(ReadOnlySpan<char> token, CssCascade? owner, out float index)
    {
        index = 0;
        if (!CssEasing.Parse(token.ToString(), out var easing)) return false;
        if (owner == null) return true;
        int i = owner._easings.FindIndex(curve => curve.Text == easing.Text);
        if (i < 0)
        {
            if (owner._easings.Count >= 1024) return false;
            i = owner._easings.Count;
            owner._easings.Add(easing);
        }
        index = i;
        return true;
    }

    private static void ParseTransition(ReadOnlySpan<char> value, ulong rank, Unit wide, Span<Declaration> block, CssCascade? owner)
    {
        Span<float> entries = stackalloc float[128];
        entries.Clear();
        int discrete = 0;
        int length = 1;
        if (wide == Unit.Px)
        {
            for (int count = 0; ; count++)
            {
                if (count == 32) return;
                int comma = FindTopLevel(value, ",");
                var part = value[..comma].Trim();
                if (part.IsEmpty) return;
                int times = 0;
                bool hasCurve = false, property = false, behavior = false;
                float d = 0, wait = 0, timing = 0, properties = CssTransitions.All;
                while (!part.IsEmpty)
                {
                    int end = FindTopLevel(part, Whitespace);
                    var token = part[..end];
                    part = part[end..].TrimStart();
                    bool negative = token[0] == '-';
                    if (TransitionDuration(negative ? token[1..] : token, out float ms))
                    {
                        if (++times > 2 || times == 1 && negative) return;
                        if (times == 1) d = ms;
                        else wait = negative ? -ms : ms;
                    }
                    else if (!behavior && token is "normal" or "allow-discrete")
                    {
                        behavior = true;
                        if (token is "allow-discrete") discrete |= 1 << count;
                    }
                    else if (!property && TransitionProperties(token, out float flags))
                    {
                        if (flags == 0 && (count != 0 || comma != value.Length)) return;
                        properties = flags;
                        property = true;
                    }
                    else if (!hasCurve && TransitionCurve(token, owner, out timing)) hasCurve = true;
                    else return;
                }
                entries[count] = properties;
                entries[32 + count] = d;
                entries[64 + count] = wait;
                entries[96 + count] = timing;
                length = count + 1;
                if (comma == value.Length) break;
                value = value[(comma + 1)..];
            }
        }
        if (owner?._animationLists.Count > 8192) return;
        Put(block, Property.TransitionProperty, rank, TransitionValue(entries[..length], wide, owner));
        Put(block, Property.TransitionDuration, rank, TransitionValue(entries.Slice(32, length), wide, owner));
        Put(block, Property.TransitionDelay, rank, TransitionValue(entries.Slice(64, length), wide, owner));
        Put(block, Property.TransitionTiming, rank, TransitionValue(entries.Slice(96, length), wide, owner));
        if (wide != Unit.Px || discrete == 0) Put(block, Property.TransitionBehavior, rank, new() { Unit = wide });
        else ParseLayoutDeclaration("transition-behavior", string.Join(", ", Enumerable.Range(0, length)
            .Select(i => (discrete & (1 << i)) != 0 ? "allow-discrete" : "normal")), rank, block, owner);
    }

    private static Declaration TransitionValue(ReadOnlySpan<float> entries, Unit unit, CssCascade? owner)
    {
        Declaration value = new() { Number = entries[0], Unit = unit };
        if (entries.Length > 1 && owner != null)
        {
            for (int i = 0; i < owner._animationLists.Count; i++)
                if (entries.SequenceEqual(owner._animationLists[i])) { value.Y = i + 1; return value; }
            owner._animationLists.Add(entries.ToArray());
            value.Y = owner._animationLists.Count;
        }
        return value;
    }

    private static bool TransitionList(Property key, ReadOnlySpan<char> value, CssCascade? owner, out Declaration result)
    {
        result = default;
        Span<float> entries = stackalloc float[32];
        int count = 0;
        while (true)
        {
            if (count == entries.Length || owner?._animationLists.Count > 8192) return false;
            int end = FindTopLevel(value, ",");
            var part = value[..end].Trim();
            if (key == Property.TransitionProperty)
            {
                if (!TransitionProperties(part, out entries[count]) || entries[count] == 0 && (end < value.Length || count > 0)) return false;
            }
            else if (key == Property.TransitionTiming)
            {
                if (!TransitionCurve(part, owner, out entries[count])) return false;
            }
            else
            {
                bool negative = key == Property.TransitionDelay && part.StartsWith("-");
                if (!TransitionDuration(negative ? part[1..] : part, out entries[count])) return false;
                if (negative) entries[count] = -entries[count];
            }
            count++;
            if (end == value.Length) break;
            value = value[(end + 1)..];
        }
        result = TransitionValue(entries[..count], Unit.Px, owner);
        return true;
    }

    private static bool TransitionDuration(ReadOnlySpan<char> s, out float milliseconds, float maximum = 86400000)
    {
        milliseconds = 0;
        if (s.StartsWith("calc("))
        {
            if (!TimeExpression(s, out milliseconds)) return false;
        }
        else if (s.EndsWith("ms"))
        {
            if (!Number(s[..^2], out milliseconds)) return false;
        }
        else if (s.EndsWith("s"))
        {
            if (!Number(s[..^1], out float seconds)) return false;
            milliseconds = seconds * 1000;
        }
        else return false;
        if (!float.IsFinite(milliseconds) || milliseconds < 0 || milliseconds > maximum) return false;
        return true;
    }

    private readonly record struct TimeTerm(float Value, bool IsTime);

    private ref struct TimeParser(ReadOnlySpan<char> text)
    {
        private readonly ReadOnlySpan<char> _text = text;
        private int _position;

        public bool Parse(out float milliseconds)
        {
            milliseconds = 0;
            if (!Sum(out var result)) return false;
            SkipSpace();
            if (_position != _text.Length || !result.IsTime || !float.IsFinite(result.Value)) return false;
            milliseconds = result.Value;
            return true;
        }

        private bool Sum(out TimeTerm result)
        {
            if (!Product(out result)) return false;
            while (true)
            {
                SkipSpace();
                if (_position >= _text.Length || _text[_position] == ')') return true;
                char op = _text[_position];
                if (op is not ('+' or '-')) return false;
                _position++;
                if (!Product(out var right) || result.IsTime != right.IsTime) return false;
                float value = op == '+' ? result.Value + right.Value : result.Value - right.Value;
                if (!float.IsFinite(value)) return false;
                result = new(value, result.IsTime);
            }
        }

        private bool Product(out TimeTerm result)
        {
            if (!Atom(out result)) return false;
            while (true)
            {
                SkipSpace();
                if (_position >= _text.Length || _text[_position] is not ('*' or '/')) return true;
                char op = _text[_position++];
                if (!Atom(out var right)) return false;
                if (op == '*')
                {
                    if (result.IsTime && right.IsTime) return false;
                    result = new(result.Value * right.Value, result.IsTime || right.IsTime);
                }
                else
                {
                    if (right.IsTime || right.Value == 0) return false;
                    result = new(result.Value / right.Value, result.IsTime);
                }
                if (!float.IsFinite(result.Value)) return false;
            }
        }

        private bool Atom(out TimeTerm result)
        {
            result = default;
            SkipSpace();
            if (_position >= _text.Length) return false;
            float sign = 1;
            if (_text[_position] is '+' or '-')
            {
                if (_text[_position++] == '-') sign = -1;
                SkipSpace();
                if (_position >= _text.Length) return false;
            }
            if (_text[_position] == '(')
            {
                _position++;
                if (!Sum(out result)) return false;
                SkipSpace();
                if (_position >= _text.Length || _text[_position++] != ')') return false;
                result = new(result.Value * sign, result.IsTime);
                return float.IsFinite(result.Value);
            }

            int start = _position;
            while (_position < _text.Length)
            {
                char ch = _text[_position];
                if (char.IsWhiteSpace(ch) || ch is '*' or '/' or '(' or ')' or ',') break;
                if (ch is '+' or '-')
                {
                    if (_position == start || _text[_position - 1] is not ('e' or 'E')) break;
                }
                _position++;
            }
            if (start == _position) return false;
            var token = _text[start.._position];
            bool time = token.EndsWith("ms", StringComparison.Ordinal) || token.EndsWith("s", StringComparison.Ordinal);
            ReadOnlySpan<char> number = token;
            float scale = 1;
            if (token.EndsWith("ms", StringComparison.Ordinal)) number = token[..^2];
            else if (token.EndsWith("s", StringComparison.Ordinal)) { number = token[..^1]; scale = 1000; }
            if (!Number(number, out float value)) return false;
            result = new(value * scale * sign, time);
            return float.IsFinite(result.Value);
        }

        private void SkipSpace()
        {
            while (_position < _text.Length && char.IsWhiteSpace(_text[_position])) _position++;
        }
    }

    private static bool TimeExpression(ReadOnlySpan<char> source, out float milliseconds)
    {
        milliseconds = 0;
        if (source.Length is < 7 or > 512 || !source.StartsWith("calc(") || source[^1] != ')') return false;
        var parser = new TimeParser(source[5..^1]);
        return parser.Parse(out milliseconds);
    }

    private static bool Channel(ReadOnlySpan<char> s, float max, out float n)
    {
        if (s.EndsWith("%")) { s = s[..^1]; max = 100; }
        if (!Number(s, out n)) return false;
        n = Math.Clamp(n / max, 0, 1);
        return true;
    }

    private static bool TryColor(ReadOnlySpan<char> s, out Color color, Color? current = null, DocumentColors? colors = null)
    {
        bool usesScheme = false;
        return TryColor(s, out color, current, colors ?? DocumentColors.Default(false), 0, ref usesScheme);
    }

    // A system keyword nested in a function makes the entire declaration depend on the used color scheme.
    private static bool TryColor(ReadOnlySpan<char> s, out Color color, Color? current, DocumentColors colors, int depth, ref bool usesScheme)
    {
        color = default;
        if (depth > 12) return false;
        if (s.StartsWith("light-dark(") && s.EndsWith(")"))
        {
            usesScheme = true;
            var pair = s[11..^1];
            int split = FindTopLevel(pair, ",");
            if (split == pair.Length || !TryColor(pair[..split].Trim(), out var light, current, colors, depth + 1, ref usesScheme) ||
                !TryColor(pair[(split + 1)..].Trim(), out var night, current, colors, depth + 1, ref usesScheme)) return false;
            color = colors.Dark ? night : light;
            return true;
        }
        if (s.StartsWith("oklch(from ") || s.StartsWith("oklab(from ") || s.StartsWith("rgb(from "))
            return RelativeColor(s, depth, current, colors, out color, ref usesScheme);
        if (s.StartsWith("oklab(") || s.StartsWith("oklch(") || s.StartsWith("lab(") || s.StartsWith("lch("))
            return LabColor(s, out color);
        if (s.StartsWith("hwb(")) return HwbColor(s, out color);
        if (s.StartsWith("color(")) return ColorFunction(s, out color);
        if (s is "currentcolor" && current.HasValue) { color = current.Value; return true; }
        if (s.StartsWith("color-mix(")) return MixColors(s, depth, out color, current, colors, ref usesScheme);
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
            "black" => 0,
            "white" => 0xffffff,
            "red" => 0xff0000,
            "green" => 0x008000,
            "blue" => 0x0000ff,
            "yellow" => 0xffff00,
            "aqua" or "cyan" => 0x00ffff,
            "fuchsia" or "magenta" => 0xff00ff,
            "silver" => 0xc0c0c0,
            "gray" or "grey" => 0x808080,
            "lime" => 0x00ff00,
            "olive" => 0x808000,
            "purple" => 0x800080,
            "teal" => 0x008080,
            "maroon" => 0x800000,
            "navy" => 0x000080,
            "orange" => 0xffa500,
            "pink" => 0xffc0cb,
            "gold" => 0xffd700,
            "rebeccapurple" => 0x663399,
            "lightgray" or "lightgrey" => 0xd3d3d3,
            "darkgray" or "darkgrey" => 0xa9a9a9,
            _ => -1
        };
        if (rgb < 0)
        {
            switch (s)
            {
                case "canvas": color = colors.Canvas; break;
                case "canvastext": color = colors.CanvasText; break;
                case "graytext": color = colors.GrayText; break;
                case "buttonborder": color = colors.ButtonBorder; break;
                case "linktext": color = colors.LinkText; break;
                default: return false;
            }
            usesScheme = true;
            return true;
        }
        color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        return true;
    }
}
