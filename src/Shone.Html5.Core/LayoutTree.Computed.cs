using System.Globalization;
using AwAUI;
using AwAUI.Text;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    private static string NumberText(float value) => value.ToString("0.######", CultureInfo.InvariantCulture);
    private static string Pixels(float value) => NumberText(value) + "px";
    private static string Dimension(BoxSize size, string fallback = "auto") => size.Unit switch
    {
        SizeUnit.Pixels => Pixels(size.Value),
        SizeUnit.Fraction when size.Offset == 0 => NumberText(size.Value * 100) + "%",
        SizeUnit.Fraction => $"calc({NumberText(size.Value * 100)}% {(size.Offset < 0 ? "-" : "+")} {Pixels(Math.Abs(size.Offset))})",
        _ => fallback
    };

    private static string CssColor(Color color)
    {
        static int Byte(float channel) => (int)Math.Clamp(channel * 255 + .5f, 0, 255);
        string rgb = $"{Byte(color.R)}, {Byte(color.G)}, {Byte(color.B)}";
        return color.IsOpaque ? $"rgb({rgb})" : $"rgba({rgb}, {NumberText(color.A)})";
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

    internal string ComputedValue(int id, string name, int pseudo)
    {
        if (!_dom.IsElement(id)) return "";
        Ensure(true);
        if (id >= _boxes.Length || !_dom.InComposition(id))
            return CssCascade.GetProperty(_dom.Attribute(id, "style"), name) ?? "";
        ref readonly var box = ref _boxes[id];
        var s = box.Style;
        string? content = null;
        CssVariableEnvironment? env = null;
        if (pseudo != 0)
            s = CascadeAt(id).PseudoStyle(id, pseudo == 1, s, out content, out env);
        if (name == "content") return content == null ? "normal" :
            "\"" + content.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        if (name.StartsWith("--", StringComparison.Ordinal))
        {
            if (pseudo == 0) env = CascadeAt(id).EnvironmentAt(id);
            return name == "--" ? env == null ? "" : string.Join('\n', env.Names) : env?.Get(name) ?? "";
        }
        var edges = s.Flow?.Edges;
        float t = edges?.Top ?? 0, r = edges?.Right ?? 0, b = edges?.Bottom ?? 0, l = edges?.Left ?? 0;
        bool measured = pseudo == 0 && box.Measured && s.Display != BoxDisplay.None;
        var rect = pseudo == 0 ? box.Local : default;
        float dx = s.TranslateX + rect.Width * s.TranslateXFraction, dy = s.TranslateY + rect.Height * s.TranslateYFraction;
        return name switch
        {
            "display" => DisplayName(s.Display),
            "position" => Position(s).ToString().ToLowerInvariant(),
            "pointer-events" => s.IgnorePointer ? "none" : "auto",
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
            "padding-top" => Pixels(s.PaddingTop - t), "padding-right" => Pixels(s.PaddingRight - r),
            "padding-bottom" => Pixels(s.PaddingBottom - b), "padding-left" => Pixels(s.PaddingLeft - l),
            "margin-top" => Pixels(s.MarginTop), "margin-right" => Pixels(s.MarginRight),
            "margin-bottom" => Pixels(s.MarginBottom), "margin-left" => Pixels(s.MarginLeft),
            "border-top-width" => Pixels(t), "border-right-width" => Pixels(r),
            "border-bottom-width" => Pixels(b), "border-left-width" => Pixels(l),
            "border-color" or "border-top-color" or "border-right-color" or "border-bottom-color" or "border-left-color" => CssColor(edges?.Ink ?? s.Foreground),
            "color" => CssColor(s.Foreground), "background-color" => CssColor(s.Background),
            "opacity" => NumberText(s.Opacity),
            "transform" => !s.HasTransform && dx == 0 && dy == 0 ? "none" : $"matrix(1, 0, 0, 1, {NumberText(dx)}, {NumberText(dy)})",
            "transform-origin" => Pixels(rect.Width / 2) + " " + Pixels(rect.Height / 2),
            "overflow" or "overflow-x" or "overflow-y" => s.Overflow.ToString().ToLowerInvariant(),
            "grid-template-columns" => pseudo != 0 ? "none" : TrackText((box.Flow as GridFlow)?.ColumnSizes),
            "grid-template-rows" => pseudo != 0 ? "none" : TrackText((box.Flow as GridFlow)?.RowSizes),
            "font-size" => Pixels(s.FontSize), "line-height" => Pixels(s.LineHeight),
            "font-weight" => s.FontWeight.ToString(CultureInfo.InvariantCulture),
            "font-family" => s.FontList?.Source ?? (s.Family == GenericFamily.Default ? "sans-serif" : s.Family.ToString()),
            "font-style" => s.FontStyle.ToString().ToLowerInvariant(),
            "text-align" => s.Align.ToString().ToLowerInvariant(),
            "text-decoration-line" or "text-decoration" => s.Decoration.ToString().ToLowerInvariant().Replace("linethrough","line-through").Replace(", "," "),
            "white-space" => s.WhiteSpace switch
            {
                WhiteSpace.PreLine => "pre-line", WhiteSpace.PreWrap => "pre-wrap", WhiteSpace.BreakSpaces => "break-spaces",
                _ => s.WhiteSpace.ToString().ToLowerInvariant()
            },
            "animation-name" => s.Animation?.Name ?? "none",
            "animation-duration" => NumberText((s.Animation?.Duration ?? 0) / 1000) + "s",
            "transition-duration" => NumberText(s.TransitionDuration / 1000) + "s",
            _ => pseudo != 0 ? "" : CssCascade.GetProperty(_dom.Attribute(id, "style"), name) ?? ""
        };
    }

    internal int OffsetMetric(int id, int kind)
    {
        Ensure(true);
        if (id >= _boxes.Length || !_dom.InComposition(id) || _boxes[id].Style.Display == BoxDisplay.None)
            return kind == 0 ? -1 : 0;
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
