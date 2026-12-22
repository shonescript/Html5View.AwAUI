using System;
using System.Collections.Generic;
using AwAUI;
using AwAUI.Graphics;

namespace Shone.Html5;

/// <summary>Ordered operations emitted only by the typed recorder.</summary>
internal enum Canvas2DOp : byte
{
    Save = 1,
    Restore = 2,
    Reset = 3,
    Translate = 4,
    Scale = 5,
    Rotate = 6,
    Transform = 7,
    SetTransform = 8,
    ResetTransform = 9,

    SetFillColor = 10,
    SetStrokeColor = 11,
    SetFillCss = 12,
    SetStrokeCss = 13,
    SetFillLinearGradient = 14,
    SetFillRadialGradient = 15,
    SetGlobalAlpha = 16,
    SetComposite = 17,
    SetLineWidth = 18,
    SetLineCap = 19,
    SetLineJoin = 20,
    SetMiterLimit = 21,
    SetLineDash = 22,
    SetLineDashOffset = 23,
    SetShadow = 24,
    SetFont = 25,
    SetTextAlign = 26,
    SetTextBaseline = 27,

    ClearRect = 30,
    FillRect = 31,
    StrokeRect = 32,

    BeginPath = 40,
    ClosePath = 41,
    MoveTo = 42,
    LineTo = 43,
    QuadraticCurveTo = 44,
    BezierCurveTo = 45,
    Arc = 46,
    ArcTo = 47,
    Ellipse = 48,
    Rect = 49,
    RoundRect = 50,
    Fill = 51,
    Stroke = 52,
    Clip = 53,

    FillText = 60,
    StrokeText = 61,
    DrawImage = 62,
}

/// <summary>
/// Reusable, single-owner recording segment. Images are borrowed until the segment is cleared.
/// CommandCount counts input operations, not display-list packets or GPU draws.
/// </summary>
internal sealed class Canvas2DCommandBuffer
{
    // G1 segments are bounded. Check budgets before appending an opcode so a rejected
    // command cannot leave an incomplete payload. One opcode takes at most one integer.
    internal const int MaxCommands = 65_536;
    const int MaxFloats = MaxCommands * 16;

    byte[] _ops = new byte[256];
    Rect[] _fillRectangles = new Rect[256];
    float[] _floats = new float[1024];
    int[] _ints = new int[256];
    readonly List<string> _strings = new(64);
    readonly List<Bitmap> _images = new(8);

    int _opCount;
    int _rectCount;
    int _floatCount;
    int _intCount;

    public int CommandCount => _opCount;
    public ReadOnlySpan<byte> Ops => _ops.AsSpan(0, _opCount);
    public ReadOnlySpan<Rect> FillRectangles => _fillRectangles.AsSpan(0, _rectCount);
    public ReadOnlySpan<float> Floats => _floats.AsSpan(0, _floatCount);
    public ReadOnlySpan<int> Ints => _ints.AsSpan(0, _intCount);
    public IReadOnlyList<string> Strings => _strings;
    public IReadOnlyList<Bitmap> Images => _images;

    public void Clear()
    {
        _opCount = 0;
        _rectCount = 0;
        _floatCount = 0;
        _intCount = 0;
        _strings.Clear();
        _images.Clear();
    }

    // ------------------------------------------------------------ Typed encoders

    public void Save() => PushOp(Canvas2DOp.Save);
    public void Restore() => PushOp(Canvas2DOp.Restore);
    public void Reset() => PushOp(Canvas2DOp.Reset);
    public void ResetTransform() => PushOp(Canvas2DOp.ResetTransform);

    public void Translate(float x, float y) { PushOp(Canvas2DOp.Translate); PushFloats(x, y); }
    public void Scale(float x, float y) { PushOp(Canvas2DOp.Scale); PushFloats(x, y); }
    public void Rotate(float radians) { PushOp(Canvas2DOp.Rotate); PushFloat(radians); }
    public void Transform(float a, float b, float c, float d, float e, float f) { PushOp(Canvas2DOp.Transform); PushFloats(a, b, c, d, e, f); }
    public void SetTransform(float a, float b, float c, float d, float e, float f) { PushOp(Canvas2DOp.SetTransform); PushFloats(a, b, c, d, e, f); }

