using AwAUI;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    // Called from the rendering opportunity after Ensure, never from geometry reads.
    internal Rect ResizeContent(int id, out Size border)
    {
        border = default;
        if (id >= _boxes.Length || !FixedVisible(id)) return default;
        ref var box = ref _boxes[id];
        if (box.Style.Display == BoxDisplay.Inline && _dom.Tag(id) is not ("img" or "canvas" or "svg")) return default;
        var style = box.Style;
        border = box.Local.Size;
        var edges = style.Flow?.Edges;
        return new Rect(style.PaddingLeft - (edges?.Left ?? 0), style.PaddingTop - (edges?.Top ?? 0),
            Math.Max(0, border.Width - style.PaddingLeft - style.PaddingRight),
            Math.Max(0, border.Height - style.PaddingTop - style.PaddingBottom));
    }

    private static bool ClipIntersection(ref Rect area, Rect clip)
    {
        float left = Math.Max(area.Left, clip.Left), top = Math.Max(area.Top, clip.Top);
        float right = Math.Min(area.Right, clip.Right), bottom = Math.Min(area.Bottom, clip.Bottom);
        // Touching edges count as intersecting, even at zero area.
        if (left > right || top > bottom) { area = default; return false; }
        area = new Rect(left, top, right - left, bottom - top);
        return true;
    }

    internal bool Intersection(int id, int root, ReadOnlySpan<float> margins, out Rect target, out Rect bounds, out Rect visible)
    {
        target = Geometry(id);
        visible = bounds = default;
        if (root != 0 && (root >= _boxes.Length || !FixedVisible(root))) return false;
        bounds = root == 0 ? Screen : ScrollPort(root);
        float w = bounds.Width * .01f;
        float top = margins[0] + margins[4] * w, right = margins[1] + margins[5] * w;
        float bottom = margins[2] + margins[6] * w, left = margins[3] + margins[7] * w;
        bounds = new(bounds.X - left, bounds.Y - top, Math.Max(0, bounds.Width + left + right), Math.Max(0, bounds.Height + top + bottom));
        if (id >= _boxes.Length || !FixedVisible(id) || id == root) return false;
        // Follow the same containing boxes as Bounds and painting, not the DOM
        // parent chain: viewport-fixed content escapes ancestor overflow clips.
        Rect clipped = target;
        for (int i = id; i != root;)
        {
            if (i == 0) return false;
            i = _boxes[i].Style.Fixed ? 0 : _boxes[i].Owner;
            if (i != root && i != 0 && _boxes[i].Style.Clip && !ClipIntersection(ref clipped, ScrollPort(i))) return false;
        }
        if (!ClipIntersection(ref clipped, bounds)) return false;
        visible = clipped;
        return true;
    }
}
