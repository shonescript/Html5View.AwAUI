using AwAUI;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Text;

namespace Shone.Html5;

public enum DomChange { Attribute, Text, Children }
public enum BoxDisplay : byte
{
    None, Inline, InlineBlock, InlineGrid, InlineFlex, Block, Flex, Grid, Table, Caption, ColumnGroup, Column, HeaderGroup, RowGroup, FooterGroup, Row, Cell, FlowRoot, Contents, Ruby, RubyText
}
public enum ObjectFit : byte { Fill, Contain, Cover, None, ScaleDown }
public readonly record struct ObjectPlacement(float Fx, float Fy, float X, float Y)
{
    public static ObjectPlacement Center => new(.5f, .5f, 0, 0);
    public Rect Fit(Rect box, Size natural, ObjectFit fit)
    {
        if (natural.IsEmpty || fit == ObjectFit.Fill) return box;
        float sx = box.Width / natural.Width, sy = box.Height / natural.Height;
        float scale = fit switch
        {
            ObjectFit.Cover => Math.Max(sx, sy),
            ObjectFit.None => 1,
            ObjectFit.ScaleDown => Math.Min(1, Math.Min(sx, sy)),
            _ => Math.Min(sx, sy)
        };
        float width = natural.Width * scale, height = natural.Height * scale;
        return new(box.X + (box.Width - width) * Fx + X, box.Y + (box.Height - height) * Fy + Y, width, height);
    }
}
public enum FloatSide : byte { None, Left, Right, Both }
public enum BoxPosition : byte { Static, Relative, Absolute, Fixed, Sticky }

// Sparse per-box flow additions; null on the common path keeps ordinary boxes allocation-free.
public sealed record FlowStyle
{
    public static FlowStyle Default { get; } = new();
    public BoxEdges? Edges { get; init; }
    public BoxSize MinWidth { get; init; }
    public BoxSize MinHeight { get; init; }
    public BoxSize MaxWidth { get; init; }
    public BoxSize MaxHeight { get; init; }
    public FloatSide Float { get; init; }
    public FloatSide Clear { get; init; }
    public BoxPosition Position { get; init; }
    public bool InlineStaticPosition { get; init; }
    public int FixedOwner { get; init; } = -1;
    public BoxSize Left { get; init; }
    public BoxSize Top { get; init; }
    public BoxSize Right { get; init; }
    public BoxSize Bottom { get; init; }
    public int ColumnCount { get; init; }
    public float ColumnWidth { get; init; }
    public bool FillAuto { get; init; }
    public bool SpanAll { get; init; }
    public bool BreakBefore { get; init; }
    public bool BreakAfter { get; init; }
    public bool AvoidBreak { get; init; }
    public bool Columns => ColumnCount != 0 || ColumnWidth != 0;
}
public enum CellAlign : byte { Baseline, Top, Middle, Bottom, TextTop, TextBottom, Sub, Super, Length }
public enum CssWordBreak : byte { Normal, BreakAll, KeepAll, BreakWord, AutoPhrase }
public enum CssResize : byte { None, Both, Horizontal, Vertical, Block, Inline }
[Flags]
public enum AutoMargin : byte { None = 0, Top = 1, Right = 2, Bottom = 4, Left = 8 }

// A size has one unit, never both. Keep auto, 0px and 0% distinct without
// paying for four Nullable<float> slots on every node (including text).
public enum SizeUnit : byte { Auto, Pixels, Fraction, FitContent, MinContent, MaxContent }
public readonly record struct BoxSize(float Value, SizeUnit Unit, float Offset = 0, float Min = float.NegativeInfinity, float Max = float.PositiveInfinity)
{
    // Intrinsic keywords normally carry no numeric payload. For calc-size
    // reuse the affine coefficients and limits already present for percentages.
    public bool Calculated => Value != 0 && Unit is not (SizeUnit.Pixels or SizeUnit.Fraction);
    public float FromIntrinsic(float basis) =>
        Calculated ? Math.Clamp(Clamp(Value * basis + Offset), 0, 16_777_216) : basis;

    public float? Resolve(float basis) => Unit switch
    {
        SizeUnit.Pixels => Clamp(Value), SizeUnit.Fraction => Clamp(Value * basis + Offset), _ => null
    };
    private float Clamp(float value) => Math.Clamp(value, Min, Max);
}

