using AwAUI;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Text;

namespace Shone.Html5;

internal abstract class PageSvg
{
    internal abstract Size IntrinsicSize { get; }
    // SVG images can have a fallback intrinsic size while retaining an aspect ratio
    // supplied by viewBox. Layout uses this separately for auto sizing and object-fit.
    internal virtual Size AspectRatioSize => IntrinsicSize;
    // An SVG whose only sizing hint is a viewBox has a natural ratio but
    // no natural dimensions. Its CSS background uses the positioning area.
    internal virtual bool HasIntrinsicDimensions => true;
    internal virtual int MissingReferences => 0;
    internal abstract bool Draw(DrawingContext dc, Rect bounds, Color currentColor);
}

internal sealed partial class LayoutTree
{
    internal int SvgVisible { get; private set; }
    internal int SvgMissing { get; private set; }
    internal int SvgPainted { get; private set; }
    internal Func<int, CssCascade, PageSvg?>? BuildSvg { get; init; }
    internal Action<int,DrawingContext,Rect>? PaintEmbedded { get; init; }
    internal Action<Bitmap>? Published { get; init; }
    private readonly Dictionary<int, PageSvg?> _vectors = [];
    private readonly Dictionary<int, PageSvg> _imageVectors = [];
    internal void ImageVector(int id,PageSvg? vector)
    {
        if (vector == null) _imageVectors.Remove(id);
        else _imageVectors[id]=vector;
        Image(id,null);
    }

    internal void AnimateImage(int id,Bitmap picture)
    {
        _images[id]=picture;
        ChangedPixels(id);
    }
    private readonly Dictionary<int, Size> _videoSizes = [];
    internal void MediaBounds(int id,out Rect bounds,out Rect visible)
    {
        ReadOnlySpan<float> zero = [0,0,0,0,0,0,0,0];
        if (!Intersection(id,0,zero,out bounds,out _,out visible)) return;
        var style = _boxes[id].Style;
        bounds = new Rect(bounds.X+style.PaddingLeft,bounds.Y+style.PaddingTop,
            Math.Max(0,bounds.Width-style.PaddingLeft-style.PaddingRight),
            Math.Max(0,bounds.Height-style.PaddingTop-style.PaddingBottom));
        visible = style.Invisible ? default : visible.Intersect(bounds);
        for (int i=id;i>0 && !visible.IsEmpty;i=_dom.FlatParent(i))
            if (_boxes[i].Style.Opacity<=0) visible=default;
    }

    internal void VideoSize(int id, Size size)
    {
        if (size.IsEmpty) _videoSizes.Remove(id);
        else _videoSizes[id] = size;
        if (_dom.Connected(id)) Invalidate(id);
    }

    internal void PaintVideo(int id, DrawingContext dc, Rect bounds, Bitmap? frame)
    {
        if (frame == null && !_images.ContainsKey(id) && !_imageVectors.ContainsKey(id)) return;
        var style = _boxes[id].Style;
        var size = frame != null ? new Size(frame.Width,frame.Height) : _dom.ImageInfo(id)?.Natural ?? default;
        if (size.IsEmpty) return;
        var target = style.Placement.Fit(bounds, size, style.Fit);
        dc.Save();
        try
        {
            dc.ClipRect(bounds);
            if (frame != null) dc.DrawImage(frame,target);
            else if (_images.TryGetValue(id,out var poster))
            {
                Published?.Invoke(poster);
                dc.DrawImage(poster,target);
            }
            else _imageVectors[id].Draw(dc,target,Color.Black);
        }
        finally { dc.Restore(); }
    }
    internal PageSvg? CachedVector(int id) => _vectors.GetValueOrDefault(id);
    private readonly Dictionary<int, (string Value, BoxStyle Style, TextLayout Layout)> _alt = [];

    private PageSvg? Vector(int id)
    {
        if (!_vectors.TryGetValue(id, out var vector) && _dom.IsSvg(id))
        {
            if (_vectors.Count >= 256) throw new InvalidOperationException("Document SVG budget exceeded.");
            _vectors[id] = vector = BuildSvg?.Invoke(id, _css);
        }
        return vector;
    }

