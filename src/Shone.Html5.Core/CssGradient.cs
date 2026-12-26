using System.Text;
using AwAUI;
using AwAUI.Graphics;

namespace Shone.Html5;

internal enum CssGradientKind { Linear, Circle, Ellipse, Conic }
internal enum RadialExtentKind : byte { Default, Circle, Ellipse }

internal readonly record struct RadialExtent(RadialExtentKind Kind, float Rx, float Ry, bool RxPercent, bool RyPercent);

internal sealed class CssGradient
{
    private readonly float _angle;
    private readonly CssGradientKind _kind;
    private readonly GradientStop[] _stops;
    // Fraction of the gradient line for percentage-based repeating gradients.
    private readonly float _period;
    // Pixel repeat or gradient-line length for pixel-based linear gradients.
    private readonly float _periodPx;
    private readonly bool _pixelUnits;
    private readonly ObjectPlacement _center;
    private readonly RadialExtent _extent;
    private Rect _bounds;
    private Brush? _brush;

    internal CssGradient(float angle, CssGradientKind kind, GradientStop[] stops, float period,
        ObjectPlacement center, string computedText, RadialExtent extent = default, bool pixelUnits = false, float periodPx = 0)
    {
        _angle = angle;
        _kind = kind;
        _stops = stops;
        _period = period;
        _center = center;
        ComputedText = computedText;
        _extent = extent;
        _pixelUnits = pixelUnits;
        _periodPx = periodPx;
    }

    internal string ComputedText { get; }

    internal Brush BrushFor(Rect rect)
    {
        if (_brush != null && _bounds == rect) return _brush;
        _bounds = rect;
        float x = rect.X + rect.Width * _center.Fx + _center.X, y = rect.Y + rect.Height * _center.Fy + _center.Y;
        var spread = _period > 0 || _periodPx > 0 ? SpreadMode.Repeat : SpreadMode.Pad;
        float length = _period > 0 ? _period : 1;
        if (_kind == CssGradientKind.Conic)
            return _brush = new ConicGradientBrush(new(x, y), (_angle - 90) * MathF.PI / 180, _stops.AsSpan(), spread, 0, length);
        if (_kind is CssGradientKind.Circle or CssGradientKind.Ellipse)
        {
            float radius;
            if (_kind == CssGradientKind.Circle)
            {
                if (_extent.Kind == RadialExtentKind.Circle)
                    radius = _extent.RxPercent ? _extent.Rx * .01f * rect.Width : _extent.Rx;
                else
                {
                    // The default farthest-corner circle passes through the farthest corner.
                    float rx = Math.Max(Math.Abs(x - rect.Left), Math.Abs(rect.Right - x));
                    float ry = Math.Max(Math.Abs(y - rect.Top), Math.Abs(rect.Bottom - y));
                    radius = float.Hypot(rx, ry);
                }
                return _brush = new RadialGradientBrush(new(x, y), radius * length, _stops.AsSpan(), spread);
            }
            float radiusX, radiusY;
            bool stretch;
            if (_extent.Kind == RadialExtentKind.Ellipse)
            {
                radiusX = _extent.RxPercent ? _extent.Rx * .01f * rect.Width : _extent.Rx;
                radiusY = _extent.RyPercent ? _extent.Ry * .01f * rect.Height : _extent.Ry;
                stretch = false;
            }
            else
            {
                // The default farthest-corner ellipse passes through both far edges at once.
                radiusX = Math.Max(Math.Abs(x - rect.Left), Math.Abs(rect.Right - x));
                radiusY = Math.Max(Math.Abs(y - rect.Top), Math.Abs(rect.Bottom - y));
                stretch = true;
            }
            if (radiusX <= 0 || radiusY <= 0) return _brush = new RadialGradientBrush(new(x, y), 1, _stops.AsSpan(), spread);
            var transform = System.Numerics.Matrix3x2.CreateScale(1, radiusY / radiusX, new System.Numerics.Vector2(x, y));
            return _brush = new RadialGradientBrush(new(x, y), (stretch ? radiusX * MathF.Sqrt(2) : radiusX) * length, _stops.AsSpan(), spread, transform);
        }
        var (dx, cos) = MathF.SinCos(_angle * MathF.PI / 180);
        float extent = (Math.Abs(dx) * rect.Width + Math.Abs(cos) * rect.Height) / 2;
        if (_pixelUnits)
        {
            float span = _periodPx > 0 ? _periodPx : Math.Max(2 * extent, .001f);
            ReadOnlySpan<GradientStop> stops = _stops;
            GradientStop[]? normalized = null;
            if (_periodPx <= 0)
            {
                normalized = new GradientStop[_stops.Length];
                for (int i = 0; i < _stops.Length; i++) normalized[i] = new(_stops[i].Offset / span, _stops[i].Color);
                stops = normalized;
            }
            var start = new Point(x - dx * extent, y + cos * extent);
            var end = new Point(start.X + dx * span, start.Y - cos * span);
            return _brush = new LinearGradientBrush(start, end, stops, spread);
        }
        return _brush = new LinearGradientBrush(new(x - dx * extent, y + cos * extent),
            new(x + dx * extent * (2 * length - 1), y - cos * extent * (2 * length - 1)), _stops.AsSpan(), spread);
    }
}

