using System;
using System.Numerics;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Text;

namespace Shone.Html5;

/// <summary>
/// Stateful drawing adapter bound to one <see cref="DrawingContext"/>. Replaying a segment
/// continues the current path, save stack and styles; the caller owns the drawing target.
/// <para>
/// Hot paths use zero-allocation solid-color fast paths (including <c>globalAlpha</c> modulation without
/// offscreen layers when <c>source-over</c> and no shadow), reusable scratch paths, zero-closure root-space
/// rendering, and full recovery from singular transforms (<c>Scale(0, 0)</c> → <c>ResetTransform()</c>).
/// </para>
/// </summary>
internal sealed class Canvas2DContext
{
    static readonly SolidColorBrush s_blackBrush = new(Color.Black);

    struct CanvasState
    {
        public Matrix3x2 Transform;     // Logical Canvas 2D CTM (may be singular)
        public Matrix3x2 DcTransform;   // Transform currently applied to DrawingContext (always invertible)
        public bool IsSingular;
        public CanvasStyle FillStyle;
        public CanvasStyle StrokeStyle;
        public float GlobalAlpha;
        public CanvasCompositeOperation Composite;
        public float LineWidth;
        public StrokeCap LineCap;
        public StrokeJoin LineJoin;
        public float MiterLimit;
        public float[]? LineDash;
        public float LineDashOffset;
        public float ShadowBlur;
        public Color ShadowColor;
        public float ShadowOffsetX;
        public float ShadowOffsetY;
        public Filter? Filter;
        public string? FilterText;
        public ParsedCanvasFont Font;
        public float LetterSpacing, WordSpacing;
        public string? FontKerning;
        public CanvasTextAlign TextAlign;
        public CanvasTextBaseline TextBaseline;
        public bool ImageSmoothingEnabled;
        public int ClipDepth, ClipCost;

        public static CanvasState CreateDefault() => new()
        {
            Transform = Matrix3x2.Identity,
            DcTransform = Matrix3x2.Identity,
            IsSingular = false,
            FillStyle = new CanvasStyle(Color.Black),
            StrokeStyle = new CanvasStyle(Color.Black),
            GlobalAlpha = 1f,
            Composite = CanvasCompositeOperation.SourceOver,
            LineWidth = 1f,
            LineCap = StrokeCap.Butt,
            LineJoin = StrokeJoin.Miter,
            MiterLimit = 10f,
            LineDash = null,
            LineDashOffset = 0f,
            ShadowBlur = 0f,
            ShadowColor = Color.Transparent,
            ShadowOffsetX = 0f,
            ShadowOffsetY = 0f,
            Font = ParsedCanvasFont.Default,
            TextAlign = CanvasTextAlign.Start,
            TextBaseline = CanvasTextBaseline.Alphabetic,
            ImageSmoothingEnabled = true,
            ClipDepth = 0,
        };
    }

    // The retained adapter records only draw operations. Save/restore, CTM and frozen
    // clip paths are logical state and must survive DrawingContext.Finish()/Reset().
    readonly List<VectorPath>? _clips;
    readonly DrawingContext _dc;
    readonly TextEngine _textEngine;
    ParagraphBuilder? _textBuilder;
    readonly Canvas2DPath _currentPath = new();
    readonly Canvas2DPath _scratchPath = new();
    CanvasState[] _stack = new CanvasState[16];
    int _stackCount;
    CanvasState _state;
    Stroke? _cachedStroke;
    bool _strokeDirty = true;

    public Canvas2DContext(DrawingContext target, TextEngine textEngine, Size viewportSize, float devicePixelRatio = 1f, bool retained = false)
    {
        if (retained) _clips = [];
        _dc = target ?? throw new ArgumentNullException(nameof(target));
        _textEngine = textEngine ?? throw new ArgumentNullException(nameof(textEngine));
        ViewportSize = viewportSize;
        DevicePixelRatio = devicePixelRatio > 0 ? devicePixelRatio : 1f;
        _state = CanvasState.CreateDefault();
    }

    public Size ViewportSize { get; }
    public float DevicePixelRatio { get; }
    public DrawingContext Target => _dc;

    // ------------------------------------------------------------ State properties

    public CanvasStyle FillStyle
    {
        get => _state.FillStyle;
        set
        {
            if (value.IsValid)
                _state.FillStyle = value;
        }
    }

    public CanvasStyle StrokeStyle
    {
        get => _state.StrokeStyle;
        set
        {
            if (value.IsValid)
                _state.StrokeStyle = value;
        }
    }

    public float GlobalAlpha
    {
        get => _state.GlobalAlpha;
        set
        {
            if (float.IsFinite(value) && value >= 0f && value <= 1f)
                _state.GlobalAlpha = value;
        }
    }

    public CanvasCompositeOperation GlobalCompositeOperation
    {
        get => _state.Composite;
        set => _state.Composite = value;
    }

    public float LineWidth
    {
        get => _state.LineWidth;
        set
        {
            if (float.IsFinite(value) && value > 0f && value != _state.LineWidth)
            {
                _state.LineWidth = value;
                _strokeDirty = true;
            }
        }
    }

    public StrokeCap LineCap
    {
        get => _state.LineCap;
        set
        {
            if (value != _state.LineCap)
            {
                _state.LineCap = value;
                _strokeDirty = true;
            }
        }
    }

    public StrokeJoin LineJoin
    {
        get => _state.LineJoin;
        set
        {
            if (value != _state.LineJoin)
            {
                _state.LineJoin = value;
                _strokeDirty = true;
            }
        }
    }

    public float MiterLimit
    {
        get => _state.MiterLimit;
        set
        {
            if (float.IsFinite(value) && value > 0f && value != _state.MiterLimit)
            {
                _state.MiterLimit = value;
                _strokeDirty = true;
            }
        }
    }

