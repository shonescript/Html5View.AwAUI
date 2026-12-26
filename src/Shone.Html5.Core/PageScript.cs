using System.Diagnostics;
using AwAUI;
using Jaunt;

namespace Shone.Html5;

// One owner, one trusted page, one realm. External modules use bounded page-owned host requests.
internal sealed partial class PageScript : IDisposable
{
    private const int MaxFrames = 4096;
    private const long WorkLimit = 20_000_000;
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan CompileDeadline = TimeSpan.FromSeconds(5);
    private static readonly JsCompileOptions CompileOptions = new()
    {
        // Hydration bundles can be several MiB and contain hundreds of thousands
        // of nodes. Keep parsing finite while leaving execution budgets separate.
        Timeout = CompileDeadline, MaxSourceLength = 16 * 1024 * 1024, MaxNodes = 4_194_304, MaxNestingDepth = 512
    };
    // The built-in bindings are a fixed assembly constant. Page sources use the
    // bounded options above, while bootstrap code keeps its smaller fixed budget.
    private static readonly JsScript Bindings = JsCompiler.CompileScript(Bootstrap, new JsCompileOptions
    {
        Timeout = Deadline, MaxSourceLength = Bootstrap.Length, MaxNodes = 256 * 1024, MaxNestingDepth = 128
    });

    private readonly int _owner = Environment.CurrentManagedThreadId;
    private Action? _requestFrame;
    private Action<double?>? _requestTask;
    private Func<string, string>? _environment;
    private JsEngine? _engine;
    private JsFunction? _dispatch, _receiveRoot, _publishNames;
    private int _publishedRoots;
    private JsValue _window;
    private readonly PageTasks _tasks;
    private double _now;
    private string? _lastSource;
    private JsScript? _lastScript;
    private Exception? _reported;
    private string? _reportedSource;
    private string? _rejection;
    private string? _operation;
    private long _operationId, _turnBytes;
    internal string? LimitContext { get; private set; }
    internal Action<string, Exception>? OnError { get; set; }
    private bool _running;
    private string _hashOld = "", _hashNew = "";
    private long _start, _work;
    private int _handle;
    private List<(int Handle, JsFunction? Callback)> _pending = [];
    private List<(int Handle, JsFunction? Callback)> _snapshot = [];

