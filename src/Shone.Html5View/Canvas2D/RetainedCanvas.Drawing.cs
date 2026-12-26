using System.Numerics;
using AwAUI;
using AwAUI.Graphics;

namespace Shone.Html5;

internal sealed partial class RetainedCanvas
{
    private static readonly string[] Composites = ["source-over", "source-in", "source-out", "source-atop", "destination-over",
        "destination-in", "destination-out", "destination-atop", "lighter", "copy", "xor", "multiply", "screen", "overlay",
        "darken", "lighten", "color-dodge", "color-burn", "hard-light", "soft-light", "difference", "exclusion", "hue",
        "saturation", "color", "luminosity"];
    private static readonly string[] Caps = ["butt", "round", "square"], Joins = ["miter", "round", "bevel"],
        Alignments = ["start", "end", "left", "right", "center"], Baselines = ["top", "hanging", "middle", "alphabetic", "ideographic", "bottom"];

    private static object Style(CanvasStyle style)
    {
        if (style.GradientValue is { } gradient) return gradient;
        if (style.PatternValue is { } pattern) return pattern;
        var c = style.ColorValue;
        int r = (int)MathF.Round(c.R * 255), g = (int)MathF.Round(c.G * 255), b = (int)MathF.Round(c.B * 255);
        return c.A >= 1 ? $"#{r:x2}{g:x2}{b:x2}" : FormattableString.Invariant($"rgba({r}, {g}, {b}, {c.A:0.###})");
    }

    internal override object GetStyle(int id, string name)
    {
        var ctx = Get(id).Context;
        return name switch
        {
            "fillStyle" => Style(ctx.FillStyle), "strokeStyle" => Style(ctx.StrokeStyle),
            "lineWidth" => ctx.LineWidth, "miterLimit" => ctx.MiterLimit, "lineDashOffset" => ctx.LineDashOffset,
            "lineCap" => Caps[(int)ctx.LineCap], "lineJoin" => Joins[(int)ctx.LineJoin],
            "globalAlpha" => ctx.GlobalAlpha, "globalCompositeOperation" => Composites[(int)ctx.GlobalCompositeOperation],
            "font" => ctx.Font, "textAlign" => Alignments[(int)ctx.TextAlign], "textBaseline" => Baselines[(int)ctx.TextBaseline],
            "imageSmoothingEnabled" => ctx.ImageSmoothingEnabled,
            "filter" => ctx.FilterText,
            "letterSpacing" => ctx.Spacing(false), "wordSpacing" => ctx.Spacing(true), "fontKerning" => ctx.FontKerning,
            "shadowColor" => Style(new CanvasStyle(ctx.ShadowColor)),
            "shadowBlur" => ctx.ShadowBlur, "shadowOffsetX" => ctx.ShadowOffsetX, "shadowOffsetY" => ctx.ShadowOffsetY,
            _ => throw new ArgumentOutOfRangeException(nameof(name))
        };
    }

    internal override void SetGlobalAlpha(int id, float value) => Get(id).Context.GlobalAlpha = value;