    public float LineDashOffset
    {
        get => _state.LineDashOffset;
        set
        {
            if (float.IsFinite(value) && value != _state.LineDashOffset)
            {
                _state.LineDashOffset = value;
                _strokeDirty = true;
            }
        }
    }

    public void SetLineDash(ReadOnlySpan<float> segments)
    {
        if (segments.Length == 0)
        {
            _state.LineDash = null;
            _strokeDirty = true;
            return;
        }
        for (int i = 0; i < segments.Length; i++)
        {
            if (!float.IsFinite(segments[i]) || segments[i] < 0f)
                return;
        }
        int outLen = (segments.Length & 1) == 1 ? segments.Length * 2 : segments.Length;
        var arr = new float[outLen];
        segments.CopyTo(arr);
        if ((segments.Length & 1) == 1)
            segments.CopyTo(arr.AsSpan(segments.Length));
        _state.LineDash = arr;
        _strokeDirty = true;
    }

    public ReadOnlySpan<float> GetLineDash() => _state.LineDash is { } arr ? arr : ReadOnlySpan<float>.Empty;

    public float ShadowBlur
    {
        get => _state.ShadowBlur;
        set { if (float.IsFinite(value) && value >= 0f) _state.ShadowBlur = value; }
    }

    public Color ShadowColor
    {
        get => _state.ShadowColor;
        set => _state.ShadowColor = value;
    }

    public float ShadowOffsetX
    {
        get => _state.ShadowOffsetX;
        set { if (float.IsFinite(value)) _state.ShadowOffsetX = value; }
    }

    public float ShadowOffsetY
    {
        get => _state.ShadowOffsetY;
        set { if (float.IsFinite(value)) _state.ShadowOffsetY = value; }
    }

    public string Font
    {
        get => _state.Font.Raw;
        set => _state.Font = Canvas2DStyleParser.ParseFont(value);
    }

    internal string FontKerning
    {
        get => _state.FontKerning ?? "auto";
        set { if (value is "none" or "normal" or "auto") _state.FontKerning = value; }
    }

    internal string Spacing(bool word) => FormattableString.Invariant($"{(word ? _state.WordSpacing : _state.LetterSpacing)}px");

