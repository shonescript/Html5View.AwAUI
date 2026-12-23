using System.Text;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Svg;

namespace Shone.Html5;

// The page arena remains authoritative. Only an immutable AwAUI vector drawing is
// cached per root, never a second scriptable document or a rasterized page.
internal sealed class SvgImage(SvgDocument drawing) : PageSvg
{
    private const int MaxChars = 131072;
    private static readonly SvgParseOptions Limits = new()
    {
        MaxInputLength = MaxChars, MaxElements = 512, MaxDepth = 32, MaxAttributesPerElement = 48,
        MaxPathSegments = 4096, MaxFlattenedPoints = 32768, MaxRenderNodes = 512, MaxDiagnostics = 1,
        MaxImagePixels = 0, MaxUseDepth = 0
    };
    private static readonly string[] Attributes =
    [
        "width", "height", "viewBox", "preserveAspectRatio", "transform", "opacity", "fill", "fill-opacity", "fill-rule",
        "stroke", "stroke-width", "stroke-opacity", "stroke-linecap", "stroke-linejoin", "stroke-miterlimit",
        "x", "y", "rx", "ry", "cx", "cy", "r", "x1", "x2", "y1", "y2", "points", "d"
    ];
    private SvgRenderOptions? _options;
    internal override Size IntrinsicSize => drawing.IntrinsicSize;
    internal override void Draw(DrawingContext dc, Rect bounds, Color currentColor)
    {
        if (drawing.UsesCurrentColor && _options?.CurrentColor != currentColor)
            _options = new SvgRenderOptions { CurrentColor = currentColor };
        drawing.Draw(dc, bounds, _options);
    }

    internal static PageSvg? Build(DomTree dom, int root, Dictionary<(int,string),string>? animated = null)
    {
        var xml = new StringBuilder();
        int nodes = 0;
        if (!Write(root, 1) || !SvgDocument.TryParse(xml.ToString(), out var drawing, out _, Limits) ||
            drawing!.Diagnostics.Count != 0 || drawing.IntrinsicSize.Width > 1_000_000 || drawing.IntrinsicSize.Height > 1_000_000) return null;
        return new SvgImage(drawing);

        bool Write(int id, int depth)
        {
            if (++nodes > Limits.MaxElements || depth > Limits.MaxDepth || xml.Length > MaxChars) return false;
            string tag = dom.Tag(id);
            if (!dom.IsSvg(id) || id != root && tag is not ("g" or "rect" or "line" or "circle" or "ellipse" or "path" or "polygon" or "polyline"))
                return true; // Skip the entire unsupported subtree, including scripts, use, image and foreignObject.
            xml.Append('<').Append(tag);
            foreach (string name in Attributes)
            {
                if ((animated?.GetValueOrDefault((id,name)) ?? dom.Attribute(id, name)) is not { } value) continue;
                if (value.Length > MaxChars - xml.Length || value.AsSpan().ContainsAny("\"<&\\") ||
                    value.Contains("url", StringComparison.OrdinalIgnoreCase)) return false;
                xml.Append(' ').Append(name).Append("=\"").Append(value).Append('"');
            }
            xml.Append('>');
            if (id == root || tag == "g")
                for (int i = dom.FirstChild(id); i >= 0; i = dom.NextSibling(i))
                    if (!Write(i, depth + 1)) return false;
            xml.Append("</").Append(tag).Append('>');
            return xml.Length <= MaxChars;
        }
    }
}
