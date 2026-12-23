using System.Diagnostics;
using AwAUI;
using Jaunt;

namespace Shone.Html5;

// One owner, one trusted page, one realm. No source discovery, loader or asynchronous host operations.
internal sealed partial class PageScript : IDisposable
{
    private const int MaxFrames = 4096;
    private const long WorkLimit = 2_000_000;
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(2);
    private static readonly JsCompileOptions CompileOptions = new()
    {
        Timeout = Deadline, MaxSourceLength = 128 * 1024, MaxNodes = 64 * 1024, MaxNestingDepth = 128
    };
    private static readonly JsScript Bindings = JsCompiler.CompileScript(Bootstrap, CompileOptions);

    private readonly int _owner = Environment.CurrentManagedThreadId;
    private Action? _requestFrame;
    private Action<double?>? _requestTask;
    private JsEngine? _engine;
    private JsFunction? _dispatch;
    private JsValue _window;
    private readonly PageTasks _tasks = new();
    private double _now;
    private string? _lastSource;
    private JsScript? _lastScript;
    private Exception? _reported;
    private bool _running, _hashChangePending;
    private string _hashOld = "", _hashNew = "";
    private long _start, _work;
    private int _handle;
    private List<(int Handle, JsFunction? Callback)> _pending = [];
    private List<(int Handle, JsFunction? Callback)> _snapshot = [];