    internal void SetSpacing(bool word, string value)
    {
        var text = value.AsSpan().Trim();
        if (text.Length < 3) return;
        var multiplier = text[^2..] switch
        {
            "px" => 1f, "em" => _state.Font.Size, "pt" => 96f / 72, "in" => 96f,
            "pc" => 16f, "cm" => 96f / 2.54f, "mm" => 96f / 25.4f, _ => float.NaN
        };
        if (!float.TryParse(text[..^2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float amount)) return;
        amount *= multiplier;
        if (!float.IsFinite(amount) || Math.Abs(amount) > 4096) return;
        if (word) _state.WordSpacing = amount;
        else _state.LetterSpacing = amount;
    }

    public CanvasTextAlign TextAlign
    {
        get => _state.TextAlign;
        set => _state.TextAlign = value;
    }

    public CanvasTextBaseline TextBaseline
    {
        get => _state.TextBaseline;
        set => _state.TextBaseline = value;
    }

    public bool ImageSmoothingEnabled
    {
        get => _state.ImageSmoothingEnabled;
        set => _state.ImageSmoothingEnabled = value;
    }

    // ------------------------------------------------------------ State stack & transforms

    internal bool HasClip => _state.ClipDepth != 0;
    internal int ClipCost => _state.ClipCost;
    internal bool CanDraw => !_state.IsSingular && (_state.GlobalAlpha > 0 || AffectsOutsideBounds(MapBlendMode(_state.Composite)));

    internal void BeginDraw()
    {
        if (!HasClip && _state.DcTransform.IsIdentity) return;
        _dc.Save();
        if (HasClip)
        {
            foreach (var path in _clips!)
            {
                if (path.IsEmpty) _dc.ClipRect(AwAUI.Rect.Empty);
                else _dc.ClipPath(path);
            }
        }
        if (!_state.DcTransform.IsIdentity) _dc.Transform(_state.DcTransform);
    }

    internal void EndDraw()
    {
        if (HasClip || !_state.DcTransform.IsIdentity) _dc.Restore();
    }

    public void Save()
    {
        if (_stackCount == 128) throw new InvalidOperationException("Canvas state stack budget exceeded.");
        if (_stackCount == _stack.Length)
            Array.Resize(ref _stack, _stack.Length * 2);
        _stack[_stackCount++] = _state;
        if (_clips == null) _dc.Save();
    }

    public void Restore()
    {
        if (_stackCount == 0) return;
        _state = _stack[--_stackCount];
        _stack[_stackCount] = default;
        _strokeDirty = true;
        if (_clips == null) _dc.Restore();
        else if (_clips.Count != _state.ClipDepth) _clips.RemoveRange(_state.ClipDepth, _clips.Count - _state.ClipDepth);
    }

    public void Reset()
    {
        while (_stackCount > 0)
            Restore();
        ResetTransform();
        _clips?.Clear();
        _state = CanvasState.CreateDefault();
        _currentPath.Clear();
        _strokeDirty = true;
    }

    public void Translate(float x, float y)
    {
        if (!float.IsFinite(x) || !float.IsFinite(y)) return;
        if (x == 0f && y == 0f) return;
        var next = Matrix3x2.CreateTranslation(x, y) * _state.Transform;
        if (!IsFinite(next)) return;
        _state.Transform = next;
        if (!_state.IsSingular)
        {
            _state.DcTransform = next;
            if (_clips == null) _dc.Translate(x, y);
        }
    }

    public void Scale(float x, float y)
    {
        if (!float.IsFinite(x) || !float.IsFinite(y)) return;
        if (x == 1f && y == 1f) return;
        var next = Matrix3x2.CreateScale(x, y) * _state.Transform;
        ApplyTransformTarget(in next);
    }

    public void Rotate(float radians)
    {
        if (!float.IsFinite(radians) || radians == 0f) return;
        var m = Matrix3x2.CreateRotation(radians);
        var next = m * _state.Transform;
        if (!IsFinite(next)) return;
        _state.Transform = next;
        if (!_state.IsSingular)
        {
            _state.DcTransform = next;
            if (_clips == null) _dc.Transform(in m);
        }
    }

    public void Transform(float a, float b, float c, float d, float e, float f)
    {
        if (!float.IsFinite(a) || !float.IsFinite(b) || !float.IsFinite(c)
            || !float.IsFinite(d) || !float.IsFinite(e) || !float.IsFinite(f))
            return;
        var next = new Matrix3x2(a, b, c, d, e, f) * _state.Transform;
        ApplyTransformTarget(in next);
    }

    public void SetTransform(float a, float b, float c, float d, float e, float f) =>
        SetTransform(new Matrix3x2(a, b, c, d, e, f));

    public void SetTransform(in Matrix3x2 matrix)
    {
        if (!IsFinite(matrix)) return;
        ApplyTransformTarget(in matrix);
    }

    public void ResetTransform() => ApplyTransformTarget(Matrix3x2.Identity);

    public Matrix3x2 GetTransform() => _state.Transform;

    void ApplyTransformTarget(in Matrix3x2 target)
    {
        if (!IsFinite(target)) return;
        _state.Transform = target;
        float det = target.GetDeterminant();
        if (!float.IsFinite(det) || MathF.Abs(det) < 1e-12f)
        {
            // Keep DcTransform invertible so subsequent ResetTransform / SetTransform always recovers cleanly
            _state.IsSingular = true;
            return;
        }

        _state.IsSingular = false;
        // Retained recording applies the absolute CTM once in BeginDraw.
        // Only immediate replay needs to derive a delta against the recorder.
        if (_clips != null)
        {
            _state.DcTransform = target;
            return;
        }
        if (_state.DcTransform.Equals(target)) return;
        if (Matrix3x2.Invert(_state.DcTransform, out var inv))
        {
            var delta = target * inv;
            _dc.Transform(in delta);
            _state.DcTransform = target;
        }
    }

    // ------------------------------------------------------------ Gradients & patterns

    public CanvasGradient CreateLinearGradient(float x0, float y0, float x1, float y1) =>
        new(new Point(x0, y0), new Point(x1, y1));

    public CanvasGradient CreateRadialGradient(float x0, float y0, float r0, float x1, float y1, float r1)
    {
        if (r0 < 0 || r1 < 0) throw new ArgumentOutOfRangeException(nameof(r0), "Radial gradient radii cannot be negative.");
        return new CanvasGradient(new Point(x0, y0), r0, new Point(x1, y1), r1);
    }

    public CanvasGradient CreateConicGradient(float startAngle, float x, float y) =>
        new(startAngle, new Point(x, y));

    public CanvasPattern CreatePattern(Bitmap image, CanvasPatternRepetition repetition = CanvasPatternRepetition.Repeat) =>
        new(image, repetition);

    // ------------------------------------------------------------ Rectangles

    public void ClearRect(float x, float y, float w, float h)
    {
        if (_state.IsSingular) return;
        var rect = NormalizeRect(x, y, w, h);
        if (rect.IsEmpty) return;
        _dc.FillRect(rect, new Paint(Color.Transparent, BlendMode.Clear, antiAlias: false));
    }

    public void FillRect(float x, float y, float w, float h) =>
        FillNormalizedRect(NormalizeRect(x, y, w, h));

    internal void FillRectRun(ReadOnlySpan<AwAUI.Rect> rectangles)
    {
        if (!CanDraw) return;

        // FillRects blends in input order under the active transform and clip. Use the same
        // effective source color as a single fill, never one opacity layer for the run.
        if (rectangles.Length > 1 && TryGetFastSolidColor(_state.FillStyle, out var solid))
        {
            _dc.FillRects(rectangles, new Paint(solid));
            return;
        }

        // Patterns, gradients, shadows and non-source-over modes retain per-rect semantics.
        foreach (var rect in rectangles)
            FillNormalizedRect(rect);
    }

    void FillNormalizedRect(AwAUI.Rect rect)
    {
        if (!CanDraw || rect.IsEmpty) return;

        // Zero-allocation solid-color fast path (also handles globalAlpha without an offscreen PushLayer)
        if (TryGetFastSolidColor(_state.FillStyle, out var solid))
        {
            _dc.FillRect(rect, solid);
            return;
        }

        bool layer = BeginShadowAndAlphaLayer(rect);
        try
        {
            if (_state.FillStyle.Kind == CanvasStyleKind.Pattern && _state.FillStyle.PatternValue is { } pat)
            {
                FillPatternInRect(rect, pat);
            }
            else if (TryBuildPaint(_state.FillStyle, insideLayer: layer, out var paint))
            {
                _dc.FillRect(rect, paint);
            }
        }
        finally
        {
            if (layer) _dc.PopLayer();
        }
    }

    public void StrokeRect(float x, float y, float w, float h)
    {
        if (!CanDraw) return;
        var rect = NormalizeRect(x, y, w, h);
        if (rect.IsEmpty) return;

        var stroke = GetStroke();
        if (TryGetFastSolidColor(_state.StrokeStyle, out var solid))
        {
            _dc.StrokeRect(rect, solid, stroke);
            return;
        }

        bool layer = BeginShadowAndAlphaLayer(rect.Inflate(stroke.Outset));
        try
        {
            if (TryBuildPaint(_state.StrokeStyle, insideLayer: layer, out var paint))
                _dc.StrokeRect(rect, paint, stroke);
        }
        finally
        {
            if (layer) _dc.PopLayer();
        }
    }

    // ------------------------------------------------------------ Current path (frozen under CTM per HTML5 spec)

    public void BeginPath() => _currentPath.Clear();
    public void ClosePath() => _currentPath.ClosePath();

    public void MoveTo(float x, float y) => _currentPath.MoveTo(TransformCurrent(x, y));
    public void LineTo(float x, float y) => _currentPath.LineTo(TransformCurrent(x, y));

    public void QuadraticCurveTo(float cpx, float cpy, float x, float y) =>
        _currentPath.QuadraticCurveTo(TransformCurrent(cpx, cpy), TransformCurrent(x, y));

    public void BezierCurveTo(float cp1x, float cp1y, float cp2x, float cp2y, float x, float y) =>
        _currentPath.BezierCurveTo(TransformCurrent(cp1x, cp1y), TransformCurrent(cp2x, cp2y), TransformCurrent(x, y));

    public void Rect(float x, float y, float w, float h)
    {
        if (_state.Transform.IsIdentity)
        {
            _currentPath.Rect(x, y, w, h);
            return;
        }
        MoveTo(x, y);
        LineTo(x + w, y);
        LineTo(x + w, y + h);
        LineTo(x, y + h);
        ClosePath();
    }

    public void RoundRect(float x, float y, float w, float h, float radius)
    {
        Span<float> r = stackalloc float[1];
        r[0] = radius;
        RoundRect(x, y, w, h, r);
    }

    public void RoundRect(float x, float y, float w, float h, ReadOnlySpan<float> radii)
    {
        if (_state.Transform.IsIdentity)
        {
            _currentPath.RoundRect(x, y, w, h, radii);
            return;
        }
        _scratchPath.Clear();
        _scratchPath.RoundRect(x, y, w, h, radii);
        _currentPath.AddPath(_scratchPath, _state.Transform);
    }

    public void Arc(float x, float y, float radius, float startAngle, float endAngle, bool counterclockwise = false)
    {
        if (_state.Transform.IsIdentity)
        {
            _currentPath.Arc(x, y, radius, startAngle, endAngle, counterclockwise);
            return;
        }
        _scratchPath.Clear();
        _scratchPath.Arc(x, y, radius, startAngle, endAngle, counterclockwise);
        _currentPath.AddPath(_scratchPath, _state.Transform);
    }

    public void ArcTo(float x1, float y1, float x2, float y2, float radius)
    {
        if (_state.Transform.IsIdentity)
        {
            _currentPath.ArcTo(x1, y1, x2, y2, radius);
            return;
        }
        if (!_state.IsSingular && Matrix3x2.Invert(_state.Transform, out var inv))
        {
            _scratchPath.Clear();
            if (_currentPath.HasCurrentPoint)
            {
                var last = _currentPath.CurrentPoint;
                var v = Vector2.Transform(new Vector2(last.X, last.Y), inv);
                _scratchPath.MoveTo(v.X, v.Y);
            }
            _scratchPath.ArcTo(x1, y1, x2, y2, radius);
            _currentPath.AddPath(_scratchPath, _state.Transform);
        }
    }

    public void Ellipse(float x, float y, float radiusX, float radiusY, float rotation, float startAngle, float endAngle, bool counterclockwise = false)
    {
        if (_state.Transform.IsIdentity)
        {
            _currentPath.Ellipse(x, y, radiusX, radiusY, rotation, startAngle, endAngle, counterclockwise);
            return;
        }
        _scratchPath.Clear();
        _scratchPath.Ellipse(x, y, radiusX, radiusY, rotation, startAngle, endAngle, counterclockwise);
        _currentPath.AddPath(_scratchPath, _state.Transform);
    }

    public void Fill(CanvasFillRule fillRule = CanvasFillRule.NonZero)
    {
        if (!CanDraw || _currentPath.IsEmpty) return;

        if (_state.DcTransform.IsIdentity)
        {
            var vp = _currentPath.ToVectorPath(fillRule);
            if (!vp.IsEmpty) FillVectorPathCore(vp);
            return;
        }
        if (Matrix3x2.Invert(_state.DcTransform, out var inv))
        {
            // Transform the CTM-frozen path back into current local space so gradients, patterns,
            // and shadow/blend geometry still evaluate under the active draw-time CTM per HTML5 spec.
            _scratchPath.Clear();
            _scratchPath.AddPath(_currentPath, inv);
            var vp = _scratchPath.ToVectorPath(fillRule);
            if (!vp.IsEmpty) FillVectorPathCore(vp);
        }
    }

    public void Fill(Canvas2DPath path, CanvasFillRule fillRule = CanvasFillRule.NonZero)
    {
        if (path is null) throw new ArgumentNullException(nameof(path));
        if (!CanDraw || path.IsEmpty) return;
        var vp = path.ToVectorPath(fillRule);
        if (vp.IsEmpty) return;
        FillVectorPathCore(vp);
    }

    public void Stroke()
    {
        if (!CanDraw || _currentPath.IsEmpty) return;

        if (_state.DcTransform.IsIdentity)
        {
            var vp = _currentPath.ToVectorPath(CanvasFillRule.NonZero);
            if (!vp.IsEmpty) StrokeVectorPathCore(vp);
            return;
        }
        if (Matrix3x2.Invert(_state.DcTransform, out var inv))
        {
            // Transform the CTM-frozen path back into current local space so lineWidth, lineDash,
            // gradients, and stroke pen shape are transformed by the active draw-time CTM per HTML5 spec.
            _scratchPath.Clear();
            _scratchPath.AddPath(_currentPath, inv);
            var vp = _scratchPath.ToVectorPath(CanvasFillRule.NonZero);
            if (!vp.IsEmpty) StrokeVectorPathCore(vp);
        }
    }

    public void Stroke(Canvas2DPath path)
    {
        if (path is null) throw new ArgumentNullException(nameof(path));
        if (!CanDraw || path.IsEmpty) return;
        var vp = path.ToVectorPath(CanvasFillRule.NonZero);
        if (vp.IsEmpty) return;
        StrokeVectorPathCore(vp);
    }

    public void Clip(CanvasFillRule fillRule = CanvasFillRule.NonZero)
    {
        if (_clips != null)
        {
            RetainClip(_currentPath.ToVectorPath(fillRule));
            return;
        }
        if (_state.IsSingular || _currentPath.IsEmpty) return;
        var vp = _currentPath.ToVectorPath(fillRule);
        if (vp.IsEmpty) return;
        if (_state.DcTransform.IsIdentity)
        {
            _dc.ClipPath(vp);
        }
        else if (Matrix3x2.Invert(_state.DcTransform, out var inv))
        {
            _scratchPath.Clear();
            _scratchPath.AddPath(_currentPath, inv);
            _dc.ClipPath(_scratchPath.ToVectorPath(fillRule));
        }
        _state.ClipDepth++;
    }

    private void RetainClip(VectorPath frozen)
    {
        int next = _state.ClipCost + 1 + frozen.Verbs.Length;
        if (_clips!.Count >= 32 || next > 32_768) throw new InvalidOperationException("Canvas clip budget exceeded.");
        _clips.Add(frozen);
        _state.ClipCost = next;
        _state.ClipDepth++;
    }

    public void Clip(Canvas2DPath path, CanvasFillRule fillRule = CanvasFillRule.NonZero)
    {
        if (path is null) throw new ArgumentNullException(nameof(path));
        if (_clips!=null)
        {
            _scratchPath.Clear();
            if (!_state.IsSingular) _scratchPath.AddPath(path,_state.Transform);
            RetainClip(_scratchPath.ToVectorPath(fillRule));
            return;
        }
        if (_state.IsSingular || path.IsEmpty) return;
        var vp = path.ToVectorPath(fillRule);
        if (vp.IsEmpty) return;
        _dc.ClipPath(vp);
        _state.ClipDepth++;
    }

    // ------------------------------------------------------------ Hit testing

    public bool IsPointInPath(float x, float y, CanvasFillRule fillRule = CanvasFillRule.NonZero) =>
        _currentPath.ContainsPoint(new Point(x, y), fillRule);

    public bool IsPointInPath(Canvas2DPath path, float x, float y, CanvasFillRule fillRule = CanvasFillRule.NonZero)
    {
        if (path is null) throw new ArgumentNullException(nameof(path));
        if (_state.IsSingular) return false;
        if (_state.Transform.IsIdentity)
            return path.ContainsPoint(new Point(x, y), fillRule);
        if (!Matrix3x2.Invert(_state.Transform, out var inv)) return false;
        var local = Vector2.Transform(new Vector2(x, y), inv);
        return path.ContainsPoint(new Point(local.X, local.Y), fillRule);
    }

    public bool IsPointInStroke(float x, float y) =>
        _currentPath.IsPointOnStroke(new Point(x, y), _state.LineWidth);

    public bool IsPointInStroke(Canvas2DPath path, float x, float y)
    {
        if (path is null) throw new ArgumentNullException(nameof(path));
        if (_state.IsSingular) return false;
        if (_state.Transform.IsIdentity)
            return path.IsPointOnStroke(new Point(x, y), _state.LineWidth);
        if (!Matrix3x2.Invert(_state.Transform, out var inv)) return false;
        var local = Vector2.Transform(new Vector2(x, y), inv);
        return path.IsPointOnStroke(new Point(local.X, local.Y), _state.LineWidth);
    }

    // ------------------------------------------------------------ Text

    public CanvasTextMetrics MeasureText(string text)
    {
        if (string.IsNullOrEmpty(text))
            return default;
        var layout = BuildTextLayout(text, s_blackBrush);
        float w = layout.Width;
        float h = layout.Height;
        float ascent = layout.LineCount > 0 ? layout.FirstBaseline : h * 0.8f;
        float descent = Math.Max(0f, h - ascent);
        float left = _state.TextAlign switch
        {
            CanvasTextAlign.Center => w * 0.5f,
            CanvasTextAlign.Right or CanvasTextAlign.End => w,
            _ => 0f,
        };
        return new CanvasTextMetrics
        {
            Width = w,
            ActualBoundingBoxLeft = left,
            ActualBoundingBoxRight = w - left,
            ActualBoundingBoxAscent = ascent,
            ActualBoundingBoxDescent = descent,
            FontBoundingBoxAscent = ascent,
            FontBoundingBoxDescent = descent,
        };
    }

    public void FillText(string text, float x, float y, float? maxWidth = null)
    {
        if (!CanDraw || string.IsNullOrEmpty(text) || !float.IsFinite(x) || !float.IsFinite(y))
            return;
        if (maxWidth is { } mw && mw <= 0f) return;
        DrawTextCore(text, x, y, maxWidth, ResolveTextBrush(_state.FillStyle));
    }

    public void StrokeText(string text, float x, float y, float? maxWidth = null)
    {
        if (!CanDraw || string.IsNullOrEmpty(text) || !float.IsFinite(x) || !float.IsFinite(y))
            return;
        if (maxWidth is { } mw && mw <= 0f) return;

        var layout = BuildTextLayout(text, ResolveTextBrush(_state.StrokeStyle));
        ComputeTextPlacement(layout, x, y, maxWidth, out float drawX, out float drawY, out _, out _, out float scaleX);

        var pb = new PathBuilder();
        layout.AppendOutlines(pb, Point.Zero);
        var outlines = pb.ToPath();
        if (outlines.IsEmpty) return;

        _dc.Save();
        _dc.Translate(drawX, drawY);
        if (scaleX < 0.9999f)
        {
            var sx = Matrix3x2.CreateScale(scaleX, 1f);
            _dc.Transform(in sx);
        }
        StrokeVectorPathCore(outlines);
        _dc.Restore();
    }

    // ------------------------------------------------------------ Images

    public void DrawImage(Bitmap image, float dx, float dy)
    {
        if (image is null) throw new ArgumentNullException(nameof(image));
        DrawImage(image, 0f, 0f, image.Width, image.Height, dx, dy, image.Width, image.Height);
    }

    public void DrawImage(Bitmap image, float dx, float dy, float dw, float dh)
    {
        if (image is null) throw new ArgumentNullException(nameof(image));
        DrawImage(image, 0f, 0f, image.Width, image.Height, dx, dy, dw, dh);
    }

    public void DrawImage(Bitmap image, float sx, float sy, float sw, float sh, float dx, float dy, float dw, float dh)
    {
        if (image is null) throw new ArgumentNullException(nameof(image));
        if (!CanDraw) return;
        var src = NormalizeRect(sx, sy, sw, sh);
        var dst = NormalizeRect(dx, dy, dw, dh);
        if (src.IsEmpty || dst.IsEmpty) return;
        DrawImage(image, src, dst);
    }

    internal void DrawImage(Bitmap image, AwAUI.Rect src, AwAUI.Rect dst)
    {
        var sampling = _state.ImageSmoothingEnabled ? ImageSampling.Linear : ImageSampling.Nearest;
        bool layer = BeginShadowLayerOnly(dst);
        try
        {
            _dc.DrawImage(image, src, dst, sampling, _state.GlobalAlpha);
        }
        finally
        {
            if (layer) _dc.PopLayer();
        }
    }

    // ------------------------------------------------------------ Internals

    internal bool HasActiveShadow =>
        !_state.ShadowColor.IsTransparent && (_state.ShadowBlur > 0f || _state.ShadowOffsetX != 0f || _state.ShadowOffsetY != 0f);

    internal bool HasEffects => HasActiveShadow || _state.Filter!=null;
    internal string FilterText
    {
        get => _state.FilterText ?? "none";
        set
        {
            if (value.Length>1024) return;
            string text=value.Trim().ToLowerInvariant();
            var filter=text=="none" ? null : CssCascade.ParseDrawingFilter(text);
            if (text!="none" && filter==null) return;
            _state.FilterText=text;
            _state.Filter=filter;
        }
    }

    bool TryGetFastSolidColor(in CanvasStyle style, out Color color)
    {
        if (style.Kind == CanvasStyleKind.Color
            && _state.Composite == CanvasCompositeOperation.SourceOver
            && !HasEffects)
        {
            var c = style.ColorValue;
            if (_state.GlobalAlpha < 0.9999f)
                c = c.WithAlpha(c.A * _state.GlobalAlpha);
            if (!c.IsTransparent)
            {
                color = c;
                return true;
            }
        }
        color = default;
        return false;
    }

    void FillVectorPathCore(VectorPath vp)
    {
        if (TryGetFastSolidColor(_state.FillStyle, out var solid))
        {
            _dc.FillPath(vp, solid);
            return;
        }

        bool layer = BeginShadowAndAlphaLayer(vp.Bounds);
        try
        {
            if (_state.FillStyle.Kind == CanvasStyleKind.Pattern && _state.FillStyle.PatternValue is { } pat)
            {
                _dc.Save();
                _dc.ClipPath(vp);
                FillPatternInRect(vp.Bounds, pat);
                _dc.Restore();
            }
            else if (TryBuildPaint(_state.FillStyle, insideLayer: layer, out var paint))
            {
                _dc.FillPath(vp, paint);
            }
        }
        finally
        {
            if (layer) _dc.PopLayer();
        }
    }

    void StrokeVectorPathCore(VectorPath vp)
    {
        var stroke = GetStroke();
        if (TryGetFastSolidColor(_state.StrokeStyle, out var solid))
        {
            _dc.StrokePath(vp, solid, stroke);
            return;
        }

        bool layer = BeginShadowAndAlphaLayer(vp.Bounds.Inflate(stroke.Outset));
        try
        {
            if (TryBuildPaint(_state.StrokeStyle, insideLayer: layer, out var paint))
                _dc.StrokePath(vp, paint, stroke);
        }
        finally
        {
            if (layer) _dc.PopLayer();
        }
    }

    void ComputeTextPlacement(TextLayout layout, float x, float y, float? maxWidth,
        out float drawX, out float drawY, out float effW, out float height, out float scaleX)
    {
        float width = layout.Width;
        height = layout.Height;
        float baseline = layout.LineCount > 0 ? layout.FirstBaseline : height * 0.8f;

        scaleX = maxWidth is { } mw && width > mw && width > 0f ? mw / width : 1f;
        effW = width * scaleX;

        drawX = _state.TextAlign switch
        {
            CanvasTextAlign.Center => x - effW * 0.5f,
            CanvasTextAlign.Right or CanvasTextAlign.End => x - effW,
            _ => x,
        };

        drawY = _state.TextBaseline switch
        {
            CanvasTextBaseline.Top or CanvasTextBaseline.Hanging => y,
            CanvasTextBaseline.Middle => y - height * 0.5f,
            CanvasTextBaseline.Bottom or CanvasTextBaseline.Ideographic => y - height,
            _ => y - baseline,
        };
    }

    void DrawTextCore(string text, float x, float y, float? maxWidth, Brush brush)
    {
        var layout = BuildTextLayout(text, brush);
        ComputeTextPlacement(layout, x, y, maxWidth, out float drawX, out float drawY, out float effW, out float height, out float scaleX);

        float overhang = MathF.Max(4f, _state.Font.Size * 0.5f);
        var bounds = new AwAUI.Rect(drawX - overhang, drawY - overhang * 0.5f, effW + overhang * 2f, height + overhang);
        bool layer = BeginShadowAndAlphaLayer(bounds);
        try
        {
            if (scaleX < 0.9999f)
            {
                _dc.Save();
                _dc.Translate(drawX, drawY);
                var sx = Matrix3x2.CreateScale(scaleX, 1f);
                _dc.Transform(in sx);
                layout.Paint(_dc, Point.Zero);
                _dc.Restore();
            }
            else
            {
                layout.Paint(_dc, new Point(drawX, drawY));
            }
        }
        finally
        {
            if (layer) _dc.PopLayer();
        }
    }

    TextLayout BuildTextLayout(string text, Brush brush)
    {
        var f = _state.Font;
        var ts = new TextStyle
        {
            FontFamilies = f.Families,
            FontSize = f.Size,
            FontWeight = f.Weight,
            FontStyle = f.Style,
            LetterSpacing = _state.LetterSpacing,
            WordSpacing = _state.WordSpacing,
            Features = FontKerning == "auto" ? null : [new FontFeature(FontFeature.Kerning, FontKerning == "normal" ? 1u : 0u)],
            Foreground = brush,
        };
        var ps = new ParagraphStyle
        {
            TextStyle = ts,
            MaxLines = 1,
            WhiteSpace = WhiteSpace.Pre,
        };
        var builder = _textBuilder;
        if (builder == null) builder = _textEngine.CreateParagraphBuilder(ps);
        else builder.Reset(ps);
        builder.AddText(text);
        var layout = builder.Build();
        builder.Reset(ps);
        _textBuilder = builder;
        layout.Layout(float.PositiveInfinity);
        return layout;
    }

    void FillPatternInRect(AwAUI.Rect rect, CanvasPattern pattern)
    {
        var bmp = pattern.Image;
        if (bmp.IsDisposed || bmp.Width <= 0 || bmp.Height <= 0) return;
        if (!Matrix3x2.Invert(pattern.Transform,out var inverse)) return;
        var local=rect.TransformBounds(inverse);
        if (!local.IsFinite || local.IsEmpty) return;

        var sampling = _state.ImageSmoothingEnabled ? ImageSampling.Linear : ImageSampling.Nearest;
        _dc.Save();
        _dc.ClipRect(rect);
        if (!pattern.Transform.IsIdentity)
        {
            var m = pattern.Transform;
            _dc.Transform(in m);
        }

        rect=local;
        if (pattern.Repetition == CanvasPatternRepetition.NoRepeat)
        {
            _dc.DrawImage(bmp, new AwAUI.Rect(0, 0, bmp.Width, bmp.Height), sampling, 1f);
        }
        else
        {
            float tileW = bmp.Width;
            float tileH = bmp.Height;
            int startCol = pattern.Repetition is CanvasPatternRepetition.Repeat or CanvasPatternRepetition.RepeatX
                ? (int)MathF.Floor(rect.Left / tileW)
                : 0;
            int endCol = pattern.Repetition is CanvasPatternRepetition.Repeat or CanvasPatternRepetition.RepeatX
                ? (int)MathF.Ceiling(rect.Right / tileW)
                : 1;
            int startRow = pattern.Repetition is CanvasPatternRepetition.Repeat or CanvasPatternRepetition.RepeatY
                ? (int)MathF.Floor(rect.Top / tileH)
                : 0;
            int endRow = pattern.Repetition is CanvasPatternRepetition.Repeat or CanvasPatternRepetition.RepeatY
                ? (int)MathF.Ceiling(rect.Bottom / tileH)
                : 1;

            if (endCol<=startCol || endRow<=startRow) { _dc.Restore();return; }
            int drawn = 0;
            for (int r = startRow; r < endRow && drawn < 4096; r++)
            {
                for (int c = startCol; c < endCol && drawn < 4096; c++)
                {
                    _dc.DrawImage(bmp, new AwAUI.Rect(c * tileW, r * tileH, tileW, tileH), sampling, 1f);
                    drawn++;
                }
            }
        }
        _dc.Restore();
    }

    internal bool BeginShadowAndAlphaLayer(AwAUI.Rect bounds, bool isolate = false)
    {
        bool hasShadow = HasActiveShadow;
        bool needsAlphaLayer = _state.GlobalAlpha < 0.9999f;
        var blend = MapBlendMode(_state.Composite);

        if (!isolate && !hasShadow && _state.Filter==null && !needsAlphaLayer && blend == BlendMode.SrcOver)
            return false;

        Filter? filter = hasShadow ? BuildDropShadowFilter() : _state.Filter;

        // Porter-Duff modes where a transparent source alters destination pixels outside the drawn shape
        // must composite across the full clipped canvas rather than clipping the layer to the shape bounds.
        AwAUI.Rect? layerBounds = AffectsOutsideBounds(blend)
            ? null
            : bounds;

        _dc.PushLayer(new LayerOptions(_state.GlobalAlpha, blend, layerBounds, filter));
        return true;
    }

    bool BeginShadowLayerOnly(AwAUI.Rect bounds)
    {
        bool hasShadow = HasActiveShadow;
        var blend = MapBlendMode(_state.Composite);
        if (!hasShadow && _state.Filter==null && blend == BlendMode.SrcOver) return false;

        Filter? filter = hasShadow ? BuildDropShadowFilter() : _state.Filter;

        AwAUI.Rect? layerBounds = AffectsOutsideBounds(blend)
            ? null
            : bounds;

        _dc.PushLayer(new LayerOptions(1f, blend, layerBounds, filter));
        return true;
    }

    Filter BuildDropShadowFilter()
    {
        float dx = _state.ShadowOffsetX;
        float dy = _state.ShadowOffsetY;
        float sigma = _state.ShadowBlur * 0.5f;

        // HTML5 Canvas 2D specifies shadow offset & blur in untransformed canvas space,
        // whereas FilterOperation.DropShadow transforms them by the active CTM.
        if (!_state.DcTransform.IsIdentity && Matrix3x2.Invert(_state.DcTransform, out var inv))
        {
            float localDx = dx * inv.M11 + dy * inv.M21;
            float localDy = dx * inv.M12 + dy * inv.M22;
            float detScale = MathF.Sqrt(MathF.Abs(_state.DcTransform.GetDeterminant()));
            dx = localDx;
            dy = localDy;
            if (detScale > 1e-4f)
                sigma /= detScale;
        }

        var shadow=FilterOperation.DropShadow(dx,dy,sigma,_state.ShadowColor);
        FilterOperation[] operations=_state.Filter==null ? [shadow] : [.._state.Filter.Operations, shadow];
        return new Filter(operations);
    }

    static bool AffectsOutsideBounds(BlendMode blend) =>
        blend is BlendMode.Src or BlendMode.DstIn or BlendMode.SrcIn or BlendMode.SrcOut or BlendMode.DstAtop;

    bool TryBuildPaint(in CanvasStyle style, bool insideLayer, out Paint paint)
    {
        // When drawing inside an isolated PushLayer, the layer itself composites with the active
        // GlobalCompositeOperation on PopLayer; inner draws must use SrcOver to avoid double-blending.
        var blend = insideLayer ? BlendMode.SrcOver : MapBlendMode(_state.Composite);
        switch (style.Kind)
        {
            case CanvasStyleKind.Color:
                if (style.ColorValue.IsTransparent)
                {
                    paint = default;
                    return false;
                }
                paint = new Paint(style.ColorValue, blend, antiAlias: true);
                return true;
            case CanvasStyleKind.Gradient when style.GradientValue is { } grad:
                paint = new Paint(grad.ToBrush(), blend, antiAlias: true);
                return true;
            case CanvasStyleKind.Brush when style.BrushValue is { } b:
                paint = new Paint(b, blend, antiAlias: true);
                return true;
            default:
                paint = default;
                return false;
        }
    }

    static Brush ResolveTextBrush(in CanvasStyle style) => style.Kind switch
    {
        CanvasStyleKind.Color => style.ColorValue.Equals(Color.Black) ? s_blackBrush : new SolidColorBrush(style.ColorValue),
        CanvasStyleKind.Gradient when style.GradientValue is { } g => g.ToBrush(),
        CanvasStyleKind.Brush when style.BrushValue is { } b => b,
        _ => s_blackBrush,
    };

    Stroke GetStroke()
    {
        if (!_strokeDirty && _cachedStroke is not null)
            return _cachedStroke;
        _cachedStroke = new Stroke(_state.LineWidth, _state.LineCap, _state.LineJoin, _state.MiterLimit, _state.LineDash, _state.LineDashOffset);
        _strokeDirty = false;
        return _cachedStroke;
    }

    Point TransformCurrent(float x, float y)
    {
        if (_state.Transform.IsIdentity) return new Point(x, y);
        var v = Vector2.Transform(new Vector2(x, y), _state.Transform);
        return new Point(v.X, v.Y);
    }

    internal static AwAUI.Rect NormalizeRect(float x, float y, float w, float h)
    {
        if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(w) || !float.IsFinite(h))
            return AwAUI.Rect.Empty;
        if (w < 0) { x += w; w = -w; }
        if (h < 0) { y += h; h = -h; }
        if (w <= 0 || h <= 0) return AwAUI.Rect.Empty;
        return new AwAUI.Rect(x, y, w, h);
    }