    public void SetFillColor(Color c) { PushOp(Canvas2DOp.SetFillColor); PushFloats(c.R, c.G, c.B, c.A); }
    public void SetStrokeColor(Color c) { PushOp(Canvas2DOp.SetStrokeColor); PushFloats(c.R, c.G, c.B, c.A); }
    public void SetFillCss(string css) { PushOp(Canvas2DOp.SetFillCss); PushInt(AddString(css)); }
    public void SetStrokeCss(string css) { PushOp(Canvas2DOp.SetStrokeCss); PushInt(AddString(css)); }
    public void SetGlobalAlpha(float alpha) { PushOp(Canvas2DOp.SetGlobalAlpha); PushFloat(alpha); }
    public void SetComposite(CanvasCompositeOperation op) { PushOp(Canvas2DOp.SetComposite); PushInt((int)op); }
    public void SetLineWidth(float width) { PushOp(Canvas2DOp.SetLineWidth); PushFloat(width); }
    public void SetLineCap(StrokeCap cap) { PushOp(Canvas2DOp.SetLineCap); PushInt((int)cap); }
    public void SetLineJoin(StrokeJoin join) { PushOp(Canvas2DOp.SetLineJoin); PushInt((int)join); }
    public void SetMiterLimit(float limit) { PushOp(Canvas2DOp.SetMiterLimit); PushFloat(limit); }
    public void SetLineDashOffset(float offset) { PushOp(Canvas2DOp.SetLineDashOffset); PushFloat(offset); }

    public void SetLineDash(ReadOnlySpan<float> segments)
    {
        PushOp(Canvas2DOp.SetLineDash, segments.Length);
        PushInt(segments.Length);
        EnsureFloats(_floatCount + segments.Length);
        segments.CopyTo(_floats.AsSpan(_floatCount));
        _floatCount += segments.Length;
    }

    public void SetShadow(float blur, float offsetX, float offsetY, Color color)
    {
        PushOp(Canvas2DOp.SetShadow);
        PushFloats(blur, offsetX, offsetY, color.R, color.G, color.B, color.A);
    }

    public void SetFont(string font) { PushOp(Canvas2DOp.SetFont); PushInt(AddString(font)); }
    public void SetTextAlign(CanvasTextAlign align) { PushOp(Canvas2DOp.SetTextAlign); PushInt((int)align); }
    public void SetTextBaseline(CanvasTextBaseline baseline) { PushOp(Canvas2DOp.SetTextBaseline); PushInt((int)baseline); }

    public void ClearRect(float x, float y, float w, float h) { PushOp(Canvas2DOp.ClearRect); PushFloats(x, y, w, h); }

    // Keep geometry in DrawingContext's native input format; no repacking on replay.
    public void FillRect(float x, float y, float w, float h)
    {
        PushOp(Canvas2DOp.FillRect, 0);
        if (_rectCount == _fillRectangles.Length)
            Array.Resize(ref _fillRectangles, _rectCount * 2);
        _fillRectangles[_rectCount++] = Canvas2DContext.NormalizeRect(x, y, w, h);
    }

    public void StrokeRect(float x, float y, float w, float h) { PushOp(Canvas2DOp.StrokeRect); PushFloats(x, y, w, h); }

    public void BeginPath() => PushOp(Canvas2DOp.BeginPath);
    public void ClosePath() => PushOp(Canvas2DOp.ClosePath);
    public void MoveTo(float x, float y) { PushOp(Canvas2DOp.MoveTo); PushFloats(x, y); }
    public void LineTo(float x, float y) { PushOp(Canvas2DOp.LineTo); PushFloats(x, y); }
    public void QuadraticCurveTo(float cpx, float cpy, float x, float y) { PushOp(Canvas2DOp.QuadraticCurveTo); PushFloats(cpx, cpy, x, y); }
    public void BezierCurveTo(float cp1x, float cp1y, float cp2x, float cp2y, float x, float y) { PushOp(Canvas2DOp.BezierCurveTo); PushFloats(cp1x, cp1y, cp2x, cp2y, x, y); }

    public void Arc(float x, float y, float radius, float startAngle, float endAngle, bool counterclockwise = false)
    {
        PushOp(Canvas2DOp.Arc);
        PushFloats(x, y, radius, startAngle, endAngle);
        PushInt(counterclockwise ? 1 : 0);
    }

    public void ArcTo(float x1, float y1, float x2, float y2, float radius)
    {
        PushOp(Canvas2DOp.ArcTo);
        PushFloats(x1, y1, x2, y2, radius);
    }