    internal PageScript(DomTree dom, Func<int, Rect> geometry, PageCanvas canvas, Action requestFrame,
        Action<float> scrollTo, Func<float> scrollY, Action<double?>? requestTask, MediaViewport viewport,
        LayoutTree layout, Action<int> activate,
        Func<string, string, string, Action<HtmlHostResponse?, Exception?>, HtmlHostRequestToken?>? fetchRequest = null,
        Func<string, bool>? navigateFragment = null, Func<bool>? historyBack = null,
        Func<bool>? historyForward = null, Func<string>? locationHash = null, Func<int>? historyLength = null,
        Func<HtmlHostRequestToken, bool>? cancelFetch = null,
        Action<string, string, string, bool>? navigate = null, PageChannels? channels = null)
    {
        _imageDom = dom;
        _startFetch = fetchRequest;
        _requestFrame = requestFrame;
        _requestTask = requestTask;
        var engine = _engine = new JsEngine(new JsEngineOptions
        {
            CompileOptions = CompileOptions,
            Limits = new JsLimits
            {
                Timeout = Deadline, MaxInstructions = WorkLimit, MaxStackDepth = 128,
                MaxPendingJobs = 4096, MaxTrackedBytes = 256L * 1024 * 1024, MaxStringLength = 1024 * 1024
            },
            UnhandledRejection = e => _reported ??= new InvalidOperationException("Unhandled Promise rejection: " + e.Reason)
        });
        try
        {
            engine.SetFunction<string, int>("__page_byId", dom.ById);
            BindTree(engine, dom);
            BindChannels(engine, channels);
            BindInteraction(engine, dom, layout, activate);
            engine.SetFunction<double>("__page_now", () => _now);
            engine.SetFunction<string,float,float>("__page_ease", (name,t)=>CssAnimation.Ease(name switch
            {
                "ease-in"=>CssTiming.EaseIn, "ease-out"=>CssTiming.EaseOut, "ease-in-out"=>CssTiming.EaseInOut,
                "step-start"=>CssTiming.StepStart, "step-end"=>CssTiming.StepEnd, _=>CssTiming.Ease
            },t));
            engine.SetFunction<int,int>("__page_attachShadow",dom.AttachShadow);
            engine.SetFunction<int,int>("__page_assignedSlot",dom.AssignedSlot);
            engine.SetFunction("__page_webEffect", (ref JsCallContext c) =>
            {
                layout.WebEffect(c.GetInt32(0),(float)c.GetNumber(1),(float)c.GetNumber(2),(float)c.GetNumber(3));
                requestFrame();
                return default;
            });
            engine.SetFunction("__page_navigate", (ref JsCallContext c) =>
            {
                navigate?.Invoke(c.GetString(0)!, c.GetString(1)!, c.GetString(2)!, c[3].AsBoolean());
                return default;
            });
            BindImages(engine, dom);
            BindTables(engine, dom);
            engine.SetFunction<string, bool>("__page_navigateFragment", fragment => navigateFragment?.Invoke(fragment) == true);
            engine.SetFunction<bool>("__page_historyBack", () => historyBack?.Invoke() == true);
            engine.SetFunction<bool>("__page_historyForward", () => historyForward?.Invoke() == true);
            engine.SetFunction<string>("__page_locationHash", () => locationHash?.Invoke() ?? "");
            engine.SetFunction<int>("__page_historyLength", () => historyLength?.Invoke() ?? 1);
            engine.SetFunction<string>("__page_hashOld", () => _hashOld);
            engine.SetFunction<string>("__page_hashNew", () => _hashNew);
            engine.SetFunction<double>("__page_abortFetch", generation =>
            {
                if (_fetches.Remove((long)generation, out var state)) cancelFetch?.Invoke(state.Token);
            });
            engine.SetFunction("__page_fetch", (ref JsCallContext c) =>
            {
                if (c.ArgumentCount != 5 || !c[3].IsFunction || !c[4].IsFunction)
                    throw c.TypeError("Invalid fetch request.");
                return (double)QueueFetchRequest(c.GetString(0)!, c.GetString(1)!, c.GetString(2)!,
                    JsFunction.FromValue(engine, c[3]), JsFunction.FromValue(engine, c[4]));
            });
            engine.SetFunction<string, int>("__page_element", dom.CreateElement);
            engine.SetFunction<string, int>("__page_textNode", dom.CreateText);
            engine.SetFunction<int, int>("__page_parent", dom.Parent);
            engine.SetFunction<int, int>("__page_first", dom.FirstChild);
            engine.SetFunction<int, int>("__page_next", dom.NextSibling);
            engine.SetFunction<int, int>("__page_previous", dom.PreviousSibling);
            engine.SetFunction<int, string>("__page_tag", dom.Tag);
            engine.SetFunction<int, bool>("__page_connected", dom.ComposedConnected);
            engine.SetFunction<int, string>("__page_text", dom.TextContent);
            engine.SetFunction<int, string>("__page_formValue", dom.FormValue);
            engine.SetFunction<int, bool>("__page_checked", dom.Checked);
            engine.SetFunction<int, bool>("__page_selectionDirty", dom.SelectionDirty);
            engine.SetFunction<int, bool, JsValue>("__page_setChecked", (id, value) => { dom.SetChecked(id, value); return default; });
            engine.SetFunction<int, string, JsValue>("__page_setFormValue", (id, value) => { dom.SetFormValue(id, value); return default; });
            engine.SetFunction<int, string>("__page_formDefaultValue", dom.FormDefaultValue);
            engine.SetFunction<int, string, JsValue>("__page_setFormDefaultValue", (id, value) => { dom.SetFormDefaultValue(id, value); return default; });
            engine.SetFunction<int, JsValue>("__page_resetForm", id => { dom.ResetForm(id); return default; });
            engine.SetFunction<int, int>("__page_formSelectionStart", id => dom.FormSelection(id).Start);
            engine.SetFunction<int, int>("__page_formSelectionEnd", id => dom.FormSelection(id).End);
            engine.SetFunction<int, int, int, JsValue>("__page_setFormSelection", (id, start, end) => { dom.SetFormSelection(id, start, end); return default; });
            engine.SetFunction<int, string, JsValue>("__page_setText", (id, text) => { dom.SetText(id, text); return default; });
            engine.SetFunction<int, int, JsValue>("__page_append", (id, child) => { dom.Append(id, child); return default; });
            engine.SetFunction<int, int, int, JsValue>("__page_insert", (id, child, before) =>
            {
                dom.InsertBefore(id, child, before);
                return default;
            });
            engine.SetFunction<int>("__page_remove", dom.Remove);
            engine.SetFunction<int, string, string?>("__page_attr", dom.Attribute);
            engine.SetFunction<int, string, string?, JsValue>("__page_setAttr", (id, name, value) =>
            {
                dom.SetAttribute(id, name, value);
                return default;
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
            engine.SetFunction<float>("__page_scrollY", scrollY);
            engine.SetFunction<float>("__page_scroll", y => scrollTo(float.IsFinite(y) ? y : 0));
            engine.SetFunction<JsValue, int>("__page_request", Request);
            engine.SetFunction<int>("__page_cancel", Cancel);
            engine.SetFunction<JsValue, int, int>("__page_timeout", (callback, delay) => ScheduleTimer(callback, delay, false));
            engine.SetFunction<JsValue, int, int>("__page_interval", (callback, delay) => ScheduleTimer(callback, delay, true));
            engine.SetFunction<int>("__page_clearTimer", ClearTimer);
            engine.SetFunction<JsValue>("__page_report", value => _reported ??= JsException.FromThrownValue(value));
            BindCanvas(engine, canvas);
            BindMedia(engine, viewport);
            BindObservers(engine, dom);
            _dispatch = JsFunction.FromValue(engine, engine.Evaluate(Bindings));
            _window = engine.GetGlobal("window");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static float Coordinate(ref JsCallContext c, int index, JsValue number)
    {
        var value = c[index];
        if (value.IsNumber) return (float)value.AsNumber();
        if (value.IsBigInt) throw c.TypeError("Expected a number, not a BigInt.");
        return (float)c.Call(number, default, [value]).AsNumber();
    }

    internal void Evaluate(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var engine = Enter();
        try
        {
            // A repeated host driver (for example advance()) need not be parsed every frame.
            if (_lastSource != source)
            {
                _lastScript = JsCompiler.CompileScript(source, CompileOptions);
                _lastSource = source;
            }
            engine.Evaluate(_lastScript!);
            Checkpoint(engine);
            ReportErrors();
        }
        finally { Exit(engine); }
    }

    internal bool HasFrameWork => _channels?.Pending == true || _pending.Count != 0 || _lifecyclePending || ImagesReady || _scrollPending || _hashChangePending ||
        _elementScroll is { Count: > 0 } || _toggles is { Count: > 0 } || MutationsPending || _intersectionTask != null;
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
            if (_lifecyclePending)
            {
                _lifecyclePending = false;
                DispatchEvent(engine, "DOMContentLoaded", 0);
                _windowLoadPending = true;
            }
            DeliverImages(engine);
            if (_channels?.Pending == true) _channels.Drain(DeliverChannel);
            DeliverToggles(engine);
            long through = _tasks.LastOrder;
            DeliverIntersections(engine);
            while (_tasks.TryTake(_now, through, out var timer))
            {
                try { engine.InvokeWithThis(timer, _window, []); }
                catch (JsException error) { _reported ??= error; }
                Checkpoint(engine);
            }
            DeliverElementScroll(engine);
            DeliverHashChange(engine);
            if (_scrollPending)
            {
                _scrollPending = false;
                DispatchEvent(engine, "scroll", 0);
            }
            (_snapshot, _pending) = (_pending, _snapshot);
            for (int i = 0; i < _snapshot.Count; i++)
            {
                if (_snapshot[i].Callback is not { } callback) continue;
                _snapshot[i] = default;
                // Each Invoke is a short root, so Promise jobs can cancel a later snapshot entry.
                try { engine.InvokeWithThis(callback, _window, [timestamp]); }
                catch (JsException error) { _reported ??= error; }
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
        if (MutationsPending) FlushHostMutations(engine);
        return engine;
    }

    // Jaunt performs the actual microtask checkpoint. Also bound the sum of roots in this turn.
    private void Checkpoint(JsEngine engine)
    {
        _work += engine.GetStatistics().LastWorkUnits;
        if (_work <= WorkLimit && Stopwatch.GetElapsedTime(_start) <= Deadline) return;
        Dispose();
        throw new TimeoutException("Page script turn exceeded its cumulative work or time budget.");
    }

    private void ReportErrors()
    {
        if (_reported is { } error) throw error;
    }

    private void Exit(JsEngine engine)
    {
        _reported = null;
        _running = false;
        if (engine.IsFaulted) Dispose();
    }

    private void CheckOwner()
    {
        if (_owner != Environment.CurrentManagedThreadId) throw new InvalidOperationException("Page script requires its owner thread.");
    }

    public void Dispose()
    {
        CheckOwner();
        _pending.Clear();
        _snapshot.Clear();
        _fetches.Clear();
        _fetchCompletions.Clear();
        _tasks.Clear();
        _toggles?.Clear();
        _delivering?.Clear();
        _elementScroll?.Clear();
        _deliveringScroll?.Clear();
        _lifecyclePending = _scrollPending = _hashChangePending = false;
        _hashOld = _hashNew = "";
        _requestTask?.Invoke(null);
        _requestFrame = null;
        _requestTask = null;
        _lastSource = null;
        _lastScript = null;
        _dispatch = null;
        _channels = null;
        _channelEvent = null;
        _frameEvents?.Clear();
        _notifyMedia = null;
        ReleaseObservers();
        _window = default;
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
          const nodes = new Map(), ids = new WeakMap(), styles = new WeakMap(), contexts = new WeakMap();
          function node(id) {
            if (id < 0) return null;
            let result = nodes.get(id);
            if (!result) {
              const tag = host.expose(id);
              result = Object.create(tag === '#text' ? Text.prototype : tag === '#comment' ? Comment.prototype :
                tag === '#doctype' ? DocumentType.prototype : tag === '#document-fragment' ? DocumentFragment.prototype : elementPrototype(tag, id));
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
          let count = 0;
          function add(target, callback, type, capture, once, handler, signal) {
            const state=signal==null?null:signals.get(signal);
            if(signal!=null&&!state)throw new TypeError('Expected AbortSignal');
            if(state?.aborted)return;
            let list = listeners.get(target);
            if (!list) listeners.set(target, list = []);
            if (!handler && list.some(r => !r.handler && r.type === type && r.callback === callback && r.capture === capture)) return;
            if (count >= 16384) throw new RangeError('Event listener limit exceeded');
            const record={ callback, type, capture, once, handler, removed: false };
            if(state){
              record.state=state;
              record.cancel=()=>drop(list,record);
              state.actions.add(record.cancel);
            }
            list.push(record);
            count++;
          }
          function drop(list, r) {
            if (!r || r.removed) return;
            r.removed = true;
            r.state?.actions.delete(r.cancel);
            list.splice(list.indexOf(r), 1);
            count--;
          }
          class Event {
            constructor(type, options = {}) {
              this.type = String(type); this.bubbles = !!options.bubbles; this.cancelable = !!options.cancelable;
              this.composed=!!options.composed;
              this.defaultPrevented = false; this.target = null; this.currentTarget = null; this.eventPhase = 0;
              this.cancelBubble = false;
            }
            preventDefault() { if (this.cancelable) this.defaultPrevented = true; }
            stopPropagation() { this.cancelBubble = true; }
            stopImmediatePropagation() { this.cancelBubble = true; this._immediate = true; }
            composedPath() { return this._path ? this._path.slice() : []; }
          }
          class EventTarget {
            addEventListener(type, callback, options) {
              if (callback == null) return;
              add(this, callback, String(type), typeof options === 'boolean' ? options : !!options?.capture, !!options?.once, false, options?.signal);
            }
            removeEventListener(type, callback, options) {
              const list = listeners.get(this), capture = typeof options === 'boolean' ? options : !!options?.capture;
              drop(list, list?.find(r => !r.handler && r.type === String(type) && r.callback === callback && r.capture === capture));
            }
            dispatchEvent(event) {
              if (!(event instanceof Event)) throw new TypeError('Expected an Event');
              if (event._path) throw new DOMException('Event is already being dispatched', 'InvalidStateError');
              const steps = dispatch(event.type, this === globalThis ? -1 : ids.get(this), event.bubbles, event.cancelable, event, this);
              while (!steps.next().done) {}
              return !event.defaultPrevented;
            }
            get onClick() { return this.onclick; }
            set onClick(value) { this.onclick = value; }
          }
          // A host event unwinds to Jaunt after each listener. Element.click() consumes the same
          // iterator synchronously while the outer script still occupies the JS stack.
          function* dispatch(type, id, bubbles = true, cancelable = true, supplied = null, self = null, deltaY = 0, inputType = null, data = null) {
            const path = [];
            let boundaries;
            if (id === undefined) path.push(self);
            else if (id < 0) path.push(globalThis);
            else if(!hasShadow){
              for(let i=id;i>=0;i=host.parent(i))path.push(node(i));
              if(path[path.length-1]===doc&&type!=='load')path.push(globalThis);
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
              if (path[path.length - 1] === doc && type !== 'load') path.push(globalThis);
            }
            let stopped = false, immediate = false;
            const event = supplied || new Event(type, {bubbles, cancelable,composed:true});
            if (!supplied && type === 'wheel') event.deltaY = deltaY;
            if (!supplied && (type === 'beforeinput' || type === 'input')) {
              event.inputType=inputType||''; event.data=data===''?null:data; event.isComposing=inputType==='insertCompositionText';
            }
            if (!supplied && type.startsWith('composition')) event.data=data??'';
            if (!supplied && type === 'hashchange') { event.oldURL=host.hashOld(); event.newURL=host.hashNew(); }
            if (!supplied && type === 'keydown') { event.key=host.key(); event.shiftKey=!!(deltaY&1); event.ctrlKey=!!(deltaY&2); }
            if (!supplied && type === 'toggle') {
              event.oldState = deltaY ? 'open' : 'closed';
              event.newState = path[0].open ? 'open' : 'closed';
            }
            // The main document load event uses Window's legacy target override.
            event.target = !supplied && type === 'load' && id === -1 ? doc : path[0];
            event._path = path;
            for (let k = 0, limit = path.length + (bubbles ? path.length : 1); k < limit && !stopped; k++) {
              const capture = k < path.length;
              const index = capture ? path.length - 1 - k : k - path.length;
              const current = path[index];
              if(boundaries){
                event.target=path[0];event._path=path;
                for(const p of boundaries){
                  if(p>=index)break;
                  if(event.target.getRootNode()===path[p])event.target=path[p].host;
                  if(path[p].mode==='closed')event._path=path.slice(p+1);
                }
              }
              const list = listeners.get(current);
              if (!list?.length) continue;
              event.currentTarget = current;
              event.eventPhase = index === 0 ? 2 : capture ? 1 : 3;
              immediate = false;
              // Freeze membership before invoking callbacks. A single listener can be
              // read directly: additions during invocation cannot extend the fixed limit.
              const length = list.length, snapshot = length === 1 ? list : list.slice();
              for (let j = 0; j < length && !immediate; j++) {
                const r = snapshot[j];
                if (r.removed || r.capture !== capture || r.type !== type) continue;
                if (r.once) drop(list, r);
                try {
                  if (typeof r.callback === 'function') {
                    if (r.callback.call(current, event) === false && r.handler) event.preventDefault();
                  } else r.callback.handleEvent(event);
                } catch (error) { host.report(error); }
                if (event.cancelBubble) stopped = true;
                if (event._immediate) immediate = true;
                yield;
              }
            }
            event.currentTarget = null;
            event.eventPhase = 0;
            event._path = null;
            event.cancelBubble = event._immediate = false;
            if (type === 'click' && !supplied && !event.defaultPrevented && !activateForm(node(id))) host.activate(id);
            return !event.defaultPrevented;
          }
          class Node extends EventTarget {
            get parentNode() { return node(host.parent(idOf(this))); }
            get parentElement() { const p = this.parentNode; return p instanceof Element ? p : null; }
            get ownerDocument() { return idOf(this) === 0 ? null : doc; }
            get nodeType() {
              switch (host.tag(idOf(this))) {
                case '#document': return 9; case '#document-fragment': return 11; case '#doctype': return 10;
                case '#text': return 3; case '#comment': return 8; default: return 1;
              }
            }
            get nodeName() { const name = host.tag(idOf(this)); return name === '#doctype' ? 'html' : name[0] === '#' || host.svg(idOf(this)) ? name : name.toUpperCase(); }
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
            cloneNode(deep = false) { return node(host.clone(idOf(this), !!deep)); }
            get firstChild() { return node(host.first(idOf(this))); }
            get nextSibling() { return node(host.next(idOf(this))); }
            get previousSibling() { return node(host.previous(idOf(this))); }
            get isConnected() { return host.connected(idOf(this)); }
            get textContent() { return host.text(idOf(this)); }
            set textContent(value) { host.setText(idOf(this), String(value ?? '')); }
            appendChild(child) { host.append(idOf(this), idOf(child)); return child; }
            insertBefore(child, reference) {
              if (arguments.length < 2) throw new TypeError('Expected a reference node');
              const parent = idOf(this), id = idOf(child), before = reference == null ? -1 : idOf(reference);
              for (let i = parent; i >= 0; i = host.parent(i))
                if (id === i) throw new DOMException('Cannot insert an ancestor', 'HierarchyRequestError');
              if (before >= 0 && host.parent(before) !== parent) throw new DOMException('Not a child', 'NotFoundError');
              host.insert(parent, id, before);
              return child;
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
            get namespaceURI() { return host.svg(idOf(this)) ? 'http://www.w3.org/2000/svg' : 'http://www.w3.org/1999/xhtml'; }
            get localName() { return host.tag(idOf(this)); }
            get innerHTML() { return host.html(idOf(this)); }
            set innerHTML(value) { host.setHtml(idOf(this), value === null ? '' : String(value)); }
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
            set scrollTop(y) { host.scrollElement(idOf(this),+y); }
            scrollTo(x,y) { this.scrollTop=typeof x==='object'?x.top??this.scrollTop:y; }
            scrollBy(x,y) { this.scrollTop+=typeof x==='object'?+(x.top??0):+y; }
            scrollIntoView() { host.reveal(idOf(this)); }
            focus() { host.focus(idOf(this)); }
            blur() { if(host.active()===idOf(this))host.focus(-1); }
            getBoundingClientRect() { return host.rect(idOf(this)); }
            get style() {
              let style = styles.get(this);
              if (!style) styles.set(this, style = new CSSStyleDeclaration(this));
              return style;
            }
            click() {
              if (clicking.has(this)) return;
              clicking.add(this);
              try { const steps = dispatch('click', idOf(this), true, true); while (!steps.next().done) {} }
              finally { clicking.delete(this); }
            }
          }
        """ + SemanticBindings + TreeBindings + TableBindings + FormBindings + """
          class CSSStyleDeclaration {
            #id;
            constructor(element) { this.#id = idOf(element); }
            get cssText() { return host.attr(this.#id, 'style') ?? ''; }
            set cssText(value) { host.setAttr(this.#id, 'style', String(value)); }
            getPropertyValue(name) { return host.style(this.#id, String(name)); }
            getPropertyPriority(name) { return host.priority(this.#id, String(name)); }
            setProperty(name, value, priority = '') {
              value = String(value ?? '');
              if (value && priority != null && priority !== '') {
                if (String(priority).toLowerCase() !== 'important') return;
                value += ' !important';
              }
              host.setStyle(this.#id, String(name), value);
            }
            removeProperty(name) {
              const old = this.getPropertyValue(name);
              host.setStyle(this.#id, String(name), null);
              return old;
            }
          }
          for (const name of ['width','height','color','backgroundColor','background','opacity','transform',
            'backgroundImage','animation','animationName','animationDuration','animationIterationCount','animationFillMode',
            'animationDelay','animationDirection','animationTimingFunction',
            'filter','mask','maskImage',
            'display','fontSize','fontWeight','fontStyle','fontFamily','whiteSpace','lineHeight','textDecoration',
            'textDecorationLine','listStyleType','overflow','overflowY','position','top','left','boxSizing',
            'tableLayout','borderSpacing','borderCollapse','verticalAlign','textAlign','captionSide',
            'float','cssFloat','clear','right','bottom','inset','columns','columnCount','columnWidth','columnFill','columnSpan',
            'breakBefore','breakAfter','breakInside',
            'flex','flexFlow','flexDirection','flexWrap','flexGrow','flexShrink','flexBasis',
            'grid','gridTemplate','gridTemplateColumns','gridTemplateRows','gridTemplateAreas','gridAutoColumns','gridAutoRows','gridAutoFlow',
            'gridArea','gridColumn','gridColumnStart','gridColumnEnd','gridRow','gridRowStart','gridRowEnd',
            'gap','columnGap','rowGap','gridGap','gridColumnGap','gridRowGap','order','zIndex','minWidth','minHeight','maxWidth','maxHeight',
            'border','borderStyle','borderWidth','borderColor','borderTopWidth','borderRightWidth','borderBottomWidth','borderLeftWidth',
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
          function setAttr(target, name, value) {
            if (!host.svg(idOf(target))) name = name.toLowerCase();
            host.setAttr(idOf(target), name, value);
          }
          class HTMLCanvasElement extends HTMLElement {
            get width() { return Number(this.getAttribute('width') ?? 300); }
            set width(value) { this.setAttribute('width', value >>> 0); }
            get height() { return Number(this.getAttribute('height') ?? 150); }
            set height(value) { this.setAttribute('height', value >>> 0); }
            getContext(type) {
              if (type !== '2d') return null;
              let context = contexts.get(this);
              if (!context) {
                host.prepareCanvas(idOf(this));
                context = new CanvasRenderingContext2D(this);
                host.context(context, idOf(this));
                contexts.set(this, context);
              }
              return context;
            }
          }
        """ + CanvasBindings + """
          for (const type of [Node, Element, Document, DocumentType, DocumentFragment, Text, Comment, HTMLTemplateElement,
            HTMLCanvasElement, HTMLTitleElement, Event, EventTarget, CSSStyleDeclaration, CanvasRenderingContext2D, CanvasGradient, CanvasPattern, ImageData])
            Object.defineProperty(globalThis, type.name, { value: type, writable: true, configurable: true });
          const doc = new Document();
          nodes.set(0, doc);
          ids.set(doc, 0);
        """ + TimerBindings + SelectionBindings + """
          Object.assign(globalThis, {
            window: globalThis, document: doc,
            requestAnimationFrame(callback) {
              if (typeof callback !== 'function') throw new TypeError('Expected a frame callback');
              return host.request(callback);
            },
            cancelAnimationFrame(handle) { host.cancel(handle | 0); },
            scrollTo(x,y) { host.scroll(+y); },
            addEventListener: EventTarget.prototype.addEventListener.bind(globalThis),
            removeEventListener: EventTarget.prototype.removeEventListener.bind(globalThis),
            dispatchEvent: EventTarget.prototype.dispatchEvent.bind(globalThis)
          });
        """ + HandlerBindings + MediaBindings + ObserverBindings + URLBlobBindings + FetchBindings + NavigationBindings +
            ShadowBindings + WebAnimationBindings + ChannelBindings + """
          Object.defineProperty(globalThis, 'scrollY', { get: host.scrollY });
          return (type, id, deltaY, inputType=null, data=null) => {
            if (type === 'DOMContentLoaded') readyState = 'interactive';
            if (type === 'load' && id === -1) readyState = 'complete';
            const input = type === 'click' || type === 'wheel' || type === 'keydown';
            const cancelable = input || type === 'beforeinput';
            const bubbles = input || cancelable || type === 'input' || type.startsWith('composition') || type === 'DOMContentLoaded' || (type === 'scroll' && id === 0);
            const steps = dispatch(type, id, bubbles, cancelable, null, null, deltaY, inputType, data);
            return () => { const step = steps.next(); return !step.done ? 1 : step.value ? 0 : -1; };
          };
        })();
        """;
}
