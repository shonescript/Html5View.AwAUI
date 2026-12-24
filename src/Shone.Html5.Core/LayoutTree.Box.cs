using AwAUI;
using AwAUI.Graphics;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    private static float ClampSize(float content, float basis, BoxSize min, BoxSize max, float inset)
    {
        if (max.Resolve(basis) is float limit) content = Math.Min(content, limit - inset);
        return Math.Max(content, Math.Max(0, (min.Resolve(basis) ?? 0) - inset));
    }

    private static float UsedHeight(in BoxStyle s, float height, float basis)
    {
        float py = s.PaddingTop + s.PaddingBottom;
        return py + ClampSize(height, basis, s.MinHeightSize, s.MaxHeightSize, s.BorderBox ? py : 0);
    }

    // Only adjoining, in-flow sibling block margins collapse here. Keep offsets
    // relative to the row so a height-only edit can still update the prefix index.
    private float BlockHeight(FlowIndex flow, int slot, ref Box box)
    {
        float height = OuterHeight(box);
        if (flow.Horizontal || flow is IndexedFlow || box.Flow is TableFlow || box.Style.Display < BoxDisplay.Block) return height;
        // A measured box may now be first, or follow inline text. Restore its own
        // offset rather than retaining the previous layout's collapsed margin.
        float top = box.Style.MarginTop;
        float previous = slot == 0 || top == 0 || flow.Rows[slot - 1].Inline != null
            ? 0 : _boxes[flow.Rows[slot - 1].Node].Style.MarginBottom;
        float overlap = previous > 0 && top > 0 ? Math.Min(previous, top) : previous < 0 && top < 0 ? Math.Max(previous, top) : 0;
        if (box.Local.Y != top - overlap) box.Local = new Rect(box.Local.X, top - overlap, box.Local.Width, box.Local.Height);
        return Math.Max(0, height - overlap);
    }

    private void PaintBorder(DrawingContext dc, Rect r, BoxEdges edges)
    {
        float middle = r.Height - edges.Top - edges.Bottom;
        Fill(dc, new Rect(r.Left, r.Top, r.Width, edges.Top), edges.Ink);
        Fill(dc, new Rect(r.Left, r.Bottom - edges.Bottom, r.Width, edges.Bottom), edges.BottomInk);
        Fill(dc, new Rect(r.Left, r.Top + edges.Top, edges.Left, middle), edges.LeftInk);
        Fill(dc, new Rect(r.Right - edges.Right, r.Top + edges.Top, edges.Right, middle), edges.RightInk);
    }
}
