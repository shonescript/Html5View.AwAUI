using AwAUI;
using AwAUI.UI;
using Shone.Html5;

namespace Shone;

public sealed partial class Html5View
{
    private readonly Ref<Element> _drawing = new();
    private readonly ScrollController _scroll = new() { ScrollAnchoring = false };
    private DocumentBands? _bands;
    private LayoutTree? _observed;
    private bool _nativeScroll, _syncPending;
    private float _surfaceHeight, _correction, _scale;

    private Node BuildScrollPort() => new Div
    {
        ScrollController = _scroll,
        Style = _nativeScroll
            ? $"display:block;width:100%;height:100%;overflow-x:hidden;overflow-y:auto;scrollbar-color:{ScrollThumb} {ScrollTrack};"
            : "display:block;width:100%;height:100%;overflow:hidden;pointer-events:none;",
        Children = [new DrawingSurface
        {
            Ref = _drawing,
            Style = "display:block;width:100%;height:100%;pointer-events:none;flex:none;",
            Draw = RecordScene != null ? DrawCalibration : _drawBands ? DrawBands : _drawViewport ? DrawViewport : null,
            DrawTile = RecordScene == null && !_drawViewport && !_drawBands ? DrawTile : null,
            TileSize = 512
        }]
    };

    private void ReleaseDocument()
    {
        if (_observed != null) _observed.Scrolled -= OnDocumentScroll;
        _observed = null;
        _bands?.Clear();
    }

    private void OnDocumentScroll(int id)
    {
        // Input normally arrives before the host's layout pass. Move the
        // controller now so that pass can nominate a pure scroll shift.
        if (id == 0 && _nativeScroll) SyncOffset();
    }

    private void SyncOffset()
    {
        double y = _nativeScroll && _observed != null ? _observed.ScrollY * _zoom : 0;
        if (Math.Abs(_scroll.OffsetY - y) > .001) _scroll.JumpTo(0, y);
        // The controller can still have last frame's scroll extent.
        _syncPending = Math.Abs(_scroll.OffsetY - y) > .01;
    }

    private void OnViewportLayout(UIRoot root)
    {
        if (_surface.Current is not { } input || _drawing.Current is not DrawingSurfaceElement drawing) return;
        SyncTheme(root);
        var size = input.BoundingRect.Size;
        float scale = root.Pipeline is RenderPipeline pipeline ? pipeline.Scale : 1;
        if (size.Width > 0 && size.Height > 0 && (_size != size || _scale != scale))
        {
            _size = size;
            _scale = scale;
            _syncPending = _nativeScroll;
            QueueFrame();
        }
        if (!_nativeScroll || _observed is not { } tree) return;
        if (_syncPending) SyncOffset();
        else if (Math.Abs(tree.ScrollY * _zoom - _scroll.OffsetY) > .01)
        {
            // The native scrollbar was dragged or paged. Commit the same
            // scroll events, snap points and deferred content as wheel input.
            tree.Scroll((float)_scroll.OffsetY / _zoom);
            SyncOffset();
        }

        // JS can set scrollTop after the host has already placed its children.
        // Cover that single frame without waiting for another geometry pass.
        float applied = input.BoundingRect.Y - drawing.BoundingRect.Y;
        float desired = (float)(Math.Round(tree.ScrollY * _zoom * (double)scale) / scale);
        float correction = Math.Abs(applied - desired) < .01f ? 0 : applied - desired;
        if (_correction != correction)
        {
            _correction = correction;
            drawing.InvalidatePaint();
        }
    }

    private void CommitPaint(HtmlDocument page, DrawingSurfaceElement surface, Size viewport, bool reset)
    {
        var tree = page.Tree;
        // After-layout observers can have changed styles or geometry.
        tree.Ensure(true);
        if (_observed != tree)
        {
            ReleaseDocument();
            _observed = tree;
            tree.Scrolled += OnDocumentScroll;
            reset = true;
        }

        bool bands = DocumentBands.Supported(tree, viewport);
        bool ordered = tree.UsesBackdrop || tree.HasViewTransition;
        bool native = bands && !tree.HasFixedContent && _scrollPointer == null &&
            tree.ContentHeight >= viewport.Height * 3 && tree.ContentHeight * _zoom <= 1_048_576 &&
            Root?.Host?.PartialRaster == true && Root.Pipeline is RenderPipeline { ScrollShiftOptimization: true };
        if (bands != _drawBands || ordered != _drawViewport || native != _nativeScroll)
        {
            _drawBands = bands;
            _drawViewport = ordered;
            _nativeScroll = native;
            _correction = 0;
            InvalidateFromLayout();
            reset = true;
        }

        float height = native ? tree.ContentHeight * _zoom : 0;
        if (_surfaceHeight != height)
        {
            _surfaceHeight = height;
            surface.SetStyleOverride("height", native ? FormattableString.Invariant($"{height}px") : null);
            reset = true;
        }
        if (reset) SyncOffset();

        if (bands)
        {
            _bands ??= new();
            if (reset) _bands.Clear();
            if (_bands.Prepare(tree, viewport, native)) surface.InvalidatePaint();
            return;
        }
        _bands?.Clear();
        var damage = page.ConsumeDamage();
        // Background sampling and view transitions require one ordered list.
        if (reset || ordered && !damage.IsEmpty) surface.InvalidatePaint();
        else if (!damage.IsEmpty) surface.InvalidatePaint(new Rect(surface.LastContentBox.X + damage.X * _zoom,
            surface.LastContentBox.Y + damage.Y * _zoom, damage.Width * _zoom, damage.Height * _zoom));
    }

    private void DrawBands(DrawingSurfacePaintContext frame)
    {
        using var canvas = CanvasImageBatch.Enter(Root?.Host);
        var dc = frame.DrawingContext;
        dc.Save();
        try
        {
            dc.Translate(frame.ContentBox.X, frame.ContentBox.Y + _correction);
            if (_zoom != 1) dc.Transform(System.Numerics.Matrix3x2.CreateScale(_zoom));
            _bands?.Paint(dc);
        }
        finally { dc.Restore(); }
    }
}