    internal void ClearImages()
    {
        _images.Clear();
        _alt.Clear();
        _vectors.Clear();
        _imageVectors.Clear();
        _videoSizes.Clear();
        BackgroundOwners.Clear();
        BackgroundImages.Clear();
        PaintTiles.Clear();
    }

    internal void ForgetImage(int id)
    {
        _imageVectors.Remove(id);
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
        if (_dom.Tag(id) is "symbol" or "defs" or "lineargradient" or "radialgradient" || HasSpriteAncestor(id))
        {
            // Local <use> instances may reference a symbol or paint server in another
            // SVG root. Invalidate every vector consumer while retaining measured boxes.
            for (int candidate = 1; candidate < _dom.Count; candidate++)
                if (_dom.Connected(candidate) && _dom.Tag(candidate) == "svg")
                {
                    _vectors.Remove(candidate);
                    ChangedPixels(candidate);
                }
            return;
        }
        _vectors.Remove(root);
        if (root == id && name is "viewBox" or "width" or "height") Invalidate(root);
        else ChangedPixels(root);

        bool HasSpriteAncestor(int node)
        {
            for (int parent = _dom.Parent(node); parent >= 0 && _dom.IsSvg(parent); parent = _dom.Parent(parent))
                if (_dom.Tag(parent) is "symbol" or "defs") return true;
            return false;
        }
    }

    private const float MissingIcon = 16;

    private TextLayout? Alt(int id)
    {
        if (_dom.Tag(id) != "img" || _dom.DeferredImages.Contains(id) ||
            _dom.ImageInfo(id) is { Complete: false } or { Natural.IsEmpty: false }) return null;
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
        "video" => _videoSizes.TryGetValue(id,out var size) ? size :
            _dom.ImageInfo(id)?.Natural is { IsEmpty:false } poster ? poster : new Size(300,150),
        "canvas" => new Size(Dimension(id, "width") ?? 300, Dimension(id, "height") ?? 150),
        "iframe" => new Size(300, 150),
        "audio" => new Size(300,54),
        _ => _dom.ImageInfo(id)?.Natural ?? default
    };

    private Size NaturalRatio(int id) => _imageVectors.TryGetValue(id, out var vector)
        ? vector.AspectRatioSize : Natural(id);

    // Intrinsic sizing runs before the containing track or column has a size.
    // A percentage must not depend on the last layout's available dimensions.
    private float ReplacedIntrinsicWidth(int id)
    {
        var style = _boxes[id].Style;
        if (Alt(id) is { } fallback) return MissingIcon + fallback.Width;
        bool canvas = _dom.Tag(id) == "canvas";
        if (!canvas && !style.WidthSpecified && Dimension(id, "width") is { } attrWidth) return attrWidth;
        var size = Natural(id);
        float? height = style.Height ?? (canvas || style.HeightSpecified ? null : Dimension(id, "height"));
        if (height.HasValue && style.AspectRatio > 0) return Math.Min(16_777_216, height.Value * style.AspectRatio);
        if (canvas && style.BorderBox && height.HasValue)
            height = Math.Max(0, height.Value - style.PaddingTop - style.PaddingBottom);
        var ratio = canvas ? size : NaturalRatio(id);
        if (height is > 0 && ratio is { Width: > 0, Height: > 0 }) return height.Value * ratio.Width / ratio.Height;
        return size.Width;
    }

