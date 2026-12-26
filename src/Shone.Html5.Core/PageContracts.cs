using AwAUI;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Text;

namespace Shone.Html5;

internal enum DomChange { Attribute, Text, Children }
internal enum BoxDisplay : byte
{
    None, Inline, InlineBlock, InlineGrid, InlineFlex, Block, Flex, Grid, Table, Caption, ColumnGroup, Column, HeaderGroup, RowGroup, FooterGroup, Row, Cell, FlowRoot, Contents, Ruby, RubyText
}
internal enum ObjectFit : byte { Fill, Contain, Cover, None, ScaleDown }
internal readonly record struct ObjectPlacement(float Fx, float Fy, float X, float Y)
{
    internal static ObjectPlacement Center => new(.5f, .5f, 0, 0);
    internal Rect Fit(Rect box, Size natural, ObjectFit fit)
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
internal enum FloatSide : byte { None, Left, Right, Both }
internal enum BoxPosition : byte { Static, Relative, Absolute, Fixed, Sticky }

// Sparse per-box flow additions; null on the common path keeps ordinary boxes allocation-free.
internal sealed record FlowStyle
{
    internal static FlowStyle Default { get; } = new();
    internal BoxEdges? Edges { get; init; }
    internal BoxSize MinWidth { get; init; }
    internal BoxSize MinHeight { get; init; }
    internal BoxSize MaxWidth { get; init; }
    internal BoxSize MaxHeight { get; init; }
    internal FloatSide Float { get; init; }
    internal FloatSide Clear { get; init; }
    internal BoxPosition Position { get; init; }
    internal bool InlineStaticPosition { get; init; }
    internal int FixedOwner { get; init; } = -1;
    internal BoxSize Left { get; init; }
    internal BoxSize Top { get; init; }
    internal BoxSize Right { get; init; }
    internal BoxSize Bottom { get; init; }
    internal int ColumnCount { get; init; }
    internal float ColumnWidth { get; init; }
    internal bool FillAuto { get; init; }
    internal bool SpanAll { get; init; }
    internal bool BreakBefore { get; init; }
    internal bool BreakAfter { get; init; }
    internal bool AvoidBreak { get; init; }
    internal bool Columns => ColumnCount != 0 || ColumnWidth != 0;
}
internal enum CellAlign : byte { Baseline, Top, Middle, Bottom, TextTop, TextBottom, Sub, Super, Length }
internal enum CssWordBreak : byte { Normal, BreakAll, KeepAll, BreakWord, AutoPhrase }
internal enum CssResize : byte { None, Both, Horizontal, Vertical, Block, Inline }
[Flags]
internal enum AutoMargin : byte { None = 0, Top = 1, Right = 2, Bottom = 4, Left = 8 }

// A size has one unit, never both. Keep auto, 0px and 0% distinct without
// paying for four Nullable<float> slots on every node (including text).
internal enum SizeUnit : byte { Auto, Pixels, Fraction, FitContent, MinContent, MaxContent }
internal readonly record struct BoxSize(float Value, SizeUnit Unit, float Offset = 0, float Min = float.NegativeInfinity, float Max = float.PositiveInfinity)
{
    // Intrinsic keywords normally carry no numeric payload. For calc-size
    // reuse the affine coefficients and limits already present for percentages.
    internal bool Calculated => Value != 0 && Unit is not (SizeUnit.Pixels or SizeUnit.Fraction);
    internal float FromIntrinsic(float basis) =>
        Calculated ? Math.Clamp(Clamp(Value * basis + Offset), 0, 16_777_216) : basis;

    internal float? Resolve(float basis) => Unit switch
    {
        SizeUnit.Pixels => Clamp(Value), SizeUnit.Fraction => Clamp(Value * basis + Offset), _ => null
    };
    private float Clamp(float value) => Math.Clamp(value, Min, Max);
}

internal sealed record ShadowEffect(float Blur, float Spread, bool Inset, Filter? TextFilter, BoxShadow? Behind = null);
internal readonly record struct BoxShadow(float X, float Y, Color Color, bool Enabled, ShadowEffect? Effect = null)
{
    internal float Outset => Effect == null ? 0 : Math.Max(0, Effect.Spread) + 1.5f * Effect.Blur + 2;
    internal float VerticalOverflow => Math.Max(Enabled && Effect?.Inset != true ? Math.Abs(Y) + Outset : 0,
        Effect?.Behind?.VerticalOverflow ?? 0);
    internal Rect Bounds(Rect rect)
    {
        var bounds = Effect?.Behind?.Bounds(rect) ?? rect;
        return !Enabled || Effect?.Inset == true ? bounds : bounds.Union(rect.Inflate(Outset).Offset(X,Y));
    }
}

internal enum OutlineStroke : byte { None, Solid, Dashed, Dotted, Double }

internal sealed record FontFamilyList(string Source, string[] Names);

internal readonly record struct BoxStyle
{
    // A unitless line-height inherits as a factor, a length (including em and %) as pixels.
    internal float LineScale { get; init; } = 1.25f; // -1 for absolute lengths
    internal FontStyle FontStyle { get; init; }
    internal GenericFamily Family { get; init; }
    internal MarkerType Marker { get; init; }
    internal WhiteSpace WhiteSpace { get; init; }
    internal CssWordBreak WordBreak { get; init; }
    internal OverflowWrap OverflowWrap { get; init; }
    internal BoxSize TextIndent { get; init; }
    internal TextDecorationLine Decoration { get; init; }
    internal TextDecorationStyle DecorationStyle { get; init; }
    internal float LetterSpacing { get; init; }
    internal float WordSpacing { get; init; }
    internal BoxDisplay Display { get; init; }
    internal GridStyle? Grid { get; init; }
    internal TextAlign Align { get; init; }
    internal CellAlign Vertical { get; init; }
    internal BoxSize VerticalOffset { get; init; }
    internal CssResize Resize { get; init; }
    internal AutoMargin AutoMargins { get; init; }
    internal bool FixedTable { get; init; }
    internal bool Collapse { get; init; }
    internal bool CaptionBelow { get; init; }
    internal float SpacingX { get; init; }
    internal float SpacingY { get; init; }
    internal BoxSize MinWidthSize => Flow?.MinWidth ?? default;
    internal BoxSize MinHeightSize => Flow?.MinHeight ?? default;
    internal BoxSize MaxWidthSize => Flow?.MaxWidth ?? default;
    internal BoxSize MaxHeightSize => Flow?.MaxHeight ?? default;
    internal BoxSize WidthSize { get; init; }
    internal BoxSize HeightSize { get; init; }
    internal float? Width => WidthSize.Unit == SizeUnit.Pixels ? WidthSize.Value : null;
    internal float? Height => HeightSize.Unit == SizeUnit.Pixels ? HeightSize.Value : null;
    internal float? WidthFraction => WidthSize.Unit == SizeUnit.Fraction ? WidthSize.Value : null;
    internal float? HeightFraction => HeightSize.Unit == SizeUnit.Fraction ? HeightSize.Value : null;
    internal float PaddingTop { get; init; }
    internal float PaddingRight { get; init; }
    internal float PaddingBottom { get; init; }
    internal float PaddingLeft { get; init; }
    internal float MarginTop { get; init; }
    internal float MarginRight { get; init; }
    internal float MarginBottom { get; init; }
    internal float MarginLeft { get; init; }
    internal float FontSize { get; init; } = 16;
    internal float LineHeight { get; init; } = 20;
    internal int FontWeight { get; init; } = 400;
    internal FontFamilyList? FontList { get; init; }
    internal bool Bold => FontWeight >= 600;
    internal Color Foreground { get; init; } = Color.Black;
    internal Color Background { get; init; } = Color.Transparent;
    internal BoxShadow Shadow { get; init; }
    internal BoxShadow TextShadow { get; init; }
    internal Color DecorationColor { get; init; }
    internal Color OutlineColor { get; init; }
    internal float OutlineWidth { get; init; }
    internal float OutlineOffset { get; init; }
    internal OutlineStroke OutlineStyle { get; init; }
    internal bool AuthorOutline { get; init; }
    internal float OutlineExtent => OutlineWidth <= 0 ? 0 : Math.Max(0, OutlineOffset + OutlineWidth);
    internal bool WidthSpecified { get; init; }
    internal bool HeightSpecified { get; init; }
    internal ObjectFit Fit { get; init; }
    internal ObjectPlacement Placement { get; init; } = ObjectPlacement.Center;
    internal bool ImportantOpacity { get; init; }
    internal bool ImportantTransform { get; init; }
    internal bool HasTransform { get; init; }
    internal float CssZoom { get; init; } = 1;
    internal float Opacity { get; init; } = 1;
    internal CssTransform Transform { get; init; } = CssTransform.Identity;
    internal ObjectPlacement TransformOrigin { get; init; } = ObjectPlacement.Center;
    internal float TranslateX { get => Transform.Pixels.M31; init => Transform = Transform with { Pixels = Transform.Pixels with { M31 = value } }; }
    internal float TranslateY { get => Transform.Pixels.M32; init => Transform = Transform with { Pixels = Transform.Pixels with { M32 = value } }; }
    internal float TranslateXFraction => Transform.Width.X;
    internal float TranslateYFraction => Transform.Height.Y;
    internal CssTransitions? Transitions { get; init; }
    internal CssGradient? Image { get; init; }
    internal CssImageStack? ImageStack { get; init; }
    // Keep both CSS numbers for computed style, including inherited ratios.
    internal (float Numerator, float Denominator) Ratio { get; init; }
    internal float AspectRatio => Ratio.Denominator > 0 ? Ratio.Numerator / Ratio.Denominator : 0;
    internal CssBackdrop? Backdrop { get; init; }
    internal CssGradient? Mask { get; init; }
    internal CssImageStack? MaskStack { get; init; }
    internal CssCascade.VisualStyle? Visual { get; init; }
    internal CssCascade.LayoutOptions? Options { get; init; }
    internal CssClip? ClipPath { get; init; }
    internal CssMotion? Motion { get; init; }
    internal BoxSize Radius { get; init; }
    internal bool MatrixRequired => Motion?.Path != null || HasTransform && !Transform.IsTranslation;
    internal Filter? Filter { get; init; }
    // Sample the existing surface with DrawBackdrop before painting this box.
    internal Filter? BackdropFilter { get; init; }
    internal CssAnimation? Animation { get; init; }
    internal OverflowMode OverflowX { get; init; }
    internal OverflowMode OverflowY { get; init; }
    internal OverflowMode Overflow => OverflowX > OverflowY ? OverflowX : OverflowY;
    internal bool Clip => Overflow != OverflowMode.Visible;
    internal FlowStyle? Flow { get; init; }
    internal bool Fixed => Flow?.Position == BoxPosition.Fixed;
    internal float Left => Flow is { Left.Unit: SizeUnit.Pixels } flow ? flow.Left.Value : 0;
    internal float Top => Flow is { Top.Unit: SizeUnit.Pixels } flow ? flow.Top.Value : 0;
    internal bool BorderBox { get; init; }
    internal string? ContainerName { get; init; }
    internal bool Invisible { get; init; }
    internal bool IgnorePointer { get; init; }
    internal bool Inert { get; init; }
    internal bool Ruby { get; init; }
    internal bool RubyText { get; init; }
    internal bool ContainerScroll { get; init; }
    internal bool ContainerInline { get; init; }
    public BoxStyle() { }
}

internal enum OverflowMode : byte { Visible, Clip, Hidden, Auto, Scroll }

internal enum CanvasAction
{
    Save, Restore, Reset, ResetTransform, Translate, Scale, Rotate, Transform, SetTransform,
    BeginPath, ClosePath, MoveTo, LineTo, QuadraticCurveTo, BezierCurveTo, Rect, RoundRect, Arc, ArcTo, Ellipse,
    Fill, Stroke, Clip, StrokeRect, FillText, StrokeText, SetLineDash, HitFill, HitStroke
}

internal abstract class PageGradient
{
    internal abstract bool AddStop(float offset, string color);
}

internal abstract class PagePattern
{
    internal abstract void SetTransform(in System.Numerics.Matrix3x2 transform);
}

internal abstract class PagePath
{
    internal abstract void Command(CanvasAction action, ReadOnlySpan<float> args);
    internal abstract void Add(PagePath source,System.Numerics.Matrix3x2 matrix);
    internal abstract int Cost { get; }
}

internal readonly record struct PageTextMetrics(float Width, float Left, float Right, float Ascent, float Descent);
internal readonly record struct CanvasFrame(PixelSize Size, byte[] Pixels, int Count = 1, int Loops = 1,
    double Timestamp = 0, double Duration = 0);

// Browser behavior lives in Core, while the drawing adapter owns AwAUI command buffers.
internal abstract class PageCanvas : IDisposable
{
    internal virtual bool SupportsImageType(string type) => false;
    internal virtual CanvasFrame? DecodeFrame(string type, byte[] bytes, int index) => null;
    internal virtual CanvasFrame? ReadSource(int id, bool canvas) => null;
    internal virtual bool StoreSnapshot(int id, CanvasFrame frame) => false;
    internal virtual void CloseSnapshot(int id) { }
    internal virtual void TransferCanvas(int id) { }
    internal abstract void Resize(int id, int width, int height);
    internal abstract void SetFill(int id, string css);
    internal abstract void FillRect(int id, float x, float y, float width, float height);
    internal abstract void ClearRect(int id, float x, float y, float width, float height);
    internal abstract void DrawImage(int id, int source, bool canvas, ReadOnlySpan<float> args);
    internal abstract void Execute(int id, CanvasAction action, ReadOnlySpan<float> args, string? text = null);
    internal abstract System.Numerics.Matrix3x2 Transform(int id);
    internal abstract bool Contains(int id, float x, float y, bool evenOdd);
    internal abstract bool ContainsStroke(int id, float x, float y);
    internal abstract PageTextMetrics Measure(int id, string text);
    internal abstract ReadOnlySpan<float> Dash(int id);
    internal abstract PageGradient Gradient(int id, ReadOnlySpan<float> args);
    internal abstract PagePattern? Pattern(int id, int source, int repetition, bool fromCanvas=false);
    internal abstract PagePath NewPath();
    internal abstract bool UsePath(int id,PagePath path,CanvasAction action,bool evenOdd,float x,float y);
    internal abstract byte[]? ExportPng(int id);
    internal abstract object GetStyle(int id, string name);
    internal abstract void SetStyle(int id, string name, object value);
    internal virtual void SetGlobalAlpha(int id, float value) => SetStyle(id, "globalAlpha", value);
    // Match the bounded canvas/ImageData working set used by ShoneHtml.
    internal const int MaxPixelsPerCall = 1_048_576;
    internal const int MaxCanvasPixels = 16_777_216;
    internal const int MaxPaintSurfaces = 16;
    internal abstract byte[]? Read(int id, int x, int y, int width, int height);
    internal abstract void Put(int id, int x, int y, int width, int height, ReadOnlySpan<byte> rgba, PixelRect dirty);
    internal abstract void Paint(int id, DrawingContext target, Rect bounds);
    internal abstract void Commit();
    internal abstract void SetImage(int id, Bitmap image);
    public abstract void Dispose();
}
