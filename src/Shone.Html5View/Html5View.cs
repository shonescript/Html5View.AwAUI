using System.Diagnostics;
using AwAUI;
using AwAUI.UI;
using AwAUI.Platform;
using Shone.Html5;

namespace Shone;

/// <summary>One native viewport. HTML strings are trusted by default and execute scripts on the
/// owner thread. Pass an explicit document created with <see cref="HtmlDocument.ParseUntrusted"/>
/// when inert content is required.</summary>
public sealed partial class Html5View : Component
{
    private readonly Ref<Element> _surface = new();
    public Rect ViewportBounds => _surface.Current?.GetBoundingClientRect() ?? Rect.Empty;
    private readonly Ref<Element> _scrollTrack = new();
    private readonly Ref<Element> _scrollThumb = new();
    private readonly Action _commit;
    private readonly long _started = Stopwatch.GetTimestamp();
    private HtmlDocument? _page;
    private Size _size;
    private float _zoom = 1;
    private bool _queued, _inFrame, _suppressClick;
    private bool _drawViewport, _drawBands;
    private long? _dragPointer;
    private (int Target, bool X, bool Y) _pan;
    private Point _panPoint;
    private bool _panning;
    private long? _scrollPointer;
    private float _scrollGrabOffset;
    private IDisposable? _fallback;
    private IDisposable? _taskTimer;
    private double _origin;
    private double? _taskDue;
    private long _wakeGeneration;
    private UIHost? _nextHost;
    private Canvas2DCommandBuffer? _commands;

    public Html5View() => _commit = Commit;
    public string? Html { get; init; }
    public HtmlDocument? Document { get; init; }
    /// <summary>The mounted document, including an inert navigation result owned by this view.</summary>
    public HtmlDocument? CurrentDocument => _page;

    // G1 fixture only. Never call the script engine from a paint callback.
    public Action<Canvas2DCommandBuffer, Size>? RecordScene { get; init; }
    public Action? AdvanceScene { get; init; }

    protected override bool CanAdoptProps(Component other) => other is Html5View view &&
        view.Html == Html && view.Document == Document && view.RecordScene == RecordScene && view.AdvanceScene == AdvanceScene;
    protected override bool PropsEqual(Component other) => CanAdoptProps(other) && ThemeStyle == ((Html5View)other).ThemeStyle;
    protected override void AdoptProps(Component other) => _themeStyle = ((Html5View)other).ThemeStyle;

    private bool LocalPoint(Point position, out Point point)
    {
        point = default;
        if (Root?.Pipeline is not RenderPipeline pipeline || _surface.Current is not { } surface ||
            !pipeline.TryMapToElement(surface, position, out var local)) return false;
        // TryMapToElement returns layout coordinates. LastContentBox belongs to
        // the paint recording and may start at zero inside a retained layer.
        var bounds = surface.BoundingRect;
        point = new Point((local.X - bounds.X) / _zoom, (local.Y - bounds.Y) / _zoom);
        return true;
    }

    private void EndDrag()
    {
        if (_dragPointer is not { } id) return;
        _dragPointer = null;
        _pan = default;
        _panning = false;
        _surface.Current?.ReleasePointerCapture(id);
        _page?.CancelSelectionDrag();
    }

    private async void CopySelection(string text)
    {
        if (Root?.Input.Clipboard is not { } clipboard) return;
        try { await clipboard.SetTextAsync(text); }
        catch (Exception error) { Debug.WriteLine(error); }
    }

    protected override Node Build() => new Div
    {
        Style = "position:relative;width:100%;height:100%;min-width:0;min-height:0;overflow:hidden;" + ThemeStyle,
        Children = [BuildSurface(), BuildScrollbar()]
    };

    private static PagePointer PointerData(PointerEvent e, Point local) =>
        new(local.X, local.Y, unchecked((int)e.PointerId),
            e.PointerType switch { PointerType.Touch => "touch", PointerType.Pen => "pen", _ => "mouse" },
            e.Button switch { PointerButtons.Middle => 1, PointerButtons.Right => 2, PointerButtons.X1 => 3,
                PointerButtons.X2 => 4, PointerButtons.None => -1, _ => 0 },
            (int)e.Buttons, (int)e.Modifiers, e.Pressure, e.IsPrimary, 0);