public sealed record ShadowEffect(float Blur, float Spread, bool Inset, Filter? TextFilter, BoxShadow? Behind = null);
public readonly record struct BoxShadow(float X, float Y, Color Color, bool Enabled, ShadowEffect? Effect = null)
{
    public float Outset => Effect == null ? 0 : Math.Max(0, Effect.Spread) + 1.5f * Effect.Blur + 2;
    public float VerticalOverflow => Math.Max(Enabled && Effect?.Inset != true ? Math.Abs(Y) + Outset : 0,
        Effect?.Behind?.VerticalOverflow ?? 0);
    public Rect Bounds(Rect rect)
    {
        var bounds = Effect?.Behind?.Bounds(rect) ?? rect;
        return !Enabled || Effect?.Inset == true ? bounds : bounds.Union(rect.Inflate(Outset).Offset(X,Y));
    }
}

public enum OutlineStroke : byte { None, Solid, Dashed, Dotted, Double }

public sealed record FontFamilyList(string Source, string[] Names);

public readonly record struct BoxStyle
{
    // A unitless line-height inherits as a factor, a length (including em and %) as pixels.
    public float LineScale { get; init; } = 1.25f; // -1 for absolute lengths
    public FontStyle FontStyle { get; init; }
    public GenericFamily Family { get; init; }
    public MarkerType Marker { get; init; }
    public WhiteSpace WhiteSpace { get; init; }
    public CssWordBreak WordBreak { get; init; }
    public OverflowWrap OverflowWrap { get; init; }
    public BoxSize TextIndent { get; init; }
    public TextDecorationLine Decoration { get; init; }
    public TextDecorationStyle DecorationStyle { get; init; }
    public float LetterSpacing { get; init; }
    public float WordSpacing { get; init; }
    public BoxDisplay Display { get; init; }
    public GridStyle? Grid { get; init; }
    public TextAlign Align { get; init; }
    public CellAlign Vertical { get; init; }
    public BoxSize VerticalOffset { get; init; }
    public CssResize Resize { get; init; }
    public AutoMargin AutoMargins { get; init; }
    public bool FixedTable { get; init; }
    public bool Collapse { get; init; }
    public bool CaptionBelow { get; init; }
    public float SpacingX { get; init; }
    public float SpacingY { get; init; }
    public BoxSize MinWidthSize => Flow?.MinWidth ?? default;
    public BoxSize MinHeightSize => Flow?.MinHeight ?? default;
    public BoxSize MaxWidthSize => Flow?.MaxWidth ?? default;
    public BoxSize MaxHeightSize => Flow?.MaxHeight ?? default;
    public BoxSize WidthSize { get; init; }
    public BoxSize HeightSize { get; init; }
    public float? Width => WidthSize.Unit == SizeUnit.Pixels ? WidthSize.Value : null;
    public float? Height => HeightSize.Unit == SizeUnit.Pixels ? HeightSize.Value : null;
    public float? WidthFraction => WidthSize.Unit == SizeUnit.Fraction ? WidthSize.Value : null;
    public float? HeightFraction => HeightSize.Unit == SizeUnit.Fraction ? HeightSize.Value : null;
    public float PaddingTop { get; init; }
    public float PaddingRight { get; init; }
    public float PaddingBottom { get; init; }
    public float PaddingLeft { get; init; }
    public float MarginTop { get; init; }
    public float MarginRight { get; init; }
    public float MarginBottom { get; init; }
    public float MarginLeft { get; init; }
    public float FontSize { get; init; } = 16;
    public float LineHeight { get; init; } = 20;
    public int FontWeight { get; init; } = 400;
    public FontFamilyList? FontList { get; init; }
    public bool Bold => FontWeight >= 600;
    internal bool UsesDefaultText { get; init; }
    internal bool LightDefaults { get; init; }
    public Color Foreground { get; init; } = Color.Black;
    public Color Background { get; init; } = Color.Transparent;
    public BoxShadow Shadow { get; init; }
    public BoxShadow TextShadow { get; init; }
    public Color DecorationColor { get; init; }
    public Color OutlineColor { get; init; }
    public float OutlineWidth { get; init; }
    public float OutlineOffset { get; init; }
    public OutlineStroke OutlineStyle { get; init; }
    public bool AuthorOutline { get; init; }
    public float OutlineExtent => OutlineWidth <= 0 ? 0 : Math.Max(0, OutlineOffset + OutlineWidth);
    public bool WidthSpecified { get; init; }
    public bool HeightSpecified { get; init; }
    public ObjectFit Fit { get; init; }
    public ObjectPlacement Placement { get; init; } = ObjectPlacement.Center;
    public bool ImportantOpacity { get; init; }
    public bool ImportantTransform { get; init; }
    public bool HasTransform { get; init; }
    public float CssZoom { get; init; } = 1;
    public float Opacity { get; init; } = 1;
    public CssTransform Transform { get; init; } = CssTransform.Identity;
    public ObjectPlacement TransformOrigin { get; init; } = ObjectPlacement.Center;
    public float TranslateX { get => Transform.Pixels.M31; init => Transform = Transform with { Pixels = Transform.Pixels with { M31 = value } }; }
    public float TranslateY { get => Transform.Pixels.M32; init => Transform = Transform with { Pixels = Transform.Pixels with { M32 = value } }; }
    public float TranslateXFraction => Transform.Width.X;
    public float TranslateYFraction => Transform.Height.Y;
    public CssTransitions? Transitions { get; init; }
    public CssGradient? Image { get; init; }
    public CssImageStack? ImageStack { get; init; }
    // Keep both CSS numbers for computed style, including inherited ratios.
    public (float Numerator, float Denominator) Ratio { get; init; }
    public float AspectRatio => Ratio.Denominator > 0 ? Ratio.Numerator / Ratio.Denominator : 0;
    public CssBackdrop? Backdrop { get; init; }
    public CssGradient? Mask { get; init; }
    public CssImageStack? MaskStack { get; init; }
    public CssCascade.VisualStyle? Visual { get; init; }
    public CssCascade.LayoutOptions? Options { get; init; }
    public CssClip? ClipPath { get; init; }
    public CssMotion? Motion { get; init; }
    public BoxSize Radius { get; init; }
    public bool MatrixRequired => Motion?.Path != null || HasTransform && !Transform.IsTranslation;
    public Filter? Filter { get; init; }
    // Sample the existing surface with DrawBackdrop before painting this box.
    public Filter? BackdropFilter { get; init; }
    public CssAnimation? Animation { get; init; }
    public OverflowMode OverflowX { get; init; }
    public OverflowMode OverflowY { get; init; }
    public OverflowMode Overflow => OverflowX > OverflowY ? OverflowX : OverflowY;
    public bool Clip => Overflow != OverflowMode.Visible;
    public FlowStyle? Flow { get; init; }
    public bool Fixed => Flow?.Position == BoxPosition.Fixed;
    public float Left => Flow is { Left.Unit: SizeUnit.Pixels } flow ? flow.Left.Value : 0;
    public float Top => Flow is { Top.Unit: SizeUnit.Pixels } flow ? flow.Top.Value : 0;
    public bool BorderBox { get; init; }
    public string? ContainerName { get; init; }
    public bool Invisible { get; init; }
    public bool IgnorePointer { get; init; }
    public bool Inert { get; init; }
    public bool Ruby { get; init; }
    public bool RubyText { get; init; }
    public bool ContainerScroll { get; init; }
    public bool ContainerInline { get; init; }
    public BoxStyle() { }
}

