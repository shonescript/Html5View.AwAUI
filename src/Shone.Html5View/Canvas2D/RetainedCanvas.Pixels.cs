using AwAUI;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;

namespace Shone.Html5;

internal sealed partial class RetainedCanvas
{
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

    // No GPU synchronization, software page backing or new renderer. Resolve only integral solid
    // rectangles from our immutable lists into a small requested window. Never read borrowed images
    // or return invented pixels for unsupported primitives, fractional coverage, paths or layers.
    internal override byte[]? Read(int id, int x, int y, int width, int height)
    {
        if (width <= 0 || height <= 0 || (long)width * height > MaxPixelsPerCall)
            throw new ArgumentOutOfRangeException(nameof(width));
        var surface = Get(id);
        surface.Seal();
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
            Span<(float, float, Rect)> stack = stackalloc (float, float, Rect)[2];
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
                    case DrawOp.ClipRect:
                        var mask = reader.Read<ClipRectCmd>().Rect;
                        clip = clip.Intersect(new Rect(mask.X + dx, mask.Y + dy, mask.Width, mask.Height));
                        break;
                    case DrawOp.DrawDisplayList:
                        int index = reader.Read<DrawDisplayListCmd>().DisplayListRef;
                        if (!ReadList(reader.GetResource<DisplayList>(index), dx, dy, clip)) return false;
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
            return depth == 0;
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
                    float back = data[i+3] / 255f * (1 - color.A), alpha = color.A + back;
                    if (alpha <= 0) continue;
                    data[i] = Channel((color.R * color.A + data[i] / 255f * back) / alpha);
                    data[i+1] = Channel((color.G * color.A + data[i+1] / 255f * back) / alpha);
                    data[i+2] = Channel((color.B * color.A + data[i+2] / 255f * back) / alpha);
                    data[i+3] = Channel(alpha);
                }
            return true;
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
