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
    private bool _scriptsDisabled;
    private readonly DomTree _dom;
    private long _frames;
    private bool _disposed, _pending = true, _updating, _commitDrained, _queuedDuringCommit, _refreshSheets;
    private bool _webGlRequested;
    private LayoutTree? _layout;
    private RetainedCanvas? _canvas;
    private RenderBackend? _canvasReadback;

    /// <summary>Opt into synchronous offscreen replay for complex canvas pixel reads and PNG export.
    /// The caller owns the backend and must keep it available on this document's thread.
    /// A GPU backend may block for readback. The regular frame path never calls this backend.</summary>
    public void SetCanvasReadbackBackend(RenderBackend backend)
    {
        Check();
        if (Initialized) throw new InvalidOperationException("Configure canvas readback before layout.");
        _canvasReadback = backend ?? throw new ArgumentNullException(nameof(backend));
    }
    private PageScript? _script;
    /// <summary>Receives errors from trusted scripts. Script errors do not stop document parsing.</summary>
    public event Action<string, Exception>? ScriptError;
    internal IEnumerable<string> SkippedShadowSheets => _dom.SkippedShadowSheets;
    private Action? _notify;
    private Action<double?>? _taskNotify;
    private Func<double>? _clock;
    internal double PageTime { get; private set; }

    internal HtmlDocument(string html, bool trusted, bool inlineModules = false)
    {
        _dom = DomTree.Parse(html, pauseForScripts: trusted, document: true, trustedDocumentNodes: trusted);
        _trusted = trusted;
        _inlineModules = inlineModules;
        if (trusted) _allowStyleResources = true;
    }

    /// <summary>Parses trusted page content. Scripts and host-backed network capabilities are
    /// enabled by default. Use <see cref="ParseUntrusted"/> for inert external content.</summary>
    public static HtmlDocument Parse(string html) => new(html, true);

    /// <summary>Parses inert host content. Scripts remain disabled and external CSS resources
    /// stay blocked unless explicitly enabled by the host.</summary>
    public static HtmlDocument ParseUntrusted(string html) => new(html, false);

    /// <summary>Evaluates document node expressions at parse time and inline scripts at first layout.
    /// Only for trusted application content on the owner thread; not a sandbox.</summary>
    public static HtmlDocument ParseTrusted(string html) => new(html, true);

    /// <summary>Opt into inline JavaScript modules for trusted markup. External module scripts use the host request handler.</summary>
    public static HtmlDocument ParseTrusted(string html, bool enableInlineModules) => new(html, true, enableInlineModules);

    /// <summary>Disables script execution for this document while retaining trusted DOM and
    /// resource behavior. Call before the first layout. Use <see cref="ParseUntrusted"/> when
    /// external resources should also remain disabled.</summary>
    public void DisableScripts()
    {
        Check();
        if (Initialized) throw new InvalidOperationException("Configure scripts before first layout.");
        _scriptsDisabled = true;
    }

    /// <summary>Restores script execution for a trusted document before its first layout.</summary>
    public void EnableScripts()
    {
        Check();
        if (!_trusted) throw new InvalidOperationException("Untrusted documents cannot enable scripts.");
        if (Initialized) throw new InvalidOperationException("Configure scripts before first layout.");
        _scriptsDisabled = false;
    }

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
    internal bool WindowLoaded => _script?.WindowLoaded ?? ((_scriptsDisabled || !_trusted) && _dom.ParserComplete);
    internal bool HasPendingResources
    {
        get
        {
            if (!_dom.ParserComplete || _pendingParserScript != null || _script?.HasPendingScripts == true ||
                _hostRequests.Count != 0 || _hostCompletions.Count != 0 || _styleTransfers.Count != 0 ||
                _scheduleFonts || _scheduleBackgrounds || _dom.PendingImages != 0 || _unsent.Count != 0) return true;
            foreach (var frame in _children.Values)
                if (!frame.Invalid && (frame.Request != null || frame.Child?.HasPendingResources == true)) return true;
            return false;
        }
    }
    internal double? NextTaskDue => EarliestTask(_script?.NextTaskDue);

    // Child realms use the same monotonic timeline as their viewport. A
    // notification describes the entire changed subtree, including cancellation.
    private double? EarliestTask(double? due, HtmlDocument? changedChild = null, double? childDeadline = null)
    {
        if (_fontBlockDue is { } fontDue && (due == null || fontDue < due)) due = fontDue;
        foreach (var entry in _children.Values)
        {
            if (entry.Invalid || entry.Child is not { } child) continue;
            var next = child == changedChild ? childDeadline : child.NextTaskDue;
            if (next is { } childDue && (due is null || childDue < due)) due = childDue;
        }
        return due;
    }
    public DocumentMetrics Metrics => _layout?.Metrics(_frames) ?? default;
    public float ScrollX => _layout?.ScrollX ?? 0;
    public float ScrollY => _layout?.ScrollY ?? 0;
    internal bool UsePrimaryScrollbar { get; set; }
    public float ContentHeight { get { Check(); Tree.Ensure(true); return Tree.ContentHeight; } }
    public bool NeedsFrame => !_disposed && (_pending || _scheduleStyles || _scheduleFonts || _scheduleBackgrounds || _svgPlaying || _playingImages != 0 || _nextHtml != null || _unsent.Count != 0 ||
        _scheduleInsertedScripts || _hostCompletions.Count != 0 || _script?.HasFrameWork == true || _layout?.HasTransitions == true || ChildrenNeedFrame());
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
        _pending = true; // Reconcile resources suspended by a previous detach.
        RequestTask(_script?.NextTaskDue);
    }

    internal void Detach()
    {
        _layout?.CloseChoiceMenu();
        ReleaseInputPicker(true);
        _layout?.EndViewTransition();
        ReleaseScreen();
        _navigation = null;
        _nextHtml = null;
        ReleaseEmbedded();
        _taskNotify?.Invoke(null);
        _notify = null;
        _taskNotify = null;
        _clock = null;
        if (!_disposed && _frameRoot == 0) SuspendImages();
        SuspendStyles();
        SuspendBackgrounds();
        SuspendFonts();
        SuspendParserScriptRequest();
        _script?.CancelDynamicModuleGraphs();
        CancelHostRequests();
    }

    private void Request()
    {
        if (_updating) { if (_commitDrained) _queuedDuringCommit = true; return; }
        if (_pending) return;
        _pending = true;
        _notify?.Invoke();
    }

    private void RequestTask(double? due) => _taskNotify?.Invoke(EarliestTask(due));

    private bool TaskDueAt(double time) => NextTaskDue is { } due && due <= time;

    /// <summary>Establish the text engine and CSS viewport. Headless callers then advance and paint explicitly.</summary>
    public void Layout(TextEngine text, Size viewport) => Layout(text, viewport, 1);

    public void Layout(TextEngine text, Size viewport, float devicePixelRatio) =>
        LayoutCore(text, viewport, devicePixelRatio, false);

    // The mounted view always follows this with AdvanceFrame. Keep public Layout
    // synchronous, but avoid running the same layout, lazy image and child-frame
    // passes both before and after the frame's resource and script work.
    private bool _presentInitialFrame;
    internal void PrepareFrame(TextEngine text, Size viewport, float devicePixelRatio) =>
        LayoutCore(text, viewport, devicePixelRatio, true);

    private void LayoutCore(TextEngine text, Size viewport, float devicePixelRatio, bool mounted)
    {
        Check();
        if (!float.IsFinite(devicePixelRatio) || devicePixelRatio <= 0) throw new ArgumentOutOfRangeException(nameof(devicePixelRatio));
        ArgumentNullException.ThrowIfNull(text);
        if (!float.IsFinite(viewport.Width) || !float.IsFinite(viewport.Height) || viewport.Width <= 0 || viewport.Height <= 0)
            throw new ArgumentOutOfRangeException(nameof(viewport));
        if (_frameParent != null)
        {
            if (_layout == null)
            {
                _layout = new LayoutTree(_dom,text,_frameParent._canvas!,viewport,devicePixelRatio,_frameRoot)
                {
                    BuildSvg = (id, css) => SvgImage.Build(_dom, id, text, css, _animatedAttributes),
                    Published = _frameParent._canvas!.Published
                };
                _layout.Scrolled += ChildScrolled;
            }
            else if (_layout.Viewport != viewport || _layout.Dpr != devicePixelRatio)
                _layout.Resize(viewport,devicePixelRatio);
            _layout.SetMediaPreferences(_frameParent._reducedMotion, _frameParent._darkScheme, _frameParent._forcedColors);
            _layout.Ensure();
            return;
        }
        if (_layout != null)
        {
            if (_layout.Viewport != viewport || _layout.Dpr != devicePixelRatio)
            {
                UpdateTime(_clock?.Invoke() ?? PageTime);
                _layout.Resize(viewport, devicePixelRatio);
                _layout.SetMediaPreferences(_reducedMotion, _darkScheme, _forcedColors);
                ResizeImages();
                Request();
                RunScriptTurn("resize", static (script, page) =>
                {
                    script.UpdateMedia(page.Tree.Media);
                    script.DispatchInput("resize", -1);
                });
            }
            else ApplyMediaPreferences();
            if (mounted) return;
            ResumeParserScriptRequest();
            RefreshDetachedHover();
            _layout.Ensure();
            PromoteImages();
            UpdateBackgrounds();
            UpdateEmbedded(_embeddedText!);
            return;
        }
        try
        {
            // Embedded documents and stand-alone SVG images must not inherit
            // this document's web fonts or start requests under its policy.
            _embeddedText = text;
            if (_trusted)
                text = _documentText = new DefaultTextEngine(new DocumentFonts(this, text.Fonts), text.Shaper, text.DefaultFontFamilies);
            _canvas = new RetainedCanvas(text, id => { Tree.ChangedPixels(id); Request(); }) { Readback = _canvasReadback };
            UpdateTime(_clock?.Invoke() ?? PageTime);
            if (_refreshSheets) _dom.CollectStyleSheets();
            _canvas.Published = image => _published.Add(image);
            _layout = new LayoutTree(_dom, text, _canvas, viewport, devicePixelRatio)
            {
                BuildSvg = (id, css) => SvgImage.Build(_dom, id, text, css, _animatedAttributes),
                PaintEmbedded = PaintEmbedded,
                FontsChanged = _trusted ? RefreshWebFonts : null,
                FrameLayout = _trusted ? BlankLayout : null,
                Published = _canvas.Published
            };
            _layout.SetMediaPreferences(_reducedMotion, _darkScheme, _forcedColors);
            _dom.ImageDisconnected += DisconnectImage;
            _dom.Changed += OnChange;
            _dom.FormValueChanged += OnFormValueChanged;
            _dom.SelectorStateChanged += OnSelectorStateChanged;
            _dom.TargetChanged += OnTargetChanged;
            _dom.SelectionChanged += SelectionChanged;
            Tree.Scrolled += OnScroll;
            Tree.FocusChanged += OnFocusChanged;
            _dom.ResourceConnected += InitializeResource;
            if (_trusted) _dom.Attached += QueueHint;
            _dom.StyleLinkChanged += ChangeStyleLink;
            _dom.ScopeSheetsChanged += ChildSheetChanged;
            var resources = _dom.TakeInitialResources();
            // Start the first CSS transfers before compiling page bindings and
            // admitting image downloads. The host queues responses for a frame.
            _collectingInitialStyles = _trusted && !_scriptsDisabled;
            CollectStyleLinks();
            SendStyleRequests();
            foreach (int i in resources)
                if (_dom.Connected(i) && _dom.Tag(i) is "canvas" or "img" or "video") InitializeResource(i);
            if (_trusted && !_scriptsDisabled)
            {
                _script = new PageScript(_dom, Tree.Geometry, _canvas, Request, RequestTask, Tree.Media, Tree,
                    Activate, StartScriptFetch, NavigateFragment, Back, Forward, () => LocationHash, () => HistoryLength,
                    CancelHostRequest, RequestNavigation, Channels, BrowserEnvironment, MaximumTimers, RequestPicker, _inlineModules,
                    () => _webGlRequested = true, _dom.InlineImportMaps, writeHistory: WriteHistory, traverseHistory: TraverseHistory,
                    documentWindow: OpenPictureDocument, openWindow: RequestPopup, closeWindow: () => CloseRequested?.Invoke());
                _script.SynchronousRequestsEnabled = _requestHandler != null && _synchronousRequestHandler != null;
                BindScriptFonts(_script);
                _script.OnError = (source, error) =>
                {
                    ReportScriptError(source, error);
                };
                _dom.DisclosureChanged += _script.QueueToggle;
                if (_channels?.Media != null)
                {
                    _dom.Attached += MediaAttached;
                    foreach (int i in resources)
                        if (_dom.Tag(i) is "video" or "audio") _script.QueueMedia(i);
                }
                _collectingInitialStyles = false;
                _script.PendingStyleLinks = BlockingStyleLinks;
                if (_initialStyleErrors != null)
                {
                    foreach (int id in _initialStyleErrors) _script.FrameEvent(id, false);
                    _initialStyleErrors = null;
                }
                UpdateTime(_clock?.Invoke() ?? PageTime);
                RunParserScripts();
            }
            else
            {
                // A trusted parser pauses at script nodes. A host that explicitly disables
                // scripts must still release those parser barriers without creating a realm.
                if (_trusted)
                    for (int i = 0; i < _dom.Scripts.Count; i++) _dom.ContinueAfterScript();
            }
            DeliverResourceHints();
            SendStyleRequests();
            SendImageRequests();
            SampleSvg();
            Tree.Ensure();
            SendFontRequests();
            PromoteImages();
            UpdateBackgrounds();
            SendImageRequests();
            UpdateEmbedded(_embeddedText);
            _canvas.Commit();
            Tree.CommitViewTransition(PageTime);
            CollectImages();
            _parserNetworkArmed = true;
            QueueParserLifecycle();
            _presentInitialFrame = mounted && _dom.Body > 0 && Tree.ContentHeight > 0 &&
                (_script?.HasFrameWork == true || _pendingParserScript != null || _hostCompletions.Count != 0);
        }
        catch { Dispose(); throw; }
    }

    private void CollectStyleLinks()
    {
        foreach (int id in _dom.DocumentLinks()) ChangeStyleLink(id);
    }

    private void MediaAttached(int id) => _script?.QueueMedia(id);

    private void InitializeResource(int id)
    {
        if (_dom.IsSvg(id)) return;
        if (_dom.Tag(id) == "script") PrepareInsertedScript(id);
        else if (_dom.Tag(id) == "canvas") ResizeCanvas(id);
        else UpdateSource(id);
    }

    private void OnChange(int id, DomChange change, string? name)
    {
        if (name == "href" && _dom.Tag(id) == "base")
        {
            _styleBaseRevision = -1;
            if (_allowStyleResources) Tree.BackgroundsChanged = true;
        }
        if (_hintTarget > 0 && (name is "href" or "title" || change == DomChange.Children && _linkHint.Length != 0))
            UpdateLinkHint(_dom.ComposedConnected(_hintTarget) ? _hintTarget : -1, refresh: true);
        if (_pickerRequest is { } picker && (change == DomChange.Children || id == picker.Control || name == "disabled") &&
            !IsInputPickerCurrent(picker)) ReleaseInputPicker(true);
        ChildChanged(id,change,name);
        if (_channels?.Media != null && (name is "src" or "preload" or "autoplay" or "controls" or "loop" or "muted" ||
            change == DomChange.Children && _dom.Tag(id) is "video" or "audio")) _script?.QueueMedia(id);
        if (ResourceHintRequested != null)
            QueueHint(change == DomChange.Text ? _dom.Parent(id) : id);
        int owner = change == DomChange.Text ? _dom.Parent(id) : id;
        if (TitleChanged != null && change != DomChange.Attribute && _dom.Tag(owner) is "title" or "head" or "html")
            TitleChanged(Title);
        if (_dom.Tag(owner) == "script")
        {
            if (change == DomChange.Attribute && name == "src") ParserScriptSourceChanged(owner);
            if (change != DomChange.Attribute || name is "src" or "type" or "language" or "nomodule")
                PrepareInsertedScript(owner);
        }
        if (change == DomChange.Attribute && name is "type" or "readonly" && id == Tree.Focused)
            SetTextControl(id, id, id);
        // Images created with new Image() are intentionally detached while their
        // source is assigned. They still load and must be able to queue load/error.
        if (change == DomChange.Attribute && _dom.Tag(id) == "img" && name is "src" or "srcset" or "sizes" or "loading")
            UpdateSource(id);
        if(_dom.HasSvgAnimations && (change==DomChange.Children || _dom.IsSvg(id))) _svgDirty=true;
        if (name == "loading" && _dom.Tag(id) == "iframe") _embeddedDirty = true;
        if(change==DomChange.Children || name is "src" or "srcdoc" or "sandbox")
        {
            InvalidateFrames(id,name);
            int changedSource = name=="src" ? id : -1;
            if (change == DomChange.Children && _dom.Tag(id) is "video" or "audio" && _dom.Attribute(id,"src")==null)
                changedSource=id;
            if (name=="src" && _dom.Tag(id)=="source" && _dom.Parent(id) is >=0 and var parent && _dom.Attribute(parent,"src")==null)
                changedSource=parent;
            _channels?.RemoveDisconnected(changedSource);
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
            if (_dom.Tag(id) == "video" && name == "poster") UpdateSource(id);
        }
        Request();
    }

    private void ReportScriptError(string source, Exception error)
    {
        try { ScriptError?.Invoke(source, error); }
        catch { /* Diagnostic callbacks cannot stop document parsing or task delivery. */ }
    }

    private void OnSelectorStateChanged(int id, DomTree.SelectorState state)
    {
        if (_dom.ComposedConnected(id)) Request();
    }

    private void OnTargetChanged(int previous, int current) => Request();

    private void ResizeCanvas(int id)
    {
        int Read(string name, int fallback) => int.TryParse(_dom.Attribute(id, name), NumberStyles.None,
            CultureInfo.InvariantCulture, out int n) ? n : fallback;
        int width = Read("width", 300), height = Read("height", 150);
        if (width > 8192 || height > 8192 || (long)width * height > PageCanvas.MaxCanvasPixels)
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
        int id = _frameRoot == 0 ? _dom.ById(elementId) : _dom.ScopedId(_frameRoot,elementId);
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
    /// <summary>Fills an editable text control using a value supplied by the host's autofill service.</summary>
    public bool TryAutofill(string elementId, string value)
    {
        Check();
        ArgumentNullException.ThrowIfNull(value);
        int id = _dom.ById(elementId);
        if (id <= 0 || !_dom.IsEditable(id) || value.Length > 1_048_576) return false;
        string? preference = _dom.Attribute(id, "autocomplete") ?? _dom.Attribute(_dom.FormOwner(id), "autocomplete");
        if (string.Equals(preference, "off", StringComparison.OrdinalIgnoreCase)) return false;
        _dom.SetScriptValue(id, value);
        _dom.SetSelectorState(id, DomTree.SelectorState.Autofill, _dom.FormValue(id).Length > 0);
        Request();
        return true;
    }
    public Rect GetBoundingClientRect(string elementId) { Check(); return Tree.Geometry(Find(elementId)); }
    public void ScrollTo(float y)
    {
        Check();
        Tree.Scroll(y);
    }

    private void OnFocusChanged(int previous, int next)
    {
        if (Tree.ChoiceMenuOwner != next) Tree.CloseChoiceMenu();
        SetTextControl(next, previous, next);
        Request();
    }

    private void OnScroll(int id)
    {
        Tree.CloseChoiceMenu();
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
        if (PickChoice(local)) return;
        int hit = Tree.HitTest(local);
        if (hit > 0 && _dom.CanDisable(hit) && _dom.Disabled(hit)) return;
        if (Tree.PressScrollBar(hit, local).HasValue) return;
        if (_children.TryGetValue(hit, out var frame) && !frame.Invalid &&
            frame.Child is { Initialized: true, _frameRoot: 0 } child && Tree.TryFramePoint(hit, local, out var framePoint))
        {
            _cancelledMouseDown = false;
            child.Click(framePoint, pointer with { X = framePoint.X, Y = framePoint.Y });
            return;
        }
        if (_frameParent?._pictureDocument == this && hit > 0 && _dom.DocumentOwner(hit) == _frameRoot)
        {
            _frameParent._script?.DispatchPointer("click", hit, pointer);
            return;
        }
        UpdateTime(_clock?.Invoke() ?? PageTime);
        _dom.SetKeyboardFocus(false);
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
        if (_dom.ComposedConnected(hit) && _dom.Tag(hit) is "select" or "input")
        {
            if (Tree.IsDropdown(hit) || _script == null && Tree.SuggestionList(hit) >= 0)
                ShowChoices(hit);
            else if (Tree.ChangeChoice(hit, local)) ChoiceChanged(hit);
        }
        if (fallback && _dom.Connected(hit) && _dom.HasDefaultSummary(hit))
            _dom.SetAttribute(hit, "open", _dom.Attribute(hit, "open") == null ? "" : null);
    }

    internal bool Wheel(Point local, float deltaY, float deltaX = 0, bool pages = false, int modifiers = 0)
    {
        Check();
        if (!Initialized) return false;
        if (Tree.ChoiceMenuContains(local))
        {
            Tree.ScrollChoiceMenu(deltaY, pages);
            Request();
            return true;
        }
        var script = _script;
        bool dispatch = script != null && (script.HasWheelListeners || _dom.HasInlineWheel);
        int hit = Tree.HitTest(local, wheelScrollOnly: !dispatch);
        if (hit < 0) return false;
        UpdateTime(_clock?.Invoke() ?? PageTime);
        if (dispatch && !script!.DispatchPointer("wheel", hit, new PagePointer(local.X, local.Y,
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
        if (_presentInitialFrame)
        {
            // The initial Layout already produced a complete frame. Present it
            // before running rAF, network completion callbacks and load events.
            _presentInitialFrame = false;
            _pending = true;
            _frames++;
            return;
        }
        if (_frameRoot != 0)
        {
            Tree.AdvanceTransitions(PageTime);
            Tree.Ensure();
            _frames++;
            _pending = false;
            return;
        }
        ApplyMediaPreferences();
        SendStyleRequests();
        DeliverResourceHints();
        if (_parserNetworkArmed) ResumeParserScriptRequest();
        DrainHostCompletions();
        if (_fontBlockDue <= PageTime) ReleaseFontBlocks();
        SendStyleRequests();
        SendFontRequests();
        SendImageRequests();
        RunScriptTurn("fetch", static (script, _) => script.DeliverFetchCompletions());
        bool imageChanged = SampleImages();
        bool svgChanged = SampleSvg();
        if (imageChanged || svgChanged || _scheduleBackgrounds || ChildrenNeedFrame()) _pending=true;
        if (Tree.AdvanceTransitions(PageTime)) _pending = true;
        bool runScript = _script is { } script &&
            (script.HasFrameWork || script.NextTaskDue is { } due && due <= PageTime);
        if (!_pending && !runScript) return;
        _updating = true;
        _commitDrained = false;
        _queuedDuringCommit = false;
        try
        {
            if (runScript) RunScriptTurn("frame", static (runtime, page) => runtime.RunFrame(page.PageTime));
            DrainDeferredScripts();
            QueueParserLifecycle();
            RefreshDetachedHover();
            Tree.Ensure();
            PromoteImages();
            UpdateBackgrounds();
            if (_embeddedText!=null) UpdateEmbedded(_embeddedText);
            RunScriptTurn("layout", static (runtime, page) => runtime.AfterLayout(page.Tree));
            _commitDrained = true;
            if (_deferredWakePending)
            {
                _deferredWakePending = false;
                Request();
            }
            _canvas!.Commit();
            Tree.CommitViewTransition(PageTime);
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
        CookieWriteRequested = null;
        InputPickerOpening = null;
        InputPickerRequested = null;
        DisposeParserScripts();
        if (_frameRoot != 0)
        {
            if (_layout != null) _layout.Scrolled -= ChildScrolled;
            _layout?.ClearTransitions();
            _layout?.ClearImages();
            return;
        }
        _dom.AbandonParser();
        _fontAssets.Clear();
        _fontFaces.Clear();
        _documentText?.ClearCaches();
        _dom.Changed -= OnChange;
        _dom.ResourceConnected -= InitializeResource;
        _dom.Attached -= QueueHint;
        _dom.Attached -= MediaAttached;
        ResourceHintRequested = null;
        _pendingHints.Clear();
        _sentHints.Clear();
        _dom.ImageDisconnected -= DisconnectImage;
        _dom.StyleLinkChanged -= ChangeStyleLink;
        _dom.ScopeSheetsChanged -= ChildSheetChanged;
        _dom.FormValueChanged -= OnFormValueChanged;
        _dom.SelectorStateChanged -= OnSelectorStateChanged;
        _dom.TargetChanged -= OnTargetChanged;
        _dom.SelectionChanged -= SelectionChanged;
        if (_layout != null)
        {
            _layout.ClearTransitions();
            _layout.Scrolled -= OnScroll;
            _layout.FocusChanged -= OnFocusChanged;
        }
        LinkRequested = null;
        LinkHintChanged = null;
        ScriptError = null;
        NavigationRequested = null;
        PopupRequested = null;
        NamedPopupRequested = null;
        CloseRequested = null;
        TitleChanged = null;
        HostRequestCompleted = null;
        HostRequestFailed = null;
        _requestHandler = null;
        _synchronousRequestHandler = null;
        if (_script != null) _dom.DisclosureChanged -= _script.QueueToggle;
        _script?.Dispose();
        _canvas?.Dispose();
        _canvasReadback = null;
        DisposeImages();
    }
}