    public void Ellipse(float x, float y, float rx, float ry, float rotation, float startAngle, float endAngle, bool counterclockwise = false)
    {
        PushOp(Canvas2DOp.Ellipse);
        PushFloats(x, y, rx, ry, rotation, startAngle, endAngle);
        PushInt(counterclockwise ? 1 : 0);
    }

    public void Rect(float x, float y, float w, float h) { PushOp(Canvas2DOp.Rect); PushFloats(x, y, w, h); }
    public void RoundRect(float x, float y, float w, float h, float radius) { PushOp(Canvas2DOp.RoundRect); PushFloats(x, y, w, h, radius); }
    public void Fill(CanvasFillRule rule = CanvasFillRule.NonZero) { PushOp(Canvas2DOp.Fill); PushInt((int)rule); }
    public void Stroke() => PushOp(Canvas2DOp.Stroke);
    public void Clip(CanvasFillRule rule = CanvasFillRule.NonZero) { PushOp(Canvas2DOp.Clip); PushInt((int)rule); }

    public void FillText(string text, float x, float y, float? maxWidth = null)
    {
        PushOp(Canvas2DOp.FillText);
        PushInt(AddString(text));
        PushFloats(x, y, maxWidth ?? -1f);
    }

    public void StrokeText(string text, float x, float y, float? maxWidth = null)
    {
        PushOp(Canvas2DOp.StrokeText);
        PushInt(AddString(text));
        PushFloats(x, y, maxWidth ?? -1f);
    }

    public void DrawImage(Bitmap image, float sx, float sy, float sw, float sh, float dx, float dy, float dw, float dh)
    {
        PushOp(Canvas2DOp.DrawImage);
        int idx = _images.Count;
        _images.Add(image);
        PushInt(idx);
        PushFloats(sx, sy, sw, sh, dx, dy, dw, dh);
    }

    public void SetFillLinearGradient(float x0, float y0, float x1, float y1, ReadOnlySpan<GradientStop> stops)
    {
        PushOp(Canvas2DOp.SetFillLinearGradient, checked(4 + stops.Length * 5));
        PushFloats(x0, y0, x1, y1);
        PushInt(stops.Length);
        for (int i = 0; i < stops.Length; i++)
        {
            var s = stops[i];
            PushFloats(s.Offset, s.Color.R, s.Color.G, s.Color.B, s.Color.A);
        }
    }

    public void SetFillRadialGradient(float x0, float y0, float r0, float x1, float y1, float r1, ReadOnlySpan<GradientStop> stops)
    {
        PushOp(Canvas2DOp.SetFillRadialGradient, checked(6 + stops.Length * 5));
        PushFloats(x0, y0, r0, x1, y1, r1);
        PushInt(stops.Length);
        for (int i = 0; i < stops.Length; i++)
        {
            var s = stops[i];
            PushFloats(s.Offset, s.Color.R, s.Color.G, s.Color.B, s.Color.A);
        }
    }

    int AddString(string value)
    {
        int idx = _strings.Count;
        _strings.Add(value ?? string.Empty);
        return idx;
    }

    // Eight is the largest fixed float payload (DrawImage). Variable encoders pass their size.
    void PushOp(Canvas2DOp op, int floatBudget = 8)
    {
        if (_opCount >= MaxCommands || floatBudget > MaxFloats - _floatCount)
            throw new InvalidOperationException("Canvas recording segment is full. Flush before recording more commands.");
        EnsureOps(_opCount + 1);
        _ops[_opCount++] = (byte)op;
    }

    void PushInt(int v) { EnsureInts(_intCount + 1); _ints[_intCount++] = v; }
    void PushFloat(float v) { EnsureFloats(_floatCount + 1); _floats[_floatCount++] = v; }

