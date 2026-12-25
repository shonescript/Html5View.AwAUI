using AwAUI;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
using AwAUI.Imaging;

namespace Shone.Html5;

internal sealed partial class RetainedCanvas
{
    internal RenderBackend? Readback { get; set; }
    private const int MaxExportPixels = 131072;
    private bool _reading;

    internal override byte[]? ExportPng(int id)
    {
        var size=Get(id).Size;
        if (size.Width==0 || size.Height==0) return [];
        if ((long)size.Width*size.Height>MaxExportPixels || ReadRegion(id,0,0,size.Width,size.Height) is not { } pixels) return null;
        using var bitmap=Bitmap.FromRgbaUnpremultiplied(pixels,size);
        return PngCodec.Encode(bitmap);
    }

    internal byte[]? Snapshot(int id, int maximumBytes)
    {
        if (!_surfaces.TryGetValue(id, out var surface)) return null;
        var size = surface.Size;
        long pixels = (long)size.Width * size.Height;
        if (pixels is <= 0 or > MaxPixelsPerCall || pixels * 4 > maximumBytes) return null;
        surface.Seal();
        if (surface.Sealed.Count == 0 && (surface.Replace || surface.Segments.Count == 0)) return null;
        return Read(id, 0, 0, size.Width, size.Height);
    }

    // Resolve only exact, integral operations from sealed immutable lists. Reject fractional
    // coverage and unsupported layers instead of inventing pixels or synchronizing the GPU.
    internal override byte[]? Read(int id, int x, int y, int width, int height)
    {
        if (width <= 0 || height <= 0 || (long)width * height > MaxPixelsPerCall)
            throw new ArgumentOutOfRangeException(nameof(width));
        return ReadRegion(id, x, y, width, height);
    }