    internal override void SetStyle(int id, string name, object value)
    {
        var ctx = Get(id).Context;
        switch (name)
        {
            case "fillStyle": ctx.FillStyle = value switch { CanvasGradient fg => new CanvasStyle(fg), CanvasPattern fp => new CanvasStyle(fp), _ => CanvasStyle.FromCss((string)value) }; break;
            case "strokeStyle": ctx.StrokeStyle = value switch { CanvasGradient sg => new CanvasStyle(sg), CanvasPattern sp => new CanvasStyle(sp), _ => CanvasStyle.FromCss((string)value) }; break;
            case "globalAlpha": ctx.GlobalAlpha = (float)value; break;
            case "lineWidth": ctx.LineWidth = (float)value; break;
            case "miterLimit": ctx.MiterLimit = (float)value; break;
            case "lineDashOffset": ctx.LineDashOffset = (float)value; break;
            case "lineCap" when Array.IndexOf(Caps, (string)value) is >= 0 and var cap: ctx.LineCap = (StrokeCap)cap; break;
            case "lineJoin" when Array.IndexOf(Joins, (string)value) is >= 0 and var join: ctx.LineJoin = (StrokeJoin)join; break;
            case "globalCompositeOperation" when Array.IndexOf(Composites, (string)value) is >= 0 and var op:
                ctx.GlobalCompositeOperation = (CanvasCompositeOperation)op; break;
            case "font" when Canvas2DStyleParser.ParseFont((string)value) is { Size: <= 1024 } font && font.Raw == ((string)value).Trim():
                ctx.Font = font.Raw; break;
            case "textAlign" when Array.IndexOf(Alignments, (string)value) is >= 0 and var align: ctx.TextAlign = (CanvasTextAlign)align; break;
            case "textBaseline" when Array.IndexOf(Baselines, (string)value) is >= 0 and var baseline:
                ctx.TextBaseline = (CanvasTextBaseline)baseline; break;
            case "imageSmoothingEnabled": ctx.ImageSmoothingEnabled = (bool)value; break;
            case "filter": ctx.FilterText=(string)value;break;
            case "letterSpacing": case "wordSpacing": ctx.SetSpacing(name == "wordSpacing", (string)value); break;
            case "fontKerning": ctx.FontKerning = (string)value; break;
            case "shadowColor" when Canvas2DStyleParser.TryParseColor((string)value,out var color): ctx.ShadowColor=color; break;
            case "shadowBlur" when value is float blur and <=256: ctx.ShadowBlur=blur; break;
            case "shadowOffsetX":ctx.ShadowOffsetX=(float)value;break;
            case "shadowOffsetY":ctx.ShadowOffsetY=(float)value;break;
        }
    }

    internal override PageGradient Gradient(int id, ReadOnlySpan<float> a) => a.Length switch
    {
        3 => Get(id).Context.CreateConicGradient(a[0], a[1], a[2]),
        4 => Get(id).Context.CreateLinearGradient(a[0], a[1], a[2], a[3]),
        6 => Get(id).Context.CreateRadialGradient(a[0], a[1], a[2], a[3], a[4], a[5]),
        _ => throw new ArgumentException("Invalid canvas gradient coordinates.", nameof(a))
    };

    internal override PagePattern? Pattern(int id, int source, int repetition, bool fromCanvas=false)
    {
        if ((uint)repetition > (uint)CanvasPatternRepetition.NoRepeat) throw new ArgumentOutOfRangeException(nameof(repetition));
        Bitmap? image;
        if(fromCanvas)
        {
            var size=Get(source).Size;
            if (size.Width<=0 || size.Height<=0 || (long)size.Width*size.Height>MaxPixelsPerCall ||
                Read(source,0,0,size.Width,size.Height) is not { } pixels) return null;
            image=Bitmap.FromRgbaUnpremultiplied(pixels,size);
        }
        else if (!_images.TryGetValue(source, out image)) return null;
        _patternImages.Add(image);
        return Get(id).Context.CreatePattern(image, (CanvasPatternRepetition)repetition);
    }

    internal override PagePath NewPath() => new Canvas2DPath();
    internal override bool UsePath(int id,PagePath path,CanvasAction action,bool evenOdd,float x,float y)
    {
        var surface=Get(id);
        var context=surface.Context;
        var geometry=(Canvas2DPath)path;
        var rule=Rule(evenOdd);
        switch(action)
        {
            case CanvasAction.HitFill:return context.IsPointInPath(geometry,x,y,rule);
            case CanvasAction.HitStroke:return context.IsPointInStroke(geometry,x,y);
            case CanvasAction.Clip:context.Clip(geometry,rule);return false;
        }
        if(!context.CanDraw || geometry.IsEmpty || surface.Size.Width==0 || surface.Size.Height==0) return false;
        surface.Begin(1+path.Cost,fill:action==CanvasAction.Fill);
        try
        {
            if(action==CanvasAction.Stroke)context.Stroke(geometry);
            else context.Fill(geometry,rule);
        }
        finally { context.EndDraw(); }
        Changed(surface);
        return false;
    }

    internal override Matrix3x2 Transform(int id) => Get(id).Context.GetTransform();
    internal override ReadOnlySpan<float> Dash(int id) => Get(id).Context.GetLineDash();
    private static CanvasFillRule Rule(bool evenOdd) => evenOdd ? CanvasFillRule.EvenOdd : CanvasFillRule.NonZero;
    internal override bool Contains(int id, float x, float y, bool evenOdd) => Get(id).Context.IsPointInPath(x, y, Rule(evenOdd));
    internal override bool ContainsStroke(int id, float x, float y) => Get(id).Context.IsPointInStroke(x, y);