    void PushFloats(float a, float b) { EnsureFloats(_floatCount + 2); _floats[_floatCount++] = a; _floats[_floatCount++] = b; }
    void PushFloats(float a, float b, float c) { EnsureFloats(_floatCount + 3); _floats[_floatCount++] = a; _floats[_floatCount++] = b; _floats[_floatCount++] = c; }
    void PushFloats(float a, float b, float c, float d) { EnsureFloats(_floatCount + 4); _floats[_floatCount++] = a; _floats[_floatCount++] = b; _floats[_floatCount++] = c; _floats[_floatCount++] = d; }
    void PushFloats(float a, float b, float c, float d, float e) { EnsureFloats(_floatCount + 5); _floats[_floatCount++] = a; _floats[_floatCount++] = b; _floats[_floatCount++] = c; _floats[_floatCount++] = d; _floats[_floatCount++] = e; }
    void PushFloats(float a, float b, float c, float d, float e, float f) { EnsureFloats(_floatCount + 6); _floats[_floatCount++] = a; _floats[_floatCount++] = b; _floats[_floatCount++] = c; _floats[_floatCount++] = d; _floats[_floatCount++] = e; _floats[_floatCount++] = f; }
    void PushFloats(float a, float b, float c, float d, float e, float f, float g) { EnsureFloats(_floatCount + 7); _floats[_floatCount++] = a; _floats[_floatCount++] = b; _floats[_floatCount++] = c; _floats[_floatCount++] = d; _floats[_floatCount++] = e; _floats[_floatCount++] = f; _floats[_floatCount++] = g; }
    void PushFloats(float a, float b, float c, float d, float e, float f, float g, float h) { EnsureFloats(_floatCount + 8); _floats[_floatCount++] = a; _floats[_floatCount++] = b; _floats[_floatCount++] = c; _floats[_floatCount++] = d; _floats[_floatCount++] = e; _floats[_floatCount++] = f; _floats[_floatCount++] = g; _floats[_floatCount++] = h; }

    void EnsureOps(int needed) { if (needed > _ops.Length) Array.Resize(ref _ops, Math.Max(needed, _ops.Length * 2)); }
    void EnsureFloats(int needed)
    {
        if (needed > _floats.Length)
            Array.Resize(ref _floats, Math.Min(MaxFloats, Math.Max(needed, _floats.Length * 2)));
    }
    void EnsureInts(int needed) { if (needed > _ints.Length) Array.Resize(ref _ints, Math.Max(needed, _ints.Length * 2)); }
}