    private byte[]? ReadRegion(int id, int x, int y, int width, int height)
    {
        if (_reading) return null;
        var surface = Get(id);
        surface.Seal();
        if (!surface.Replace) CheckImages(id,surface.CommittedImages);
        byte[]? simple = ReadIntegral(surface, x, y, width, height);
        if (simple != null || Readback is not { } backend) return simple;
        var size = surface.Size;
        if ((long)size.Width * size.Height > MaxPixelsPerCall || surface.HistoryCommands > 32768) return null;
        int left = Math.Max(0, x), top = Math.Max(0, y);
        int right = (int)Math.Min((long)x + width, size.Width), bottom = (int)Math.Min((long)y + height, size.Height);
        var result = new byte[width * height * 4];
        if (left >= right || top >= bottom) return result;
        // Replay the complete bounded surface so that clips, filters and
        // transparent Porter-Duff sources outside the requested area survive.
        _reading = true;
        try
        {
            using var dc = new DrawingContext();
            if (!surface.Replace)
                foreach (var segment in surface.Segments) dc.DrawDisplayList(segment);
            foreach (var segment in surface.Sealed) dc.DrawDisplayList(segment);
            using var target = backend.CreateOffscreenTarget(size, 1);
            target.Render(dc.Finish(), new RenderOptions(Color.Transparent));
            if (!target.LastFramePresented) return null;
            var rect = new PixelRect(left, top, right - left, bottom - top);
            var block = new byte[rect.Width * rect.Height * 4];
            target.ReadPixels(rect, block, PixelFormat.Rgba8888);
            for (int row = 0; row < rect.Height; row++)
            {
                var pixels = block.AsSpan(row * rect.Width * 4, rect.Width * 4);
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    int alpha = pixels[i + 3];
                    if (alpha == 255) continue;
                    for (int c = i; c < i + 3; c++)
                        pixels[c] = alpha == 0 ? (byte)0 : (byte)Math.Min(255, (pixels[c] * 255 + alpha / 2) / alpha);
                }
                pixels.CopyTo(result.AsSpan(((row + top - y) * width + left - x) * 4));
            }
            return result;
        }
        catch (Exception error) when (error is InvalidOperationException or NotSupportedException or ArgumentException) { return null; }
        finally { _reading = false; }
    }

    private static byte[]? ReadIntegral(Surface surface, int x, int y, int width, int height)
    {
        var data = new byte[width * height * 4];
        int work = 1_048_576;
        var bounds = new Rect(0, 0, surface.Size.Width, surface.Size.Height);
        if (!surface.Replace)
            foreach (var list in surface.Segments)
                if (!ReadList(list, 0, 0, bounds)) return null;
        foreach (var list in surface.Sealed)
            if (!ReadList(list, 0, 0, bounds)) return null;
        return data;

        // Each list is balanced. A retained draw may save once for the CTM and once for a
        // nested 1:1 copy. The copy-depth limit is enforced when the list is recorded.
        bool ReadList(DisplayList list, float dx, float dy, Rect clip)
        {
            Span<(float, float, Rect)> stack = stackalloc (float, float, Rect)[4];
            byte[]? backdrop = null;
            PushLayerCmd layer = default;
            Rect layerClip = default;
            int depth = 0;
            var reader = list.GetReader();
            while (reader.MoveNext())
            {
                if (--work < 0) return false;
                switch (reader.Op)
                {
                    case DrawOp.Save when depth < stack.Length:
                        stack[depth++] = (dx, dy, clip);
                        break;
                    case DrawOp.Restore when depth > 0:
                        (dx, dy, clip) = stack[--depth];
                        break;
                    case DrawOp.Transform:
                        var m = reader.Read<TransformCmd>().Matrix;
                        if (m.M11 != 1 || m.M12 != 0 || m.M21 != 0 || m.M22 != 1 ||
                            !float.IsInteger(m.M31) || !float.IsInteger(m.M32)) return false;
                        dx += m.M31; dy += m.M32;
                        break;
                    case DrawOp.Translate:
                        var offset = reader.Read<TranslateCmd>();
                        if (!float.IsInteger(offset.Dx) || !float.IsInteger(offset.Dy)) return false;
                        dx += offset.Dx; dy += offset.Dy;
                        break;
                    case DrawOp.PushLayer:
                        layer = reader.Read<PushLayerCmd>();
                        if (backdrop != null || layer.HasFilter != 0 ||
                            layer.BlendMode is >= BlendMode.Multiply and <= BlendMode.Luminosity) return false;
                        // Charge even empty layers. Nested display lists inherit the same work budget.
                        work -= data.Length / 4 + 16;
                        if (work < 0) return false;
                        layerClip = clip;
                        if (layer.HasBounds != 0)
                        {
                            var b = layer.Bounds;
                            layerClip = clip.Intersect(new Rect(b.X + dx, b.Y + dy, b.Width, b.Height));
                        }
                        backdrop = data;
                        data = new byte[backdrop.Length];
                        break;
                    case DrawOp.PopLayer when backdrop != null:
                        var pixels = data;
                        data = backdrop;
                        backdrop = null;
                        if (!Composite(pixels, layer, layerClip)) return false;
                        break;
                    case DrawOp.ClipPath:
                        var path = reader.Read<ClipPathCmd>();
                        if (!Rectangle(reader.GetResource<VectorPath>(path.PathRef), out var box)) return false;
                        clip = clip.Intersect(new Rect(box.X + dx, box.Y + dy, box.Width, box.Height));
                        break;
                    case DrawOp.FillPath:
                        var fill = reader.Read<FillPathCmd>();
                        if (!Rectangle(reader.GetResource<VectorPath>(fill.PathRef), out var shape) ||
                            !Apply(shape, fill.Paint, dx, dy, clip)) return false;
                        break;
                    case DrawOp.ClipRect:
                        var mask = reader.Read<ClipRectCmd>().Rect;
                        clip = clip.Intersect(new Rect(mask.X + dx, mask.Y + dy, mask.Width, mask.Height));
                        break;
                    case DrawOp.DrawDisplayList:
                        int index = reader.Read<DrawDisplayListCmd>().DisplayListRef;
                        if (!ReadList(reader.GetResource<DisplayList>(index), dx, dy, clip)) return false;
                        break;
                    case DrawOp.DrawImage:
                        var draw=reader.Read<DrawImageCmd>();
                        if (!ApplyImage(draw,reader.GetImage(draw),dx,dy,clip)) return false;
                        break;
                    case DrawOp.FillRect:
                        var rect = reader.Read<FillRectCmd>();
                        if (!Apply(rect.Rect, rect.Paint, dx, dy, clip)) return false;
                        break;
                    case DrawOp.FillRects:
                        var paint = reader.Read<FillBatchCmd>().Paint;
                        foreach (var item in reader.GetRects())
                            if (!Apply(item, paint, dx, dy, clip)) return false;
                        break;
                    default: return false;
                }
            }
            return depth == 0 && backdrop == null;
        }

        static bool Rectangle(VectorPath path, out Rect bounds)
        {
            bounds = default;
            if (path.Verbs is not [PathVerb.Move, PathVerb.Line, PathVerb.Line, PathVerb.Line, PathVerb.Close]) return false;
            var p = path.Points;
            if (!(p[0].X == p[1].X && p[1].Y == p[2].Y && p[2].X == p[3].X && p[3].Y == p[0].Y) &&
                !(p[0].Y == p[1].Y && p[1].X == p[2].X && p[2].Y == p[3].Y && p[3].X == p[0].X)) return false;
            bounds = path.Bounds;
            return true;
        }

        bool Composite(byte[] pixels, PushLayerCmd layer, Rect area)
        {
            if (area.IsEmpty) return true;
            if (!float.IsInteger(area.Left) || !float.IsInteger(area.Top) ||
                !float.IsInteger(area.Right) || !float.IsInteger(area.Bottom)) return false;
            int left = Math.Max(x, (int)area.Left), top = Math.Max(y, (int)area.Top);
            int right = (int)Math.Min((long)x + width, (int)area.Right), bottom = (int)Math.Min((long)y + height, (int)area.Bottom);
            for (int row = top; row < bottom; row++)
                for (int col = left; col < right; col++)
                {
                    int i = 4 * ((row - y) * width + col - x);
                    float s = pixels[i + 3] / 255f * layer.Opacity, d = data[i + 3] / 255f;
                    (float source, float destination) = layer.BlendMode switch
                    {
                        BlendMode.SrcOver => (s, d * (1 - s)),
                        BlendMode.Src => (s, 0f),
                        BlendMode.SrcIn => (s * d, 0f),
                        BlendMode.SrcOut => (s * (1 - d), 0f),
                        BlendMode.SrcAtop => (s * d, d * (1 - s)),
                        BlendMode.DstOver => (s * (1 - d), d),
                        BlendMode.DstIn => (0f, d * s),
                        BlendMode.DstOut => (0f, d * (1 - s)),
                        BlendMode.DstAtop => (s * (1 - d), d * s),
                        BlendMode.Xor => (s * (1 - d), d * (1 - s)),
                        BlendMode.Plus => (s, d),
                        BlendMode.Clear => (0f, 0f),
                        _ => throw new InvalidOperationException()
                    };
                    float alpha = Math.Min(1, source + destination);
                    if (alpha == 0) { data.AsSpan(i, 4).Clear(); continue; }
                    for (int j = i; j < i + 3; j++)
                        data[j] = Channel((pixels[j] * source + data[j] * destination) / (255 * alpha));
                    data[i + 3] = Channel(alpha);
                }
            return true;
        }

        bool ApplyImage(DrawImageCmd draw,Bitmap image,float dx,float dy,Rect clip)
        {
            var source=draw.Src;
            var dest=draw.Dst;
            if (source.Width!=dest.Width || source.Height!=dest.Height || !float.IsInteger(source.X) ||
                !float.IsInteger(source.Y) || !float.IsInteger(dest.X) || !float.IsInteger(dest.Y) ||
                source.Left<0 || source.Top<0 || source.Right>image.Width || source.Bottom>image.Height) return false;
            var area=new Rect(dest.X+dx,dest.Y+dy,dest.Width,dest.Height).Intersect(clip);
            if (area.IsEmpty) return true;
            if (!float.IsInteger(area.Left) || !float.IsInteger(area.Top) ||
                !float.IsInteger(area.Right) || !float.IsInteger(area.Bottom)) return false;
            int left=Math.Max(x,(int)area.Left),top=Math.Max(y,(int)area.Top);
            int right=(int)Math.Min((long)x+width,(int)area.Right),bottom=(int)Math.Min((long)y+height,(int)area.Bottom);
            if (left>=right || top>=bottom) return true;
            work-=(right-left)*(bottom-top);
            if (work<0) return false;
            for(int row=top;row<bottom;row++)
                for(int col=left;col<right;col++)
                {
                    var color=image.GetPixel((int)(source.X+col-dest.X-dx),(int)(source.Y+row-dest.Y-dy));
                    Blend(4*((row-y)*width+col-x),color.WithAlpha(color.A*draw.Opacity));
                }
            return true;
        }

        bool Apply(Rect rect, PaintData paint, float dx, float dy, Rect clip)
        {
            if (!paint.IsSolid || paint.BlendMode is not (BlendMode.SrcOver or BlendMode.Clear)) return false;
            rect = new Rect(rect.X + dx, rect.Y + dy, rect.Width, rect.Height).Intersect(clip);
            if (rect.IsEmpty) return true;
            if (rect.Left != MathF.Floor(rect.Left) || rect.Top != MathF.Floor(rect.Top) ||
                rect.Right != MathF.Floor(rect.Right) || rect.Bottom != MathF.Floor(rect.Bottom)) return false;
            int left = Math.Max(x, (int)rect.Left), top = Math.Max(y, (int)rect.Top);
            int right = (int)Math.Min((long)x + width, (int)rect.Right), bottom = (int)Math.Min((long)y + height, (int)rect.Bottom);
            if (left >= right || top >= bottom) return true;
            work -= (right - left)*(bottom - top);
            if (work < 0) return false;
            var color = paint.Color;
            for (int row = top; row < bottom; row++)
                for (int col = left; col < right; col++)
                {
                    int i = 4 * ((row - y) * width + col - x);
                    if (paint.BlendMode == BlendMode.Clear) { data.AsSpan(i, 4).Clear(); continue; }
                    Blend(i,color);
                }
            return true;
        }
        void Blend(int i,Color color)
        {
            float back = data[i+3] / 255f * (1 - color.A), alpha = color.A + back;
            if (alpha <= 0) return;
            data[i] = Channel((color.R * color.A + data[i] / 255f * back) / alpha);
            data[i+1] = Channel((color.G * color.A + data[i+1] / 255f * back) / alpha);
            data[i+2] = Channel((color.B * color.A + data[i+2] / 255f * back) / alpha);
            data[i+3] = Channel(alpha);
        }
        static byte Channel(float value) => (byte)Math.Clamp(MathF.Round(value * 255), 0, 255);
    }

    // ImageData replacement ignores the CTM, path clip, alpha and blend state. Clear the exact
    // dirty rectangle once, then emit contiguous same-color runs; no JS memory survives the call.
    internal override void Put(int id, int x, int y, int width, int height, ReadOnlySpan<byte> rgba, PixelRect dirty)
    {
        if (width <= 0 || height <= 0 || (long)width*height > MaxPixelsPerCall || rgba.Length != width*height*4)
            throw new ArgumentOutOfRangeException(nameof(width));
        var surface = Get(id);
        int left = Math.Max(0, dirty.X), top = Math.Max(0, dirty.Y);
        int right = Math.Min(width, dirty.X + dirty.Width), bottom = Math.Min(height, dirty.Y + dirty.Height);
        if (left >= right || top >= bottom || x <= -right || y <= -bottom || x >= surface.Size.Width - left || y >= surface.Size.Height - top) return;
        left = Math.Max(left, -x); top = Math.Max(top, -y);
        right = Math.Min(right, surface.Size.Width - x); bottom = Math.Min(bottom, surface.Size.Height - y);
        if (left >= right || top >= bottom) return;
        surface.Begin(1 + (right-left)*(bottom-top), raw: true);
        var dc = surface.Recorder;
        dc.FillRect(new Rect(x+left, y+top, right-left, bottom-top), new Paint(Color.Transparent, BlendMode.Clear, antiAlias:false));
        for (int row = top; row < bottom; row++)
        {
            for (int col = left; col < right;)
            {
                int start = col++;
                var color = rgba.Slice(4*(row*width+start), 4);
                while (col < right && color.SequenceEqual(rgba.Slice(4*(row*width+col), 4))) col++;
                if (color[3] != 0)
                    dc.FillRect(new Rect(x + start, y + row, col - start, 1), Color.FromRgba(color[0], color[1], color[2], color[3]));
            }
        }
        Changed(surface);
    }
}
