using AwAUI;
using AwAUI.Graphics.Text;
using AwAUI.Text;

namespace Shone.Html5;

public enum GenericFamily : byte { Default, Monospace, Serif, SansSerif, System, Arial, Georgia, Tahoma, TimesNewRoman, Verdana, CourierNew }

public sealed partial class CssCascade
{
    public bool FlowMayInherit { get; private set; }
    private bool _mayHaveFlow, _mayHaveEdges;

    private BoxStyle Resolve(string tag, bool hidden, in BoxStyle parent, Span<Declaration> values, string? listType, bool link, bool root,
        CssVariableEnvironment? pseudoVariables = null, bool pseudo = false)
    {
        bool special = tag is "head" or "style" or "script" or "js" or "lua" or "py" or "cs" or "lisp" or "title" or "meta" or "link" or "base" or "template";
        BoxDisplay display = tag switch
        {
            "html" or "body" or "div" or "section" or "article" or "aside" or "header" or "footer" or "nav" or "main" or
            "p" or "ul" or "ol" or "li" or "dl" or "dt" or "dd" or "blockquote" or "pre" or "form" or "hr" or "address" or
            "menu" or "summary" or "details" or "fieldset" or "legend" or "hgroup" or "search" or "figure" or "figcaption" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" => BoxDisplay.Block,
            "canvas" or "img" or "svg" or "iframe" or "video" or "input" or "textarea" or "button" or "select" or "progress" => BoxDisplay.InlineBlock,
            "audio" when _dom.Attribute(_element,"controls")!=null => BoxDisplay.InlineBlock,
            "audio" or "source" or "datalist" or "rp" => BoxDisplay.None,
            // Assigned children participate in the surrounding formatting
            // context unless the author gives the slot its own box.
            "slot" => BoxDisplay.Contents,
            "ruby" => BoxDisplay.Ruby, "rt" => BoxDisplay.RubyText, "meter" => BoxDisplay.InlineBlock,
            "dialog" => BoxDisplay.Block,
            "table" => BoxDisplay.Table, "caption" => BoxDisplay.Caption,
            "colgroup" => BoxDisplay.ColumnGroup, "col" => BoxDisplay.Column,
            "thead" => BoxDisplay.HeaderGroup, "tbody" => BoxDisplay.RowGroup, "tfoot" => BoxDisplay.FooterGroup,
            "tr" => BoxDisplay.Row, "th" or "td" => BoxDisplay.Cell,
            _ => BoxDisplay.Inline
        };
        // A hidden outer SVG (often a symbol sheet) must not reserve the
        // default replaced-element rectangle. Author CSS still takes priority.
        if (hidden || tag == "noscript" && _dom.Scripting || !pseudo && tag == "svg" &&
            string.Equals(_dom.Attribute(_element, "display")?.Trim(), "none", StringComparison.OrdinalIgnoreCase))
            display = BoxDisplay.None;
        display = (BoxDisplay)Scalar(values, Property.Display, (int)display, (int)parent.Display, (int)BoxDisplay.Inline);
        bool openPopover = !pseudo && _dom.PopoverOpen(_element);
        if (!pseudo && _element >= 0 && _dom.Attribute(_element, "popover") != null && !openPopover &&
            !(tag == "dialog" && _dom.Attribute(_element, "open") != null)) display = BoxDisplay.None;
        if (openPopover && display == BoxDisplay.Inline) display = BoxDisplay.Block;
        float margin = tag == "body" ? 8 : 0;
        float padding = openPopover ? 4 : tag is "td" or "th" ? 1 : 0;
        var verticalAlign = tag switch
        {
            "thead" or "tbody" or "tfoot" => CellAlign.Middle,
            "tr" or "td" or "th" => parent.Vertical,
            "sub" => CellAlign.Sub, "sup" => CellAlign.Super,
            _ => CellAlign.Baseline
        };
        var align = tag == "caption" || (tag == "th" && parent.Align == TextAlign.Start) ? TextAlign.Center : parent.Align;
        // HTML Living Standard § Rendering: these are UA defaults, never added to the author cascade.
        var (scale, spacing) = tag switch
        {
            "h1" => (2f, .67f), "h2" => (1.5f, .83f), "h3" => (1.17f, 1f),
            "h4" => (1f, 1.33f), "h5" => (.83f, 1.67f), "h6" => (.67f, 2.33f),
            "small" or "sub" or "sup" => (1f / 1.2f, 0f),
            "rt" => (.5f, 0f),
            "pre" or "p" or "blockquote" or "ol" or "ul" or "menu" or "dl" or "figure" => (1f, 1f),
            "hr" => (1f, .5f),
            _ => (1f, 0f)
        };
        // A font or line-height declaration cannot depend on its own result.
        // Resolve its line units against the parent (initial values at root).
        if (_relativeLengths)
        {
            ref var size = ref values[(int)Property.FontSize];
            float parentCap = NeedsCap(size) ? parent.FontSize *
                (CapRatio?.Invoke(parent.FontList, parent.Family, parent.FontWeight, parent.FontStyle) ?? .7f) : 0;
            ResolveLength(ref size, parent.FontSize, root ? 16 : _rootFont, parent.LineHeight, root ? 20 : _rootLine, parentCap);
        }
        string inputType = tag == "input" ? (_dom.Attribute(_element, "type")?.ToLowerInvariant() ?? "text") : "";
        bool nativeControl = tag is "button" or "select" or "textarea" || tag == "input" && inputType != "hidden";
        bool disabledControl = nativeControl && _dom.Disabled(_element);
        bool textArea = tag == "textarea";
        bool buttonControl = tag == "button" || tag == "input" && inputType is "button" or "submit" or "reset";
        bool textInput = tag == "input" && inputType is not ("hidden" or "button" or "submit" or "reset" or "file" or "checkbox" or "radio" or "range" or "color");
        float uaControlFont = nativeControl && values[(int)Property.FontSize].Rank == 0
            ? 13.333333f : Math.Min(16_777_216, parent.FontSize * scale);
        float font = Scalar(values, Property.FontSize, uaControlFont, parent.FontSize, 16, parent.FontSize);
        var visual = ComputeVisual(values, parent.Visual, font);
        var options = ComputeOptions(values, parent.Options, font, visual);
        bool noAppearance = options?.Get("appearance") == "none";
        _usesColorScheme |= options?.Get("color-scheme") is "light dark" or "dark light";
        if (parent.Options?.Get("content-visibility") == "hidden") display = BoxDisplay.None;
        bool darkControl = options?.Get("color-scheme") switch
        {
            "dark" or "only dark" => true,
            "dark light" or "light dark" => _viewport.Dark,
            _ => false
        };
        _darkInk = DarkScheme(options?.Get("color-scheme"));
        if (root) _rootFont = font;
        int listDepth = 0;
        if (tag is "ul" or "ol" or "menu")
        {
            for (int p = _dom.FlatParent(_element); p >= 0 && listDepth < 2; p = _dom.FlatParent(p))
                if (_dom.Tag(p) is "ul" or "ol" or "menu") listDepth++;
            if (listDepth > 0) spacing = 0;
        }
        if (inputType == "range") margin = 2;
        float vertical = spacing != 0 ? font * spacing : margin;
        float horizontal = tag is "blockquote" or "figure" ? 40 : tag == "fieldset" ? 2 : margin;
        MarkerType marker = listType switch
        {
            "a" => MarkerType.LowerAlpha, "A" => MarkerType.UpperAlpha,
            "i" => MarkerType.LowerRoman, "I" => MarkerType.UpperRoman, "1" => MarkerType.Decimal,
            "circle" => MarkerType.Circle, "square" => MarkerType.Square, "disc" => MarkerType.Disc,
            _ when tag == "ol" => MarkerType.Decimal,
            _ when tag == "summary" && !pseudo && _dom.IsPrimarySummary(_element) =>
                values[(int)Property.Display].Rank != 0 ? MarkerType.None :
                _dom.Attribute(_dom.Parent(_element), "open") == null ? MarkerType.DisclosureClosed : MarkerType.DisclosureOpen,
            _ when tag is "ul" or "menu" => listDepth switch { 0 => MarkerType.Disc, 1 => MarkerType.Circle, _ => MarkerType.Square },
            _ => parent.Marker
        };
        int defaultWeight = tag is "th" or "strong" or "b" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" ? 700 : nativeControl ? 400 : parent.FontWeight;
        int weight = (int)Scalar(values, Property.Bold, defaultWeight, parent.FontWeight, 400);
        ref readonly var faces = ref values[(int)Property.Family];
        bool monospace = textArea || tag is "code" or "pre" or "kbd" or "samp";
        var list = faces.Rank == 0 ? nativeControl || monospace ? null : parent.FontList : faces.Unit == Unit.Inherit ? parent.FontList :
            faces.Y > 0 ? _families[(int)faces.Y - 1] : null;
        var style = nativeControl && values[(int)Property.FontStyle].Rank == 0 ? FontStyle.Normal :
            tag is "em" or "i" or "cite" or "var" or "dfn" or "address" ? FontStyle.Italic : parent.FontStyle;
        var family = monospace ? GenericFamily.Monospace : nativeControl ? GenericFamily.Arial : parent.Family;
        style = (FontStyle)Scalar(values, Property.FontStyle, (int)style, (int)parent.FontStyle);
        family = (GenericFamily)Scalar(values, Property.Family, (int)family, (int)parent.Family);
        ref var lh = ref values[(int)Property.LineHeight];
        float cap = -1;
        if (_relativeLengths)
        {
            if (NeedsCap(lh)) cap = font * (CapRatio?.Invoke(list, family, weight, style) ?? .7f);
            ResolveLength(ref lh, font, _rootFont, parent.LineHeight, root ? 20 : _rootLine, cap);
        }
        float lineScale = nativeControl && lh.Rank == 0 ? -1 : lh.Rank == 0 || lh.Unit == Unit.Inherit ? parent.LineScale :
            lh.Unit == Unit.Initial ? 1.25f : lh.Unit == Unit.Multiple ? lh.Number : -1;
        // Native controls establish their own font and normal line box. Keep
        // author line heights, including explicit inheritance, on the CSS path.
        float line = nativeControl && lh.Rank == 0 ? font * (textArea ? 1.075f : buttonControl ? 1.17f : 1.14f) : lineScale >= 0 ? Math.Min(16_777_216, lineScale * font) :
            Scalar(values, Property.LineHeight, parent.LineHeight, parent.LineHeight, em: font);
        if (root) _rootLine = line;
        if (_relativeLengths)
            foreach (ref var value in values)
                if (value.Unit >= Unit.Rem)
                {
                    if (cap < 0 && NeedsCap(value)) cap = font * (CapRatio?.Invoke(list, family, weight, style) ?? .7f);
                    ResolveLength(ref value, font, _rootFont, line, _rootLine, cap);
                }
        var space = tag == "pre" ? WhiteSpace.Pre : parent.WhiteSpace;
        var decoration = tag switch
        {
            "u" or "ins" => TextDecorationLine.Underline,
            "a" when link => TextDecorationLine.Underline,
            "del" or "s" => TextDecorationLine.LineThrough,
            _ => TextDecorationLine.None
        };
        var fg = values[(int)Property.Foreground];
        Color foreground = fg.Rank == 0 && link ? ColorsFor(_darkInk && !parent.LightDefaults).LinkText :
            fg.Rank == 0 && tag == "mark" ? Color.Black :
            fg.Unit == Unit.Initial || root && fg.Rank == 0 ? ColorsFor(_darkInk).CanvasText :
            fg.Rank == 0 || fg.Unit is Unit.CurrentColor or Unit.Inherit ? parent.Foreground :
            Ink(fg, parent.Foreground);
        if (nativeControl && fg.Rank == 0) foreground = disabledControl ? Color.FromRgb(117, 117, 117) : darkControl ? Color.White : Color.Black;
        var bg = values[(int)Property.Background];
        Color background = bg.Rank == 0 && tag == "mark" ? Color.FromRgb(255, 255, 0) :
            bg.Rank == 0 && nativeControl ? buttonControl ? Color.FromRgb(239, 239, 239) : disabledControl ? Color.FromRgb(240, 240, 240) : Color.White : bg.Unit switch
        {
            Unit.CurrentColor => foreground,
            Unit.Inherit => parent.Background,
            _ => Ink(bg, foreground)
        };
        if (nativeControl && bg.Rank == 0 && darkControl) background = Color.FromRgb(42, 42, 42);
        if (inputType == "file" && bg.Rank == 0) background = Color.Transparent;
        if (openPopover)
        {
            if (bg.Rank == 0) background = darkControl ? Color.FromRgb(42,42,42) : Color.White;
            if (fg.Rank == 0) foreground = darkControl ? Color.White : Color.Black;
        }
        // Legacy pages often specify just a white background or just dark body
        // text. Adapt only UA defaults and preserve explicitly inherited ink.
        bool usesDefaultText = false, lightDefaults = false;
        if (_darkInk && options?.Get("color-scheme") is null or "normal" && !nativeControl && !openPopover)
        {
            usesDefaultText = (root || parent.UsesDefaultText) &&
                (fg.Unit is Unit.Inherit or Unit.CurrentColor || fg.Rank == 0 && !link && tag != "mark");
            lightDefaults = background.IsOpaque ? IsLight(background) :
                parent.LightDefaults || (root || tag == "body") && !usesDefaultText && foreground.IsOpaque && !IsLight(foreground);
            if (usesDefaultText && lightDefaults != parent.LightDefaults)
                foreground = ColorsFor(!lightDefaults).CanvasText;
        }
        ref readonly var shadowValue = ref values[(int)Property.BoxShadow];
        BoxShadow shadow = shadowValue.Unit switch
        {
            Unit.Inherit => parent.Shadow,
            Unit.Px or Unit.CurrentColor when shadowValue.Rank != 0 => ComputedShadow(shadowValue, foreground),
            _ => default
        };
        var ts = values[(int)Property.TextShadow];
        BoxShadow textShadow = ts.Rank == 0 || ts.Unit == Unit.Inherit ? parent.TextShadow :
            ts.Unit == Unit.Initial ? default : ComputedShadow(ts, foreground);
        bool forcedColors = _viewport.ForcedColors && options?.Get("forced-color-adjust") != "none";
        if (forcedColors)
        {
            bool dark = _viewport.Dark;
            foreground = link ? dark ? Color.FromRgb(255,255,0) : Color.FromRgb(0,0,180) :
                disabledControl ? Color.FromRgb(128,128,128) : dark ? Color.White : Color.Black;
            if (options?.Get("forced-color-adjust") == "preserve-parent-color" && (fg.Rank == 0 || fg.Unit == Unit.Inherit))
                foreground = parent.Foreground;
            if (root || background.A > 0) background = dark ? Color.Black : Color.White;
            shadow = default;
            textShadow = default;
        }
        Color EffectColor(Declaration value, Color inherited) => forcedColors || value.Rank == 0 || value.Unit == Unit.Initial ? foreground :
            value.Unit == Unit.Inherit ? inherited : Ink(value, foreground);
        var objectPosition = values[(int)Property.ObjectPosition];
        var transform = values[(int)Property.Transform];
        var origin = values[(int)Property.TransformOrigin];
        var translate = values[(int)Property.Translate];
        var rotate = values[(int)Property.Rotate];
        var scaleValue = values[(int)Property.Scale];
        var channels = new TransformChannels(TransformValue(transform, parent.Transform),
            scaleValue.Rank == 0 ? CssTransform.Identity : TransformValue(scaleValue, CssTransform.Identity),
            rotate.Rank == 0 ? CssTransform.Identity : TransformValue(rotate, CssTransform.Identity),
            translate.Rank == 0 ? CssTransform.Identity : TransformValue(translate, CssTransform.Identity));
        var matrix = scaleValue.Rank == 0 && rotate.Rank == 0 && translate.Rank == 0 ? channels.Matrix : channels.Compose();
        float cssZoom = 1;
        if (options?.Get("zoom") is { } zoom && ScaleNumber(zoom, out var factor) && factor is > 0 and not 1)
        {
            cssZoom = factor;
            matrix = matrix.Then(new CssTransform(System.Numerics.Matrix3x2.CreateScale(factor),default,default));
        }
        FlowStyle? flow = _mayHaveFlow ? Flow(values, parent.Flow, font) : null;
        if ((!pseudo && (_dom.Modal(_element) || _element == _dom.FullscreenElement && _element > 0)) ||
            openPopover && values[(int)Property.Position].Rank == 0)
            flow = (flow ?? FlowStyle.Default) with { Position = BoxPosition.Fixed };
        bool collapse = Flag(values, Property.Collapse, parent.Collapse, tag != "table" && parent.Collapse);
        float borderScale = !collapse ? 1 : display switch
        {
            BoxDisplay.Table or BoxDisplay.Cell => .5f,
            BoxDisplay.Row or BoxDisplay.HeaderGroup or BoxDisplay.RowGroup or BoxDisplay.FooterGroup => 0,
            _ => 1
        };
        float uaBorderWidth = tag == "fieldset" || openPopover || buttonControl || textInput ? 2 : tag is "select" or "textarea" or "hr" ? 1 : 0;
        if (noAppearance && nativeControl) uaBorderWidth = 0;
        if (!pseudo && parent.Options?.Get("margin-trim") is { } trim and not "none" && _dom.IsElement(_element))
            TrimMargins(trim, parent, values);
        float topInset = textArea || buttonControl ? 2 : tag == "fieldset" ? .35f * font : textInput ? 1 : padding;
        float bottomInset = tag == "fieldset" ? .625f * font : topInset;
        float sideInset = buttonControl ? 6 : tag == "fieldset" ? .75f * font :
            textInput || tag is "textarea" or "legend" ? 2 : padding;
        BoxEdges? edges;
        if (uaBorderWidth > 0)
        {
            for (int side = 0; side < 4; side++)
            {
                var styleProperty = SideStyle(side);
                var colorProperty = SideColor(side);
                if (values[(int)styleProperty].Rank == 0)
                    values[(int)styleProperty] = new() { Rank = 1, Unit = Unit.Px, Number = tag switch { "fieldset" => 5, "hr" => 7, _ => 1 } };
                var widthProperty = (Property)((int)Property.BorderTop + side);
                if (values[(int)widthProperty].Rank == 0)
                    values[(int)widthProperty] = new() { Rank = 1, Unit = Unit.Px, Number = uaBorderWidth };
                if (values[(int)colorProperty].Rank == 0)
                {
                    Color color = tag == "fieldset" ? Color.FromRgb(192, 192, 192) :
                        disabledControl ? Color.FromRgb(190, 190, 190) : Color.FromRgb(118, 118, 118);
                    values[(int)colorProperty] = new() { Rank = 1, Unit = Unit.Px, Color = color };
                }
            }
            edges = Edges(values, parent.Flow?.Edges, font, foreground, borderScale);
        }
        else edges = _mayHaveEdges ? Edges(values, parent.Flow?.Edges, font, foreground, borderScale) : null;
        if (edges != null) flow = (flow ?? FlowStyle.Default) with { Edges = edges };
        AutoMargin autoMargins = AutoMargin.None;
        for (int i = 0; i < 4; i++)
        {
            var side = (AutoMargin)(1 << i);
            var unit = values[(int)Property.MarginTop + i].Unit;
            if (unit == Unit.Auto || unit == Unit.Inherit && (parent.AutoMargins & side) != 0) autoMargins |= side;
        }
        var width = Size(values[(int)Property.Width], font, parent.WidthSize);
        if (tag == "fieldset" && values[(int)Property.MinWidth].Rank == 0)
            flow = (flow ?? FlowStyle.Default) with { MinWidth = new(0, SizeUnit.MinContent) };
        if (tag == "legend" && values[(int)Property.Width].Rank == 0) width = new(0, SizeUnit.FitContent);
        var height = Size(values[(int)Property.Height], font, parent.HeightSize);
        var containment = options?.Get("contain");
        if (options?.Get("content-visibility") == "hidden" || containment is "strict" || containment?.Contains("size", StringComparison.Ordinal) == true)
        {
            var intrinsic = options!.Sides("contain-intrinsic-size");
            if (height.Unit == SizeUnit.Auto && containment != "inline-size")
                height = new(intrinsic.Right, SizeUnit.Pixels);
            if (width.Unit == SizeUnit.Auto && intrinsic.Top > 0 && display == BoxDisplay.InlineBlock)
                width = new(intrinsic.Top, SizeUnit.Pixels);
        }
        ref readonly var ratio = ref values[(int)Property.AspectRatio];
        var overflowX = (OverflowMode)Scalar(values, Property.ClipX, 0, (int)parent.OverflowX);
        var overflowY = (OverflowMode)Scalar(values, Property.Clip, 0, (int)parent.OverflowY);
        if (containment is "strict" or "content" || containment?.Contains("paint", StringComparison.Ordinal) == true ||
            options?.Get("content-visibility") is "hidden" or "auto")
        {
            if (overflowX == OverflowMode.Visible) overflowX = OverflowMode.Clip;
            if (overflowY == OverflowMode.Visible) overflowY = OverflowMode.Clip;
        }
        float gutter = options?.Get("scrollbar-gutter") is "stable" or "stable both-edges" or "both-edges stable" &&
            overflowY >= OverflowMode.Hidden ? options.Get("scrollbar-width") switch { "none" => 0, "thin" => 8, _ => 16 } : 0;
        if (overflowX >= OverflowMode.Hidden || overflowY >= OverflowMode.Hidden)
        {
            if (overflowX < OverflowMode.Hidden) overflowX = overflowX == OverflowMode.Clip ? OverflowMode.Hidden : OverflowMode.Auto;
            if (overflowY < OverflowMode.Hidden) overflowY = overflowY == OverflowMode.Clip ? OverflowMode.Hidden : OverflowMode.Auto;
        }
        ref readonly var va = ref values[(int)Property.Vertical];
        if (va.Rank != 0)
            verticalAlign = va.Unit switch
            {
                Unit.Keyword => (CellAlign)va.Number, Unit.Inherit => parent.Vertical,
                Unit.Initial => CellAlign.Baseline, _ => CellAlign.Length
            };
        if (cap < 0 && values[(int)Property.Grid].Rank != 0 && _grid!.NeedsGapCap)
            cap = font * (CapRatio?.Invoke(list, family, weight, style) ?? .7f);
        ref readonly var indent = ref values[(int)Property.TextIndent];
        return new()
        {
            Visual = visual,
            Options = options,
            MaskStack = values[(int)Property.MaskLayers].Unit == Unit.Inherit ? parent.MaskStack :
                values[(int)Property.MaskLayers].Number > 0 ? _gradientStacks[(int)values[(int)Property.MaskLayers].Number - 1] : null,
            Ruby = display == BoxDisplay.Ruby, RubyText = display == BoxDisplay.RubyText,
            Display = special ? BoxDisplay.None : display switch
            {
                BoxDisplay.Ruby => BoxDisplay.InlineBlock, BoxDisplay.RubyText => BoxDisplay.Inline, _ => display
            },
            Grid = values[(int)Property.Grid].Rank != 0 ? _grid!.Resolve(parent.Grid, parent.FontSize, font, line, cap) :
                display is BoxDisplay.Grid or BoxDisplay.InlineGrid ? GridStyle.Default : null,
            WidthSpecified = values[(int)Property.Width].Rank != 0,
            HeightSpecified = values[(int)Property.Height].Rank != 0,
            Fit = (ObjectFit)Scalar(values, Property.Fit, 0, (int)parent.Fit),
            Placement = objectPosition.Unit == Unit.Inherit ? parent.Placement :
                objectPosition.Rank == 0 || objectPosition.Unit == Unit.Initial ? ObjectPlacement.Center :
                new(objectPosition.FractionX, objectPosition.FractionY, objectPosition.Number, objectPosition.Y),
            WidthSize = width,
            HeightSize = height,
            AutoMargins = autoMargins,
            MarginTop = Scalar(values, Property.MarginTop, vertical, parent.MarginTop, em: font),
            MarginRight = Scalar(values, Property.MarginRight, horizontal, parent.MarginRight, em: font),
            MarginBottom = Scalar(values, Property.MarginBottom, vertical, parent.MarginBottom, em: font),
            MarginLeft = Scalar(values, Property.MarginLeft, tag == "dd" ? 40 : horizontal, parent.MarginLeft, em: font),
            PaddingTop = Scalar(values, Property.PaddingTop, topInset, parent.PaddingTop, em: font) + borderScale * (edges?.Top ?? 0),
            PaddingRight = gutter + Scalar(values, Property.PaddingRight, sideInset, parent.PaddingRight, em: font) + borderScale * (edges?.Right ?? 0),
            PaddingBottom = Scalar(values, Property.PaddingBottom, bottomInset, parent.PaddingBottom, em: font) + borderScale * (edges?.Bottom ?? 0),
            PaddingLeft = (gutter > 0 && options!.Get("scrollbar-gutter") != "stable" ? gutter : 0) +
                Scalar(values, Property.PaddingLeft, tag is "ul" or "ol" or "menu" ? 40 : sideInset, parent.PaddingLeft, em: font) + borderScale * (edges?.Left ?? 0),
            Align = (TextAlign)Scalar(values, Property.Align, (int)align, (int)parent.Align),
            Vertical = verticalAlign,
            VerticalOffset = verticalAlign != CellAlign.Length ? default :
                va.Rank == 0 ? parent.VerticalOffset : Size(va, font, parent.VerticalOffset),
            Resize = (CssResize)Scalar(values, Property.Resize, textArea ? (int)CssResize.Both : 0, (int)parent.Resize),
            FixedTable = Flag(values, Property.FixedTable, parent.FixedTable),
            CaptionBelow = Flag(values, Property.CaptionBelow, parent.CaptionBelow, parent.CaptionBelow),
            Collapse = collapse,
            SpacingX = Scalar(values, Property.SpacingX, tag == "table" ? 2 : parent.SpacingX, parent.SpacingX, em: font),
            SpacingY = Scalar(values, Property.SpacingY, tag == "table" ? 2 : parent.SpacingY, parent.SpacingY, em: font),
            Marker = (MarkerType)Scalar(values, Property.Marker, (int)marker, (int)parent.Marker, (int)MarkerType.Disc),
            UsesDefaultText = usesDefaultText, LightDefaults = lightDefaults,
            FontSize = font, LineHeight = line, LineScale = lineScale, FontWeight = weight, FontList = list, Foreground = foreground, Background = background, Shadow = shadow,
            FontStyle = style, Family = family,
            WhiteSpace = (WhiteSpace)Scalar(values, Property.WhiteSpace, (int)space, (int)parent.WhiteSpace),
            WordBreak = (CssWordBreak)Scalar(values, Property.WordBreak, (int)parent.WordBreak, (int)parent.WordBreak),
            OverflowWrap = (OverflowWrap)Scalar(values, Property.OverflowWrap, (int)parent.OverflowWrap, (int)parent.OverflowWrap),
            TextIndent = indent.Rank == 0 ? parent.TextIndent : Size(indent, font, parent.TextIndent),
            Decoration = (TextDecorationLine)Scalar(values, Property.Decoration, (int)decoration, (int)parent.Decoration),
            DecorationStyle = (TextDecorationStyle)Scalar(values, Property.DecorationStyle, 0, (int)parent.DecorationStyle),
            LetterSpacing = Scalar(values, Property.LetterSpacing, parent.LetterSpacing, parent.LetterSpacing, em: font),
            WordSpacing = Scalar(values, Property.WordSpacing, parent.WordSpacing, parent.WordSpacing, em: font),
            TextShadow = textShadow,
            DecorationColor = EffectColor(values[(int)Property.DecorationColor], parent.DecorationColor),
            OutlineColor = EffectColor(values[(int)Property.OutlineColor], parent.OutlineColor),
            OutlineStyle = (OutlineStroke)Scalar(values, Property.OutlineStyle, 0, (int)parent.OutlineStyle),
            AuthorOutline = values[(int)Property.OutlineStyle].Rank != 0 ||
                values[(int)Property.OutlineWidth] is { Rank: > 0, Number: 0 },
            OutlineOffset = Scalar(values, Property.OutlineOffset, 0, parent.OutlineOffset, em: font),
            OutlineWidth = Flag(values, Property.OutlineStyle, parent.OutlineWidth > 0)
                ? SnapBorder(Scalar(values, Property.OutlineWidth, 3, parent.OutlineWidth, 3, font)) : 0,
            ImportantOpacity = (values[(int)Property.Opacity].Rank & Important) != 0,
            ImportantTransform = (transform.Rank & Important) != 0,
            CssZoom = cssZoom,
            HasTransform = cssZoom != 1 || (transform.Unit == Unit.Inherit ? parent.HasTransform : transform.Rank != 0 && transform.Unit != Unit.Initial) ||
                scaleValue.Rank != 0 && scaleValue.Unit != Unit.Initial || rotate.Rank != 0 && rotate.Unit != Unit.Initial || translate.Rank != 0 && translate.Unit != Unit.Initial,
            Opacity = Scalar(values, Property.Opacity, 1, parent.Opacity, 1),
            Transform = matrix,
            TransformOrigin = origin.Unit == Unit.Inherit ? parent.TransformOrigin :
                origin.Rank == 0 || origin.Unit == Unit.Initial ? ObjectPlacement.Center :
                new(origin.FractionX, origin.FractionY, origin.Number, origin.Y),
            Transitions = Transitions(values, parent.Transitions),
            Animation = Animation(values, channels, pseudoVariables),
            Motion = Motion(values, parent.Motion, font),
            Radius = Size(values[(int)Property.BorderRadius], font, parent.Radius),
            ClipPath = values[(int)Property.ClipPath].Unit == Unit.Inherit ? parent.ClipPath :
                values[(int)Property.ClipPath].Number > 0 ? _clips[(int)values[(int)Property.ClipPath].Number - 1] : null,
            Mask = values[(int)Property.Mask].Unit == Unit.Inherit ? parent.Mask :
                values[(int)Property.Mask].Number > 0 ? _gradients[(int)values[(int)Property.Mask].Number-1] : null,
            Filter = values[(int)Property.Filter].Unit == Unit.Inherit ? parent.Filter :
                values[(int)Property.Filter].Number > 0 ? _filters[(int)values[(int)Property.Filter].Number-1] : null,
            BackdropFilter = values[(int)Property.BackdropFilter].Unit == Unit.Inherit ? parent.BackdropFilter :
                values[(int)Property.BackdropFilter].Number > 0 ? _filters[(int)values[(int)Property.BackdropFilter].Number-1] : null,
            Image = forcedColors ? null : values[(int)Property.Image].Unit == Unit.Inherit ? parent.Image :
                values[(int)Property.Image].Number is > 0 ? _gradients[(int)values[(int)Property.Image].Number - 1] : null,
            ImageStack = forcedColors ? null : values[(int)Property.ImageLayers].Unit == Unit.Inherit ? parent.ImageStack :
                values[(int)Property.ImageLayers].Number is > 0 ? _gradientStacks[(int)values[(int)Property.ImageLayers].Number - 1] : null,
            Ratio = ratio.Unit == Unit.Inherit ? parent.Ratio : (ratio.Number, ratio.Y),
            Backdrop = ComputeBackdrop(values,parent.Backdrop),
            OverflowX = overflowX, OverflowY = overflowY, Flow = flow,
            BorderBox = Flag(values, Property.BorderBox, parent.BorderBox, tag is "table" or "select" || buttonControl || inputType is "checkbox" or "radio" or "search"),
            IgnorePointer = Flag(values, Property.PointerEvents, parent.IgnorePointer, parent.IgnorePointer),
            Inert = parent.Inert || _element >= 0 && _dom.Attribute(_element, "inert") != null,
            Invisible = Flag(values, Property.Visibility, parent.Invisible, parent.Invisible),
            ContainerName = values[(int)Property.ContainerName].Number is > 0 and var key ? _containerNames![(int)key - 1] : null,
            ContainerInline = Scalar(values, Property.ContainerType, 0, 0) == 1,
            ContainerScroll = Scalar(values, Property.ContainerType, 0, 0) == 2
        };
    }