    private void MeasureImage(int id, ref float? width, ref float? height)
    {
        var size = Natural(id);
        // Canvas attributes describe the bitmap, not CSS presentational hints.
        // Its natural aspect ratio applies to the content box even when an
        // author-specified width or height describes the border box.
        if (_dom.Tag(id) == "canvas")
        {
            ref readonly var style = ref _boxes[id].Style;
            float px = style.BorderBox ? style.PaddingLeft + style.PaddingRight : 0;
            float py = style.BorderBox ? style.PaddingTop + style.PaddingBottom : 0;
            if (width == null && height.HasValue && size.Height > 0)
                width = px + Math.Min(16_777_216, Math.Max(0, height.Value - py) * size.Width / size.Height);
            if (height == null && width.HasValue && size.Width > 0)
                height = py + Math.Min(16_777_216, Math.Max(0, width.Value - px) * size.Height / size.Width);
            width ??= px + size.Width;
            height ??= py + size.Height;
            return;
        }
        var ratio = NaturalRatio(id);
        if (_dom.Tag(id) == "iframe") { width ??= 300; height ??= 150; }
        else if (_dom.Tag(id)=="audio") { width ??= 300; height ??= 54; }
        else if (!size.IsEmpty)
        {
            if (width == null && height == null || ratio.IsEmpty)
            {
                width ??= size.Width;
                height ??= size.Height;
            }
            else
            {
                width ??= height * (ratio.Width / ratio.Height) ?? size.Width;
                height ??= width * (ratio.Height / ratio.Width);
            }
        }
        else if (Alt(id) is { } text)
        {
            // A failed HTML image with non-empty alternative text is an inline
            // fallback. Drop the HTML dimension hints while preserving author CSS.
            var style = _boxes[id].Style;
            if (!style.WidthSpecified || width == null)
                width = MissingIcon + text.Width + (style.BorderBox ? style.PaddingLeft + style.PaddingRight : 0);
            if (!style.HeightSpecified || height == null)
                height = Math.Max(MissingIcon, text.Height) + (style.BorderBox ? style.PaddingTop + style.PaddingBottom : 0);
        }
        else { width ??= 0; height ??= 0; }
    }

    private void PaintImage(int id, DrawingContext dc, Rect inner, Color ink)
    {
        if (inner.IsEmpty) return;
        if (_dom.Tag(id) is "iframe" or "video" or "audio") PaintEmbedded?.Invoke(id,dc,inner);
        else if (_dom.Tag(id) == "svg")
        {
            SvgVisible++;
            if (Vector(id) is { } vector)
            {
                SvgMissing += vector.MissingReferences;
                if (vector.Draw(dc, inner, ink)) SvgPainted++;
            }
        }
        else if (_imageVectors.TryGetValue(id,out var resource))
        {
            var style = _boxes[id].Style;
            var dest = style.Placement.Fit(inner, NaturalRatio(id), style.Fit);
            dc.Save();
            try
            {
                dc.ClipRect(inner);
                resource.Draw(dc,dest,Color.Black);
            }
            finally { dc.Restore(); }
        }
        else if (_images.TryGetValue(id, out var image))
        {
            Published?.Invoke(image);
            var style = _boxes[id].Style;
            var dest = style.Placement.Fit(inner, NaturalRatio(id), style.Fit);
            var sampling = style.Visual?.Pixelated == true ? ImageSampling.Nearest : ImageSampling.Linear;
            if (dest == inner) dc.DrawImage(image, inner, sampling);
            else
            {
                dc.Save();
                dc.ClipRect(inner);
                dc.DrawImage(image, dest, sampling);
                dc.Restore();
            }
        }
        else if (Alt(id) is { } layout)
        {
            dc.Save();
            dc.ClipRect(inner);
            float x = inner.Left + 1, y = inner.Top + Math.Max(0, (layout.Height - MissingIcon) / 2) + 1;
            var stroke = new Stroke(1);
            var frame = Color.FromRgb(123, 135, 143);
            dc.StrokeRect(new Rect(x, y, 13, 13), frame, stroke);
            dc.FillCircle(new Point(x + 9, y + 4), 1.5f, Color.FromRgb(76, 145, 198));
            var ridge = Color.FromRgb(71, 139, 92);
            dc.DrawLine(new Point(x + 1, y + 11), new Point(x + 5, y + 6), ridge, stroke);
            dc.DrawLine(new Point(x + 5, y + 6), new Point(x + 11, y + 11), ridge, stroke);
            layout.Paint(dc, new Point(inner.X + MissingIcon, inner.Y), new Paint(ink));
            dc.Restore();
        }
    }
}