    internal PageScript(DomTree dom, Func<int, Rect> geometry, PageCanvas canvas, Action requestFrame,
        Action<double?>? requestTask, MediaViewport viewport,
        LayoutTree layout, Action<int> activate,
        Func<string, string, ReadOnlyMemory<byte>, HtmlHostHeader[], HtmlFetchOptions, Action<HtmlHostResponse?, Exception?>, HtmlHostRequestToken?>? fetchRequest = null,
        Func<string, bool>? navigateFragment = null, Func<bool>? historyBack = null,
        Func<bool>? historyForward = null, Func<string>? locationHash = null, Func<int>? historyLength = null,
        Func<HtmlHostRequestToken, bool>? cancelFetch = null,
        Action<string, string, string, bool>? navigate = null, PageChannels? channels = null,
        Func<string, string>? environment = null, int timerLimit = PageTasks.Capacity, Func<int, bool>? picker = null,
        bool inlineModules = false, Action? webGlRequested = null, IReadOnlyList<string>? importMaps = null,
        Func<string, bool, bool>? writeHistory = null, Func<int, bool>? traverseHistory = null,
        Func<int,int,int,bool>? documentWindow = null, Func<string, bool>? openWindow = null)
    {
        _tasks = new(timerLimit);
        _modules = new();
        _moduleResolver = new PageModuleResolver(this);
        _imageDom = dom;
        _startFetch = fetchRequest;
        _cancelFetch = cancelFetch;
        _requestFrame = requestFrame;
        _requestTask = requestTask;
        _environment = environment;
        InitializeImportMaps(importMaps);
        var engine = _engine = new JsEngine(new JsEngineOptions
        {
            TimeZone = TimeZoneInfo.Local,
            ModuleResolver = _moduleResolver,
            CompileOptions = CompileOptions,
            Limits = new JsLimits
            {
                Timeout = Deadline, MaxInstructions = WorkLimit, MaxStackDepth = 512,
                // Jaunt counts cumulative allocations, including objects already
                // collected between turns. Keep a finite lifetime cap for feeds.
                MaxPendingJobs = 4096, MaxTrackedBytes = 2L * 1024 * 1024 * 1024, MaxStringLength = 8 * 1024 * 1024
            },
            UnhandledRejection = e => _rejection ??= e.Reason
        });
        engine.SetDynamicModuleResolver((IJsDynamicModuleResolver)_moduleResolver!);
        try
        {
            engine.SetFunction<string, int>("__page_byId", dom.ById);
            BindTree(engine, dom);
            BindInsertedScripts(engine, dom);
            BindXPath(engine, dom);
            engine.SetFunction<int,int,int,bool>("__page_documentWindow", (id,w,h) => documentWindow?.Invoke(id,w,h) == true);
            BindDocuments(engine, dom);
            engine.SetFunction<JsValue>("__page_namesHook", callback => _publishNames = JsFunction.FromValue(engine, callback));
            engine.SetFunction("__page_newNames",(ref JsCallContext c) =>
            {
                if (!dom.HasWindowKeys) return default;
                var (added, removed, reset, frames) = dom.TakeWindowKeys();
                return c.CreateArray([
                    c.CreateArray(Array.ConvertAll(added, static s => (JsValue)s)),
                    c.CreateArray(Array.ConvertAll(removed, static s => (JsValue)s)),
                    reset, frames]);
            });
            BindLanguage(engine);
            engine.SetFunction("__page_moduleDone", ModuleDone);
            engine.SetFunction<JsValue>("__page_importHook", callback => _importInline = JsFunction.FromValue(engine, callback));
            engine.SetFunction<string>("__page_blobRealm", () => Guid.NewGuid().ToString("N"));
            BindBlobUrls(engine);
            BindBinary(engine);
            engine.SetFunction("__page_random", (ref JsCallContext c) =>
            {
                int count = c.GetInt32(0);
                if ((uint)count > 65536) throw c.TypeError("Invalid random byte count.");
                var bytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(count);
                var values = new JsValue[count];
                for (int i = 0; i < count; i++) values[i] = (int)bytes[i];
                return c.CreateArray(values);
            });
            engine.SetFunction<string, string>("__page_environment", key => environment?.Invoke(key) ?? "");
            engine.SetFunction<int, bool>("__page_picker", id => picker?.Invoke(id) == true);
            engine.SetFunction("__page_takePicker", TakePickerResult);
            engine.SetFunction("__page_webgl", (ref JsCallContext c) =>
            {
                webGlRequested?.Invoke();
                return default;
            });
            BindChannels(engine, channels);
            BindInteraction(engine, dom, layout, activate);
            engine.SetFunction<double>("__page_now", () => _now);
            long origin = Stopwatch.GetTimestamp();
            BindPaintTiming(engine, layout, origin);
            BindViewTransitions(engine, layout);
            engine.SetFunction<double>("__page_elapsed", () => Stopwatch.GetElapsedTime(origin).TotalMilliseconds);
            var easing = new Dictionary<string,CssEasing>(StringComparer.Ordinal);
            bool ResolveEase(string text)
            {
                if (easing.ContainsKey(text)) return true;
                if (!CssEasing.Parse(text,out var curve)) return false;
                if (easing.Count >= 256) easing.Clear();
                easing[text] = curve;
                return true;
            }
            engine.SetFunction<string,bool>("__page_validEase",ResolveEase);
            engine.SetFunction<string,float,float>("__page_ease",(name,t)=>ResolveEase(name)?easing[name].Evaluate(t):t);
            engine.SetFunction<int>("__page_registerControl",dom.RegisterControl);
            engine.SetFunction<int,bool>("__page_indeterminate",dom.Indeterminate);
            engine.SetFunction("__page_selectorState",(ref JsCallContext c) =>
            {
                dom.SetSelectorState(c.GetInt32(0), c.GetString(1)!, c.GetBoolean(2));
                return default;
            });
            engine.SetFunction("__page_customState",(ref JsCallContext c) =>
            {
                dom.SetCustomState(c.GetInt32(0), c.GetString(1)!, c.GetBoolean(2));
                return default;
            });
            engine.SetFunction<int,int,int>("__page_attachShadow",(id,flags)=>dom.AttachShadow(id,(DomTree.ShadowOptions)flags));
            engine.SetFunction<int,int>("__page_shadowFlags",id=>(int)dom.ShadowFlags(id));
            engine.SetFunction<int,bool>("__page_canHostShadow",dom.CanHostShadow);
            engine.SetFunction<int>("__page_currentScript", () => dom.CurrentScript);
            engine.SetFunction<string>("__page_write", dom.WriteMarkup);
            engine.SetFunction<JsValue>("__page_receiveRoot", callback => _receiveRoot = JsFunction.FromValue(engine, callback));
            engine.SetFunction<int,int>("__page_assignedSlot",dom.AssignedSlot);
            engine.SetFunction<int, double>("__page_slotVersion", dom.SlotVersion);
            engine.SetFunction("__page_assignedNodes", (ref JsCallContext c) =>
                HandleArray(ref c, dom.AssignedNodes(c.GetInt32(0))));
            engine.SetFunction<string,bool>("__page_validTransform", layout.ValidTransform);
            engine.SetFunction("__page_webEffect", (ref JsCallContext c) =>
            {
                layout.WebEffect(c.GetInt32(0), (float)c.GetNumber(1), c.GetString(2)!, c.GetString(3)!, (float)c.GetNumber(4), (float)c.GetNumber(5));
                requestFrame();
                return default;
            });
            engine.SetFunction("__page_navigate", (ref JsCallContext c) =>
            {
                navigate?.Invoke(c.GetString(0)!, c.GetString(1)!, c.GetString(2)!, c[3].AsBoolean());
                return default;
            });
            engine.SetFunction<string, bool>("__page_openWindow", url => openWindow?.Invoke(url) == true);
            BindImages(engine, dom);
            BindTables(engine, dom);
            engine.SetFunction<string, bool>("__page_navigateFragment", fragment => navigateFragment?.Invoke(fragment) == true);
            engine.SetFunction<bool>("__page_historyBack", () => historyBack?.Invoke() == true);
            engine.SetFunction<bool>("__page_historyForward", () => historyForward?.Invoke() == true);
            engine.SetFunction<string>("__page_locationHash", () => locationHash?.Invoke() ?? "");
            engine.SetFunction<int>("__page_historyLength", () => historyLength?.Invoke() ?? 1);
            engine.SetFunction<string, bool, bool>("__page_writeHistory", (url, replace) => writeHistory?.Invoke(url, replace) == true);
            engine.SetFunction<int, bool>("__page_traverseHistory", delta => traverseHistory?.Invoke(delta) == true);
            engine.SetFunction<string>("__page_hashOld", () => _hashOld);
            engine.SetFunction<string>("__page_hashNew", () => _hashNew);
            engine.SetFunction<double>("__page_abortFetch", generation =>
            {
                if (_fetches.Remove((long)generation, out var state)) cancelFetch?.Invoke(state.Token);
            });
            engine.SetFunction("__page_responseHeaders", (ref JsCallContext c) =>
            {
                var pairs = new JsValue[_responseHeaders.Length];
                for (int i = 0; i < pairs.Length; i++) pairs[i] = c.CreateArray([_responseHeaders[i].Name, _responseHeaders[i].Value]);
                return c.CreateArray(pairs);
            });
            engine.SetFunction("__page_beacon", SendBeacon);
            engine.SetFunction("__page_fetch", (ref JsCallContext c) =>
            {
                if (c.ArgumentCount != 10 || !c[4].IsFunction || !c[5].IsFunction)
                    throw c.TypeError("Invalid fetch request.");
                var pairs = c[3];
                var countValue = c.GetOwnDataProperty(pairs, "length");
                if (!countValue.IsNumber || countValue.AsNumber() is < 0 or > 32) throw c.TypeError("Invalid request headers.");
                var headers = new HtmlHostHeader[(int)countValue.AsNumber()];
                for (int i = 0; i < headers.Length; i++)
                {
                    var pair = c.GetOwnDataProperty(pairs, i.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    var name = c.GetOwnDataProperty(pair, "0");
                    var value = c.GetOwnDataProperty(pair, "1");
                    if (!name.IsString || !value.IsString) throw c.TypeError("Invalid request header pair.");
                    headers[i] = new HtmlHostHeader(name.AsString(), value.AsString());
                }
                return (double)QueueFetchRequest(c.GetString(0)!, c.GetString(1)!, ReadRequestBytes(ref c), headers,
                    new HtmlFetchOptions(c.GetString(6) == "same-origin", c.GetString(7) == "error", c.GetString(8)!, c.GetString(9)!, true),
                    JsFunction.FromValue(engine, c[4]), JsFunction.FromValue(engine, c[5]));
            });
            engine.SetFunction<string, int>("__page_element", dom.CreateElement);
            engine.SetFunction<string, int>("__page_textNode", dom.CreateText);
            engine.SetFunction<int, int>("__page_parent", dom.Parent);
            engine.SetFunction<int, int>("__page_first", dom.FirstChild);
            engine.SetFunction<int, int>("__page_next", dom.NextSibling);
            engine.SetFunction<int, int>("__page_previous", dom.PreviousSibling);
            engine.SetFunction<int, string>("__page_tag", dom.Tag);
            engine.SetFunction<int, bool>("__page_connected", dom.InDocumentTree);
            engine.SetFunction<int, string>("__page_text", dom.TextContent);
            engine.SetFunction<int, string>("__page_formValue", dom.ScriptValue);
            engine.SetFunction<int, string>("__page_inputType", dom.InputType);
            engine.SetFunction<int, int>("__page_inputRevision", dom.InputRevision);
            engine.SetFunction<string, string, double>("__page_inputNumber", HtmlInputValue.Number);
            engine.SetFunction<string, double, string>("__page_inputFormat", HtmlInputValue.Format);
            engine.SetFunction<int, bool>("__page_badNumber", id => dom.FormValue(id).Length != 0 && dom.ScriptValue(id).Length == 0);
            engine.SetFunction<int, bool>("__page_disabled", dom.Disabled);
            engine.SetFunction<int, bool>("__page_checked", dom.Checked);
            engine.SetFunction<int, bool>("__page_selectionDirty", dom.SelectionDirty);
            engine.SetFunction<int, bool, JsValue>("__page_setChecked", (id, value) => { dom.SetChecked(id, value); return default; });
            engine.SetFunction<int, string, JsValue>("__page_setFormValue", (id, value) =>
            {
                dom.SetScriptValue(id, value);
                return default;
            });
            engine.SetFunction<int, string>("__page_formDefaultValue", dom.FormDefaultValue);
            engine.SetFunction<int, string, JsValue>("__page_setFormDefaultValue", (id, value) => { dom.SetFormDefaultValue(id, value); return default; });
            engine.SetFunction<int, JsValue>("__page_resetForm", id => { dom.ResetForm(id); return default; });
            engine.SetFunction<int, int>("__page_formSelectionStart", id => dom.FormSelection(id).Start);
            engine.SetFunction<int, int>("__page_formSelectionEnd", id => dom.FormSelection(id).End);
            engine.SetFunction<int, int, int, JsValue>("__page_setFormSelection", (id, start, end) =>
            {
                dom.SetFormSelection(id, start, end);
                if (layout.Focused == id)
                {
                    layout.ChangedPixels(id);
                    requestFrame();
                }
                return default;
            });
            engine.SetFunction("__page_setText", (ref JsCallContext c) =>
            {
                dom.SetText(c.GetInt32(0), c.GetString(1)!);
                return RunInsertedScripts(ref c);
            });
            engine.SetFunction("__page_append", (ref JsCallContext c) =>
            {
                dom.Append(c.GetInt32(0), c.GetInt32(1));
                return RunInsertedScripts(ref c);
            });
            engine.SetFunction("__page_insert", (ref JsCallContext c) =>
            {
                dom.InsertBefore(c.GetInt32(0), c.GetInt32(1), c.GetInt32(2));
                return RunInsertedScripts(ref c);
            });
            engine.SetFunction<int>("__page_remove", dom.Remove);
            engine.SetFunction<int, string, string?>("__page_attr", dom.Attribute);
            engine.SetFunction("__page_setAttr", (ref JsCallContext c) =>
            {
                dom.SetAttribute(c.GetInt32(0), c.GetString(1)!, c.GetString(2));
                return RunInsertedScripts(ref c);
            });
            BindStyles(engine, dom, layout);
            engine.SetFunction<int, int, string>("__page_styleName", (id, index) =>
            {
                var names = CssCascade.InlineNames(dom.Attribute(id, "style"));
                return index < 0 ? names.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) :
                    index < names.Length ? names[index] : "";
            });
            engine.SetFunction<int, string, string>("__page_style", (id, name) =>
                CssCascade.GetProperty(dom.Attribute(id, "style"), name) ?? "");
            engine.SetFunction<int, string, string>("__page_priority", (id, name) =>
            {
                CssCascade.GetProperty(dom.Attribute(id, "style"), name, out bool important);
                return important ? "important" : "";
            });
            engine.SetFunction<int, string, string?, JsValue>("__page_setStyle", (id, name, value) =>
            {
                dom.SetAttribute(id, "style", CssCascade.SetProperty(dom.Attribute(id, "style"), name, value));
                return default;
            });
            engine.SetFunction<int, float>("__page_width", id => MathF.Floor(geometry(id).Width + .5f));
            engine.SetFunction<int, float>("__page_height", id => MathF.Floor(geometry(id).Height + .5f));
            engine.SetFunction("__page_rect", (ref JsCallContext c) =>
            {
                var r = geometry(c.GetInt32(0));
                var result = c.CreateObject();
                c.SetProperty(result, "x", r.X);
                c.SetProperty(result, "y", r.Y);
                c.SetProperty(result, "width", r.Width);
                c.SetProperty(result, "height", r.Height);
                c.SetProperty(result, "left", r.X);
                c.SetProperty(result, "top", r.Y);
                c.SetProperty(result, "right", r.X + r.Width);
                c.SetProperty(result, "bottom", r.Y + r.Height);
                return result;
            });
            engine.SetFunction<float>("__page_scrollY", () => layout.ScrollY);
            engine.SetFunction<float>("__page_scrollX", () => layout.ScrollX);
            engine.SetFunction("__page_scroll", (ref JsCallContext c) =>
            {
                layout.Scroll((float)c.GetNumber(0), (float)c.GetNumber(1));
                return default;
            });
            engine.SetFunction<JsValue, int>("__page_request", Request);
            engine.SetFunction<int>("__page_cancel", Cancel);
            engine.SetFunction<JsValue, int, int>("__page_timeout", (callback, delay) => ScheduleTimer(callback, delay, false));
            engine.SetFunction<JsValue, int, int>("__page_interval", (callback, delay) => ScheduleTimer(callback, delay, true));
            engine.SetFunction<int>("__page_clearTimer", id => ClearTimer(id));
            engine.SetFunction<JsValue, int, int>("__page_internalTask", (callback, delay) => ScheduleTimer(callback, delay, false, true));
            engine.SetFunction<int>("__page_clearInternalTask", id => ClearTimer(id, true));
            engine.SetFunction<JsValue, int, int, int>("__page_schedulerTask", (callback, delay, priority) =>
                ScheduleTimer(callback, delay, false, true, Math.Clamp(priority, 0, 2)));
            engine.SetFunction<JsValue>("__page_report", value => _reported ??= JsException.FromThrownValue(value));
            engine.SetFunction<JsValue>("__page_reportJob", value =>
            {
                if (_reported != null) return;
                _reported = JsException.FromThrownValue(value);
                _reportedSource = "queueMicrotask";
            });
            BindCanvas(engine, canvas, dom);
            BindPaintWorklet(engine);
            BindMedia(engine, viewport);
            BindObservers(engine, dom);
            BindIndexedDb(engine);
            _dispatch = JsFunction.FromValue(engine, engine.Evaluate(Bindings));
            _window = engine.GetGlobal("window");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal static JsScript CompileClassic(string source, string? origin, CancellationToken cancellation = default) =>
        JsCompiler.CompileScript(source, origin == null ? CompileOptions : new JsCompileOptions
        {
            SourceName = origin, Timeout = CompileOptions.Timeout, MaxSourceLength = CompileOptions.MaxSourceLength,
            MaxNodes = CompileOptions.MaxNodes, MaxNestingDepth = CompileOptions.MaxNestingDepth
        }, cancellation);

    internal void Evaluate(string source, string? origin = null, int scriptElement = -1, JsScript? prepared = null,
        Exception? preparationError = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        var engine = Enter();
        try
        {
            // Publish parser-created roots, named properties and pending DOM
            // reactions in Enter before surfacing an off-thread compile error.
            if (preparationError != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(preparationError);
            // A repeated host driver (for example advance()) need not be parsed every frame.
            if (_lastSource != source || _lastScript?.SourceName != (origin ?? CompileOptions.SourceName))
            {
                _lastScript = prepared ?? CompileClassic(source, origin);
                _lastSource = source;
            }
            try
            {
                if (scriptElement < 0) engine.Evaluate(_lastScript!);
                else
                {
                    // document.currentScript must be null while a parser fetch is
                    // pending and again when promise jobs run after evaluation.
                    using var execution = engine.BeginExecution();
                    int previous = _imageDom.CurrentScript;
                    _imageDom.SetCurrentScript(scriptElement);
                    try { execution.Evaluate(_lastScript!); }
                    finally { _imageDom.SetCurrentScript(previous); }
                    execution.Complete();
                }
            }
            catch (JsException error)
            {
                if (!TryDescribeNonCallable(source, error, out var description)) throw;
                OnError?.Invoke(origin ?? "script", new InvalidOperationException(description, error));
                return;
            }
            Checkpoint(engine);
            ReportErrors(origin);
        }
        finally { Exit(engine); }
    }

    private static bool TryDescribeNonCallable(string source, JsException error, out string description)
    {
        description = "";
        if (error.Name != "TypeError" || !error.ErrorMessage.Contains("not a function", StringComparison.OrdinalIgnoreCase)) return false;
        int line = 0, column = 0;
        foreach (var frame in error.JsStackTrace.Split('\n'))
        {
            var value = frame.AsSpan().Trim();
            int close = value.LastIndexOf(')');
            if (close >= 0) value = value[..close];
            int last = value.LastIndexOf(':');
            if (last <= 0 || !int.TryParse(value[(last + 1)..], out column)) continue;
            int previous = value[..last].LastIndexOf(':');
            if (previous <= 0 || !int.TryParse(value[(previous + 1)..last], out line)) continue;
            break;
        }
        if (line <= 0 || column <= 0) return false;
        int start = 0;
        for (int current = 1; current < line; current++)
        {
            int newline = source.IndexOf('\n', start);
            if (newline < 0) return false;
            start = newline + 1;
        }
        int end = source.IndexOf('\n', start);
        if (end < 0) end = source.Length;
        var text = source.AsSpan(start, end - start);
        int cursor = column - 1;
        if ((uint)cursor >= (uint)text.Length || !IdentifierStart(text[cursor])) return false;
        int nameStart = cursor;
        cursor++;
        while (cursor < text.Length && IdentifierPart(text[cursor])) cursor++;
        while (true)
        {
            int dot = cursor;
            while (dot < text.Length && char.IsWhiteSpace(text[dot])) dot++;
            if (dot >= text.Length || text[dot] != '.') break;
            dot++;
            while (dot < text.Length && char.IsWhiteSpace(text[dot])) dot++;
            if (dot >= text.Length || !IdentifierStart(text[dot])) return false;
            cursor = dot + 1;
            while (cursor < text.Length && IdentifierPart(text[cursor])) cursor++;
        }
        int call = cursor;
        while (call < text.Length && char.IsWhiteSpace(text[call])) call++;
        if (call >= text.Length || text[call] != '(') return false;
        while (nameStart > 0)
        {
            int dot = nameStart;
            while (dot > 0 && char.IsWhiteSpace(text[dot - 1])) dot--;
            if (dot == 0 || text[dot - 1] != '.') break;
            int previousEnd = dot - 1;
            while (previousEnd > 0 && char.IsWhiteSpace(text[previousEnd - 1])) previousEnd--;
            int previousStart = previousEnd;
            while (previousStart > 0 && IdentifierPart(text[previousStart - 1])) previousStart--;
            if (previousStart == previousEnd || !IdentifierStart(text[previousStart])) break;
            nameStart = previousStart;
        }
        var target = text[nameStart..cursor].ToString().Replace(" ", "", StringComparison.Ordinal);
        description = $"{target} is not callable at {line}:{column}";
        return true;

        static bool IdentifierStart(char c) => c is '_' or '$' || char.IsAsciiLetter(c) || c >= 0x80 && char.IsLetter(c);
        static bool IdentifierPart(char c) => IdentifierStart(c) || char.IsAsciiDigit(c) || c >= 0x80 && char.IsDigit(c);
    }

    internal bool HasFrameWork => _focusEvents.Count != 0 || _channels?.Pending == true || _mediaLoads.Count != 0 || _pending.Count != 0 || _lifecyclePending && _openModules.Count == 0 || ImagesReady || _scrollPending || _hashChanges.Count != 0 ||
        _pictureWindowClosed > 0 || _fragmentTarget > 0 || _elementScroll is { Count: > 0 } || _toggles is { Count: > 0 } || MutationsPending || _intersectionTask != null ||
        _fetchCompletions.Count != 0 || !_dynamicModuleCompletions.IsEmpty || !_dynamicModuleCancellations.IsEmpty ||
        _paintPending || _pickerControl != null || _insertedScripts != null || _connectivity.HasValue;
    internal double? NextTaskDue => _tasks.NextDue;
    internal void SetTime(double now) => _now = now;

    private int Request(JsValue callback)
    {
        if (!callback.IsFunction) throw new ArgumentException("Expected a frame callback.");
        if (_pending.Count >= MaxFrames) throw new InvalidOperationException("Animation frame queue limit exceeded.");
        int handle = checked(++_handle);
        _pending.Add((handle, JsFunction.FromValue(_engine!, callback)));
        if (_pending.Count == 1) _requestFrame!();
        return handle;
    }

    private void Cancel(int handle)
    {
        for (int i = 0; i < _pending.Count; i++)
            if (_pending[i].Handle == handle) { _pending.RemoveAt(i); return; }
        for (int i = 0; i < _snapshot.Count; i++)
            if (_snapshot[i].Handle == handle) { _snapshot[i] = default; return; }
    }

    internal void RunFrame(double timestamp)
    {
        var engine = Enter();
        try
        {
            RunInsertedScripts(engine);
            if (_paintPending) DeliverPaintTiming(engine);
            if (_focusEvents.Count != 0) DispatchEvent(engine, "@focus", 0);
            if (_pickerControl != null) DeliverInputPicker(engine, _imageDom!);
            if (_pictureWindowClosed > 0)
            {
                int root = _pictureWindowClosed;
                _pictureWindowClosed = -1;
                DispatchEvent(engine, "@pictureclosed", root);
            }
            DeliverImages(engine);
            if (_lifecyclePending && _openModules.Count == 0 && PendingDeferScripts == 0)
            {
                _lifecyclePending = false;
                DispatchEvent(engine, "DOMContentLoaded", 0);
                _windowLoadPending = true;
            }
            DeliverImages(engine);
            if (_channels?.Pending == true) _channels.Drain(DeliverChannel);
            StartMedia(engine);
            DeliverToggles(engine);
            long through = _tasks.LastOrder;
            DeliverIntersections(engine);
            long slice = Stopwatch.GetTimestamp();
            while (_tasks.TryTake(_now, through, out var timer, out int handle))
            {
                _operation = "timer";
                _operationId = handle;
                try { engine.InvokeWithThis(timer, _window, []); }
                catch (JsException error) { _reported ??= error; }
                Checkpoint(engine);
                // Leave the rest in deadline order for the next owner notification.
                if (Stopwatch.GetElapsedTime(slice) >= TaskSlice) break;
            }
            DeliverElementScroll(engine);
            DeliverHashChange(engine);
            if (_connectivity is { } online)
            {
                _connectivity = null;
                DispatchEvent(engine, online ? "online" : "offline", -1);
            }
            if (_scrollPending)
            {
                _scrollPending = false;
                DispatchEvent(engine, "scroll", 0);
            }
            (_snapshot, _pending) = (_pending, _snapshot);
            for (int i = 0; i < _snapshot.Count; i++)
            {
                if (_snapshot[i].Callback is not { } callback) continue;
                _operation = "requestAnimationFrame";
                _operationId = _snapshot[i].Handle;
                _snapshot[i] = default;
                // Each Invoke is a short root, so Promise jobs can cancel a later snapshot entry.
                try { engine.InvokeWithThis(callback, _window, [timestamp]); }
                catch (JsException error)
                {
                    if (_reported == null) { _reported = error; _reportedSource = "requestAnimationFrame"; }
                }
                Checkpoint(engine);
            }
            ReportErrors();
        }
        finally
        {
            _snapshot.Clear();
            Exit(engine);
            RequestTaskWake();
        }
    }

    private JsEngine Enter()
    {
        CheckOwner();
        if (_running) throw new InvalidOperationException("Cannot re-enter a page script turn.");
        var engine = _engine ?? throw new ObjectDisposedException(nameof(PageScript));
        _running = true;
        _start = Stopwatch.GetTimestamp();
        _work = 0;
        _turnBytes = engine.GetStatistics().TrackedBytes;
        _operation = LimitContext = null;
        _operationId = 0;
        if (_imageDom is { } dom && (_publishedRoots < dom.DeclaredRoots.Count || dom.HasWindowKeys))
        {
            try
            {
                if (dom.HasWindowKeys) { engine.Invoke(_publishNames!); Checkpoint(engine); }
                while (_publishedRoots < dom.DeclaredRoots.Count)
                {
                    var (root, owner, mode) = dom.DeclaredRoots[_publishedRoots++];
                    engine.Invoke(_receiveRoot!, owner, root, mode);
                    Checkpoint(engine);
                }
            }
            catch { Exit(engine); throw; }
        }
        if (MutationsPending) FlushHostMutations(engine);
        return engine;
    }

    // Jaunt performs the actual microtask checkpoint. Also bound the sum of roots in this turn.
    private void Checkpoint(JsEngine engine)
    {
        _work += engine.GetStatistics().LastWorkUnits;
        if (_work <= WorkLimit && Stopwatch.GetElapsedTime(_start) <= Deadline) return;
        DescribeLimit(engine);
        Dispose();
        throw new TimeoutException("Page script turn exceeded its cumulative work or time budget.");
    }

    private void DescribeLimit(JsEngine engine)
    {
        var stats = engine.GetStatistics();
        string callback = _operation == null ? "" : $" {_operation} #{_operationId}";
        LimitContext = $"{callback} (pageTime={_now:F0}ms, turnBytes={stats.TrackedBytes - _turnBytes}, " +
            $"realmBytes={stats.TrackedBytes}, lastWork={stats.LastWorkUnits}, executions={stats.Executions})";
    }

    private void ReportErrors(string? source = null)
    {
        if (_reported is { } error) OnError?.Invoke(_reportedSource ?? source ?? "script", error);
        if (_rejection is { } reason)
            OnError?.Invoke(source ?? _operation ?? "script", new InvalidOperationException("Unhandled Promise rejection: " + reason));
    }

    private void Exit(JsEngine engine)
    {
        _reported = null;
        _reportedSource = null;
        _rejection = null;
        _running = false;
        if (engine.IsFaulted)
        {
            if (LimitContext == null) DescribeLimit(engine);
            Dispose();
        }
        else DeliverSettledModules();
    }

    private void CheckOwner()
    {
        if (_owner != Environment.CurrentManagedThreadId) throw new InvalidOperationException("Page script requires its owner thread.");
    }

    public void Dispose()
    {
        CheckOwner();
        UnbindPaintTiming();
        _transitionTree?.EndViewTransition();
        _transitionTree = null;
        _painters.Clear();
        _paintCache = null;
        _currentPaint = null;
        _sampleProgress = null;
        _pending.Clear();
        _snapshot.Clear();
        if (_fetches.Count != 0)
        {
            var requests = _fetches.Values.ToArray();
            _fetches.Clear();
            foreach (var state in requests) _cancelFetch?.Invoke(state.Token);
        }
        _fetchCompletions.Clear();
        _objectUrls.Clear();
        _objectUrlData.Clear();
        _objectUrlBytes = 0;
        _pickerControl = null;
        _pickerResult = null;
        _tasks.Clear();
        _toggles?.Clear();
        _delivering?.Clear();
        _elementScroll?.Clear();
        _deliveringScroll?.Clear();
        _lifecyclePending = _scrollPending = false;
        _connectivity = null;
        _hashChanges.Clear();
        _hashOld = _hashNew = "";
        _requestTask?.Invoke(null);
        _requestFrame = null;
        _requestTask = null;
        _environment = null;
        _lastSource = null;
        _lastScript = null;
        _dispatch = _receiveRoot = _publishNames = null;
        _channels = null;
        _channelEvent = null;
        _frameEvents?.Clear();
        _loadingFrames?.Clear();
        _notifyMedia = null;
        ReleaseFontFaces();
        ReleaseObservers();
        _window = default;
        _importInline = null;
        _inlineRunner = null;
        _insertedScripts = null;
        _openModules.Clear();
        _moduleCompletions.Clear();
        _settledModules?.Clear();
        _insertedModuleBases.Clear();
        DisposeDynamicModuleGraphs();
        _externalModules.Clear();
        _compiledExternalModules.Clear();
        _reported = null;
        _tables?.Dispose();
        _tables = null;
        _engine?.Dispose();
        _engine = null;
    }

    // Jaunt's public C# API defines global host functions, not prototype descriptors. Capture and
    // remove the private bindings before page code runs. Wrappers retain expandos, never DOM data.
    private const string Bootstrap = """
        (() => {
          'use strict';
          const host = Object.create(null);
          for (const key of Object.keys(globalThis)) {
            if (key.startsWith('__page_')) {
              host[key.slice(7)] = globalThis[key];
              delete globalThis[key];
            }
          }
          host.inlineRunner((id,source)=>{try{host.evalInserted(id,source)}catch(error){host.report(error)}});
          if(host.importHook)host.importHook(id=>import(id).then(()=>host.moduleDone(id),error=>host.moduleDone(id,error)));
          const nodes = new Map(), ids = new WeakMap(), styles = new WeakMap(), contexts = new WeakMap();
          function node(id) {
            if (id < 0) return null;
            let result = nodes.get(id);
            if (!result) {
              const tag = host.expose(id);
              result = Object.create(tag === '#document' ? (host.docType(id)==='text/html'?Document:XMLDocument).prototype :
                tag === '#text' ? Text.prototype : tag === '#comment' ? Comment.prototype :
                tag === '#doctype' ? DocumentType.prototype : tag === '#document-fragment' ? DocumentFragment.prototype : elementPrototype(tag, id));
              if(tag==='#document'||tag==='form'&&!host.svg(id))result=namedWrapper(result);
              if ((tag === 'img' || tag === 'canvas') && !host.svg(id)) host.source(result, id, tag === 'canvas');
              ids.set(result, id);
              nodes.set(id, result);
            }
            return result;
          }
          function idOf(value) {
            const id = ids.get(value);
            if (id === undefined) throw new TypeError('Expected a page node');
            return id;
          }
          let readyState = 'loading';
          const listeners = new WeakMap(), clicking = new Set();
          const mediaTargets = new WeakMap(), mediaLists = new Set();
          const pointerTypes=new Set(['pointerdown','pointermove','pointerup','pointercancel','pointerover','pointerout','pointerenter','pointerleave',
            'mousedown','mouseup','mousemove','mouseover','mouseout','mouseenter','mouseleave','dblclick']);
          function watchInput(type, delta) {
            if (type === 'wheel' || pointerTypes.has(type)) host.watchPointer(type, delta);
          }
          let count = 0;
          function add(target, callback, type, capture, once, handler, signal, passive=false) {
            const state=signal==null?null:signals.get(signal);
            if(signal!=null&&!state)throw new TypeError('Expected AbortSignal');
            if(state?.aborted)return;
            let list = listeners.get(target);
            if (!list) listeners.set(target, list = []);
            if (!handler && list.some(r => !r.handler && r.type === type && r.callback === callback && r.capture === capture)) return;
            if (count >= 16384) throw new RangeError('Event listener limit exceeded');
            const record={ callback, type, capture, once, handler, passive, removed: false };
            if(type==='change'&&mediaTargets.has(target)){
              const item=mediaTargets.get(target);
              if(!item.listeners){
                if(mediaLists.size>=8192)throw new RangeError('Media listener limit exceeded');
                item.matches=host.mediaMatch(item.media);
                if(!mediaLists.size)host.watchMedia(updateMedia);
                mediaLists.add(item);
              }
              item.listeners++;
              record.media=item;
            }
            if(state){
              record.state=state;
              record.cancel=()=>drop(list,record);
              state.actions.add(record.cancel);
            }
            list.push(record);
            watchInput(type, 1);
            count++;
          }
          function drop(list, r) {
            if (!r || r.removed) return;
            r.removed = true;
            r.state?.actions.delete(r.cancel);
            if(r.media&&--r.media.listeners===0)mediaLists.delete(r.media);
            list.splice(list.indexOf(r), 1);
            watchInput(r.type, -1);
            count--;
          }
          let trustedActivation = false;
          const trustedEvents = new WeakSet(), eventStates = new WeakMap();
          class Event {
            get isTrusted() { return trustedEvents.has(this); }
            get target() { return eventStates.get(this).target; }
            get currentTarget() { return eventStates.get(this).current; }
            get timeStamp() { return eventStates.get(this).timeStamp; }
            get eventPhase() { return eventStates.get(this).phase; }
            get defaultPrevented() { return eventStates.get(this).prevented; }
            get cancelBubble() { return eventStates.get(this).stop; }
            set cancelBubble(value) { if (value) this.stopPropagation(); }
            get _path() { return eventStates.get(this).path; }
            constructor(type, options = {}) {
              this.type = String(type); this.bubbles = !!options.bubbles; this.cancelable = !!options.cancelable;
              this.composed=!!options.composed;
              // Delegated event handlers compare this with performance.now()
              // at listener registration to reject clicks already in flight.
              eventStates.set(this,{timeStamp:host.elapsed(),target:null,current:null,phase:0,path:null,prevented:false,stop:false,immediate:false,passive:false});
            }
            initEvent(type,bubbles=false,cancelable=false){
              if(this._path)return;
              trustedEvents.delete(this);
              this.type=String(type);this.bubbles=!!bubbles;this.cancelable=!!cancelable;
              const s=eventStates.get(this);
              s.prevented=s.stop=s.immediate=false;
              s.target=null;
            }
            preventDefault() { const s=eventStates.get(this); if (this.cancelable&&!s.passive) s.prevented=true; }
            get returnValue(){return !this.defaultPrevented}
            set returnValue(value){if(!value)this.preventDefault()}
            get srcElement(){return this.target}
            stopPropagation() { eventStates.get(this).stop=true; }
            stopImmediatePropagation() { const s=eventStates.get(this); s.stop=s.immediate=true; }
            composedPath() { return this._path ? this._path.slice() : []; }
          }
          class CustomEvent extends Event {
            constructor(type, options = {}) {
              super(type, options);
              this.detail = options.detail === undefined ? null : options.detail;
            }
            initCustomEvent(type, bubbles = false, cancelable = false, detail = null) {
              if (this._path) return;
              this.initEvent(type,bubbles,cancelable); this.detail = detail;
            }
          }
          class EventTarget {
            addEventListener(type, callback, options) {
              if (this!==globalThis&&!(this instanceof EventTarget))throw new TypeError('Illegal invocation');
              if (callback == null) return;
              if(typeof callback!=='function'&&typeof callback!=='object')throw new TypeError('Invalid event listener');
              add(this, callback, String(type), typeof options === 'boolean' ? options : !!options?.capture, !!options?.once, false, options?.signal, !!options?.passive);
            }
            removeEventListener(type, callback, options) {
              if (this!==globalThis&&!(this instanceof EventTarget))throw new TypeError('Illegal invocation');
              const list = listeners.get(this), capture = typeof options === 'boolean' ? options : !!options?.capture;
              drop(list, list?.find(r => !r.handler && r.type === String(type) && r.callback === callback && r.capture === capture));
            }
            dispatchEvent(event) {
              if (this!==globalThis&&!(this instanceof EventTarget))throw new TypeError('Illegal invocation');
              if (!(event instanceof Event)) throw new TypeError('Expected an Event');
              if (event._path||!event.type) throw new DOMException('Invalid dispatch state', 'InvalidStateError');
              trustedEvents.delete(event);
              const steps = dispatch(event.type, this === globalThis ? -1 : ids.get(this), event.bubbles, event.cancelable, event, this);
              while (!steps.next().done) {}
              return !event.defaultPrevented;
            }
            get onClick() { return this.onclick; }
            set onClick(value) { this.onclick = value; }
          }
          // Both click entry points consume this iterator on the same JS stack.
          function* dispatch(type, id, bubbles = true, cancelable = true, supplied = null, self = null, deltaY = 0, inputType = null, data = null, trusted = false) {
            const path = [];
            let boundaries;
            if (id === undefined) {
              path.push(self);
              if(type==='error'||type==='abort')idbEvents.appendParents(path,self);
            }
            else if (id < 0) path.push(globalThis);
            else if(!hasShadow){
              for(let i=id;i>=0;i=host.parent(i))path.push(node(i));
            }
            else {
              for(let n=node(id);n;){
                path.push(n);
                if(n instanceof ShadowRoot){
                  if(supplied&&!supplied.composed&&path[0].getRootNode()===n)break;
                  (boundaries??=[]).push(path.length-1);
                  n=n.host;
                }else n=node(host.assignedSlot(idOf(n)))??n.parentNode;
              }
            }
            if(type!=='load'&&path[path.length-1] instanceof Document){
              const owner=path[path.length-1];
              const win=owner===doc?globalThis:owner.defaultView;
              if(win)path.push(win);
            }
            let stopped = false, immediate = false;
            const eventType=type.startsWith('pointer')||type==='click'?PointerEvent:pointerTypes.has(type)?MouseEvent:type==='wheel'?WheelEvent:type==='keydown'||type==='keyup'?KeyboardEvent:type.startsWith('composition')?CompositionEvent:
              type==='input'||type==='beforeinput'?InputEvent:type==='hashchange'?HashChangeEvent:type==='toggle'?ToggleEvent:Event;
            const event = supplied || new eventType(type, {bubbles, cancelable,composed:true});
            if (trusted) trustedEvents.add(event);
            if(!supplied&&trusted&&event instanceof MouseEvent){
              const [x,y,pid,kind,button,buttons,mods,pressure,primary,detail,dx,mode,related]=host.pointer();
              event.clientX=x;event.clientY=y;event.detail=detail;event.button=button;event.buttons=buttons;
              event.view=globalThis;event.relatedTarget=related>0?node(related):null;
              event.shiftKey=!!(mods&1);event.ctrlKey=!!(mods&2);event.altKey=!!(mods&4);event.metaKey=!!(mods&8);
              if(event instanceof PointerEvent){
                event.pointerId=pid;event.pointerType=kind??'';event.pressure=pressure;event.isPrimary=primary;
              }
              if(type==='wheel'){event.deltaX=dx;event.deltaY=deltaY;event.deltaMode=mode}
            }
            if (!supplied && (type === 'beforeinput' || type === 'input')) {
              event.inputType=inputType||''; event.data=data===''?null:data; event.isComposing=inputType==='insertCompositionText';
            }
            if (!supplied && type.startsWith('composition')) event.data=data??'';
            if (!supplied && type === 'hashchange') { event.oldURL=host.hashOld(); event.newURL=host.hashNew(); }
            if (!supplied && (type === 'keydown'||type === 'keyup')) {
              event.key=host.key();event.code=host.code();event.view=globalThis;
              event.shiftKey=!!(deltaY&1);event.ctrlKey=!!(deltaY&2);event.altKey=!!(deltaY&4);event.metaKey=!!(deltaY&8);
              event.location=(deltaY>>5)&3;event.repeat=!!(deltaY&128);event.isComposing=!!(deltaY&256);
            }
            if (!supplied && type === 'toggle') {
              event.oldState = deltaY ? 'open' : 'closed';
              event.newState = path[0].open ? 'open' : 'closed';
            }
            // The main document load event uses Window's legacy target override.
            // Dispatch updates internal slots even if a listener freezes the
            // event or shadows currentTarget with a read-only own property.
            const state = eventStates.get(event);
            state.target = !supplied && type === 'load' && id === -1 ? doc : path[0];
            state.path = path;
            try {
              for (let k = 0, limit = path.length + (bubbles||boundaries ? path.length : 1); k < limit && !stopped; k++) {
                const capture = k < path.length;
                const index = capture ? path.length - 1 - k : k - path.length;
                const current = path[index];
                if(boundaries){
                  state.target=path[0];state.path=path;
                  for(const p of boundaries){
                    if(p>=index)break;
                    if(state.target.getRootNode()===path[p])state.target=path[p].host;
                    if(path[p].mode==='closed')state.path=path.slice(p+1);
                  }
                }
                const targetPhase=index===0||boundaries&&current===state.target;
                if(!capture&&!bubbles&&!targetPhase)continue;
                if (current === globalThis) {
                  if ((type === 'load' || type === 'online' || type === 'offline') && doc.body?.getAttribute('on'+type) != null) syncInlineHandler(doc.body, type);
                }
                else if (current.nodeType === 1 && (type === 'wheel' || current.getAttribute('on' + type) !== null)) syncInlineHandler(current, type);
                const list = listeners.get(current);
                if (!list?.length) continue;
                state.current = current;
                state.phase = targetPhase ? 2 : capture ? 1 : 3;
                immediate = false;
                // Freeze membership before invoking callbacks. A single listener can be
                // read directly: additions during invocation cannot extend the fixed limit.
                const length = list.length, snapshot = length === 1 ? list : list.slice();
                for (let j = 0; j < length && !immediate; j++) {
                  const r = snapshot[j];
                  if (r.removed || r.capture !== capture || r.type !== type) continue;
                  if (r.once) drop(list, r);
                  state.passive=r.passive;
                  try {
                    if (typeof r.callback === 'function') {
                      if (r.handler && type==='error' && current===globalThis && event instanceof ErrorEvent) {
                        if (r.callback.call(current,event.message,event.filename,event.lineno,event.colno,event.error)===true)
                          event.preventDefault();
                      } else if (r.callback.call(current, event) === false && r.handler) event.preventDefault();
                    } else r.callback.handleEvent(event);
                  } catch (error) {
                    if(id===undefined)idbEvents.handlerFailed(event);
                    host.report(error);
                  }
                  state.passive=false;
                  if (state.stop) stopped = true;
                  if (state.immediate) immediate = true;
                  yield;
                }
              }
            } finally {
              state.current=null; state.phase=0; state.path=null;
              state.stop=state.immediate=state.passive=false;
            }
            if (type === 'click' && !supplied && !event.defaultPrevented && !activateMedia(node(id),event) && !activateForm(node(id))) host.activate(id);
            return !event.defaultPrevented;
          }
          class Node extends EventTarget {
            get parentNode() { return node(host.parent(idOf(this))); }
            get parentElement() { const p = this.parentNode; return p instanceof Element ? p : null; }
            get ownerDocument() { return node(host.documentOwner(idOf(this))); }
            get baseURI() {
              const owner=this instanceof Document?this:this.ownerDocument;
              return owner===doc||owner?.defaultView?host.environment('base'):owner?.URL??'about:blank';
            }
            get nodeType() {
              switch (host.tag(idOf(this))) {
                case '#document': return 9; case '#document-fragment': return 11; case '#doctype': return 10;
                case '#text': return 3; case '#comment': return 8; default: return 1;
              }
            }
            get nodeName() { return this.nodeType===10?this.name:host.qualifiedName(idOf(this)); }
            get nodeValue() { return this.nodeType === 3 || this.nodeType === 8 ? this.textContent : null; }
            set nodeValue(value) { if (this.nodeType === 3 || this.nodeType === 8) this.textContent = value; }
            get lastChild() { return node(host.last(idOf(this))); }
            get childNodes() { return childrenOf(this, false); }
            hasChildNodes() { return host.first(idOf(this)) >= 0; }
            contains(value) {
              if (value == null) return false;
              const self = idOf(this);
              for (let i = idOf(value); i >= 0; i = host.parent(i)) if (i === self) return true;
              return false;
            }
            getRootNode(options={}) {
              let i = idOf(this), p;
              while ((p = host.parent(i)) >= 0) i = p;
              const root=node(i);
              return options.composed&&root instanceof ShadowRoot?root.host.getRootNode(options):root;
            }
            cloneNode(deep = false) {
              if(this instanceof ShadowRoot)throw new DOMException('Shadow root cannot be cloned','NotSupportedError');
              if(this instanceof Document){
                const copy=node(host.newDocument(this.contentType));
                if(deep)for(const child of this.childNodes)copy.appendChild(copy.importNode(child,true));
                return copy;
              }
              return cloneInto(this.ownerDocument,this,deep);
            }
            get firstChild() { return node(host.first(idOf(this))); }
            get nextSibling() { return node(host.next(idOf(this))); }
            get previousSibling() { return node(host.previous(idOf(this))); }
            get isConnected() { return host.connected(idOf(this)); }
            get textContent() { return host.text(idOf(this)); }
            set textContent(value) { host.setText(idOf(this), String(value ?? '')); }
            appendChild(child) {
              if(!(child instanceof Node))throw new TypeError('Expected a node');
              if(this.nodeType===9)insertSequence(this,null,[child]);
              else {validateInsertion(this,child);host.append(idOf(this),idOf(child))}
              return child;
            }
            insertBefore(child, reference) {
              if (arguments.length < 2) throw new TypeError('Expected a reference node');
              if(!(child instanceof Node))throw new TypeError('Expected a node');
              if(reference!==null&&!(reference instanceof Node))throw new TypeError('Expected a reference node');
              if(reference!==null&&reference.parentNode!==this)throw new DOMException('Not a child','NotFoundError');
              if(this.nodeType===9)insertSequence(this,reference,[child]);
              else {validateInsertion(this,child);host.insert(idOf(this),idOf(child),reference===null?-1:idOf(reference))}
              return child;
            }
            replaceChild(child, oldChild) {
              if (!(child instanceof Node) || !(oldChild instanceof Node))
                throw new TypeError('Expected nodes');
              if (oldChild.parentNode !== this)
                throw new DOMException('Not a child','NotFoundError');
              if (child === oldChild) return oldChild;
              insertSequence(this,oldChild.nextSibling,[child],oldChild);
              return oldChild;
            }
            removeChild(child) {
              const id = idOf(child);
              if (host.parent(id) !== idOf(this)) throw new DOMException('Not a child', 'NotFoundError');
              host.remove(id);
              return child;
            }
            remove() { host.remove(idOf(this)); }
          }
          class Element extends Node {
            get namespaceURI() { return host.namespaceOf(idOf(this)); }
            get prefix() { const tag=this.nodeName;return tag.includes(':')?tag.split(':')[0]:null; }
            get localName() {
              const id=idOf(this);
              if(!host.exactCase(id))return host.tag(id);
              const name=host.qualifiedName(id);return name.slice(name.indexOf(':')+1);
            }
            get innerHTML() { return host.html(idOf(this)); }
            set innerHTML(value) { host.setHtml(idOf(this), value === null ? '' : String(value)); }
            get outerHTML() { return host.outerHtml(idOf(this)); }
            set outerHTML(value) {
              const html = value === null ? '' : String(value);
              if (this.parentNode instanceof Document) throw new DOMException('Document root', 'NoModificationAllowedError');
              host.setOuterHtml(idOf(this), html);
            }
            hasAttribute(name) { return this.getAttribute(name) !== null; }
            toggleAttribute(name, force) {
              name = String(name);
              const present = this.hasAttribute(name), wanted = force === undefined ? !present : !!force;
              if (present !== wanted) setAttr(this, name, wanted ? '' : null);
              return wanted;
            }
            matches(selector) { return host.matches(idOf(this), String(selector)); }
            closest(selector) {
              selector = String(selector);
              for (let n = this; n; n = n.parentElement) if (n.matches(selector)) return n;
              return null;
            }
            get id() { return this.getAttribute('id') ?? ''; }
            set id(value) { this.setAttribute('id', value); }
            get className() { return this.getAttribute('class') ?? ''; }
            set className(value) { this.setAttribute('class', value); }
            get tagName() { return this.nodeName; }
            getAttribute(name) { return host.attr(idOf(this), String(name)); }
            setAttribute(name, value) { setAttr(this, String(name), String(value)); }
            removeAttribute(name) { setAttr(this, String(name), null); }
            get offsetWidth() { return host.width(idOf(this)); }
            get offsetHeight() { return host.height(idOf(this)); }
            get clientHeight() { return Math.round(host.scrollMetric(idOf(this),1)); }
            get scrollHeight() { return Math.round(host.scrollMetric(idOf(this),2)); }
            get scrollTop() { return host.scrollMetric(idOf(this),0); }
            set scrollTop(y) { host.scrollElement(idOf(this),this.scrollLeft,+y); }
            get scrollLeft() { return host.scrollMetric(idOf(this),3); }
            set scrollLeft(x) { host.scrollElement(idOf(this),+x,this.scrollTop); }
            get clientWidth() { return Math.round(host.scrollMetric(idOf(this),4)); }
            get scrollWidth() { return Math.round(host.scrollMetric(idOf(this),5)); }
            scrollTo(x,y) { moveViewport(x,y,false,this); }
            scrollBy(x,y) { moveViewport(x,y,true,this); }
            scrollIntoView(options) { revealMatchedNode(this,options); }
            focus(options) { focusElement(this,options); }
            blur() { if(host.active()===idOf(this))focusElement(null); }
            getBoundingClientRect() {
              return DOMRect.fromRect(host.rect(idOf(this)));
            }
            get style() {
              let style = styles.get(this);
              if (!style) styles.set(this, style = new CSSStyleDeclaration(this));
              return style;
            }
            set style(value) { this.style.cssText = value === null ? '' : value; }
            click() {
              if (clicking.has(this)||['input','select','textarea','button'].includes(this.localName)&&host.disabled(idOf(this))) return;
              clicking.add(this);
              try { const steps = dispatch('click', idOf(this), true, true); while (!steps.next().done) {} }
              finally { clicking.delete(this); }
            }
          }
        """ + SemanticBindings + TreeBindings + AttributeBindings + TableBindings + FormBindings + """
          function cssName(name) {
            return String(name).replace(/^-(?:(?:webkit|moz|ms|o)-(transform(?:-origin)?|user-select|filter|backdrop-filter)|(?:webkit|moz)-(appearance))$/i,'$1$2');
          }
          class CSSStyleDeclaration {
            #id;
            constructor(element) { this.#id = idOf(element); }
            get length() { return Number(host.styleName(this.#id, -1)); }
            item(i) { i = i >>> 0; return i > 65536 ? '' : host.styleName(this.#id, i); }
            get cssText() { return host.attr(this.#id, 'style') ?? ''; }
            set cssText(value) { host.setAttr(this.#id, 'style', String(value)); }
            getPropertyValue(name) { return host.style(this.#id, cssName(name)); }
            getPropertyPriority(name) { return host.priority(this.#id, cssName(name)); }
            setProperty(name, value, priority = '') {
              value = String(value ?? '');
              if (value && priority != null && priority !== '') {
                if (String(priority).toLowerCase() !== 'important') return;
                value += ' !important';
              }
              host.setStyle(this.#id, cssName(name), value);
            }
            removeProperty(name) {
              const old = this.getPropertyValue(name);
              host.setStyle(this.#id, cssName(name), null);
              return old;
            }
          }
          for (const name of ['width','height','color','backgroundColor','background','opacity','transform','translate','rotate','scale',
            'transition','transitionProperty','transitionDuration','transitionDelay','transitionTimingFunction',
            'content','backgroundImage','backgroundPosition','backgroundPositionX','backgroundPositionY','backgroundSize','backgroundRepeat',
            'animation','animationName','animationDuration','animationIterationCount','animationFillMode',
            'animationDelay','animationDirection','animationTimingFunction','animationPlayState',
            'transformOrigin','userSelect','borderTopLeftRadius','borderTopRightRadius','borderBottomLeftRadius','borderBottomRightRadius',
            'offsetPath','offsetAnchor','offsetDistance','offsetRotate','clipPath','filter','backdropFilter','mask','maskImage','visibility','aspectRatio','container','containerName','containerType',
            'borderRadius','objectFit','objectPosition','overflowX','textOverflow','textTransform','letterSpacing','wordSpacing',
            'wordBreak','overflowWrap','wordWrap','textIndent','resize',
            'cursor','pointerEvents','boxShadow','textShadow','outline','outlineOffset',
            'display','font','fontSize','fontWeight','fontStyle','fontFamily','whiteSpace','lineHeight','textDecoration',
            'writingMode','textOrientation','textBoxTrim','maskComposite','mixBlendMode','backgroundBlendMode',
            'backgroundClip','WebkitBackgroundClip','isolation','shapeOutside','lineClamp','WebkitLineClamp','textWrap','textWrapStyle',
            'hyphens','textDecorationThickness','textUnderlineOffset','textDecorationSkipInk','textEmphasis','textEmphasisStyle',
            'WebkitTextStroke','fontVariationSettings','fontOpticalSizing','fontVariantNumeric','fontFeatureSettings','fontSynthesis',
            'fontSizeAdjust','fontPalette','tabSize','imageRendering','paintOrder','colorInterpolationFilters',
            'fill','fillRule','fillOpacity','stroke','strokeWidth','strokeOpacity','strokeLinecap','strokeLinejoin','strokeMiterlimit','strokeDasharray','strokeDashoffset',
            'textDecorationLine','textDecorationStyle','listStyleType','overflow','overflowY','position','top','left','boxSizing',
            'textDecorationColor','outlineWidth','outlineStyle','outlineColor','borderTopColor','borderBottomColor','borderLeftColor','borderRightColor',
            'tableLayout','borderSpacing','borderCollapse','verticalAlign','textAlign','captionSide',
            'float','cssFloat','clear','right','bottom','inset','columns','columnCount','columnWidth','columnFill','columnSpan',
            'breakBefore','breakAfter','breakInside','insetInline','insetBlock','scrollbarGutter','scrollbarWidth','scrollbarColor',
            'direction','insetInlineStart','insetInlineEnd','insetBlockStart','insetBlockEnd',
            'scrollSnapType','scrollSnapAlign','scrollBehavior','scrollMargin','scrollPadding','overscrollBehavior',
            'scrollMarginTop','scrollMarginRight','scrollMarginBottom','scrollMarginLeft',
            'scrollPaddingTop','scrollPaddingRight','scrollPaddingBottom','scrollPaddingLeft',
            'contentVisibility','contain','containIntrinsicSize','anchorName','positionAnchor','positionArea','fieldSizing',
            'marginTrim','zoom','appearance','willChange','touchAction','viewTransitionName','readingFlow','perspective',
            'transformStyle','backfaceVisibility','transitionBehavior','animationTimeline','animationRange','animationComposition',
            'interpolateSize','accentColor','caretColor','colorScheme','forcedColorAdjust','containerType','containerName',
            'flex','flexFlow','flexDirection','flexWrap','flexGrow','flexShrink','flexBasis',
            'grid','gridTemplate','gridTemplateColumns','gridTemplateRows','gridTemplateAreas','gridAutoColumns','gridAutoRows','gridAutoFlow',
            'gridArea','gridColumn','gridColumnStart','gridColumnEnd','gridRow','gridRowStart','gridRowEnd',
            'gap','columnGap','rowGap','gridGap','gridColumnGap','gridRowGap','order','zIndex','minWidth','minHeight','maxWidth','maxHeight',
            'border','borderStyle','borderWidth','borderColor','borderTopWidth','borderRightWidth','borderBottomWidth','borderLeftWidth',
            'borderTop','borderRight','borderBottom','borderLeft','borderTopStyle','borderRightStyle','borderBottomStyle','borderLeftStyle',
            'justifyContent','justifyItems','justifySelf','alignContent','alignItems','alignSelf','placeContent','placeItems','placeSelf',
            'padding','paddingTop','paddingRight','paddingBottom','paddingLeft',
            'margin','marginTop','marginRight','marginBottom','marginLeft']) {
            const css = name === 'cssFloat' ? 'float' : name.replace(/[A-Z]/g, c => '-' + c.toLowerCase());
            Object.defineProperty(CSSStyleDeclaration.prototype, name, {
              enumerable: true, configurable: true,
              get() { return this.getPropertyValue(css); },
              set(value) { this.setProperty(css, value); }
            });
          }
          for (const key of ['transform','transformOrigin','filter','backdropFilter','userSelect']) {
            const descriptor=Object.getOwnPropertyDescriptor(CSSStyleDeclaration.prototype,key);
            for(const prefix of ['Webkit','webkit','Moz','ms','O'])
              Object.defineProperty(CSSStyleDeclaration.prototype,prefix+key[0].toUpperCase()+key.slice(1),descriptor);
          }
          for(const key of ['WebkitAppearance','webkitAppearance','MozAppearance'])
            Object.defineProperty(CSSStyleDeclaration.prototype,key,
              Object.getOwnPropertyDescriptor(CSSStyleDeclaration.prototype,'appearance'));
          for(const key of ['TextStroke','LineClamp','BackgroundClip'])
            Object.defineProperty(CSSStyleDeclaration.prototype,'webkit'+key,
              Object.getOwnPropertyDescriptor(CSSStyleDeclaration.prototype,'Webkit'+key));
          for(const key of Object.keys(CSSStyleDeclaration.prototype)){
            if(!/[A-Z]/.test(key)||/^(Webkit|webkit|Moz|ms|O)/.test(key))continue;
            Object.defineProperty(CSSStyleDeclaration.prototype,key.replace(/[A-Z]/g,c=>'-'+c.toLowerCase()),
              Object.getOwnPropertyDescriptor(CSSStyleDeclaration.prototype,key));
          }
          function setAttr(target, name, value) {
            if (!host.exactCase(idOf(target))) name = name.toLowerCase();
            if (value === null) detachAttribute(target,name);
            host.setAttr(idOf(target), name, value);
          }
          let webGlRequested=false;
          class HTMLCanvasElement extends HTMLElement {
            toDataURL(){
              host.prepareCanvas(idOf(this));
              const encoded=host.canvasPng.call(this,false);
              if(encoded==null)throw new DOMException('Canvas content cannot be exported within the readback budget','NotSupportedError');
              return encoded;
            }
            toBlob(callback){
              if(typeof callback!=='function')throw new TypeError('Expected a callback');
              host.prepareCanvas(idOf(this));
              const encoded=host.canvasPng.call(this,true);
              const blob=encoded==null?null:new Blob([Uint8Array.fromBase64(encoded)],{type:'image/png'});
              timer(host.internalTask,()=>callback(blob),0,[]);
            }
            get width() { return Number(this.getAttribute('width') ?? 300); }
            set width(value) { this.setAttribute('width', value >>> 0); }
            get height() { return Number(this.getAttribute('height') ?? 150); }
            set height(value) { this.setAttribute('height', value >>> 0); }
            getContext(type,options) {
              if(transferredCanvases.has(this))throw new DOMException('Canvas was transferred','InvalidStateError');
              if(type==='webgl'||type==='webgl2'||type==='experimental-webgl'){
                if(!webGlRequested){
                  webGlRequested=true;
                  host.webgl();
                  try{console.warn('轻量引擎不支持 WebGL，请切换系统内核')}catch{}
                }
                return null;
              }
              if (type !== '2d') return null;
              let context = contexts.get(this);
              if (!context) {
                host.prepareCanvas(idOf(this));
                context = new CanvasRenderingContext2D(this,options);
                host.context(context, idOf(this));
                contexts.set(this, context);
              }
              return context;
            }
          }
        """ + CanvasBindings + """
          for (const type of [Node, Attr, NamedNodeMap, Element, Document, DocumentType, DocumentFragment, Text, Comment, HTMLTemplateElement,
            HTMLCanvasElement, HTMLTitleElement, Event, CustomEvent, EventTarget, CSSStyleDeclaration, CanvasRenderingContext2D, CanvasGradient, CanvasPattern, ImageData, Path2D])
            Object.defineProperty(globalThis, type.name, { value: type, writable: true, configurable: true });
          // Installing document members (including getAnimations) asks the
          // proxy for own descriptors before XMLDocument and frame types exist.
          let namedPropertiesReady=false;
          const doc = namedWrapper(new Document());
          nodes.set(0, doc);
          ids.set(doc, 0);
        """ + TimerBindings + SelectionBindings + LanguageBindings + """
          Object.assign(globalThis, {
            window: globalThis, document: doc,
            requestAnimationFrame(callback) {
              if (typeof callback !== 'function') throw new TypeError('Expected a frame callback');
              return host.request(callback);
            },
            cancelAnimationFrame(handle) { host.cancel(handle | 0); },
            addEventListener: EventTarget.prototype.addEventListener.bind(globalThis),
            removeEventListener: EventTarget.prototype.removeEventListener.bind(globalThis),
            dispatchEvent: EventTarget.prototype.dispatchEvent.bind(globalThis)
          });
        """ + HandlerBindings + MediaBindings + ObserverBindings + DataBindings + StreamBindings + URLBlobBindings + FetchBindings + NavigationBindings +
            ShadowBindings + WebAnimationBindings + ChannelBindings + EnvironmentBindings + CollectionBindings + TimingBindings + InputEventBindings + StyleBindings + MessagingBindings + ComponentBindings + DocumentBindings + DomCompatibilityBindings + XPathBindings + PaintWorkletBindings + """
          namedPropertiesReady=true;
          function notifyWindowLoad(){
            try {
              const bus=globalThis.sj_evt;
              if(typeof bus?.fire==='function')bus.fire('onP1');
            } catch(error){host.report(error)}
          }
          return (type, id, deltaY, inputType=null, data=null) => {
            if(type==='@focus'){flushFocus();return true}
            if(type==='@media'){prepareMedia(node(id));return true}
            if(type==='@pictureclosed'){retireDocumentWindow(id);return true}
            if(type==='@reveal'){const target=node(id);if(target?.isConnected)revealMatchedNode(target);return true}
            if(type==='DOMContentLoaded')applyAutofocus();
            if(type==='@submit'){implicitSubmit(node(id));return true}
            if(type==='@picker'){applyInputPicker(node(id),host.takePicker());return true}
            if (type === 'DOMContentLoaded' || type === 'load' && id === -1) {
              readyState = type === 'DOMContentLoaded' ? 'interactive' : 'complete';
              const changes=dispatch('readystatechange',0,false,false,null,null,0,null,null,true);
              const lifecycle=dispatch(type,id,type==='DOMContentLoaded',false,null,null,0,null,null,true);
              let changed=false;
              return ()=>{
                if(!changed){
                  if(!changes.next().done)return 1;
                  changed=true;
                }
                const step=lifecycle.next();
                if(!step.done)return 1;
                if(type==='load')notifyWindowLoad();
                return step.value?0:-1;
              };
            }
            const input = type === 'click' || type === 'wheel' || type === 'keydown' || type === 'keyup';
            const crossing=type==='mouseenter'||type==='mouseleave'||type==='pointerenter'||type==='pointerleave';
            const cancelable = input || type === 'beforeinput' || pointerTypes.has(type)&&!crossing&&type!=='pointercancel';
            const bubbles = input || cancelable || type==='pointercancel' || type === 'input' || type === 'change' || type.startsWith('composition') ||
              (type === 'scroll' && (id === 0 || id > 0 && host.tag(id)==='#document'));
            const supplied = type==='popstate'?new PopStateEvent(type,{state:globalThis.history.state}):null;
            const steps = dispatch(type, id, bubbles, cancelable, supplied, null, deltaY, inputType, data, true);
            // Keep host activation on one JS stack until currentTarget is cleared.
            if (type === 'click') {
              trustedActivation = true;
              try {
                if(popoverStack.length&&!node(id)?.closest?.('[popovertarget]'))dismissPopovers(node(id));
                let step;
                do { step = steps.next(); } while (!step.done);
                return step.value;
              } finally { trustedActivation = false; }
            }
            return () => {
              const step=steps.next();
              if(!step.done)return 1;
              if(type==='pointerup'||type==='pointercancel')endCapturedPointer();
              if(type==='resize'||type==='scroll'&&id===0)updateVisualViewport(type);
              if(type==='beforeinput'&&step.value&&handleEditInput(node(id),inputType,data))return -1;
              if(type==='popstate')navigationTraversal();
              if(type==='keydown'&&step.value&&host.key()==='Escape'&&closeTopWatcher())return -1;
              if(type==='keydown'&&step.value&&host.key()==='Escape'){
                if(doc.fullscreenElement){doc.exitFullscreen();return -1}
                if(dismissPopovers(null,null,true))return -1;
                const dialog=topDialog();
                if(dialog){dialog.requestClose();return -1}
              }
              return step.value?0:-1;
            };
          };
        })();
        """;
}
