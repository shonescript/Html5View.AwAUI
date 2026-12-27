using System.Text;
using System.Globalization;
using AwAUI.Text;
using AwAUI.UI;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Svg;
using System.Xml;

namespace Shone.Html5;

// The page arena remains authoritative. Only an immutable AwAUI vector drawing is
// cached per root, never a second scriptable document or a rasterized page.
public sealed partial class SvgImage : PageSvg
{
    private const int MaxChars = 131072;
    private SvgDocument drawing;
    private readonly Size intrinsicSize;
    private readonly Size aspectRatioSize;
    private readonly bool hasIntrinsicDimensions;
    private bool _inlineUserSpace;
    private sealed record InlineSource(DomTree Dom, int Root, TextEngine Text, CssCascade Css,
        Dictionary<(int,string),string>? Animated);
    private InlineSource? _viewportSource;

    private SvgImage(SvgDocument drawing, Size? intrinsicSize = null, Size? aspectRatioSize = null, bool hasIntrinsicDimensions = true)
    {
        this.drawing = drawing;
        this.intrinsicSize = intrinsicSize ?? drawing.IntrinsicSize;
        this.aspectRatioSize = aspectRatioSize ?? drawing.IntrinsicSize;
        this.hasIntrinsicDimensions = hasIntrinsicDimensions;
    }

    public static PageSvg? LoadImage(string xml,TextEngine text)
    {
        // Isolated vector resource, with no DOM, image resolver or script entry point.
        if (xml.Length is 0 or > MaxChars || Encoding.UTF8.GetByteCount(xml)>MaxChars ||
            xml.Contains("<!DOCTYPE",StringComparison.OrdinalIgnoreCase) ||
            xml.Contains("<!ENTITY",StringComparison.OrdinalIgnoreCase)) return null;
        // UTF8Encoding.GetString preserves the byte order mark. XmlReader over
        // a StringReader treats it as text before the root and loses SVG sizing.
        if (xml[0] == '\uFEFF') xml = xml[1..];
        if (!SvgDocument.TryParse(xml,out var art,out _,Options(text)) || art==null ||
            art.IntrinsicSize.Width is not (>0 and <=1_000_000) ||
            art.IntrinsicSize.Height is not (>0 and <=1_000_000) ||
            art.Diagnostics.Any(d=>d.Code!=SvgDiagnosticCode.UnsupportedFeature)) return null;
        var root = ReadRootSizing(xml);
        var intrinsic = root.HasExplicitDimension ? art.IntrinsicSize : new Size(300, 150);
        return new SvgImage(art, intrinsic, root.AspectRatio ?? art.IntrinsicSize, root.HasExplicitDimension);
    }

