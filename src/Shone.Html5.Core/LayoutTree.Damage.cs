using AwAUI;
using AwAUI.Graphics;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    // A scroll moves the viewport over the document. Only edits invalidate
    // retained document commands. Record them at the offset of the edit, even
    // for content outside the current viewport or between two scroll events.
    private readonly Rect[] _documentDamage = new Rect[16];
    private int _damageCount;
    private Rect _overlayDamage;
    private bool _viewportMoved, _hasSticky;

    internal bool HasFixedContent => _fixedPaint.Count != 0 || _choiceMenu != null;
    // An unbounded change inside a fixed subtree can invalidate the entire
    // overlay without evicting any of the document underneath it.
    private void DamageSubtree(int id)
    {
        if (_fullDamage) return;
        if (_fixedPaint.Count != 0)
        {
            for (int i = id; i > 0 && i != _documentRoot; i = _dom.FlatParent(i))
            {
                if (!_boxes[i].Style.Fixed) continue;
                _overlayDamage = Screen;
                return;
            }
        }
        _fullDamage = true;
    }

    internal bool CanRetainBands
    {
        get
        {
            if (_hasSticky || UsesBackdrop || HasViewTransition || _mixedLayers.Count != 0) return false;
            int background = CanvasBackground;
            if (background < 0) return true;
            ref readonly var style = ref _boxes[background].Style;
            return style.ImageStack == null && style.Image == null && style.Backdrop == null;
        }
    }

    private void Damage(Rect rect, bool overlay)
    {
        if (!rect.IsFinite) { _fullDamage = true; return; }
        if (rect.IsEmpty) return;
        if (overlay) { _overlayDamage = _overlayDamage.Union(rect); return; }

        rect = rect.Offset(ScrollX, ScrollY);
        for (int i = 0; i < _damageCount; i++)
        {
            if (!_documentDamage[i].Intersects(rect)) continue;
            _documentDamage[i] = _documentDamage[i].Union(rect);
            return;
        }
        if (_damageCount == _documentDamage.Length)
            _documentDamage[0] = _documentDamage[0].Union(rect);
        else _documentDamage[_damageCount++] = rect;
    }

    // Only the retained painter consumes the separate document rectangles.
    // The span is borrowed until the next mutation on the owner thread.
    internal ReadOnlySpan<Rect> ConsumeChanges(out bool all, out bool moved, out Rect overlay)
    {
        all = _fullDamage;
        moved = _viewportMoved;
        overlay = _overlayDamage;
        var edits = _documentDamage.AsSpan(0, _damageCount);
        _damageCount = 0;
        _overlayDamage = default;
        _fullDamage = _viewportMoved = false;
        return edits;
    }

    internal Rect ConsumeDamage()
    {
        var edits = ConsumeChanges(out bool all, out bool moved, out Rect damage);
        if (all || moved) return Screen;
        foreach (var rect in edits) damage = damage.Union(rect.Offset(-ScrollX, -ScrollY).Intersect(Screen));
        return damage.Intersect(Screen);
    }

    // Extend realization only to the edges of the bands we are about to
    // record. Visible rows and fixed content were already prepared by Ensure.
    internal void PrepareBandEdges(float top, float bottom)
    {
        if (!_hasDeferred) return;
        if (top < ScrollY) Reveal(_documentRoot, -ScrollY, new Rect(0, top - ScrollY, Screen.Width, ScrollY - top));
        float extra = bottom - ScrollY - Screen.Height;
        if (extra > 0) Reveal(_documentRoot, -ScrollY, new Rect(0, Screen.Height, Screen.Width, extra));
    }

    internal void PaintDocumentBand(DrawingContext dc, Rect clip) => PaintScene(dc, clip, documentOnly: true);
    internal void PaintFixedOverlay(DrawingContext dc) => PaintScene(dc, Screen, overlayOnly: true);
}
