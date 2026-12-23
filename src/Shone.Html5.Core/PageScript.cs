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
    private JsEngine? _engine;
    private JsFunction? _click;
    private JsValue _window;
    private string? _lastSource;
    private JsScript? _lastScript;
    private Exception? _reported;
    private bool _running;
    private long _start, _work;
    private int _handle;
    private List<(int Handle, JsFunction? Callback)> _pending = [];
    private List<(int Handle, JsFunction? Callback)> _snapshot = [];

    internal PageScript(DomTree dom, Func<int, Rect> geometry, PageCanvas canvas, Action requestFrame,
        Action<float> scrollTo, Func<float> scrollY)
    {
        _requestFrame = requestFrame;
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
            BindTables(engine, dom);
            engine.SetFunction<string, int>("__page_element", dom.CreateElement);
            engine.SetFunction<string, int>("__page_textNode", dom.CreateText);
            engine.SetFunction<int, int>("__page_parent", dom.Parent);
            engine.SetFunction<int, int>("__page_first", dom.FirstChild);
            engine.SetFunction<int, int>("__page_next", dom.NextSibling);
            engine.SetFunction<int, int>("__page_previous", dom.PreviousSibling);
            engine.SetFunction<int, string>("__page_tag", dom.Tag);
            engine.SetFunction<int, bool>("__page_connected", dom.Connected);
            engine.SetFunction<int, string>("__page_text", dom.TextContent);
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
            engine.SetFunction<JsValue>("__page_report", value => _reported ??= JsException.FromThrownValue(value));
            BindCanvas(engine, canvas);
            _click = JsFunction.FromValue(engine, engine.Evaluate(Bindings));
            _window = engine.GetGlobal("window");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private enum DrawOp { Fill, Clear, Image }

    // Native functions on one context prototype. Only bind wrappers actually created in this realm;
    // numeric draws need no JS adapter, per-instance methods or script-visible handles.
    private static void BindCanvas(JsEngine engine, PageCanvas canvas)
    {
        var contexts = new Dictionary<JsValue, int>();
        var images = new Dictionary<JsValue, int>();
        var number = engine.GetGlobal("Number");
        engine.SetFunction<JsValue, int, JsValue>("__page_context", (context, id) => { contexts.Add(context, id); return default; });
        engine.SetFunction<JsValue, int, JsValue>("__page_source", (image, id) => { images.Add(image, id); return default; });
        engine.SetFunction<JsValue, string, JsValue>("__page_fill", (context, css) => { canvas.SetFill(contexts[context], css); return default; });
        engine.SetFunction("__page_fillRect", (ref JsCallContext c) => Draw(ref c, DrawOp.Fill), 4);
        engine.SetFunction("__page_clearRect", (ref JsCallContext c) => Draw(ref c, DrawOp.Clear), 4);
        engine.SetFunction("__page_image", (ref JsCallContext c) => Draw(ref c, DrawOp.Image), 5);

        JsValue Draw(ref JsCallContext c, DrawOp op)
        {
            if (!contexts.TryGetValue(c.This, out int id)) throw c.TypeError("Expected a canvas context.");
            int offset = 0, source = -1;
            if (op == DrawOp.Image)
            {
                if (c.ArgumentCount != 5 || !images.TryGetValue(c[0], out source))
                    throw c.TypeError("Expected an image element, x, y, width, height.");
                offset = 1;
            }
            else if (c.ArgumentCount < 4) throw c.TypeError("Expected rectangle coordinates.");
            float x = Coordinate(ref c, offset, number), y = Coordinate(ref c, offset + 1, number);
            float w = Coordinate(ref c, offset + 2, number), h = Coordinate(ref c, offset + 3, number);
            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(w) || !float.IsFinite(h)) return default;
            switch (op)
            {
                case DrawOp.Fill: canvas.FillRect(id, x, y, w, h); break;
                case DrawOp.Clear: canvas.ClearRect(id, x, y, w, h); break;
                case DrawOp.Image: canvas.DrawImage(id, source, x, y, w, h); break;
            }
            return default;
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

    internal void DispatchClick(int target)
    {
        var engine = Enter();
        try
        {
            if (target < 0) return;
            var step = JsFunction.FromValue(engine, engine.Invoke(_click!, target));
            Checkpoint(engine);
            bool more;
            do
            {
                more = engine.Invoke(step).AsBoolean();
                Checkpoint(engine);
            } while (more);
            ReportErrors();
        }
        finally { Exit(engine); }
    }

    internal bool HasFrameCallbacks => _pending.Count != 0;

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
        _requestFrame = null;
        _lastSource = null;
        _lastScript = null;
        _click = null;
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
                tag === '#doctype' ? DocumentType.prototype : tag === '#document-fragment' ? DocumentFragment.prototype : elementPrototype(tag));
              if (tag === 'img') host.source(result, id);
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
          const listeners = new WeakMap(), clicking = new Set();
          let count = 0;
          function add(target, callback, capture, once, handler) {
            let list = listeners.get(target);
            if (!list) listeners.set(target, list = []);
            if (!handler && list.some(r => !r.handler && r.callback === callback && r.capture === capture)) return;
            if (count >= 16384) throw new RangeError('Click listener limit exceeded');
            list.push({ callback, capture, once, handler, removed: false });
            count++;
          }
          function drop(list, r) {
            if (!r || r.removed) return;
            r.removed = true;
            list.splice(list.indexOf(r), 1);
            count--;
          }
          class EventTarget {
            addEventListener(type, callback, options) {
              if (type !== 'click' || callback == null) return;
              add(this, callback, typeof options === 'boolean' ? options : !!options?.capture, !!options?.once, false);
            }
            removeEventListener(type, callback, options) {
              if (type !== 'click') return;
              const list = listeners.get(this), capture = typeof options === 'boolean' ? options : !!options?.capture;
              drop(list, list?.find(r => !r.handler && r.callback === callback && r.capture === capture));
            }
            get onclick() { return listeners.get(this)?.find(r => r.handler)?.callback ?? null; }
            set onclick(value) {
              const list = listeners.get(this), r = list?.find(r => r.handler);
              if (typeof value !== 'function') drop(list, r);
              else if (r) r.callback = value;
              else add(this, value, false, false, true);
            }
            get onClick() { return this.onclick; }
            set onClick(value) { this.onclick = value; }
          }
          // A host click unwinds to Jaunt after each listener. Element.click() consumes the same
          // iterator synchronously while the outer script still occupies the JS stack.
          function* dispatch(id) {
            if (!count) { host.activate(id); return; }
            const path = [];
            for (let i = id; i >= 0; i = host.parent(i)) path.push(i);
            if (path[path.length - 1] === 0) path.push(-1);
            let stopped = false, immediate = false;
            const event = {
              type: 'click', target: node(id), currentTarget: null, bubbles: true, cancelable: true,
              defaultPrevented: false, eventPhase: 0,
              preventDefault() { this.defaultPrevented = true; },
              stopPropagation() { stopped = true; },
              stopImmediatePropagation() { stopped = immediate = true; }
            };
            for (let k = 0; k < 2 * path.length && !stopped; k++) {
              const capture = k < path.length;
              const index = capture ? path.length - 1 - k : k - path.length;
              const current = path[index] === -1 ? globalThis : nodes.get(path[index]);
              const list = listeners.get(current);
              if (!list?.length) continue;
              event.currentTarget = current;
              event.eventPhase = index === 0 ? 2 : capture ? 1 : 3;
              for (const r of list.slice()) {
                if (immediate) break;
                if (r.removed || r.capture !== capture) continue;
                if (r.once) drop(list, r);
                try {
                  if (typeof r.callback === 'function') {
                    if (r.callback.call(current, event) === false && r.handler) event.preventDefault();
                  } else r.callback.handleEvent(event);
                } catch (error) { host.report(error); }
                yield;
              }
            }
            event.currentTarget = null;
            event.eventPhase = 0;
            if (!event.defaultPrevented) host.activate(id);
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
            get nodeName() { const name = host.tag(idOf(this)); return name === '#doctype' ? 'html' : name[0] === '#' ? name : name.toUpperCase(); }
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
            getRootNode() {
              let i = idOf(this), p;
              while ((p = host.parent(i)) >= 0) i = p;
              return node(i);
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
            get localName() { return host.tag(idOf(this)); }
            get innerHTML() { return host.html(idOf(this)); }
            set innerHTML(value) { host.setHtml(idOf(this), value === null ? '' : String(value)); }
            hasAttribute(name) { return this.getAttribute(name) !== null; }
            toggleAttribute(name, force) {
              name = String(name);
              const present = this.hasAttribute(name), wanted = force === undefined ? !present : !!force;
              if (present !== wanted) setAttr(this, name.toLowerCase(), wanted ? '' : null);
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
            get tagName() { return host.tag(idOf(this)).toUpperCase(); }
            getAttribute(name) { return host.attr(idOf(this), String(name).toLowerCase()); }
            setAttribute(name, value) { setAttr(this, String(name).toLowerCase(), String(value)); }
            removeAttribute(name) { setAttr(this, String(name).toLowerCase(), null); }
            get offsetWidth() { return host.width(idOf(this)); }
            get offsetHeight() { return host.height(idOf(this)); }
            getBoundingClientRect() { return host.rect(idOf(this)); }
            get style() {
              let style = styles.get(this);
              if (!style) styles.set(this, style = new CSSStyleDeclaration(this));
              return style;
            }
            click() {
              if (clicking.has(this)) return;
              clicking.add(this);
              try { const steps = dispatch(idOf(this)); while (!steps.next().done) {} }
              finally { clicking.delete(this); }
            }
          }
        """ + SemanticBindings + TreeBindings + TableBindings + """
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
            'display','fontSize','fontWeight','fontStyle','fontFamily','whiteSpace','lineHeight','textDecoration',
            'textDecorationLine','listStyleType','overflow','position','top','left','boxSizing',
            'tableLayout','borderSpacing','borderCollapse','verticalAlign','textAlign','captionSide',
            'float','cssFloat','clear','right','bottom','inset','columns','columnCount','columnWidth','columnFill','columnSpan',
            'breakBefore','breakAfter','breakInside',
            'grid','gridTemplate','gridTemplateColumns','gridTemplateRows','gridTemplateAreas','gridAutoColumns','gridAutoRows','gridAutoFlow',
            'gridArea','gridColumn','gridColumnStart','gridColumnEnd','gridRow','gridRowStart','gridRowEnd',
            'gap','columnGap','rowGap','gridGap','gridColumnGap','gridRowGap','order','zIndex','minWidth','minHeight',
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
          const fills = new WeakMap();
          function setAttr(target, name, value) {
            host.setAttr(idOf(target), name, value);
            if (name === 'width' || name === 'height') fills.delete(contexts.get(target));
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
          class CanvasRenderingContext2D {
            constructor(canvas) { Object.defineProperty(this, 'canvas', { value: canvas }); }
            get fillStyle() { return fills.get(this) ?? '#000000'; }
            set fillStyle(value) {
              const css = String(value);
              host.fill(this, css);
              fills.set(this, css);
            }
          }
          Object.assign(CanvasRenderingContext2D.prototype, {
            fillRect: host.fillRect, clearRect: host.clearRect, drawImage: host.image
          });
          for (const type of [Node, Element, Document, DocumentType, DocumentFragment, Text, Comment, HTMLTemplateElement,
            HTMLCanvasElement, HTMLTitleElement, EventTarget, CSSStyleDeclaration, CanvasRenderingContext2D])
            Object.defineProperty(globalThis, type.name, { value: type, writable: true, configurable: true });
          const doc = new Document();
          nodes.set(0, doc);
          ids.set(doc, 0);
          Object.assign(globalThis, {
            window: globalThis, document: doc,
            requestAnimationFrame(callback) {
              if (typeof callback !== 'function') throw new TypeError('Expected a frame callback');
              return host.request(callback);
            },
            cancelAnimationFrame(handle) { host.cancel(handle | 0); },
            scrollTo(x,y) { host.scroll(+y); },
            addEventListener: EventTarget.prototype.addEventListener.bind(globalThis),
            removeEventListener: EventTarget.prototype.removeEventListener.bind(globalThis)
          });
          for (const key of ['onclick', 'onClick']) Object.defineProperty(globalThis, key,
            Object.getOwnPropertyDescriptor(EventTarget.prototype, key));
          Object.defineProperty(globalThis, 'scrollY', { get: host.scrollY });
          return id => { const steps = dispatch(id); return () => !steps.next().done; };
        })();
        """;
}