    private static (bool HasExplicitDimension, Size? AspectRatio) ReadRootSizing(string xml)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaxChars,
                IgnoreWhitespace = true
            });
            while (reader.Read())
                if (reader.NodeType == XmlNodeType.Element)
                {
                    if (reader.LocalName != "svg") return default;
                    bool explicitDimension = Absolute(reader.GetAttribute("width")) || Absolute(reader.GetAttribute("height"));
                    var viewBox = reader.GetAttribute("viewBox");
                    if (viewBox == null) return (explicitDimension, null);
                    var parts = viewBox.Split([' ', '\t', '\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length != 4 ||
                        !float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float width) ||
                        !float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float height) ||
                        !float.IsFinite(width) || !float.IsFinite(height) || width <= 0 || height <= 0)
                        return (explicitDimension, null);
                    return (explicitDimension, new Size(width, height));
                }
        }
        catch (XmlException) { }
        return default;

        static bool Absolute(string? text)
        {
            var value = text.AsSpan().Trim();
            return !value.IsEmpty && !value.EndsWith("%") && !value.Equals("auto", StringComparison.OrdinalIgnoreCase);
        }
    }
    private static SvgParseOptions Options(TextEngine text) => new()
    {
        MaxInputLength = MaxChars, MaxElements = 512, MaxDepth = 32, MaxAttributesPerElement = 48,
        MaxPathSegments = 4096, MaxFlattenedPoints = 32768, MaxRenderNodes = 512, MaxDiagnostics = 8,
        MaxImagePixels = 0, MaxUseDepth = 16, TextRenderer = new TextEngineSvgTextRenderer(text)
    };
    private static readonly string[] Attributes =
    [
        "id", "width", "height", "viewBox", "preserveAspectRatio", "transform", "opacity", "color", "fill", "fill-opacity", "fill-rule",
        "stroke", "stroke-width", "stroke-opacity", "stroke-linecap", "stroke-linejoin", "stroke-miterlimit",
        "stroke-dasharray", "stroke-dashoffset",
        "x", "y", "rx", "ry", "cx", "cy", "r", "x1", "x2", "y1", "y2", "points", "d",
        "href", "xlink:href", "offset", "stop-color", "stop-opacity", "gradientUnits", "gradientTransform",
        "spreadMethod", "fx", "fy", "filter", "stdDeviation", "dx", "dy", "flood-color", "flood-opacity",
        "font-size", "font-weight", "font-family", "text-anchor", "clip-path", "mask", "marker-start", "marker-mid", "marker-end"
    ];
    private static readonly HashSet<string> Elements = new(StringComparer.Ordinal)
    {
        "svg", "g", "defs", "symbol", "use", "rect", "line", "circle", "ellipse", "path", "polygon", "polyline",
        "lineargradient", "radialgradient", "stop", "filter", "fegaussianblur", "fedropshadow", "clippath", "mask", "marker",
        "text", "tspan"
    };
    private SvgRenderOptions? _options;
    private (SvgDocument? Art, Filter? Effect, DisplayList? Content)[]? _layers;
    public override Size IntrinsicSize => intrinsicSize;
    public override Size AspectRatioSize => aspectRatioSize;
    public override bool HasIntrinsicDimensions => hasIntrinsicDimensions;
    private int _missing;
    public override int MissingReferences => _missing;
    private DisplayList? _recording;
    private Size _size;
    public override bool Draw(DrawingContext dc, Rect bounds, Color currentColor)
    {
        var size = bounds.Size;
        if (_viewportSource is { } source && drawing.ViewBox.Size != size)
        {
            // AwAUI resolves percentage lengths and <use> viewports during parsing.
            // Rebuild against the content box without changing intrinsic layout
            // dimensions or scaling absolute SVG coordinates with the viewport.
            var resized = BuildInline(source.Dom, source.Root, source.Text, source.Css, source.Animated, size);
            if (resized == null) return false;
            drawing = resized.drawing;
            _layers = resized._layers;
            _recording = null;
        }
        if (_recording == null || _size != size || (_layers != null || drawing.UsesCurrentColor) && _options?.CurrentColor != currentColor)
        {
            _size = size;
            _options = new SvgRenderOptions { CurrentColor = currentColor, ClipToViewport = !_inlineUserSpace };
            using var local = new DrawingContext();
            Record(local, new Rect(0, 0, size.Width, size.Height));
            _recording = local.Finish();
        }
        if (_recording.Bounds.IsEmpty) return false;
        dc.Save();
        dc.Translate(bounds.X, bounds.Y);
        dc.DrawDisplayList(_recording);
        dc.Restore();
        return true;
    }

    private void Record(DrawingContext dc, Rect bounds)
    {
        // Without a viewBox each unit in an inline SVG is one CSS pixel.
        // The parser's intrinsic fallback (often 300x150) is not a viewBox
        // to fit into the element. Clip to its actual layout viewport.
        var destination = _inlineUserSpace ? drawing.ViewBox : bounds;
        if (_layers == null && !_inlineUserSpace) { drawing.Draw(dc, bounds, _options); return; }
        dc.Save();
        dc.ClipRect(bounds);
        if (_layers == null)
        {
            drawing.Draw(dc, destination, _options);
            dc.Restore();
            return;
        }
        foreach (var (art, effect, content) in _layers)
        {
            if (effect != null) dc.PushLayer(new LayerOptions(1, BlendMode.SrcOver, null, effect));
            if (content != null)
            {
                dc.Save();
                dc.Transform(drawing.PreserveAspectRatio.GetTransform(drawing.ViewBox, destination));
                dc.DrawDisplayList(content);
                dc.Restore();
            }
            else art!.Draw(dc, destination, _options);
            if (effect != null) dc.PopLayer();
        }
        dc.Restore();
    }

    public static PageSvg? Build(DomTree dom, int root, TextEngine text, CssCascade css, Dictionary<(int,string),string>? animated = null) =>
        BuildInline(dom, root, text, css, animated, null);

    private static SvgImage? BuildInline(DomTree dom, int root, TextEngine text, CssCascade css,
        Dictionary<(int,string),string>? animated, Size? viewport)
    {
        var limits = Options(text);
        var xml = new StringBuilder();
        int nodes = 0, start = 0, missing = 0;
        bool dependsOnViewport = false;
        List<(int Begin, int End, Filter? Effect, int Foreign)>? slices = null;
        var definitions = new StringBuilder();
        var references = new HashSet<int>();
        var imports = new Queue<int>();
        var inheritedPaint = css.InheritedVectorPaint(root);
        if (dom.OuterHtml(root).Length > MaxChars) return null;
        if (!Write(root, 1) || !SvgDocument.TryParse(xml.ToString(), out var drawing, out _, limits) ||
            drawing!.Diagnostics.Any(d => d.Code is not (SvgDiagnosticCode.MissingReference or SvgDiagnosticCode.UnsupportedFeature)) ||
            drawing.IntrinsicSize.Width > 1_000_000 || drawing.IntrinsicSize.Height > 1_000_000) return null;
        var image = new SvgImage(drawing) { _missing = missing, _inlineUserSpace = !drawing.HasViewBox };
        if (viewport == null && image._inlineUserSpace && dependsOnViewport)
            image._viewportSource = new(dom, root, text, css, animated);
        if (slices != null)
        {
            // Retain document order and isolate the filter to the affected root child.
            // Bound the total input across layers, including repeated definitions.
            int budget = MaxChars * 4;
            var layers = new List<(SvgDocument?, Filter?, DisplayList?)>();
            string prefix = xml.ToString(0, start) + definitions;
            foreach (var (begin, end, effect, foreign) in slices)
            {
                budget -= prefix.Length + end - begin + 6;
                if (budget < 0 || layers.Count == 32) return null;
                if (foreign > 0)
                {
                    if (ForeignContent(dom, css, text, foreign, drawing.ViewBox) is { } content)
                        layers.Add((null, effect, content));
                    continue;
                }
                string part = prefix + xml.ToString(begin, end - begin) + "</svg>";
                if (!SvgDocument.TryParse(part, out var art, out _, limits) || art == null) return null;
                layers.Add((art, effect, null));
            }
            image._layers = layers.ToArray();
        }
        return image;

        Filter? Effect(int id)
        {
            string? value = dom.Attribute(id, "filter");
            if (value == null || !IsLocalPaintReference(value)) return null;
            int filter = dom.ById(value.Trim()[5..^1]);
            if (filter <= 0 || dom.Tag(filter) != "filter" || !dom.IsSvg(filter)) return null;
            List<FilterOperation> effects = [];
            for (int n = dom.FirstChild(filter); n >= 0; n = dom.NextSibling(n))
            {
                if (effects.Count == 8) return null;
                float Read(string name, float fallback) =>
                    float.TryParse(dom.Attribute(n, name), NumberStyles.Float, CultureInfo.InvariantCulture, out float f)
                        && float.IsFinite(f) ? f : fallback;
                float blur = Math.Clamp(Read("stdDeviation", 2), 0, 32);
                if (dom.Tag(n) == "fegaussianblur") effects.Add(FilterOperation.Blur(blur));
                if (dom.Tag(n) == "fedropshadow")
                {
                    if (!Color.TryParse(dom.Attribute(n, "flood-color") ?? "#000", out var ink)) ink = Color.Black;
                    effects.Add(FilterOperation.DropShadow(Math.Clamp(Read("dx", 2), -256, 256),
                        Math.Clamp(Read("dy", 2), -256, 256), blur, ink.WithAlpha(Math.Clamp(Read("flood-opacity", 1), 0, 1))));
                }
            }
            return effects.Count == 0 ? null : new Filter(effects);
        }

        void Link(string key)
        {
            int target = dom.ById(key);
            if (target <= 0 || !dom.IsSvg(target) || !references.Add(target)) return;
            for (int i = target; i > 0; i = dom.Parent(i)) if (i == root) return;
            imports.Enqueue(target);
        }

        bool Write(int id, int depth)
        {
            if (++nodes > limits.MaxElements || depth > limits.MaxDepth || xml.Length > MaxChars) return false;
            string tag = dom.Tag(id);
            if (tag == "#text" && dom.Tag(dom.Parent(id)) is "text" or "tspan")
            {
                string content = dom.TextContent(id);
                if (content.Length > MaxChars - xml.Length) return false;
                xml.Append(System.Security.SecurityElement.Escape(content));
                return xml.Length <= MaxChars;
            }
            if (!dom.IsSvg(id) || !Elements.Contains(tag))
                return true; // Foreign content is recorded separately, never passed to the SVG resource parser.
            if (tag == "use")
            {
                dependsOnViewport = true;
                string? href = (dom.Attribute(id, "href") ?? dom.Attribute(id, "xlink:href"))?.Trim();
                if (href is not { Length: > 1 and <= 256 } || href[0] != '#' || !dom.IsSvg(dom.ById(href[1..])))
                {
                    missing++;
                    return true;
                }
            }
            var paint = css.VectorPaint(id);
            string? Attribute(string name) => animated?.GetValueOrDefault((id,name)) ?? paint.Value(name) ?? dom.Attribute(id, name);
            string? outline = null;
            if (tag is "polyline" or "polygon" &&
                Attribute("stroke-linejoin") == "miter" && Attribute("fill") == "none" &&
                Attribute("stroke") is { } stroke && (stroke == "currentColor" || Color.TryParse(stroke, out _)) &&
                Attribute("stroke-linecap") is null or "butt" && Attribute("stroke-dasharray") is null or "none" &&
                Attribute("marker-start") == null && Attribute("marker-mid") == null && Attribute("marker-end") == null)
                outline = MiterOutline(Attribute("points"), Attribute("stroke-width"), Attribute("stroke-miterlimit"), tag == "polygon");
            string xmlTag = outline == null ? XmlName(tag) : "path";
            xml.Append('<').Append(xmlTag);
            foreach (string name in Attributes)
            {
                var attribute = outline == null ? Attribute(name) : name switch
                {
                    "points" => null, "d" => outline, "fill" => Attribute("stroke"),
                    "fill-rule" => "nonzero", "fill-opacity" => Attribute("stroke-opacity") ?? "1",
                    "stroke" => "none", _ => Attribute(name)
                };
                if (id == root && viewport is { } size && name is "width" or "height")
                    attribute = (name == "width" ? size.Width : size.Height).ToString(CultureInfo.InvariantCulture);
                if (id == root && attribute is null or "inherit" or "unset") attribute = inheritedPaint.Value(name);
                if (attribute == null) continue;
                if (id != root && attribute.EndsWith('%')) dependsOnViewport = true;
                if (name is "color" or "fill" or "stroke" or "stroke-width" or "stroke-dasharray" or "stroke-dashoffset" or "stroke-miterlimit" or
                    "stroke-linecap" or "stroke-linejoin" or "fill-rule" or "fill-opacity" or "stroke-opacity")
                    attribute = css.VectorAttribute(id, attribute);
                if (attribute is not { } value) continue;
                if (value.Length > MaxChars - xml.Length || value.AsSpan().ContainsAny("\"<&\\")) return false;
                if (name is "href" or "xlink:href")
                {
                    // The control has no SVG image resolver. Only same-document fragment references
                    // are accepted, and both spellings are normalized to the SVG 2 attribute.
                    value = value.Trim();
                    if (!value.StartsWith('#') || value.Length is < 2 or > 256) continue;
                    if (name == "xlink:href" && dom.Attribute(id, "href") != null) continue;
                    Link(value[1..]);
                    xml.Append(" href=\"").Append(value).Append('"');
                    continue;
                }
                if (value.Contains("url", StringComparison.OrdinalIgnoreCase) &&
                    !IsLocalPaintReference(value)) return false;
                if (IsLocalPaintReference(value)) Link(value.Trim()[5..^1]);
                xml.Append(' ').Append(name).Append("=\"").Append(value).Append('"');
            }
            xml.Append('>');
            if (id == root)
            {
                start = xml.Length;
                for (int i = dom.FirstChild(id); i >= 0; i = dom.NextSibling(i))
                    if (dom.Attribute(i, "filter") != null || dom.Tag(i) == "foreignobject") { slices = []; break; }
                for (int i = dom.FirstChild(id); i >= 0; i = dom.NextSibling(i))
                {
                    int begin = xml.Length;
                    if (dom.Tag(i) == "foreignobject" && dom.IsSvg(i))
                    {
                        slices!.Add((begin, begin, Effect(i), i));
                        continue;
                    }
                    if (!Write(i, depth + 1)) return false;
                    if (slices == null || xml.Length == begin) continue;
                    if (dom.Tag(i) is "defs" or "symbol" or "filter")
                        definitions.Append(xml, begin, xml.Length - begin);
                    else slices.Add((begin, xml.Length, Effect(i), 0));
                }
                // Only include local definitions reached from this root, so a large
                // unrelated sprite cannot exhaust another icon's parse budget.
                if (imports.Count != 0)
                {
                    int begin = xml.Length;
                    xml.Append("<defs>");
                    while (imports.TryDequeue(out int next))
                        if (!Write(next, depth + 2)) return false;
                    xml.Append("</defs>");
                    if (slices != null) definitions.Append(xml, begin, xml.Length - begin);
                }
            }
            else if (tag is "text" or "tspan" or "g" or "defs" or "symbol" or "filter" or "clippath" or "mask" or "marker" or
                "lineargradient" or "radialgradient")
                for (int i = dom.FirstChild(id); i >= 0; i = dom.NextSibling(i))
                    if (!Write(i, depth + 1)) return false;
            xml.Append("</").Append(xmlTag).Append('>');
            return xml.Length <= MaxChars;
        }

        static string XmlName(string name) => name switch
        {
            "lineargradient" => "linearGradient",
            "radialgradient" => "radialGradient",
            "clippath" => "clipPath",
            "fegaussianblur" => "feGaussianBlur",
            "fedropshadow" => "feDropShadow",
            _ => name
        };

        static bool IsLocalPaintReference(string value)
        {
            ReadOnlySpan<char> text = value.AsSpan().Trim();
            return text.StartsWith("url(#", StringComparison.OrdinalIgnoreCase) && text.EndsWith(')') &&
                text.Length is > 6 and <= 256 && !text[5..^1].ContainsAny("() \t\r\n\"'\\");
        }
    }
}