internal sealed class CssImageStack(CssGradient[] layers, string computedText)
{
    internal CssGradient[] Layers { get; } = layers;
    internal string ComputedText { get; } = computedText;
}

internal sealed partial class CssCascade
{
    private readonly List<CssGradient> _gradients = [];
    private readonly Dictionary<string,int> _gradientIds = new(StringComparer.Ordinal);
    private readonly List<CssImageStack> _gradientStacks = [];
    private readonly Dictionary<string,int> _gradientStackIds = new(StringComparer.Ordinal);

    private static bool ParseImage(ReadOnlySpan<char> value, ulong rank, Span<Declaration> block, CssCascade? owner, Property property = Property.Image)
    {
        if (value is "none" or "initial" or "unset" or "inherit")
        {
            Declaration reset = new() { Unit = value is "inherit" ? Unit.Inherit : Unit.Initial };
            Put(block, property, rank, reset);
            Put(block, property == Property.Image ? Property.ImageLayers : Property.MaskLayers, rank, reset);
            return true;
        }
        if (FindTopLevel(value, ",") != value.Length)
        {
            List<int>? ids = owner == null ? null : [];
            StringBuilder? text = owner == null ? null : new StringBuilder();
            var rest = value;
            int layers = 0;
            while (true)
            {
                int comma = FindTopLevel(rest, ",");
                var part = rest[..comma].Trim();
                if (part.IsEmpty || layers >= 16 || !ParseGradient(part, owner, out int layerId, out string? layerText)) return false;
                if (owner != null)
                {
                    if (layers > 0) text!.Append(", ");
                    text!.Append(layerText);
                    ids!.Add(layerId);
                }
                layers++;
                if (comma == rest.Length) break;
                rest = rest[(comma + 1)..];
            }
            if (owner == null) return true;
            string stackKey = value.ToString();
            if (!owner._gradientStackIds.TryGetValue(stackKey, out int stack))
            {
                if (owner._gradientStacks.Count >= 256) return false;
                var gradientLayers = new CssGradient[ids!.Count];
                for (int i = 0; i < ids.Count; i++) gradientLayers[i] = owner._gradients[ids[i] - 1];
                owner._gradientStacks.Add(new CssImageStack(gradientLayers, text!.ToString()));
                stack = owner._gradientStackIds[stackKey] = owner._gradientStacks.Count;
            }
            Put(block, property == Property.Image ? Property.ImageLayers : Property.MaskLayers, rank, new() { Number = stack });
            Put(block, property, rank, new());
            return true;
        }
        if (!ParseGradient(value, owner, out int id, out _)) return false;
        if (owner == null) return true;
        Put(block, property, rank, new() { Number = id });
        Put(block, property == Property.Image ? Property.ImageLayers : Property.MaskLayers, rank, new());
        return true;
    }