/// <summary>Zero-reflection flat command player that replays a <see cref="Canvas2DCommandBuffer"/> into a <see cref="Canvas2DContext"/>.</summary>
internal static class Canvas2DCommandPlayer
{
    public static void Replay(Canvas2DCommandBuffer buffer, Canvas2DContext ctx)
    {
        if (buffer is null) throw new ArgumentNullException(nameof(buffer));
        if (ctx is null) throw new ArgumentNullException(nameof(ctx));

        var ops = buffer.Ops;
        var rectangles = buffer.FillRectangles;
        var f = buffer.Floats;
        var iv = buffer.Ints;
        var strings = buffer.Strings;
        var images = buffer.Images;
        int fi = 0, ii = 0;

        for (int oi = 0; oi < ops.Length; oi++)
        {
            var op = (Canvas2DOp)ops[oi];
            switch (op)
            {
                case Canvas2DOp.Save: ctx.Save(); break;
                case Canvas2DOp.Restore: ctx.Restore(); break;
                case Canvas2DOp.Reset: ctx.Reset(); break;
                case Canvas2DOp.ResetTransform: ctx.ResetTransform(); break;
                case Canvas2DOp.Translate:
                    if (fi + 2 > f.Length) return;
                    ctx.Translate(f[fi++], f[fi++]); break;
                case Canvas2DOp.Scale:
                    if (fi + 2 > f.Length) return;
                    ctx.Scale(f[fi++], f[fi++]); break;
                case Canvas2DOp.Rotate:
                    if (fi + 1 > f.Length) return;
                    ctx.Rotate(f[fi++]); break;
                case Canvas2DOp.Transform:
                    if (fi + 6 > f.Length) return;
                    ctx.Transform(f[fi++], f[fi++], f[fi++], f[fi++], f[fi++], f[fi++]); break;
                case Canvas2DOp.SetTransform:
                    if (fi + 6 > f.Length) return;
                    ctx.SetTransform(f[fi++], f[fi++], f[fi++], f[fi++], f[fi++], f[fi++]); break;

                case Canvas2DOp.SetFillColor:
                    if (fi + 4 > f.Length) return;
                    ctx.FillStyle = new Color(f[fi++], f[fi++], f[fi++], f[fi++]); break;
                case Canvas2DOp.SetStrokeColor:
                    if (fi + 4 > f.Length) return;
                    ctx.StrokeStyle = new Color(f[fi++], f[fi++], f[fi++], f[fi++]); break;
                case Canvas2DOp.SetFillCss:
                {
                    if (ii >= iv.Length) return;
                    int si = iv[ii++];
                    if ((uint)si < (uint)strings.Count) ctx.FillStyle = strings[si];
                    break;
                }
                case Canvas2DOp.SetStrokeCss:
                {
                    if (ii >= iv.Length) return;
                    int si = iv[ii++];
                    if ((uint)si < (uint)strings.Count) ctx.StrokeStyle = strings[si];
                    break;
                }
                case Canvas2DOp.SetFillLinearGradient:
                {
                    if (fi + 4 > f.Length || ii >= iv.Length) return;
                    var grad = ctx.CreateLinearGradient(f[fi++], f[fi++], f[fi++], f[fi++]);
                    int stopCount = iv[ii++];
                    if (stopCount < 0 || fi + stopCount * 5 > f.Length) return;
                    for (int s = 0; s < stopCount; s++)
                        grad.AddColorStop(f[fi++], new Color(f[fi++], f[fi++], f[fi++], f[fi++]));
                    ctx.FillStyle = grad;
                    break;
                }
                case Canvas2DOp.SetFillRadialGradient:
                {
                    if (fi + 6 > f.Length || ii >= iv.Length) return;
                    var grad = ctx.CreateRadialGradient(f[fi++], f[fi++], f[fi++], f[fi++], f[fi++], f[fi++]);
                    int stopCount = iv[ii++];
                    if (stopCount < 0 || fi + stopCount * 5 > f.Length) return;
                    for (int s = 0; s < stopCount; s++)
                        grad.AddColorStop(f[fi++], new Color(f[fi++], f[fi++], f[fi++], f[fi++]));
                    ctx.FillStyle = grad;
                    break;
                }
                case Canvas2DOp.SetGlobalAlpha:
                    if (fi + 1 > f.Length) return;
                    ctx.GlobalAlpha = f[fi++]; break;
                case Canvas2DOp.SetComposite:
                    if (ii >= iv.Length) return;
                    ctx.GlobalCompositeOperation = (CanvasCompositeOperation)iv[ii++]; break;
                case Canvas2DOp.SetLineWidth:
                    if (fi + 1 > f.Length) return;
                    ctx.LineWidth = f[fi++]; break;
                case Canvas2DOp.SetLineCap:
                    if (ii >= iv.Length) return;
                    ctx.LineCap = (StrokeCap)iv[ii++]; break;
                case Canvas2DOp.SetLineJoin:
                    if (ii >= iv.Length) return;
                    ctx.LineJoin = (StrokeJoin)iv[ii++]; break;
                case Canvas2DOp.SetMiterLimit:
                    if (fi + 1 > f.Length) return;
                    ctx.MiterLimit = f[fi++]; break;
                case Canvas2DOp.SetLineDash:
                {
                    if (ii >= iv.Length) return;
                    int len = iv[ii++];
                    if (len < 0 || fi + len > f.Length) return;
                    ctx.SetLineDash(f.Slice(fi, len));
                    fi += len;
                    break;
                }
                case Canvas2DOp.SetLineDashOffset:
                    if (fi + 1 > f.Length) return;
                    ctx.LineDashOffset = f[fi++]; break;
                case Canvas2DOp.SetShadow:
                    if (fi + 7 > f.Length) return;
                    ctx.ShadowBlur = f[fi++];
                    ctx.ShadowOffsetX = f[fi++];
                    ctx.ShadowOffsetY = f[fi++];
                    ctx.ShadowColor = new Color(f[fi++], f[fi++], f[fi++], f[fi++]);
                    break;
                case Canvas2DOp.SetFont:
                {
                    if (ii >= iv.Length) return;
                    int si = iv[ii++];
                    if ((uint)si < (uint)strings.Count) ctx.Font = strings[si];
                    break;
                }
                case Canvas2DOp.SetTextAlign:
                    if (ii >= iv.Length) return;
                    ctx.TextAlign = (CanvasTextAlign)iv[ii++]; break;
                case Canvas2DOp.SetTextBaseline:
                    if (ii >= iv.Length) return;
                    ctx.TextBaseline = (CanvasTextBaseline)iv[ii++]; break;

                case Canvas2DOp.ClearRect:
                    if (fi + 4 > f.Length) return;
                    ctx.ClearRect(f[fi++], f[fi++], f[fi++], f[fi++]); break;
                case Canvas2DOp.FillRect:
                {
                    // Every other opcode (including save/restore and clip) is a barrier.
                    var tail = ops[oi..];
                    int count = tail.IndexOfAnyExcept((byte)Canvas2DOp.FillRect);
                    if (count < 0) count = tail.Length;
                    ctx.FillRectRun(rectangles[..count]);
                    rectangles = rectangles[count..];
                    oi += count - 1;
                    break;
                }
                case Canvas2DOp.StrokeRect:
                    if (fi + 4 > f.Length) return;
                    ctx.StrokeRect(f[fi++], f[fi++], f[fi++], f[fi++]); break;

                case Canvas2DOp.BeginPath: ctx.BeginPath(); break;
                case Canvas2DOp.ClosePath: ctx.ClosePath(); break;
                case Canvas2DOp.MoveTo:
                    if (fi + 2 > f.Length) return;
                    ctx.MoveTo(f[fi++], f[fi++]); break;
                case Canvas2DOp.LineTo:
                    if (fi + 2 > f.Length) return;
                    ctx.LineTo(f[fi++], f[fi++]); break;
                case Canvas2DOp.QuadraticCurveTo:
                    if (fi + 4 > f.Length) return;
                    ctx.QuadraticCurveTo(f[fi++], f[fi++], f[fi++], f[fi++]); break;
                case Canvas2DOp.BezierCurveTo:
                    if (fi + 6 > f.Length) return;
                    ctx.BezierCurveTo(f[fi++], f[fi++], f[fi++], f[fi++], f[fi++], f[fi++]); break;
                case Canvas2DOp.Arc:
                    if (fi + 5 > f.Length || ii >= iv.Length) return;
                    ctx.Arc(f[fi++], f[fi++], f[fi++], f[fi++], f[fi++], iv[ii++] != 0);
                    break;
                case Canvas2DOp.ArcTo:
                    if (fi + 5 > f.Length) return;
                    ctx.ArcTo(f[fi++], f[fi++], f[fi++], f[fi++], f[fi++]);
                    break;
                case Canvas2DOp.Ellipse:
                    if (fi + 7 > f.Length || ii >= iv.Length) return;
                    ctx.Ellipse(f[fi++], f[fi++], f[fi++], f[fi++], f[fi++], f[fi++], f[fi++], iv[ii++] != 0);
                    break;
                case Canvas2DOp.Rect:
                    if (fi + 4 > f.Length) return;
                    ctx.Rect(f[fi++], f[fi++], f[fi++], f[fi++]); break;
                case Canvas2DOp.RoundRect:
                    if (fi + 5 > f.Length) return;
                    ctx.RoundRect(f[fi++], f[fi++], f[fi++], f[fi++], f[fi++]); break;
                case Canvas2DOp.Fill:
                    if (ii >= iv.Length) return;
                    ctx.Fill((CanvasFillRule)iv[ii++]); break;
                case Canvas2DOp.Stroke: ctx.Stroke(); break;
                case Canvas2DOp.Clip:
                    if (ii >= iv.Length) return;
                    ctx.Clip((CanvasFillRule)iv[ii++]); break;

                case Canvas2DOp.FillText:
                {
                    if (ii >= iv.Length || fi + 3 > f.Length) return;
                    int si = iv[ii++];
                    float x = f[fi++], y = f[fi++], mw = f[fi++];
                    if ((uint)si < (uint)strings.Count) ctx.FillText(strings[si], x, y, mw >= 0f ? mw : null);
                    break;
                }
                case Canvas2DOp.StrokeText:
                {
                    if (ii >= iv.Length || fi + 3 > f.Length) return;
                    int si = iv[ii++];
                    float x = f[fi++], y = f[fi++], mw = f[fi++];
                    if ((uint)si < (uint)strings.Count) ctx.StrokeText(strings[si], x, y, mw >= 0f ? mw : null);
                    break;
                }
                case Canvas2DOp.DrawImage:
                {
                    if (ii >= iv.Length || fi + 8 > f.Length) return;
                    int imgIdx = iv[ii++];
                    float sx = f[fi++], sy = f[fi++], sw = f[fi++], sh = f[fi++];
                    float dx = f[fi++], dy = f[fi++], dw = f[fi++], dh = f[fi++];
                    if ((uint)imgIdx < (uint)images.Count)
                        ctx.DrawImage(images[imgIdx], sx, sy, sw, sh, dx, dy, dw, dh);
                    break;
                }
            }
        }
    }
}
