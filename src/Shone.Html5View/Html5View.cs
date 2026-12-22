using System.Diagnostics;
using AwAUI;
using AwAUI.UI;
using Shone.Html5;

namespace Shone;

/// <summary>One native viewport. HTML strings are inert. Use an explicitly trusted document for scripts.</summary>
public sealed partial class Html5View : Component
{
    private readonly Ref<Element> _surface = new();
    private readonly Action _commit;
    private readonly long _started = Stopwatch.GetTimestamp();
    private HtmlDocument? _page;
    private Size _size;
    private bool _queued, _inFrame;
    private IDisposable? _fallback;
    private UIHost? _nextHost;
    private Canvas2DCommandBuffer? _commands;

    public Html5View() => _commit = Commit;
    public string? Html { get; init; }
    public HtmlDocument? Document { get; init; }

    // G1 fixture only. Never call the script engine from a paint callback.
    internal Action<Canvas2DCommandBuffer, Size>? RecordScene { get; init; }
    internal Action? AdvanceScene { get; init; }

    protected override bool PropsEqual(Component other) => other is Html5View view &&
        view.Html == Html && view.Document == Document && view.RecordScene == RecordScene && view.AdvanceScene == AdvanceScene;
    protected override bool CanAdoptProps(Component other) => PropsEqual(other);

    protected override Node Build() => new DrawingSurface
    {
        Id = "html5-viewport",
        Ref = _surface,
        Style = "display:block;width:100%;height:100%;flex:1 1 auto",
        Draw = RecordScene == null ? null : DrawCalibration,
        DrawTile = RecordScene == null ? DrawTile : null,
        TileSize = 512,
        OnContentBoxChanged = (box, _) =>
        {
            if (_page == null || box.IsEmpty || box.Size == _size) return;
            _size = box.Size;
            QueueFrame();
        },
        OnWheel = e =>
        {
            if (_page is not { Initialized: true } page) return;
            float old = page.ScrollY;
            page.ScrollTo(old + e.DeltaY);
            if (old != page.ScrollY) e.PreventDefault();
        },
        OnClick = e =>
        {
            if (AdvanceScene != null)
            {
                AdvanceScene();
                (_surface.Current as DrawingSurfaceElement)?.InvalidatePaint();
            }
            else if (_page is { Initialized: true } page && Root?.Pipeline is RenderPipeline pipeline &&
                _surface.Current is DrawingSurfaceElement surface && pipeline.TryMapToElement(surface, e.Position, out var local))
                page.Click(new Point(local.X - surface.LastContentBox.X, local.Y - surface.LastContentBox.Y));
        }
    };

    protected override void OnMount()
    {
        if (Html != null && Document != null) throw new InvalidOperationException("Specify Html or Document, not both.");
        _page = Document ?? (Html == null ? null : HtmlDocument.Parse(Html));
        if (_page == null) return;
        _page.Attach(QueueFrame);
        QueueFrame();
    }

    private void QueueFrame()
    {
        if (_queued || _inFrame || _page == null || Root is not { } root) return;
        _queued = true;
        root.RequestAfterLayout(_commit);
    }

    private void Commit()
    {
        _queued = false;
        if (_page == null || Root?.TextEngine is not { } text || _surface.Current is not DrawingSurfaceElement surface) return;
        if (_size.Width <= 0 || _size.Height <= 0) _size = Root.ViewportSize;
        if (_size.Width <= 0 || _size.Height <= 0) return;
        _inFrame = true;
        try
        {
            _page.Layout(text, _size);
            _page.AdvanceFrame(Stopwatch.GetElapsedTime(_started).TotalMilliseconds);
            var damage = _page.ConsumeDamage();
            if (!damage.IsEmpty) surface.InvalidatePaint(damage.Offset(surface.LastContentBox.X, surface.LastContentBox.Y));
        }
        finally { _inFrame = false; }
        if (!_page.NeedsFrame || _nextHost != null || _fallback != null) return;
        // RequestAfterLayout may run more than once per host frame. Schedule recursive rAF only after presentation work.
        if (Root.Host is { } host)
        {
            _nextHost = host;
            host.FrameCompleted += OnFrameCompleted;
        }
        else _fallback = Root.Clock?.Schedule(TimeSpan.FromMilliseconds(16), () => { _fallback = null; QueueFrame(); });
    }

    private void OnFrameCompleted(UIHost host)
    {
        host.FrameCompleted -= OnFrameCompleted;
        _nextHost = null;
        if (_page?.NeedsFrame == true) QueueFrame();
    }

    protected override void OnUnmount()
    {
        if (_nextHost != null) _nextHost.FrameCompleted -= OnFrameCompleted;
        _nextHost = null;
        _fallback?.Dispose();
        _fallback = null;
        _page?.Detach();
        if (Document == null) _page?.Dispose();
        _page = null;
    }

    private void DrawTile(DrawingSurfacePaintContext frame, Rect tile)
    {
        if (_page is not { Initialized: true } page) return;
        var dc = frame.DrawingContext;
        var box = frame.ContentBox;
        dc.Save();
        try
        {
            dc.Translate(box.X, box.Y);
            page.Paint(dc, tile.Offset(-box.X, -box.Y));
        }
        finally { dc.Restore(); }
    }

    private void DrawCalibration(DrawingSurfacePaintContext frame)
    {
        if (RecordScene == null || frame.ContentBox.IsEmpty) return;
        var target = frame.DrawingContext;
        _commands ??= new Canvas2DCommandBuffer();
        target.Save();
        try
        {
            target.Translate(frame.ContentBox.X, frame.ContentBox.Y);
            var context = new Canvas2DContext(target, frame.TextEngine, frame.ContentBox.Size, frame.Scale);
            RecordScene(_commands, frame.ContentBox.Size);
            Canvas2DCommandPlayer.Replay(_commands, context);
        }
        finally
        {
            _commands.Clear();
            target.Restore();
        }
    }
}