    static bool IsFinite(in Matrix3x2 m) =>
        float.IsFinite(m.M11) && float.IsFinite(m.M12) &&
        float.IsFinite(m.M21) && float.IsFinite(m.M22) &&
        float.IsFinite(m.M31) && float.IsFinite(m.M32);

    internal static BlendMode MapBlendMode(CanvasCompositeOperation op) => op switch
    {
        CanvasCompositeOperation.SourceIn => BlendMode.SrcIn,
        CanvasCompositeOperation.SourceOut => BlendMode.SrcOut,
        CanvasCompositeOperation.SourceAtop => BlendMode.SrcAtop,
        CanvasCompositeOperation.DestinationOver => BlendMode.DstOver,
        CanvasCompositeOperation.DestinationIn => BlendMode.DstIn,
        CanvasCompositeOperation.DestinationOut => BlendMode.DstOut,
        CanvasCompositeOperation.DestinationAtop => BlendMode.DstAtop,
        CanvasCompositeOperation.Lighter => BlendMode.Plus,
        CanvasCompositeOperation.Copy => BlendMode.Src,
        CanvasCompositeOperation.Xor => BlendMode.Xor,
        CanvasCompositeOperation.Multiply => BlendMode.Multiply,
        CanvasCompositeOperation.Screen => BlendMode.Screen,
        CanvasCompositeOperation.Overlay => BlendMode.Overlay,
        CanvasCompositeOperation.Darken => BlendMode.Darken,
        CanvasCompositeOperation.Lighten => BlendMode.Lighten,
        CanvasCompositeOperation.ColorDodge => BlendMode.ColorDodge,
        CanvasCompositeOperation.ColorBurn => BlendMode.ColorBurn,
        CanvasCompositeOperation.HardLight => BlendMode.HardLight,
        CanvasCompositeOperation.SoftLight => BlendMode.SoftLight,
        CanvasCompositeOperation.Difference => BlendMode.Difference,
        CanvasCompositeOperation.Exclusion => BlendMode.Exclusion,
        CanvasCompositeOperation.Hue => BlendMode.Hue,
        CanvasCompositeOperation.Saturation => BlendMode.Saturation,
        CanvasCompositeOperation.Color => BlendMode.Color,
        CanvasCompositeOperation.Luminosity => BlendMode.Luminosity,
        _ => BlendMode.SrcOver,
    };
}
