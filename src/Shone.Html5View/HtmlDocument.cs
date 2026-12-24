using System.Globalization;
using Jaunt;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Text;

namespace Shone.Html5;

/// <summary>One thread-affine document and its single viewport. No file or network loader.</summary>
public sealed partial class HtmlDocument : IDisposable
{
    private readonly int _owner = Environment.CurrentManagedThreadId;
    private readonly bool _trusted;
    private readonly bool _inlineModules;
    private readonly DomTree _dom;
    private long _frames;
    private bool _disposed, _pending = true, _updating, _commitDrained, _queuedDuringCommit, _refreshSheets;
    private bool _webGlRequested;
    private LayoutTree? _layout;
    private RetainedCanvas? _canvas;
    private PageScript? _script;
    /// <summary>Handles errors from trusted inline scripts. Without a subscriber errors propagate to the caller.</summary>
    public event Action<string, Exception>? ScriptError;
    private Action? _notify;
    private Action<double?>? _taskNotify;
    private Func<double>? _clock;
    internal double PageTime { get; private set; }

    internal HtmlDocument(string html, bool trusted, bool inlineModules = false)
    {
        _dom = DomTree.Parse(html, pauseForScripts: trusted, document: true, trustedDocumentNodes: trusted);
        _trusted = trusted;
        _inlineModules = inlineModules;
    }

    public static HtmlDocument Parse(string html) => new(html, false);

    /// <summary>Evaluates document node expressions at parse time and inline scripts at first layout.
    /// Only for trusted application content on the owner thread; not a sandbox.</summary>
    public static HtmlDocument ParseTrusted(string html) => new(html, true);

    /// <summary>Opt into deferred, inline JavaScript modules for trusted markup. No external module loader.</summary>
    public static HtmlDocument ParseTrusted(string html, bool enableInlineModules) => new(html, true, enableInlineModules);

    private float _zoom = 1;
    /// <summary>Logical magnification used by the attached view. Layout and input APIs use CSS pixels.</summary>
    public float Zoom
    {
        get => _zoom;
        set
        {
            Check();
            if (!float.IsFinite(value) || value is < .5f or > 3f) throw new ArgumentOutOfRangeException(nameof(value));
            if (value == _zoom) return;
            _zoom = value;
            Request();
        }
    }

    public int NodeCount => _dom.Count;
    /// <summary>True after trusted script requested an unavailable WebGL context.</summary>
    public bool WebGlRequested => _webGlRequested;
    internal DomTree Dom => _dom;
    internal bool HasScriptRuntime => _script != null;
    public DocumentMetrics Metrics => _layout?.Metrics(_frames) ?? default;
    public float ScrollX => _layout?.ScrollX ?? 0;
    public float ScrollY => _layout?.ScrollY ?? 0;
    public float ContentHeight { get { Check(); Tree.Ensure(true); return Tree.ContentHeight; } }
    public bool NeedsFrame => !_disposed && (_pending || _svgPlaying || _nextHtml != null || _unsent.Count != 0 ||
        _script?.HasFrameWork == true || _layout?.HasTransitions == true || ChildrenNeedFrame());
    private void UpdateTime(double timestamp)
    {
        if (!double.IsFinite(timestamp)) throw new ArgumentOutOfRangeException(nameof(timestamp));
        PageTime = Math.Max(PageTime, timestamp);
        _script?.SetTime(PageTime);
    }
    internal LayoutTree Tree => _layout ?? throw new InvalidOperationException("Layout must be initialized first.");
    internal bool Initialized => _layout != null && !_disposed;