    private Node BuildSurface() => new Div
    {
        Id = "html5-viewport",
        Ref = _surface,
        Style = "position:relative;display:block;width:100%;height:100%;min-width:0;min-height:0;overflow:hidden;" + CanvasStyle,
        Children = [BuildScrollPort(), new Div
        {
            // Route touch and wheel gestures through the DOM. Only the native
            // scrollbar gutter should be picked by the host scroll manager.
            Style = _nativeScroll ? "position:absolute;left:0;right:14px;top:0;bottom:0;" : "display:none;"
        }],
        TabIndex = RecordScene == null ? 0 : null,
        OnWheel = e =>
        {
            if (_page is not { Initialized: true } page || !LocalPoint(e.Position, out var local)) return;
            bool pages = e.DeltaMode == WheelDeltaMode.Page;
            var viewport = Root?.ViewportSize ?? _size;
            float dx = e.DeltaX / (pages ? Math.Max(1, viewport.Width) : _zoom);
            float dy = e.DeltaY / (pages ? Math.Max(1, viewport.Height) : _zoom);
            if (page.Wheel(local, dy, dx, pages, (int)e.Modifiers)) e.PreventDefault();
        },
        OnKeyDown = e =>
        {
            if (_page is { Initialized: true } page &&
                page.KeyDown(e.Key, (e.Modifiers & KeyModifiers.Shift) != 0, e.HasPrimaryModifier, CopySelection, e)) e.PreventDefault();
            if (_surface.Current is { } element) element.CustomTextInputClient = _page?.ActiveTextInputClient;
        },
        OnKeyUp = e =>
        {
            if (_page is { Initialized: true } page &&
                page.KeyUp(e.Key, (e.Modifiers & KeyModifiers.Shift) != 0, e.HasPrimaryModifier, e)) e.PreventDefault();
        },
        OnBlur = _ => _page?.Blur(),
        OnPointerDown = e =>
        {
            if (_page is not { Initialized: true } page || !LocalPoint(e.Position, out var local)) return;
            bool allowed = page.RoutePointer("pointerdown", PointerData(e, local));
            if (!allowed) e.PreventDefault();
            if (!e.IsPrimary || e.PointerType != PointerType.Touch && e.Button != PointerButtons.Left) return;
            EndDrag();
            _suppressClick = false;
            if (!allowed) return;
            if (e.PointerType == PointerType.Touch)
            {
                _pan = page.Tree.TouchPan(local);
                if (!_pan.X && !_pan.Y) return;
                _panPoint = local;
            }
            else if (!page.PointerDown(local, (e.Modifiers & KeyModifiers.Shift) != 0)) return;
            _dragPointer = e.PointerId;
            _surface.Current?.SetPointerCapture(e.PointerId);
        },
        OnPointerMove = e =>
        {
            if (_page is not { Initialized: true } page || !LocalPoint(e.Position, out var local)) return;
            if (_dragPointer == e.PointerId && (_pan.X || _pan.Y))
            {
                float dx = _pan.X ? _panPoint.X - local.X : 0;
                float dy = _pan.Y ? _panPoint.Y - local.Y : 0;
                if (_panning || (dx * dx + dy * dy) * _zoom * _zoom >= 36)
                {
                    if (!_panning) page.RoutePointer("pointercancel", PointerData(e, local));
                    _panning = true;
                    _panPoint = local;
                    page.Tree.ScrollChain(_pan.Target, dy, dx);
                    e.PreventDefault();
                    return;
                }
            }
            if (!page.RoutePointer("pointermove", PointerData(e, local))) e.PreventDefault();
            if (_dragPointer == e.PointerId && !_pan.X && !_pan.Y) page.PointerMove(local);
        },
        OnPointerLeave = e =>
        {
            if (_page is not { Initialized: true } page) return;
            LocalPoint(e.Position, out var local);
            page.RoutePointer("pointerleave", PointerData(e, local));
        },
        OnPointerUp = e =>
        {
            if (_dragPointer == e.PointerId && _panning)
            {
                _suppressClick = true;
                EndDrag();
                e.PreventDefault();
                return;
            }
            bool mapped = LocalPoint(e.Position, out var local);
            if (mapped && _page is { Initialized: true } page && !page.RoutePointer("pointerup", PointerData(e, local)))
                e.PreventDefault();
            if (_dragPointer != e.PointerId) return;
            _suppressClick = !mapped || !_pan.X && !_pan.Y && _page?.PointerUp(local) == true;
            EndDrag();
        },
        OnPointerCancel = e =>
        {
            LocalPoint(e.Position, out var local);
            if (_page is { Initialized: true } page && (!_panning || _dragPointer != e.PointerId))
                page.RoutePointer("pointercancel", PointerData(e, local));
            if (_dragPointer == e.PointerId) EndDrag();
        },
        OnClick = e =>
        {
            if (AdvanceScene != null)
            {
                AdvanceScene();
                (_drawing.Current as DrawingSurfaceElement)?.InvalidatePaint();
            }
            else if (!_suppressClick && _page is { Initialized: true } page && LocalPoint(e.Position, out var local))
            {
                page.Click(local, PointerData(e, local) with { Button = 0, Detail = e.PointerId < 0 ? 1 : 0 });
                if (_surface.Current is { } element)
                {
                    element.CustomTextInputClient = page.ActiveTextInputClient;
                    element.NotifyTextInputStateChanged();
                }
            }
        }
    };