    // Whitespace and comments do not generate boxes at a block edge. Trim
    // before percentage margins are captured in BoxEdges for later resolution.
    private void TrimMargins(string trim, in BoxStyle parent, Span<Declaration> values)
    {
        bool inline = trim.StartsWith("inline", StringComparison.Ordinal);
        bool rtl = parent.Options?.Get("direction") == "rtl";
        var start = inline ? Property.InsetInlineStart : Property.InsetBlockStart;
        if (!trim.EndsWith("-end", StringComparison.Ordinal) && AtEdge(true, parent.WhiteSpace))
            Zero(values, PhysicalInset(start, parent.Visual, rtl));
        if (!trim.EndsWith("-start", StringComparison.Ordinal) && AtEdge(false, parent.WhiteSpace))
            Zero(values, PhysicalInset(start + 1, parent.Visual, rtl));

        static void Zero(Span<Declaration> values, Property side)
        {
            var property = Property.MarginTop + (side - Property.Top);
            values[(int)property] = new Declaration { Key = property, Rank = 1 };
        }

        bool AtEdge(bool before, WhiteSpace space)
        {
            for (int id = _element; ; )
            {
                id = before ? _dom.PreviousSibling(id) : _dom.NextSibling(id);
                if (id < 0) return true;
                var tag = _dom.Tag(id);
                if (tag is "#comment" or "script" or "style" or "template") continue;
                if (tag != "#text") return false;
                var text = _dom.TextContent(id).AsSpan();
                if (space is WhiteSpace.Normal or WhiteSpace.NoWrap) text = text.Trim(Whitespace);
                else if (space == WhiteSpace.PreLine) text = text.Trim(" \t");
                if (!text.IsEmpty) return false;
            }
        }
    }