    private static bool ParseGradient(ReadOnlySpan<char> value, CssCascade? owner, out int id, out string? computedText)
    {
        id = 0;
        computedText = null;
        if (!value.EndsWith(")")) return false;
        bool repeat = value.StartsWith("repeating-");
        var function = repeat ? value[10..] : value;
        bool radial = function.StartsWith("radial-gradient("), conic = function.StartsWith("conic-gradient(");
        bool linear = function.StartsWith("linear-gradient(");
        if (!radial && !conic && !linear) return false;
        string key = value.ToString();
        if (owner != null && owner._gradientIds.TryGetValue(key, out int cached))
        {
            id = cached;
            computedText = owner._gradients[cached - 1].ComputedText;
            return true;
        }
        if (owner?._gradients.Count >= 1024) return false;
        var args = function[(conic ? 15 : 16)..^1];
        bool pixelUnits = linear && HasPixelStops(args);
        float angle = conic ? 0 : 180;
        var kind = radial ? CssGradientKind.Ellipse : conic ? CssGradientKind.Conic : CssGradientKind.Linear;
        var center = ObjectPlacement.Center;
        RadialExtent extent = default;
        var computed = owner == null ? null : new StringBuilder().Append(value[..(value.IndexOf('(') + 1)]);
        Span<GradientStop> stops = stackalloc GradientStop[32];
        ReadOnlySpan<char> interpolation = default;
        int count = 0, anchor = -1;
        bool first = true;
        while (true)
        {
            int comma = FindTopLevel(args, ",");
            var part = args[..comma].Trim();
            bool last = comma == args.Length;
            if (part.IsEmpty || count == stops.Length) return false;
            if (first && !last && part.StartsWith("in "))
            {
                interpolation = part[3..].Trim();
                if (interpolation is not ("oklab" or "oklch" or "lab" or "lch" or "srgb" or "srgb-linear")) return false;
                computed?.Append(part);
            }
            else if (first && !last && radial && TryRadialPrelude(part, out var radialKind, out var radialCenter, out var radialExtent))
            {
                kind = radialKind;
                center = radialCenter;
                extent = radialExtent;
                if (computed != null) AppendRadialPrelude(computed, kind, center, extent);
            }
            else if (first && !last && conic && part.StartsWith("from ") && part.EndsWith("deg"))
            {
                if (!Number(part[5..^3], out angle)) return false;
                angle %= 360;
                if (angle != 0) computed?.Append(part);
            }
            else if (first && !last && linear && part.StartsWith("to "))
            {
                angle = part switch { "to top" => 0, "to right" => 90, "to bottom" => 180, "to left" => 270, _ => -1 };
                if (angle < 0) return false;
                if (angle != 180) computed?.Append(part);
            }
            else if (first && !last && linear && part.EndsWith("deg"))
            {
                if (!Number(part[..^3], out angle)) return false;
                angle %= 360;
                if (angle != 180) computed?.Append(part);
            }
            else
            {
                var stop = part;
                bool explicitOffset = true;
                bool pixel = false;
                float offset = 0;
                if (conic && part.EndsWith("deg"))
                {
                    int space = part.LastIndexOf(' ');
                    if (space < 0 || !Number(part[(space + 1)..^3], out float degrees) || degrees is < 0 or > 360) return false;
                    offset = degrees / 360;
                    part = part[..space].TrimEnd();
                }
                else
                {
                    int space = part.LastIndexOf(' ');
                    if (space > 0)
                    {
                        var tail = part[(space + 1)..];
                        if (tail.EndsWith("%"))
                        {
                            if (!Number(tail[..^1], out float percent) || percent is < 0 or > 100) return false;
                            if (pixelUnits && percent != 0) return false;
                            offset = percent / 100;
                            part = part[..space].TrimEnd();
                        }
                        else if (tail.EndsWith("px"))
                        {
                            if (!Number(tail[..^2], out float pixels) || pixels < 0) return false;
                            if (!pixelUnits) return false;
                            offset = pixels;
                            pixel = true;
                            part = part[..space].TrimEnd();
                        }
                        else if (tail is "0")
                        {
                            offset = 0;
                            part = part[..space].TrimEnd();
                        }
                        else explicitOffset = false;
                    }
                    else explicitOffset = false;
                }
                if (!TryColor(part, out var color)) return false;
                if (!explicitOffset)
                {
                    if (last)
                    {
                        if (pixelUnits && count > 0) return false;
                        offset = 1;
                    }
                    else offset = count == 0 ? 0 : -1;
                }
                if (pixelUnits && !pixel && explicitOffset && offset != 0) return false;
                if (computed != null)
                {
                    if (computed[^1] != '(') computed.Append(", ");
                    computed.Append(ColorText(color));
                    if (part.Length < stop.Length) computed.Append(' ').Append(stop[part.Length..].Trim());
                }
                if (offset >= 0 && anchor >= 0)
                {
                    float start = stops[anchor].Offset;
                    offset = Math.Max(start, offset);
                    for (int i = anchor + 1; i < count; i++)
                        stops[i] = new(start + (offset-start)*(i-anchor)/(count-anchor), stops[i].Color);
                }
                if (offset >= 0) anchor = count;
                stops[count++] = new(offset, color);
            }
            if (last) break;
            first = false;
            args = args[(comma+1)..];
        }
        if (count < 2) return false;
        float period = 0, periodPx = 0;
        if (repeat)
        {
            if (pixelUnits)
            {
                periodPx = stops[count-1].Offset;
                if (periodPx <= 0 || stops[0].Offset != 0) return false;
                for (int i = 0; i < count; i++) stops[i] = new(stops[i].Offset / periodPx, stops[i].Color);
            }
            else
            {
                period = stops[count-1].Offset;
                if (period <= 0 || stops[0].Offset != 0) return false;
                for (int i = 0; i < count; i++) stops[i] = new(stops[i].Offset / period, stops[i].Color);
            }
        }
        if (owner == null) return true;
        string resolved = computed!.Append(')').ToString();
        GradientStop[] resolvedStops;
        if (interpolation.IsEmpty || interpolation is "srgb") resolvedStops = stops[..count].ToArray();
        else
        {
            // Bound the stop count even if an author supplies many color stops.
            int steps = Math.Min(16, 31 / (count - 1));
            resolvedStops = new GradientStop[steps * (count - 1) + 1];
            resolvedStops[0] = stops[0];
            for (int i = 1; i < count; i++)
            {
                var a = stops[i - 1];
                var b = stops[i];
                for (int k = 1; k < steps; k++)
                {
                    float t = (float)k / steps;
                    float alpha = float.Lerp(a.Color.A, b.Color.A, t);
                    var color = InterpolateColor(interpolation, a.Color, b.Color, alpha > 0 ? b.Color.A * t / alpha : t, alpha);
                    resolvedStops[(i - 1) * steps + k] = new(float.Lerp(a.Offset, b.Offset, t), color);
                }
                resolvedStops[i * steps] = b;
            }
        }
        owner._gradients.Add(new(angle, kind, resolvedStops, period, center, resolved, extent, pixelUnits, periodPx));
        id = owner._gradients.Count;
        owner._gradientIds.Add(key, id);
        computedText = resolved;
        return true;
    }