    private Node BuildScrollbar() => new Div
    {
        Id = "html5-scroll-track",
        Ref = _scrollTrack,
        Style = "position:absolute;right:2px;top:2px;bottom:2px;width:10px;display:none;border-radius:5px;" +
            "background:var(--html5-scroll-track,light-dark(#00000014,#ffffff20));",
        Children = [new Div
        {
            Id = "html5-scroll-thumb",
            Ref = _scrollThumb,
            Style = "position:absolute;left:1px;top:0;width:8px;height:20px;border-radius:4px;" +
                "background:var(--html5-scroll-thumb,light-dark(#505050a6,#d0d0d0a6));",
            OnPointerDown = e =>
            {
                if (e.Button != PointerButtons.Left || _page is not { Initialized: true } page || _scrollTrack.Current is not { } track || _scrollThumb.Current is not { } thumb) return;
                _scrollPointer = e.PointerId;
                _scrollGrabOffset = e.Position.Y - thumb.GetBoundingClientRect().Y;
                thumb.SetPointerCapture(e.PointerId);
                e.PreventDefault();
            },
            OnPointerMove = e =>
            {
                if (_scrollPointer != e.PointerId || _page is not { Initialized: true } page || _scrollTrack.Current is not { } track || _scrollThumb.Current is not { } thumb) return;
                var bounds = track.GetBoundingClientRect();
                float travel = Math.Max(0, bounds.Height - thumb.GetBoundingClientRect().Height);
                if (travel > 0) MoveScrollbar(page, (e.Position.Y - bounds.Y - _scrollGrabOffset) / travel);
                e.PreventDefault();
            },
            OnPointerUp = e =>
            {
                if (_scrollPointer != e.PointerId) return;
                _scrollPointer = null;
                _scrollThumb.Current?.ReleasePointerCapture(e.PointerId);
            },
            OnPointerCancel = e =>
            {
                if (_scrollPointer != e.PointerId) return;
                _scrollPointer = null;
                _scrollThumb.Current?.ReleasePointerCapture(e.PointerId);
            }
        }],
        OnPointerDown = e =>
        {
            if (e.Button != PointerButtons.Left || _page is not { Initialized: true } page || _scrollTrack.Current is not { } track || _scrollThumb.Current is not { } thumb || e.Target != track) return;
            var bounds = track.GetBoundingClientRect();
            float travel = Math.Max(0, bounds.Height - thumb.GetBoundingClientRect().Height);
            if (travel > 0) MoveScrollbar(page, (e.Position.Y - bounds.Y) / bounds.Height);
            e.PreventDefault();
        }
    };