public enum OverflowMode : byte { Visible, Clip, Hidden, Auto, Scroll }

public enum CanvasAction
{
    Save, Restore, Reset, ResetTransform, Translate, Scale, Rotate, Transform, SetTransform,
    BeginPath, ClosePath, MoveTo, LineTo, QuadraticCurveTo, BezierCurveTo, Rect, RoundRect, Arc, ArcTo, Ellipse,
    Fill, Stroke, Clip, StrokeRect, FillText, StrokeText, SetLineDash, HitFill, HitStroke
}

public abstract class PageGradient
{
    public abstract bool AddStop(float offset, string color);
}

public abstract class PagePattern
{
    public abstract void SetTransform(in System.Numerics.Matrix3x2 transform);
}

public abstract class PagePath
{
    public abstract void Command(CanvasAction action, ReadOnlySpan<float> args);
    public abstract void Add(PagePath source,System.Numerics.Matrix3x2 matrix);
    public abstract int Cost { get; }
}

public readonly record struct PageTextMetrics(float Width, float Left, float Right, float Ascent, float Descent);
public readonly record struct CanvasFrame(PixelSize Size, byte[] Pixels, int Count = 1, int Loops = 1,
    double Timestamp = 0, double Duration = 0);

// Browser behavior lives in Core, while the drawing adapter owns AwAUI command buffers.
public abstract class PageCanvas : IDisposable
{
    public virtual bool SupportsImageType(string type) => false;
    public virtual CanvasFrame? DecodeFrame(string type, byte[] bytes, int index) => null;
    public virtual CanvasFrame? ReadSource(int id, bool canvas) => null;
    public virtual bool StoreSnapshot(int id, CanvasFrame frame) => false;
    public virtual void CloseSnapshot(int id) { }
    public virtual void TransferCanvas(int id) { }
    public abstract void Resize(int id, int width, int height);
    public abstract void SetFill(int id, string css);
    public abstract void FillRect(int id, float x, float y, float width, float height);
    public abstract void ClearRect(int id, float x, float y, float width, float height);
    public abstract void DrawImage(int id, int source, bool canvas, ReadOnlySpan<float> args);
    public abstract void Execute(int id, CanvasAction action, ReadOnlySpan<float> args, string? text = null);
    public abstract System.Numerics.Matrix3x2 Transform(int id);
    public abstract bool Contains(int id, float x, float y, bool evenOdd);
    public abstract bool ContainsStroke(int id, float x, float y);
    public abstract PageTextMetrics Measure(int id, string text);
    public abstract ReadOnlySpan<float> Dash(int id);
    public abstract PageGradient Gradient(int id, ReadOnlySpan<float> args);
    public abstract PagePattern? Pattern(int id, int source, int repetition, bool fromCanvas=false);
    public abstract PagePath NewPath();
    public abstract bool UsePath(int id,PagePath path,CanvasAction action,bool evenOdd,float x,float y);
    public abstract byte[]? ExportPng(int id);
    public abstract object GetStyle(int id, string name);
    public abstract void SetStyle(int id, string name, object value);
    public virtual void SetGlobalAlpha(int id, float value) => SetStyle(id, "globalAlpha", value);
    // Match the bounded canvas/ImageData working set used by ShoneHtml.
    public const int MaxPixelsPerCall = 1_048_576;
    public const int MaxCanvasPixels = 16_777_216;
    public const int MaxPaintSurfaces = 16;
    public abstract byte[]? Read(int id, int x, int y, int width, int height);
    public abstract void Put(int id, int x, int y, int width, int height, ReadOnlySpan<byte> rgba, PixelRect dirty);
    public abstract void Paint(int id, DrawingContext target, Rect bounds);
    public abstract void Commit();
    public abstract void SetImage(int id, Bitmap image);
    public abstract void Dispose();
}