    private void Check()
    {
        if (Environment.CurrentManagedThreadId != _owner) throw new InvalidOperationException("Use the document owner thread.");
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    internal void Attach(Action notify, Action<double?>? taskNotify = null, Func<double>? clock = null)
    {
        Check();
        if (_notify != null) throw new InvalidOperationException("The document already has a viewport.");
        _notify = notify;
        _taskNotify = taskNotify;
        _clock = clock;
        RequestTask(_script?.NextTaskDue);
    }

    internal void Detach()
    {
        _navigation = null;
        _nextHtml = null;
        ReleaseEmbedded();
        _taskNotify?.Invoke(null);
        _notify = null;
        _taskNotify = null;
        _clock = null;
        if (!_disposed) SuspendImages();
        CancelHostRequests();
    }

    private void Request()
    {
        if (_updating) { if (_commitDrained) _queuedDuringCommit = true; return; }
        if (_pending) return;
        _pending = true;
        _notify?.Invoke();
    }

    private void RequestTask(double? due) => _taskNotify?.Invoke(due);

    /// <summary>Establish the text engine and CSS viewport. Headless callers then advance and paint explicitly.</summary>
    public void Layout(TextEngine text, Size viewport) => Layout(text, viewport, 1);

    public void Layout(TextEngine text, Size viewport, float devicePixelRatio)
    {
        Check();
        if (!float.IsFinite(devicePixelRatio) || devicePixelRatio <= 0) throw new ArgumentOutOfRangeException(nameof(devicePixelRatio));
        ArgumentNullException.ThrowIfNull(text);
        if (!float.IsFinite(viewport.Width) || !float.IsFinite(viewport.Height) || viewport.Width <= 0 || viewport.Height <= 0)
            throw new ArgumentOutOfRangeException(nameof(viewport));
        if (_layout != null)
        {
            if (_layout.Viewport != viewport || _layout.Dpr != devicePixelRatio)
            {
                UpdateTime(_clock?.Invoke() ?? PageTime);
                _layout.Resize(viewport, devicePixelRatio);
                ResizeImages();
                Request();
                _script?.UpdateMedia(_layout.Media);
                _script?.DispatchInput("resize", -1);
            }
            _layout.Ensure();
            PromoteImages();
            UpdateEmbedded(text);
            return;
        }
        try
        {
            _canvas = new RetainedCanvas(text, id => { Tree.ChangedPixels(id); Request(); });
            if (_refreshSheets) _dom.CollectStyleSheets();
            _canvas.Published = image => _published.Add(image);
            _layout = new LayoutTree(_dom, text, _canvas, viewport, devicePixelRatio)
            {
                BuildSvg = (id, css) => SvgImage.Build(_dom, id, text, css, _animatedAttributes),
                PaintEmbedded = PaintEmbedded,
                Published = _canvas.Published
            };
            _dom.ImageDisconnected += DisconnectImage;
            _dom.Changed += OnChange;
            _dom.FormValueChanged += OnFormValueChanged;
            _dom.SelectionChanged += SelectionChanged;
            Tree.Scrolled += OnScroll;
            Tree.FocusChanged += OnFocusChanged;
            _dom.ResourceConnected += InitializeResource;
            for (int i = 1; i < _dom.Count; i++)
                if (_dom.Connected(i) && _dom.Tag(i) is "canvas" or "img") InitializeResource(i);
            if (_trusted)
            {
                _script = new PageScript(_dom, Tree.Geometry, _canvas, Request, RequestTask, Tree.Media, Tree,
                    Activate, StartScriptFetch, NavigateFragment, Back, Forward, () => LocationHash, () => HistoryLength,
                    CancelHostRequest, RequestNavigation, Channels, BrowserEnvironment, MaximumTimers, RequestPicker, _inlineModules,
                    () => _webGlRequested = true);
                _script.OnError = (source, error) =>
                {
                    if (ScriptError is not { } report) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
                    else report(source, error);
                };
                _dom.DisclosureChanged += _script.QueueToggle;
                UpdateTime(_clock?.Invoke() ?? PageTime);
                for (int i = 0; i < _dom.Scripts.Count; i++)
                {
                    if (_script != null)
                    {
                        string source = $"script[{i + 1}]";
                        try { _script.Evaluate(_dom.Scripts[i], source); }
                        catch (Exception error) when (ScriptError != null &&
                            error is JsCompileException or JsException or JsLimitExceededException or TimeoutException)
                        {
                            if (error is JsLimitExceededException or TimeoutException)
                            {
                                // Stop the faulted realm. Continue parsing inert markup,
                                // preserving the DOM and avoiding a second budget fault.
                                _dom.DisclosureChanged -= _script.QueueToggle;
                                _script.Dispose();
                                _script = null;
                            }
                            ScriptError(source, error);
                        }
                    }
                    _dom.ContinueAfterScript();
                }
                if (_inlineModules && _dom.InlineModules is { } modules)
                    _script?.RunInlineModules(modules);
            }
            SendImageRequests();
            SampleSvg();
            Tree.Ensure();
            PromoteImages();
            SendImageRequests();
            UpdateEmbedded(text);
            _canvas.Commit();
            CollectImages();
            _script?.QueueLifecycleEvents();
        }
        catch { Dispose(); throw; }
    }

    private void InitializeResource(int id)
    {
        if (_dom.IsSvg(id)) return;
        if (_dom.Tag(id) == "canvas") ResizeCanvas(id);
        else UpdateSource(id);
    }

    private void OnChange(int id, DomChange change, string? name)
    {
        if (change == DomChange.Attribute && name is "type" or "readonly" && id == Tree.Focused)
            SetTextControl(id, id, id);
        if(_dom.HasSvgAnimations && (change==DomChange.Children || _dom.IsSvg(id))) _svgDirty=true;
        if(change==DomChange.Children || name is "src" or "srcdoc")
        {
            InvalidateFrames(id,name);
            _channels?.RemoveDisconnected(name=="src"?id:-1);
        }
        if (_dom.HasShadow && _dom.ShadowScope(id)>=0) { Request(); return; }
        if (_dom.IsSvg(id)) { if (_dom.Connected(id)) Request(); return; }
        if (!_dom.Connected(id))
        {
            if (change == DomChange.Attribute && _dom.Tag(id) == "canvas" && name is "width" or "height") _dom.PrepareCanvas(id);
            return;
        }
        if (change == DomChange.Children && _dom.Tag(id) == "picture") RefreshPicture(id);
        if (change == DomChange.Attribute)
        {
            if (_dom.Tag(id) == "source" && _dom.Tag(_dom.Parent(id)) == "picture" && name is "srcset" or "sizes" or "media" or "type")
                RefreshPicture(_dom.Parent(id));
            if (_dom.Tag(id) == "canvas" && name is "width" or "height") ResizeCanvas(id);
            if (_dom.Tag(id) == "img" && name is "src" or "srcset" or "sizes" or "loading") UpdateSource(id);
        }
        Request();
    }

    private void ResizeCanvas(int id)
    {
        int Read(string name, int fallback) => int.TryParse(_dom.Attribute(id, name), NumberStyles.None,
            CultureInfo.InvariantCulture, out int n) ? n : fallback;
        int width = Read("width", 300), height = Read("height", 150);
        if (width > 8192 || height > 8192 || (long)width * height > 16_777_216)
            width = height = 0; // Preserve the DOM dimensions, leave the surface unallocated.
        _canvas!.Resize(id, width, height);
    }

    /// <summary>Snapshot of a small, readable canvas. Returns null for empty, unsupported or over-budget content.</summary>
    public byte[]? GetCanvasSnapshot(string elementId, int maximumBytes)
    {
        Check();
        int id = Find(elementId);
        if (_dom.Tag(id) != "canvas" || _dom.IsSvg(id)) throw new ArgumentException("Expected an HTML canvas.", nameof(elementId));
        return _canvas?.Snapshot(id, maximumBytes);
    }

    private int Find(string elementId)
    {
        int id = _dom.ById(elementId);
        return id >= 0 ? id : throw new KeyNotFoundException(elementId);
    }

    public string GetText(string elementId) { Check(); return _dom.TextContent(Find(elementId)); }
    public string GetInnerHtml(string elementId) { Check(); return _dom.InnerHtml(Find(elementId)); }
    /// <summary>Parses in the target element's context. Fragment scripts never execute.</summary>
    public void SetInnerHtml(string elementId, string html)
    {
        Check();
        _dom.SetInnerHtml(Find(elementId), html);
        _refreshSheets = !Initialized;
    }
    public void SetText(string elementId, string text)
    {
        Check();
        _dom.SetText(Find(elementId), text);
        _refreshSheets = !Initialized;
    }
    public void SetAttribute(string elementId, string name, string? value) { Check(); _dom.SetAttribute(Find(elementId), name, value); }
    public Rect GetBoundingClientRect(string elementId) { Check(); return Tree.Geometry(Find(elementId)); }
    public void ScrollTo(float y)
    {
        Check();
        Tree.Scroll(y);
    }

    private void OnFocusChanged(int previous, int next)
    {
        SetTextControl(next, previous, next);
        Request();
    }

    private void OnScroll(int id)
    {
        _script?.QueueScroll(id);
        Request();
    }

    private long _lastClickStamp;
    private Point _lastClickPoint;
    private int _lastClickId = -1, _clickCount;

    public void Click(Point local) => Click(local, new PagePointer(local.X, local.Y));

    internal void Click(Point local, PagePointer pointer)
    {
        Check();
        if (!Initialized) return;
        int hit = Tree.HitTest(local);
        if (hit > 0 && _dom.CanDisable(hit) && _dom.Disabled(hit)) return;
        UpdateTime(_clock?.Invoke() ?? PageTime);
        bool focusAllowed = !_cancelledMouseDown;
        _cancelledMouseDown = false;
        if (focusAllowed && !Tree.FocusLink(Tree.FocusCandidate(hit), reveal:false)) Tree.FocusLink(-1, reveal:false);
        _script?.FlushFocus();
        if (hit <= 0 || !_dom.ComposedConnected(hit)) return;
        if (focusAllowed && _textControl == hit)
        {
            int caret = Tree.FormControlPosition(hit, local);
            (_textClient ??= new(this)).Selection = new(caret, caret);
        }
        bool fallback = Tree.HitDisclosure(hit, local);
        if (_script == null) Activate(hit);
        else
        {
            if (pointer.Detail == 0)
            {
                long stamp = System.Diagnostics.Stopwatch.GetTimestamp();
                bool repeat = hit == _lastClickId && Math.Abs(local.X - _lastClickPoint.X) <= 4 &&
                    Math.Abs(local.Y - _lastClickPoint.Y) <= 4 &&
                    System.Diagnostics.Stopwatch.GetElapsedTime(_lastClickStamp, stamp).TotalMilliseconds <= 500;
                _clickCount = repeat ? _clickCount + 1 : 1;
                _lastClickId = hit;
                _lastClickPoint = local;
                _lastClickStamp = stamp;
                pointer = pointer with { Detail = _clickCount };
            }
            bool allowed = _script.DispatchPointer("click", hit, pointer);
            if (pointer.Detail == 2 && _dom.ComposedConnected(hit)) _script.DispatchPointer("dblclick", hit, pointer);
            if (!allowed) return;
        }
        if (_dom.ComposedConnected(hit) && _dom.Tag(hit) is "select" or "input" && Tree.ChangeChoice(hit, local))
            ChoiceChanged(hit);
        if (fallback && _dom.Connected(hit) && _dom.HasDefaultSummary(hit))
            _dom.SetAttribute(hit, "open", _dom.Attribute(hit, "open") == null ? "" : null);
    }

    internal bool Wheel(Point local, float deltaY, float deltaX = 0, bool pages = false, int modifiers = 0)
    {
        Check();
        if (!Initialized) return false;
        int hit = Tree.HitTest(local);
        if (hit < 0) return false;
        UpdateTime(_clock?.Invoke() ?? PageTime);
        if (_script != null && !_script.DispatchPointer("wheel", hit, new PagePointer(local.X, local.Y,
            Modifiers: modifiers, Detail: 0, DeltaX: deltaX, DeltaMode: pages ? 2 : 0), deltaY)) return true;
        return Tree.ScrollChain(hit, deltaY, deltaX, pages);
    }

    internal void Evaluate(string source)
    {
        Check();
        UpdateTime(_clock?.Invoke() ?? PageTime);
        (_script ?? throw new InvalidOperationException("No trusted realm.")).Evaluate(source);
    }

    public void AdvanceFrame(double timestampMilliseconds)
    {
        Check();
        if (!Initialized || _updating) throw new InvalidOperationException("Invalid frame transaction.");
        UpdateTime(timestampMilliseconds);
        SendImageRequests();
        DrainHostCompletions();
        _script?.DeliverFetchCompletions();
        if (SampleSvg() || ChildrenNeedFrame()) _pending=true;
        if (Tree.AdvanceTransitions(PageTime)) _pending = true;
        bool runScript = _script is { } script &&
            (script.HasFrameWork || script.NextTaskDue is { } due && due <= PageTime);
        if (!_pending && !runScript) return;
        _updating = true;
        _commitDrained = false;
        _queuedDuringCommit = false;
        try
        {
            if (runScript) _script!.RunFrame(PageTime);
            Tree.Ensure();
            PromoteImages();
            if (_embeddedText!=null) UpdateEmbedded(_embeddedText);
            _script?.AfterLayout(Tree);
            _commitDrained = true;
            _canvas!.Commit();
            CollectImages();
            _frames++;
            _pending = _queuedDuringCommit;
        }
        finally { _updating = false; _commitDrained = false; }
    }

    internal Rect ConsumeDamage() => Tree.ConsumeDamage();
    internal void RecalculateForComparison() { Check(); Tree.Recalculate(); }
    internal void Paint(DrawingContext dc, Rect clip) => Tree.Paint(dc, clip);

    public void Dispose()
    {
        if (_disposed) return;
        Check();
        _textClient?.CancelComposition();
        _textControl = -1;
        _disposed = true;
        Detach();
        _dom.AbandonParser();
        _dom.FormValueChanged -= OnFormValueChanged;
        _dom.SelectionChanged -= SelectionChanged;
        if (_layout != null)
        {
            _layout.ClearTransitions();
            _layout.Scrolled -= OnScroll;
            _layout.FocusChanged -= OnFocusChanged;
        }
        LinkRequested = null;
        NavigationRequested = null;
        HostRequestCompleted = null;
        HostRequestFailed = null;
        _requestHandler = null;
        if (_script != null) _dom.DisclosureChanged -= _script.QueueToggle;
        _script?.Dispose();
        _canvas?.Dispose();
        DisposeImages();
    }
}
