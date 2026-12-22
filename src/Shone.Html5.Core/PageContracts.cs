using AwAUI;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Text;

namespace Shone.Html5;

internal enum DomChange { Attribute, Text, Children }
internal enum BoxDisplay : byte { None, Block, Inline, InlineBlock }

// Dimensions are CSS pixels; null means auto, percentages are fractions.
internal readonly record struct BoxStyle
{
    // A unitless line-height inherits as a factor, a length (including em and %) as pixels.
    internal float LineScale { get; init; } = 1.25f; // -1 for absolute lengths
    internal FontStyle FontStyle { get; init; }
    internal GenericFamily Family { get; init; }
    internal MarkerType Marker { get; init; }
    internal WhiteSpace WhiteSpace { get; init; }
    internal TextDecorationLine Decoration { get; init; }
    internal BoxDisplay Display { get; init; }
    internal float? Width { get; init; }
    internal float? Height { get; init; }
    internal float? WidthFraction { get; init; }
    internal float? HeightFraction { get; init; }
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
    internal bool Bold { get; init; }
    internal Color Foreground { get; init; } = Color.Black;
    internal Color Background { get; init; } = Color.Transparent;
    internal float Opacity { get; init; } = 1;
    internal float TranslateX { get; init; }
    internal float TranslateY { get; init; }
    internal bool Clip { get; init; }
    internal bool Fixed { get; init; }
    internal float Left { get; init; }
    internal float Top { get; init; }
    internal bool BorderBox { get; init; }
    public BoxStyle() { }
}

// Browser behavior lives in Core, while the drawing adapter owns AwAUI command buffers.
internal abstract class PageCanvas : IDisposable
{
    internal abstract void Resize(int id, int width, int height);
    internal abstract void SetFill(int id, string css);
    internal abstract void FillRect(int id, float x, float y, float width, float height);
    internal abstract void ClearRect(int id, float x, float y, float width, float height);
    internal abstract void DrawImage(int id, int source, float x, float y, float width, float height);
    internal abstract void Paint(int id, DrawingContext target, Rect bounds);
    internal abstract void Commit();
    internal abstract void SetImage(int id, Bitmap image);
    public abstract void Dispose();
}