    // Common single declarations on cards need no per-element style object.
    private static readonly FlowStyle AvoidColumnBreak = new() { AvoidBreak = true };
    private static readonly FlowStyle LeftFloat = new() { Float = FloatSide.Left };
    private static readonly FlowStyle RightFloat = new() { Float = FloatSide.Right };
    private static readonly FlowStyle RelativePosition = new() { Position = BoxPosition.Relative };

    private FlowStyle? Flow(ReadOnlySpan<Declaration> values, FlowStyle? parent, float em)
    {
        int specified = 0;
        for (var key = Property.Float; key < Property.TransitionProperty; key++)
        {
            ref readonly var declaration = ref values[(int)key];
            if (declaration.Rank == 0) continue;
            specified++;
            if (declaration.Unit == Unit.Inherit) FlowMayInherit = true;
        }
        if (specified == 0) return null;
        if (specified == 1)
        {
            if (values[(int)Property.BreakInside].Number == 1) return AvoidColumnBreak;
            if (values[(int)Property.Position].Number == (int)BoxPosition.Relative) return RelativePosition;
            if (values[(int)Property.Float].Number == (int)FloatSide.Left) return LeftFloat;
            if (values[(int)Property.Float].Number == (int)FloatSide.Right) return RightFloat;
        }
        var inherited = parent ?? FlowStyle.Default;
        return new()
        {
            MinWidth = Size(values[(int)Property.MinWidth], em, inherited.MinWidth),
            MinHeight = Size(values[(int)Property.MinHeight], em, inherited.MinHeight),
            MaxWidth = Size(values[(int)Property.MaxWidth], em, inherited.MaxWidth),
            MaxHeight = Size(values[(int)Property.MaxHeight], em, inherited.MaxHeight),
            Float = (FloatSide)Scalar(values, Property.Float, 0, (int)inherited.Float),
            Clear = (FloatSide)Scalar(values, Property.Clear, 0, (int)inherited.Clear),
            Position = (BoxPosition)Scalar(values, Property.Position, 0, (int)inherited.Position),
            Left = Size(values[(int)Property.Left], em, inherited.Left), Top = Size(values[(int)Property.Top], em, inherited.Top),
            Right = Size(values[(int)Property.Right], em, inherited.Right), Bottom = Size(values[(int)Property.Bottom], em, inherited.Bottom),
            ColumnCount = (int)Math.Min(65_537, Scalar(values, Property.ColumnCount, 0, inherited.ColumnCount)),
            ColumnWidth = FlowColumnWidth(values[(int)Property.ColumnWidth], inherited, em),
            FillAuto = Flag(values, Property.ColumnFill, inherited.FillAuto),
            SpanAll = Flag(values, Property.ColumnSpan, inherited.SpanAll),
            BreakBefore = Flag(values, Property.BreakBefore, inherited.BreakBefore),
            BreakAfter = Flag(values, Property.BreakAfter, inherited.BreakAfter),
            AvoidBreak = Flag(values, Property.BreakInside, inherited.AvoidBreak)
        };
    }

