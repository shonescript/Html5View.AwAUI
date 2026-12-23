using AwAUI;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Text;

namespace Shone.Html5;

internal abstract class PageSvg
{
    internal abstract Size IntrinsicSize { get; }
    internal abstract void Draw(DrawingContext dc, Rect bounds, Color currentColor);
}

internal sealed partial class LayoutTree
{
    internal Func<int, PageSvg?>? BuildSvg { get; init; }
    internal Action<int,DrawingContext,Rect>? PaintEmbedded { get; init; }
    internal Action<Bitmap>? Published { get; init; }
    private readonly Dictionary<int, PageSvg?> _vectors = [];
    private readonly Dictionary<int, (string Value, BoxStyle Style, TextLayout Layout)> _alt = [];

    private PageSvg? Vector(int id)
    {
        if (!_vectors.TryGetValue(id, out var vector) && _dom.IsSvg(id))
        {
            if (_vectors.Count >= 256) throw new InvalidOperationException("Document SVG budget exceeded.");
            _vectors[id] = vector = BuildSvg?.Invoke(id);
        }
        return vector;
    }

    internal void ClearImages()
    {
        _images.Clear();
        _alt.Clear();
        _vectors.Clear();
    }

    internal void ForgetImage(int id)
    {
        _images.Remove(id);
        _alt.Remove(id);
        _vectors.Remove(id);
    }

    internal void RefreshVector(int root)
    {
        _vectors.Remove(root);
        ChangedPixels(root);
    }

    private void SvgChanged(int id, string? name)
    {
        int root = id;
        while (_dom.IsSvg(_dom.FlatParent(root))) root = _dom.FlatParent(root);
        if (_dom.Tag(root) != "svg") return;
        _vectors.Remove(root);
        if (root == id && name is "viewBox" or "width" or "height") Invalidate(root);
        else ChangedPixels(root);
    }

    private TextLayout? Alt(int id)
    {
        if (_dom.Attribute(id, "alt") is not { Length: > 0 and <= 4096 } value) return null;
        var style = _boxes[id].Style;
        if (_alt.TryGetValue(id, out var cached) && cached.Value == value && cached.Style == style) return cached.Layout;
        if (_alt.Count >= 256) _alt.Clear();
        var layout = _text.CreateLayout(value, Formatting(style with { WhiteSpace = WhiteSpace.NoWrap }), 1_000_000);
        _alt[id] = (value, style, layout);
        _paragraphs++;
        return layout;
    }

    private Size Natural(int id) => _dom.Tag(id) switch
    {
        "svg" => Vector(id)?.IntrinsicSize ?? new Size(300, 150),
        "canvas" or "iframe" or "video" => new Size(300, 150),
        _ => _dom.ImageInfo(id)?.Natural ?? default
    };

    private float ReplacedWidth(int id) => Dimension(id, "width") ??
        (Natural(id) is { Width: > 0 } size ? size.Width : Alt(id)?.Width ?? 0);

    private void MeasureImage(int id, ref float? width, ref float? height)
    {
        var size = Natural(id);
        if (_dom.Tag(id) is "canvas" or "iframe" or "video") { width ??= 300; height ??= 150; }
        else if (!size.IsEmpty)
        {
            width ??= height * size.Width / size.Height ?? size.Width;
            height ??= width * size.Height / size.Width;
        }
        else
        {
            var text = Alt(id);
            width ??= text?.Width ?? 0;
            height ??= text?.Height ?? 0;
        }
    }

    private void PaintImage(int id, DrawingContext dc, Rect inner, Color ink)
    {
        if (inner.IsEmpty) return;
        if (_dom.Tag(id) is "iframe" or "video") PaintEmbedded?.Invoke(id,dc,inner);
        else if (_dom.Tag(id) == "svg") Vector(id)?.Draw(dc, inner, ink);
        else if (_images.TryGetValue(id, out var image))
        {
            Published?.Invoke(image);
            dc.DrawImage(image, inner);
        }
        else if (Alt(id) is { } layout)
        {
            dc.Save();
            dc.ClipRect(inner);
            layout.Paint(dc, new Point(inner.X, inner.Y), new Paint(ink));
            dc.Restore();
        }
    }
}