    // A linear gradient whose color stops use pixel positions needs geometry-dependent
    // normalization at paint time. Detect that case before choosing stop units.
    private static bool HasPixelStops(ReadOnlySpan<char> args)
    {
        bool firstPart = true;
        while (!args.IsEmpty)
        {
            int comma = FindTopLevel(args, ",");
            var part = args[..comma].Trim();
            if (firstPart) firstPart = false;
            else
            {
                int space = part.LastIndexOf(' ');
                if (space > 0 && part[(space + 1)..].EndsWith("px") && Number(part[(space + 1)..^2], out _)) return true;
            }
            if (comma == args.Length) break;
            args = args[(comma + 1)..];
        }
        return false;
    }

    private static string Axis(float fraction, float offset) => offset == 0
        ? FormattableString.Invariant($"{fraction * 100:0.######}%")
        : FormattableString.Invariant($"{offset:0.######}px");

    private static string ExtentText(float value, bool percent) => percent
        ? FormattableString.Invariant($"{value:0.##}%")
        : FormattableString.Invariant($"{value:0.##}px");

    private static void AppendRadialPrelude(StringBuilder computed, CssGradientKind kind, ObjectPlacement center, RadialExtent extent)
    {
        bool wrote = false;
        if (kind == CssGradientKind.Circle)
        {
            computed.Append("circle");
            wrote = true;
            if (extent.Kind == RadialExtentKind.Circle)
                computed.Append(' ').Append(ExtentText(extent.Rx, extent.RxPercent));
        }
        else if (extent.Kind == RadialExtentKind.Ellipse)
        {
            computed.Append("ellipse ").Append(ExtentText(extent.Rx, extent.RxPercent)).Append(' ').Append(ExtentText(extent.Ry, extent.RyPercent));
            wrote = true;
        }
        if (center != ObjectPlacement.Center)
        {
            if (wrote) computed.Append(' ');
            computed.Append("at ").Append(Axis(center.Fx, center.X)).Append(' ').Append(Axis(center.Fy, center.Y));
        }
    }