    private static string Text(string text)
    {
        if (text.Length > 4096) throw new InvalidOperationException("Canvas text budget exceeded.");
        return text.Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ').Replace('\f', ' ');
    }

    internal override PageTextMetrics Measure(int id, string text)
    {
        var m = Get(id).Context.MeasureText(Text(text));
        return new(m.Width, m.ActualBoundingBoxLeft, m.ActualBoundingBoxRight, m.ActualBoundingBoxAscent, m.ActualBoundingBoxDescent);
    }

    internal override void Execute(int id, CanvasAction action, ReadOnlySpan<float> a, string? text = null)
    {
        var s = Get(id);
        var c = s.Context;
        if (action is >= CanvasAction.ClosePath and <= CanvasAction.Ellipse)
        {
            if (s.PathCost >= 4096) throw new InvalidOperationException("Canvas path budget exceeded.");
            s.PathCost++;
        }
        switch (action)
        {
            case CanvasAction.Save: c.Save(); return;
            case CanvasAction.Restore: c.Restore(); return;
            case CanvasAction.Reset: Resize(id, s.Size.Width, s.Size.Height); return;
            case CanvasAction.Translate: c.Translate(a[0], a[1]); return;
            case CanvasAction.Scale: c.Scale(a[0], a[1]); return;
            case CanvasAction.Rotate: c.Rotate(a[0]); return;
            case CanvasAction.Transform: c.Transform(a[0], a[1], a[2], a[3], a[4], a[5]); return;
            case CanvasAction.SetTransform: c.SetTransform(a[0], a[1], a[2], a[3], a[4], a[5]); return;
            case CanvasAction.ResetTransform: c.ResetTransform(); return;
            case CanvasAction.SetLineDash: c.SetLineDash(a); return;
            case CanvasAction.BeginPath: c.BeginPath(); s.PathCost = 0; return;
            case CanvasAction.ClosePath: c.ClosePath(); return;
            case CanvasAction.Rect: c.Rect(a[0], a[1], a[2], a[3]); return;
            case CanvasAction.RoundRect: c.RoundRect(a[0], a[1], a[2], a[3], a[4..]); return;
            case CanvasAction.MoveTo: c.MoveTo(a[0], a[1]); return;
            case CanvasAction.LineTo: c.LineTo(a[0], a[1]); return;
            case CanvasAction.QuadraticCurveTo: c.QuadraticCurveTo(a[0], a[1], a[2], a[3]); return;
            case CanvasAction.BezierCurveTo: c.BezierCurveTo(a[0], a[1], a[2], a[3], a[4], a[5]); return;
            case CanvasAction.Arc: c.Arc(a[0], a[1], a[2], a[3], a[4], a[5] != 0); return;
            case CanvasAction.ArcTo: c.ArcTo(a[0], a[1], a[2], a[3], a[4]); return;
            case CanvasAction.Ellipse: c.Ellipse(a[0], a[1], a[2], a[3], a[4], a[5], a[6], a[7] != 0); return;
            case CanvasAction.Clip: c.Clip(Rule(a[0] != 0)); return;
        }
        if (!c.CanDraw || s.Size.Width == 0 || s.Size.Height == 0) return;
        if (text != null) text = Text(text);
        int cost = action is CanvasAction.Fill or CanvasAction.Stroke ? s.PathCost : text?.Length ?? 0;
        s.Begin(1 + cost,fill:action is CanvasAction.Fill or CanvasAction.FillText);
        try
        {
            switch (action)
            {
                case CanvasAction.StrokeRect: c.StrokeRect(a[0], a[1], a[2], a[3]); break;
                case CanvasAction.Fill: c.Fill(Rule(a[0] != 0)); break;
                case CanvasAction.Stroke: c.Stroke(); break;
                case CanvasAction.FillText: c.FillText(text!, a[0], a[1], a.Length > 2 ? a[2] : null); break;
                case CanvasAction.StrokeText: c.StrokeText(text!, a[0], a[1], a.Length > 2 ? a[2] : null); break;
                default: throw new ArgumentOutOfRangeException(nameof(action));
            }
        }
        finally { c.EndDraw(); }
        Changed(s);
    }
}
