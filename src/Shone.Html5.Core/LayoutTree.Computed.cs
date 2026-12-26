using System.Globalization;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Text;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    private static string NumberText(float value) => value.ToString("0.######", CultureInfo.InvariantCulture);
    private static string Pixels(float value) => NumberText(value) + "px";
    private static string GapText(GridBreadth gap, float font) => gap.Unit switch
    {
        GridUnit.Fraction => NumberText(gap.Value * 100) + "%",
        GridUnit.Px or GridUnit.Em => Pixels(gap.Pixels(font).Value),
        _ => "normal"
    };

    private static string InsetsText(in BoxStyle style)
    {
        var flow = style.Flow;
        var options = style.Options;
        string top = options?.Get("top") ?? Dimension(flow?.Top ?? default);
        string right = options?.Get("right") ?? Dimension(flow?.Right ?? default);
        string bottom = options?.Get("bottom") ?? Dimension(flow?.Bottom ?? default);
        string left = options?.Get("left") ?? Dimension(flow?.Left ?? default);
        if (right != left) return $"{top} {right} {bottom} {left}";
        if (top != bottom) return $"{top} {right} {bottom}";
        return top == right ? top : $"{top} {right}";
    }
    private static string AnimationValues(CssAnimation? item, Func<CssAnimation, string> value, string initial)
    {
        if (item == null) return initial;
        if (item.Next == null) return value(item);
        var result = new System.Text.StringBuilder();
        for (; item != null; item = item.Next)
        {
            if (result.Length > 0) result.Append(", ");
            result.Append(value(item));
        }
        return result.ToString();
    }

    private static string ClipText(CssClip? shape)
    {
        if (shape == null) return "none";
        if (shape.Ellipse)
        {
            string radius = Dimension(shape.Right, "closest-side");
            if (!shape.Circle) radius += " " + Dimension(shape.Bottom, "closest-side");
            return (shape.Circle ? "circle(" : "ellipse(") + radius + " at " + Dimension(shape.Left) + " " + Dimension(shape.Top) + ")";
        }
        string edges = Dimension(shape.Top);
        if (shape.Right != shape.Left || shape.Top != shape.Bottom || shape.Right != shape.Top) edges += " " + Dimension(shape.Right);
        if (shape.Right != shape.Left || shape.Top != shape.Bottom) edges += " " + Dimension(shape.Bottom);
        if (shape.Right != shape.Left) edges += " " + Dimension(shape.Left);
        if (shape.Radius.Value != 0 || shape.Radius.Offset != 0) edges += " round " + Dimension(shape.Radius);
        return "inset(" + edges + ")";
    }

    private string FilterText(int id, Filter? filter)
    {
        if (filter == null || filter.IsEmpty) return "none";
        if (CascadeAt(id).FilterText(filter) is { } text) return text;
        return string.Join(" ", filter.Operations.Select(op => op switch
        {
            BlurFilterOperation blur => "blur(" + Pixels(blur.StdDeviationX) + ")",
            DropShadowFilterOperation shadow => $"drop-shadow({CssColor(shadow.Color)} {Pixels(shadow.OffsetX)} {Pixels(shadow.OffsetY)} {Pixels(shadow.StdDeviationX)})",
            ColorMatrixFilterOperation matrix when matrix.Matrix[18] != 1 => "opacity(" + NumberText(matrix.Matrix[18]) + ")",
            ColorMatrixFilterOperation matrix when matrix.Matrix[0] == matrix.Matrix[6] && matrix.Matrix[6] == matrix.Matrix[12] &&
                matrix.Matrix[1] == 0 && matrix.Matrix[4] == 0 => "brightness(" + NumberText(matrix.Matrix[0]) + ")",
            _ => "none"
        }));
    }
    private static string Dimension(BoxSize size, string fallback = "auto") => size.Unit switch
    {
        SizeUnit.Pixels => Pixels(size.Value),
        SizeUnit.MaxContent => "max-content", SizeUnit.MinContent => "min-content", SizeUnit.FitContent => "fit-content",
        SizeUnit.Fraction when size.Offset == 0 => NumberText(size.Value * 100) + "%",
        SizeUnit.Fraction => $"calc({NumberText(size.Value * 100)}% {(size.Offset < 0 ? "-" : "+")} {Pixels(Math.Abs(size.Offset))})",
        _ => fallback
    };

    private static string CssColor(Color color) => CssCascade.ColorText(color);
    private static string CssBoxShadow(BoxShadow shadow)
    {
        if (!shadow.Enabled) return "none";
        string text = $"{CssColor(shadow.Color)} {Pixels(shadow.X)} {Pixels(shadow.Y)} {Pixels(shadow.Effect?.Blur ?? 0)} {Pixels(shadow.Effect?.Spread ?? 0)}{(shadow.Effect?.Inset == true ? " inset" : "")}";
        return shadow.Effect?.Behind is { } behind ? text + ", " + CssBoxShadow(behind) : text;
    }

    private static string DisplayName(BoxDisplay display) => display switch
    {
        BoxDisplay.InlineFlex => "inline-flex", BoxDisplay.InlineGrid => "inline-grid",
        BoxDisplay.InlineBlock => "inline-block", BoxDisplay.FlowRoot => "flow-root",
        BoxDisplay.ColumnGroup => "table-column-group", BoxDisplay.RowGroup => "table-row-group",
        BoxDisplay.HeaderGroup => "table-header-group", BoxDisplay.FooterGroup => "table-footer-group",
        BoxDisplay.Cell => "table-cell", BoxDisplay.Caption => "table-caption",
        BoxDisplay.Row => "table-row", BoxDisplay.Column => "table-column",
        _ => display.ToString().ToLowerInvariant()
    };

    private static string TrackText(float[]? sizes) =>
        sizes is { Length: > 0 } ? string.Join(" ", sizes.Select(Pixels)) : "none";

    private CssCascade CascadeAt(int id) => _dom.HasShadow ? _scopes.GetValueOrDefault(_dom.ShadowScope(id), _css) : _css;

    internal string ComputedValue(int id, string name) => ComputedValue(id, name, 0);

    private static string BackgroundOffset(CssBackdrop? image,bool x)
    {
        var p=image?.Position??default;
        float n=x?p.X:p.Y;
        return n==0 ? NumberText(100*(x?p.Fx:p.Fy))+"%" : Pixels(n);
    }
    private static string BackgroundExtent(BackgroundSize size)
    {
        return size.Fit switch
        {
            ObjectFit.Cover=>"cover",
            ObjectFit.Contain=>"contain",
            ObjectFit.None=>Part(size.Width,size.RelativeX)+(size.Height<0?"":" "+Part(size.Height,size.RelativeY)),
            _=>"auto"
        };
        static string Part(float value,bool percent)=>value<0?"auto":percent?NumberText(value)+"%":Pixels(value);
    }

    internal string ComputedPseudoValue(int id, string name, string selector)
    {
        var target = CssCascade.ParsePseudo(selector, out string? argument);
        if (target is CssCascade.PseudoTarget.Invalid or CssCascade.PseudoTarget.Part or CssCascade.PseudoTarget.Slotted) return "";
        return ComputedValue(id, name, (int)target, argument);
    }

    internal string ComputedValue(int id, string name, int pseudo, string? argument = null)
    {
        if (!_dom.IsElement(id)) return "";
        Ensure(true);
        if (id >= _boxes.Length || !InViewportTree(id))
            return CssCascade.GetProperty(_dom.Attribute(id, "style"), name) ?? "";
        if (name is "width" or "height" or "transform") RealizeAncestors(id);
        ref readonly var box = ref _boxes[id];
        var s = box.Style;
        string? content = null;
        CssVariableEnvironment? env = null;
        PseudoBox? pseudoBox = null;
        if (pseudo > 2)
        {
            var data = CascadeAt(id).ResolvePseudo(id, (CssCascade.PseudoTarget)pseudo, s, argument);
            (s, content, env) = (data.Style, data.Content, data.Variables);
            if (name == "content" && data.ContentSet && content == null) return "none";
        }
        else if (pseudo != 0)
        {
            s = CascadeAt(id).PseudoStyle(id, pseudo == 1, s, out content, out env);
            if (_generatedBoxes.TryGetValue((id, pseudo == 1), out pseudoBox)) s = pseudoBox.Style;
        }
        if (name == "content") return content == null ? "normal" :
            "\"" + content.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        if (name.StartsWith("--", StringComparison.Ordinal))
        {
            if (pseudo == 0) env = CascadeAt(id).EnvironmentAt(id);
            return name == "--" ? env == null ? "" : string.Join('\n', env.Names) : env?.Get(name) ?? "";
        }
        var edges = s.Flow?.Edges;
        float t = edges?.Top ?? 0, r = edges?.Right ?? 0, b = edges?.Bottom ?? 0, l = edges?.Left ?? 0;
        bool measured = (pseudo == 0 || pseudoBox != null) && box.Measured && s.Display != BoxDisplay.None;
        var rect = pseudo == 0 ? box.Local : pseudoBox != null ? PseudoRect(pseudoBox, box.Local) : default;
        var matrix = s.Transform.Resolve(rect);
        if (name != "text-indent" && s.Visual?.Get(name) is { } visual) return visual;
        if (s.Options?.Get(name) is { } specified) return specified;
        if (name is "inset-inline" or "inset-block" or "inset-inline-start" or "inset-inline-end" or
            "inset-block-start" or "inset-block-end")
        {
            bool inline = name.StartsWith("inset-inline", StringComparison.Ordinal);
            string start = CssCascade.LogicalInsetValue(s, inline, false, static size => Dimension(size));
            string end = CssCascade.LogicalInsetValue(s, inline, true, static size => Dimension(size));
            return name.EndsWith("-end", StringComparison.Ordinal) ? end :
                name.EndsWith("-start", StringComparison.Ordinal) || start == end ? start : start + " " + end;
        }
        return name switch
        {
            "display" => s.Ruby ? "ruby" : s.RubyText ? "ruby-text" : DisplayName(s.Display),
            "position" => s.Flow is { FixedOwner: >= 0 } ? "fixed" : Position(s).ToString().ToLowerInvariant(),
            "direction" => "ltr",
            "anchor-name" or "position-area" => "none",
            "position-anchor" => "auto",
            "pointer-events" => s.IgnorePointer ? "none" : "auto",
            "container-name" => s.ContainerName ?? "none",
            "container-type" => s.ContainerScroll ? "scroll-state" : s.ContainerInline ? "inline-size" : "normal",
            "scroll-behavior" or "overscroll-behavior" or "user-select" or "touch-action" => "auto",
            "content-visibility" => "visible",
            "scroll-snap-type" or "scroll-snap-align" or "contain" or "contain-intrinsic-size" or "margin-trim" or "view-transition-name" => "none",
            "scroll-padding" or "scroll-padding-top" or "scroll-padding-right" or "scroll-padding-bottom" or "scroll-padding-left" or
                "scrollbar-color" or "scrollbar-width" or "scrollbar-gutter" or "will-change" or "forced-color-adjust" or "accent-color" => "auto",
            "scroll-margin" or "scroll-margin-top" or "scroll-margin-right" or "scroll-margin-bottom" or "scroll-margin-left" => "0px",
            "field-sizing" => "fixed",
            "color-scheme" => "normal",
            "caret-color" => CssColor(s.Foreground),
            "zoom" => "1",
            "appearance" => _dom.Tag(id) is "input" or "button" or "select" or "textarea" or "progress" or "meter" ? "auto" : "none",
            "aspect-ratio" => s.AspectRatio > 0 ? NumberText(s.Ratio.Numerator) + " / " + NumberText(s.Ratio.Denominator) : "auto",
            "inset" => InsetsText(s),
            "reading-flow" => "normal",
            "visibility" => s.Invisible ? "hidden" : "visible",
            "object-fit" => s.Fit == ObjectFit.ScaleDown ? "scale-down" : s.Fit.ToString().ToLowerInvariant(),
            "object-position" => (s.Placement.X != 0 ? Pixels(s.Placement.X) : NumberText(s.Placement.Fx * 100) + "%") + " " +
                                 (s.Placement.Y != 0 ? Pixels(s.Placement.Y) : NumberText(s.Placement.Fy * 100) + "%"),
            "box-sizing" => s.BorderBox ? "border-box" : "content-box",
            "width" => measured ? Pixels(Math.Max(0, rect.Width - (s.BorderBox ? 0 : s.PaddingLeft + s.PaddingRight))) : Dimension(s.WidthSize),
            "height" => measured ? Pixels(Math.Max(0, rect.Height - (s.BorderBox ? 0 : s.PaddingTop + s.PaddingBottom))) : Dimension(s.HeightSize),
            "min-width" => Dimension(s.MinWidthSize), "max-width" => Dimension(s.MaxWidthSize, "none"),
            "min-height" => Dimension(s.MinHeightSize), "max-height" => Dimension(s.MaxHeightSize, "none"),
            "top" => Dimension(s.Flow?.Top ?? default), "left" => Dimension(s.Flow?.Left ?? default),
            "right" => Dimension(s.Flow?.Right ?? default), "bottom" => Dimension(s.Flow?.Bottom ?? default),
            "padding-top" => Pixels(s.PaddingTop - t * (edges?.InsetScale ?? 1)), "padding-right" => Pixels(s.PaddingRight - r * (edges?.InsetScale ?? 1)),
            "padding-bottom" => Pixels(s.PaddingBottom - b * (edges?.InsetScale ?? 1)), "padding-left" => Pixels(s.PaddingLeft - l * (edges?.InsetScale ?? 1)),
            "margin-top" => Pixels(s.MarginTop), "margin-right" => Pixels(s.MarginRight),
            "margin-bottom" => Pixels(s.MarginBottom), "margin-left" => Pixels(s.MarginLeft),
            "border-top-width" => Pixels(t), "border-right-width" => Pixels(r),
            "border-bottom-width" => Pixels(b), "border-left-width" => Pixels(l),
            "border-color" or "border-top-color" => CssColor(edges?.Ink ?? s.Foreground),
            "border-right-color" => CssColor(edges?.RightInk ?? s.Foreground),
            "border-bottom-color" => CssColor(edges?.BottomInk ?? s.Foreground),
            "border-left-color" => CssColor(edges?.LeftInk ?? s.Foreground),
            "outline-color" => CssColor(s.OutlineColor), "outline-width" => Pixels(s.OutlineWidth),
            "outline-style" => s.OutlineStyle.ToString().ToLowerInvariant(),
            "outline-offset" => Pixels(s.OutlineOffset),
            "text-decoration-color" => CssColor(s.DecorationColor),
            "text-decoration-style" => s.DecorationStyle.ToString().ToLowerInvariant(),
            "letter-spacing" => s.LetterSpacing == 0 ? "normal" : Pixels(s.LetterSpacing),
            "word-spacing" => s.WordSpacing == 0 ? "normal" : Pixels(s.WordSpacing),
            "box-shadow" => CssBoxShadow(s.Shadow),
            "text-shadow" => s.TextShadow.Enabled ? $"{CssColor(s.TextShadow.Color)} {Pixels(s.TextShadow.X)} {Pixels(s.TextShadow.Y)} {Pixels(s.TextShadow.Effect?.Blur ?? 0)}" : "none",
            "color" => CssColor(s.Foreground), "background-color" => CssColor(s.Background),
            "background-image" when s.Backdrop is {} picture => picture.ImageText(),
            "background-image" => s.ImageStack?.ComputedText ?? s.Image?.ComputedText ?? "none",
            "background-position-x"=>BackgroundOffset(s.Backdrop,true),
            "background-position-y"=>BackgroundOffset(s.Backdrop,false),
            "background-position"=>BackgroundOffset(s.Backdrop,true)+" "+BackgroundOffset(s.Backdrop,false),
            "background-repeat"=>s.Backdrop?.Repeat switch
            {
                BackgroundRepeat.None=>"no-repeat",BackgroundRepeat.StopX=>"repeat-y",
                BackgroundRepeat.StopY=>"repeat-x",_=>"repeat"
            },
            "background-size"=>BackgroundExtent(s.Backdrop?.Size??default),
            "opacity" => NumberText(s.Opacity),
            "clip-path" => ClipText(s.ClipPath),
            "offset-path" => s.Motion?.Path is not { } path ? "none" : path.PathData != null ?
                $"path(\"{path.PathData}\")" : path.Shape == null ? "border-box" : ClipText(path.Shape),
            "offset-distance" => Dimension(s.Motion?.Distance ?? default, "0px"),
            "offset-anchor" => s.Motion is not { } anchored || anchored.Anchor == ObjectPlacement.Center ? "auto" :
                (anchored.Anchor.X != 0 ? Pixels(anchored.Anchor.X) : NumberText(anchored.Anchor.Fx * 100) + "%") + " " +
                (anchored.Anchor.Y != 0 ? Pixels(anchored.Anchor.Y) : NumberText(anchored.Anchor.Fy * 100) + "%"),
            "offset-rotate" => s.Motion is not { } motion ? "auto" :
                (motion.AutoRotate ? "auto " : "") + NumberText(motion.Angle * (180 / MathF.PI)) + "deg",
            "border-radius" or "border-top-left-radius" or "border-bottom-left-radius" or "border-top-right-radius" or "border-bottom-right-radius"
                => Dimension(s.Radius, "0px"),
            "border-top-style" => edges?.Hidden(0) == true ? "hidden" : BorderStyleName(edges?.TopStyle ?? 0),
            "border-right-style" => edges?.Hidden(1) == true ? "hidden" : BorderStyleName(edges?.RightStyle ?? 0),
            "border-bottom-style" => edges?.Hidden(2) == true ? "hidden" : BorderStyleName(edges?.BottomStyle ?? 0),
            "border-left-style" => edges?.Hidden(3) == true ? "hidden" : BorderStyleName(edges?.LeftStyle ?? 0),
            "filter" => FilterText(id, s.Filter),
            "mask-image" or "mask" => s.MaskStack?.ComputedText ?? s.Mask?.ComputedText ?? "none",
            "mask-composite" => "add",
            "mix-blend-mode" or "background-blend-mode" or "font-variant-numeric" or "font-variation-settings" or
                "font-feature-settings" or "font-palette" or "paint-order" or "initial-letter" => "normal",
            "isolation" or "font-optical-sizing" or "image-rendering" or "text-underline-offset" or
                "text-decoration-thickness" or "text-decoration-skip-ink" or "text-wrap-style" => "auto",
            "text-box-trim" or "line-clamp" or "-webkit-line-clamp" or "text-emphasis-style" or "text-emphasis" or
                "font-size-adjust" or "shape-outside" => "none",
            "writing-mode" => "horizontal-tb",
            "text-orientation" => "mixed",
            "text-overflow" => "clip",
            "text-transform" => "none",
            "tab-size" => "8",
            "hyphens" => "manual",
            "background-clip" or "-webkit-background-clip" => "border-box",
            "color-interpolation-filters" => "linearRGB",
            "backdrop-filter" => FilterText(id, s.BackdropFilter),
            "z-index" => s.Grid?.ZIndex?.ToString(CultureInfo.InvariantCulture) ?? "auto",
            "align-items" => s.Grid?.AlignItems switch
            {
                GridAlign.FlexStart => "flow-start", GridAlign.FlexEnd => "flow-end",
                GridAlign.Start => "start", GridAlign.End => "end", GridAlign.Baseline => "baseline",
                GridAlign.Center => "center", GridAlign.Stretch => "stretch", _ => "normal"
            },
            "border-collapse" => s.Collapse ? "collapse" : "separate",
            "border-spacing" => s.SpacingX == s.SpacingY ? Pixels(s.SpacingX) : Pixels(s.SpacingX) + " " + Pixels(s.SpacingY),
            "transform" when s.HasTransform && s.Transform.Spatial != null => Matrix3DText(s.Transform, rect),
            "transform" => !s.HasTransform ? "none" : $"matrix({NumberText(matrix.M11)}, {NumberText(matrix.M12)}, {NumberText(matrix.M21)}, {NumberText(matrix.M22)}, {NumberText(matrix.M31)}, {NumberText(matrix.M32)})",
            "transform-origin" => Pixels(s.TransformOrigin.X + rect.Width * s.TransformOrigin.Fx) + " " +
                Pixels(s.TransformOrigin.Y + rect.Height * s.TransformOrigin.Fy),
            "overflow" when s.OverflowX != s.OverflowY => $"{s.OverflowX} {s.OverflowY}".ToLowerInvariant(),
            "overflow" or "overflow-x" => s.OverflowX.ToString().ToLowerInvariant(),
            "overflow-y" => s.OverflowY.ToString().ToLowerInvariant(),
            "gap" or "grid-gap" when s.Grid is { } grid && grid.RowGap != grid.ColumnGap =>
                GapText(grid.RowGap, s.FontSize) + " " + GapText(grid.ColumnGap, s.FontSize),
            "gap" or "grid-gap" or "row-gap" or "grid-row-gap" => GapText(s.Grid?.RowGap ?? default, s.FontSize),
            "column-gap" or "grid-column-gap" => GapText(s.Grid?.ColumnGap ?? default, s.FontSize),
            "grid-template-columns" => pseudo != 0 ? "none" : s.Grid?.Columns?.Keyword ?? TrackText((box.Flow as GridFlow)?.ColumnSizes),
            "grid-template-rows" => pseudo != 0 ? "none" : s.Grid?.Rows?.Keyword ?? TrackText((box.Flow as GridFlow)?.RowSizes),
            "font-size" => Pixels(s.FontSize), "line-height" => Pixels(s.LineHeight),
            "font-weight" => s.FontWeight.ToString(CultureInfo.InvariantCulture),
            // UA monospace defaults (notably pre/code/kbd/samp) must remain visible
            // even if an inherited or stale concrete font list is attached to the box.
            "font-family" => s.Family == GenericFamily.Monospace ? "monospace" : s.FontList?.Source ?? s.Family switch
            {
                GenericFamily.Default or GenericFamily.SansSerif => "sans-serif", GenericFamily.Serif => "serif",
                GenericFamily.Monospace => "monospace", GenericFamily.System => "system-ui",
                GenericFamily.TimesNewRoman => "\"Times New Roman\"", GenericFamily.CourierNew => "\"Courier New\"",
                _ => s.Family.ToString()
            },
            "font-style" => s.FontStyle.ToString().ToLowerInvariant(),
            "text-align" => s.Align.ToString().ToLowerInvariant(),
            "resize" => s.Resize.ToString().ToLowerInvariant(),
            "list-style-type" => s.Marker switch
            {
                MarkerType.LowerAlpha => "lower-alpha", MarkerType.UpperAlpha => "upper-alpha",
                MarkerType.LowerRoman => "lower-roman", MarkerType.UpperRoman => "upper-roman",
                MarkerType.DisclosureOpen => "disclosure-open", MarkerType.DisclosureClosed => "disclosure-closed",
                _ => s.Marker.ToString().ToLowerInvariant()
            },
            "text-indent" => Dimension(s.TextIndent, "0px") + (s.Visual?.Get(name) is { } flags ? " " + flags : ""),
            "vertical-align" => s.Vertical switch
            {
                CellAlign.Length => Dimension(s.VerticalOffset, "0px"),
                CellAlign.TextTop => "text-top", CellAlign.TextBottom => "text-bottom",
                _ => s.Vertical.ToString().ToLowerInvariant()
            },
            "word-break" => s.WordBreak switch
            {
                CssWordBreak.BreakAll => "break-all", CssWordBreak.KeepAll => "keep-all",
                CssWordBreak.BreakWord => "break-word", CssWordBreak.AutoPhrase => "auto-phrase", _ => "normal"
            },
            "overflow-wrap" or "word-wrap" => s.OverflowWrap switch
            {
                OverflowWrap.Anywhere => "anywhere", OverflowWrap.BreakWord => "break-word", _ => "normal"
            },
            "text-decoration-line" or "text-decoration" => s.Decoration.ToString().ToLowerInvariant().Replace("linethrough","line-through").Replace(", "," "),
            "white-space" => s.WhiteSpace switch
            {
                WhiteSpace.PreLine => "pre-line", WhiteSpace.PreWrap => "pre-wrap", WhiteSpace.BreakSpaces => "break-spaces",
                _ => s.WhiteSpace.ToString().ToLowerInvariant()
            },
            "animation-name" => AnimationValues(s.Animation, static a => a.Name, "none"),
            "animation-duration" => AnimationValues(s.Animation, static a => NumberText(a.Duration / 1000) + "s", "0s"),
            "animation-delay" => AnimationValues(s.Animation, static a => NumberText(a.Delay / 1000) + "s", "0s"),
            "animation-timing-function" => AnimationValues(s.Animation, static a => a.Curve?.Text ?? "ease", "ease"),
            "animation-iteration-count" => AnimationValues(s.Animation, static a => float.IsFinite(a.Iterations) ? NumberText(a.Iterations) : "infinite", "1"),
            "animation-play-state" => AnimationValues(s.Animation, static a => a.Paused ? "paused" : "running", "running"),
            "animation-direction" => AnimationValues(s.Animation, static a => a.Direction switch
                { CssDirection.AlternateReverse => "alternate-reverse", _ => a.Direction.ToString().ToLowerInvariant() }, "normal"),
            "animation-fill-mode" => AnimationValues(s.Animation, static a => a.Fill switch
                { 1 => "forwards", 2 => "backwards", 3 => "both", _ => "none" }, "none"),
            "transition-duration" => s.Transitions is not { } d ? "0s" : string.Join(", ", d.Duration.Select(v => NumberText(v / 1000) + "s")),
            "transition-delay" => s.Transitions is not { } wait ? "0s" : string.Join(", ", wait.Delay.Select(v => NumberText(v / 1000) + "s")),
            "transition-timing-function" => s.Transitions is not { } timing ? "ease" : string.Join(", ", timing.Curves.Select(v => v.Text)),
            "transition-property" => s.Transitions is not { } props ? "all" : string.Join(", ", props.Properties.Select(v =>
                v switch { 0 => "none", 1 => "opacity", 2 => "transform", 4 => "display",
                    8 => "visibility", 16 => "width", 32 => "height", _ => "all" })),
            "transition-behavior" or "animation-range" => "normal",
            "animation-composition" => "replace",
            "animation-timeline" => "auto",
            "interpolate-size" => "numeric-only",
            _ => pseudo != 0 ? "" : CssCascade.GetProperty(_dom.Attribute(id, "style"), name) ?? ""
        };
    }

    private static string Matrix3DText(CssTransform transform, Rect rect)
    {
        var matrix = transform.Full;
        var shift = transform.Width * rect.Width + transform.Height * rect.Height;
        matrix.M41 += shift.X;
        matrix.M42 += shift.Y;
        string[] entries = new string[16];
        for (int i = 0; i < entries.Length; i++) entries[i] = NumberText(matrix[i / 4, i % 4]);
        return "matrix3d(" + string.Join(", ", entries) + ")";
    }

    private static string BorderStyleName(byte style) => style switch
    {
        1 => "solid", 2 => "dashed", 3 => "dotted", 4 => "double",
        5 => "groove", 6 => "ridge", 7 => "inset", 8 => "outset", _ => "none"
    };

    internal int OffsetMetric(int id, int kind)
    {
        Ensure(true);
        if (id >= _boxes.Length || !InViewportTree(id) || _boxes[id].Style.Display == BoxDisplay.None)
            return kind == 0 ? -1 : 0;
        RealizeAncestors(id);
        var edge = _boxes[id].Style.Flow?.Edges;
        if (kind >= 3) return (int)MathF.Round((kind == 3 ? edge?.Left : edge?.Top) ?? 0);
        int parent = -1;
        if (id != _body && id != _html && !_boxes[id].Style.Fixed)
            for (int p = _dom.FlatParent(id); p > 0; p = _dom.FlatParent(p))
                if (p == _body || Position(_boxes[p].Style) != BoxPosition.Static || _boxes[p].Style.HasTransform ||
                    Position(_boxes[id].Style) == BoxPosition.Static && _dom.Tag(p) is "table" or "td" or "th")
                { parent = p; break; }
        if (kind == 0) return parent;
        if (id == _body || id == _html) return 0;
        var a = Bounds(id);
        var origin = parent > 0 ? Bounds(parent) : default;
        float offset = kind == 1 ? a.X - origin.X : a.Y - origin.Y;
        if (parent > 0)
        {
            edge = _boxes[parent].Style.Flow?.Edges;
            offset -= (kind == 1 ? edge?.Left : edge?.Top) ?? 0;
        }
        else if (!_boxes[id].Style.Fixed) offset += kind == 1 ? ScrollX : ScrollY;
        for (int i = id; i > 0 && i != parent; i = _dom.FlatParent(i))
        {
            var box = _boxes[i];
            offset -= kind == 1 ? box.Style.TranslateX + box.Local.Width * box.Style.TranslateXFraction :
                box.Style.TranslateY + box.Local.Height * box.Style.TranslateYFraction;
            int p = _dom.FlatParent(i);
            if (p > 0) offset += kind == 1 ? ScrollLeft(p) : ScrollOffset(p);
        }
        return (int)MathF.Floor(offset + .5f);
    }
}