    private static bool TryRadialPrelude(ReadOnlySpan<char> text, out CssGradientKind kind, out ObjectPlacement center, out RadialExtent extent)
    {
        kind = CssGradientKind.Ellipse;
        center = ObjectPlacement.Center;
        extent = default;
        var rest = text;
        bool shapeKeyword = false;
        int split = FindTopLevel(rest, Whitespace);
        if (rest[..split] is "circle" or "ellipse")
        {
            shapeKeyword = true;
            if (rest[..split] is "circle") kind = CssGradientKind.Circle;
            rest = rest[split..].TrimStart();
            if (rest.IsEmpty) return true;
        }
        bool positioned = false, cornerKeyword = false;
        float first = 0, second = 0;
        bool firstPercent = false, secondPercent = false;
        int sizes = 0;
        while (!rest.IsEmpty)
        {
            split = FindTopLevel(rest, Whitespace);
            var token = rest[..split];
            var remaining = rest[split..].TrimStart();
            if (token is "at")
            {
                Declaration position = default;
                if (!ParseObjectPosition(remaining, ref position)) return false;
                center = new(position.FractionX, position.FractionY, position.Number, position.Y);
                positioned = true;
                rest = default;
                break;
            }
            if (token is "closest-side" or "farthest-side" or "closest-corner" or "farthest-corner")
            {
                if (sizes != 0 || cornerKeyword) return false;
                // Only the default farthest-corner keyword is modeled exactly.
                if (token != "farthest-corner") return false;
                cornerKeyword = true;
                rest = remaining;
                continue;
            }
            if (sizes == 2) return false;
            bool percent = false;
            var number = token;
            if (number.EndsWith("%")) percent = true;
            else if (number.EndsWith("px")) number = number[..^2];
            else if (number is not "0") return false;
            if (percent) number = number[..^1];
            if (!Number(number, out float amount) || amount < 0) return false;
            if (sizes == 0) { first = amount; firstPercent = percent; }
            else { second = amount; secondPercent = percent; }
            sizes++;
            rest = remaining;
        }
        if (!shapeKeyword && !positioned && !cornerKeyword && sizes == 0) return false;
        if (sizes == 1)
        {
            if (kind != CssGradientKind.Circle) return false;
            extent = new(RadialExtentKind.Circle, first, first, firstPercent, firstPercent);
        }
        else if (sizes == 2)
        {
            if (kind == CssGradientKind.Circle) return false;
            extent = new(RadialExtentKind.Ellipse, first, second, firstPercent, secondPercent);
        }
        return true;
    }
}