    private static float FlowColumnWidth(Declaration value, FlowStyle inherited, float em) => value.Unit switch
    {
        Unit.Inherit => inherited.ColumnWidth,
        Unit.Em => Math.Max(1, value.Number * em),
        Unit.Px when value.Rank != 0 => Math.Max(1, value.Number),
        _ => 0
    };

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

    private static BoxSize Size(Declaration value, float font, BoxSize parent) => value.Unit switch
    {
        Unit.Inherit => parent,
        Unit.Fraction => new(value.Number, SizeUnit.Fraction, value.Y),
        Unit.FractionClamp => new(value.Number, SizeUnit.Fraction, value.Y, value.FractionX, value.FractionY),
        Unit.Auto or Unit.MinContent or Unit.MaxContent or Unit.FitContent when value.Number != 0 =>
            new(value.Number, value.Unit switch
            {
                Unit.MinContent => SizeUnit.MinContent, Unit.MaxContent => SizeUnit.MaxContent,
                Unit.FitContent => SizeUnit.FitContent, _ => SizeUnit.Auto
            }, value.Y, value.FractionX, value.FractionY),
        Unit.MinContent => new(0, SizeUnit.MinContent),
        Unit.MaxContent => new(0, SizeUnit.MaxContent),
        Unit.FitContent => new(0, SizeUnit.FitContent),
        Unit.Em => new(value.Number * font, SizeUnit.Pixels),
        Unit.Px when value.Rank != 0 => new(value.Number, SizeUnit.Pixels),
        _ => default
    };
}