    private float _thumbHeight = -1, _thumbTop = -1;
    private int _scrollElement;
    private float _scrollRange, _trackTop = 2;
    private bool _trackVisible;

    private void MoveScrollbar(HtmlDocument page, float fraction)
    {
        float offset = Math.Clamp(fraction, 0, 1) * _scrollRange;
        if (_scrollElement == 0) page.ScrollTo(offset);
        else page.Tree.ScrollElement(_scrollElement, offset);
    }

    private void UpdateScrollbar(HtmlDocument page, Size viewport)
    {
        if (_scrollTrack.Current is not { } track || _scrollThumb.Current is not { } thumb) return;
        float range = Math.Max(0, page.Tree.ContentHeight - viewport.Height);
        float offset = page.ScrollY, extent = viewport.Height, trackTop = 2;
        int element = 0;
        if (range == 0 && page.UsePrimaryScrollbar && !_nativeScroll)
        {
            (element, var port, range, offset) = page.Tree.PrimaryScrollbar();
            extent = port.Height;
            trackTop += Math.Max(0, port.Top * _zoom);
        }
        bool visible = !_nativeScroll && range > 0 && viewport.Height > 0;
        if ((!visible || _scrollElement != element) && _scrollPointer is { } pointer)
        {
            _scrollPointer = null;
            thumb.ReleasePointerCapture(pointer);
        }
        _scrollElement = element;
        _scrollRange = range;
        if (_trackVisible != visible)
        {
            track.SetStyleOverride("display", visible ? "block" : "none");
            _trackVisible = visible;
        }
        if (!visible) return;
        if (_trackTop != trackTop)
        {
            track.SetStyleOverride("top", FormattableString.Invariant($"{trackTop}px"));
            _trackTop = trackTop;
        }
        float trackHeight = Math.Max(0, _size.Height - trackTop - 2);
        float thumbHeight = Math.Min(trackHeight, Math.Max(20, trackHeight * extent / (extent + range)));
        float top = (trackHeight - thumbHeight) * Math.Clamp(offset / range, 0, 1);
        if (_thumbHeight != thumbHeight)
        {
            thumb.SetStyleOverride("height", FormattableString.Invariant($"{thumbHeight}px"));
            _thumbHeight = thumbHeight;
        }
        if (_thumbTop != top)
        {
            thumb.SetStyleOverride("top", FormattableString.Invariant($"{top}px"));
            _thumbTop = top;
        }
    }

    protected override void OnMount()
    {
        if (Html != null && Document != null) throw new InvalidOperationException("Specify Html or Document, not both.");
        _page = Document ?? (Html == null ? null : HtmlDocument.Parse(Html));
        if (_page == null) return;
        if (Root != null) Root.LayoutCompleted += OnViewportLayout;
        _origin = ClockMilliseconds - _page.PageTime;
        _page.Attach(QueueFrame, ScheduleTask, PageNow);
        QueueFrame();
    }

    private void QueueFrame()
    {
        if (_queued || _inFrame || _page == null || Root is not { } root) return;
        _queued = true;
        root.RequestAfterLayout(_commit);
    }

    private double ClockMilliseconds => Root?.Clock?.Now.TotalMilliseconds ?? Stopwatch.GetElapsedTime(_started).TotalMilliseconds;
    private double PageNow() => ClockMilliseconds - _origin;

    private void ScheduleTask(double? due)
    {
        // A commit can settle requests and replace several child timers. Arm
        // the single host wake from the final document state after the commit.
        if (_inFrame || _taskDue == due && (due == null || _taskTimer != null)) return;
        long generation = ++_wakeGeneration;
        _taskTimer?.Dispose();
        _taskTimer = null;
        _taskDue = due;
        if (due == null || _page == null || Root?.Clock is not { } clock) return;
        double delay = Math.Max(0, due.Value - PageNow());
        _taskTimer = clock.Schedule(TimeSpan.FromMilliseconds(Math.Ceiling(delay)), () =>
        {
            // A clock may already have posted the callback when its registration was cancelled.
            if (_wakeGeneration != generation || _page is not { Initialized: true }) return;
            _taskTimer = null;
            _taskDue = null;
            if (PageNow() < due.Value) ScheduleTask(due);
            else QueueFrame();
        });
    }

    private void Commit()
    {
        _queued = false;
        if (_page == null || Root?.TextEngine is not { } text || _drawing.Current is not DrawingSurfaceElement surface) return;
        if (_size.Width <= 0 || _size.Height <= 0) _size = Root.ViewportSize;
        if (_size.Width <= 0 || _size.Height <= 0) return;
        _inFrame = true;
        try
        {
            bool replaced = false;
            if (_page.TakeNavigation() is { } next)
            {
                EndDrag();
                if (_surface.Current is { } input) input.CustomTextInputClient = null;
                ReleaseDocument();
                _page.Detach();
                if (!ReferenceEquals(_page, Document)) _page.Dispose();
                _page = next;
                _origin = ClockMilliseconds;
                next.Attach(QueueFrame, ScheduleTask, PageNow);
                replaced = true;
            }
            bool zoomChanged = replaced || _zoom != _page.Zoom;
            _zoom = _page.Zoom;
            var viewport = new Size(_size.Width / _zoom, _size.Height / _zoom);
            SyncTheme(Root);
            _page.PrepareFrame(text, viewport, (Root.Pipeline is RenderPipeline pipeline ? pipeline.Scale : 1) * _zoom);
            _page.AdvanceFrame(PageNow());
            if (_surface.Current is { } element) element.CustomTextInputClient = _page.ActiveTextInputClient;
            CommitPaint(_page, surface, viewport, zoomChanged);
            UpdateScrollbar(_page, viewport);
        }
        finally { _inFrame = false; }
        // Short intervals used for drawing can share the next presentation
        // wake with rAF. AdvanceFrame still enforces the actual timer deadline.
        var due = _page.NextTaskDue;
        bool nextFrame = Root.Host != null && due is { } time && time - PageNow() <= 16;
        ScheduleTask(nextFrame ? null : due);
        if (!nextFrame && !_page.NeedsFrame || _nextHost != null || _fallback != null) return;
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
        if (_page != null && (_page.NeedsFrame || _page.NextTaskDue is { } time && time - PageNow() <= 16)) QueueFrame();
    }

    protected override void OnUnmount()
    {
        if (_nextHost != null) _nextHost.FrameCompleted -= OnFrameCompleted;
        _nextHost = null;
        _fallback?.Dispose();
        _fallback = null;
        ScheduleTask(null);
        EndDrag();
        if (_surface.Current is { } element) element.CustomTextInputClient = null;
        if (Root != null) Root.LayoutCompleted -= OnViewportLayout;
        ReleaseDocument();
        _bands?.Dispose();
        _bands = null;
        _page?.Detach();
        if (!ReferenceEquals(_page, Document)) _page?.Dispose();
        _page = null;
    }

    private void DrawViewport(DrawingSurfacePaintContext frame) => DrawTile(frame, frame.ContentBox);

    private void DrawTile(DrawingSurfacePaintContext frame, Rect tile)
    {
        if (_page is not { Initialized: true } page) return;
        using var canvas = CanvasImageBatch.Enter(Root?.Host);
        var dc = frame.DrawingContext;
        var box = frame.ContentBox;
        dc.Save();
        try
        {
            dc.Translate(box.X, box.Y);
            if (_zoom != 1) dc.Transform(System.Numerics.Matrix3x2.CreateScale(_zoom));
            page.Paint(dc, new Rect((tile.X-box.X)/_zoom, (tile.Y-box.Y)/_zoom, tile.Width/_zoom, tile.Height/_zoom));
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
