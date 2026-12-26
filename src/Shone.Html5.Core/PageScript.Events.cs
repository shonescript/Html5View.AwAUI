using Jaunt;

namespace Shone.Html5;

internal readonly record struct PagePointer(float X, float Y, int Id = 1, string Kind = "mouse",
    int Button = 0, int Buttons = 0, int Modifiers = 0, float Pressure = 0, bool Primary = true,
    int Detail = 1, float DeltaX = 0, int DeltaMode = 0, int Related = -1);

internal sealed partial class PageScript
{
    private const string HandlerBindings = """
          for (const type of ['click','load','error','input','beforeinput','beforematch','compositionstart','compositionupdate','compositionend','scroll','wheel','toggle','beforetoggle','keydown','resize','readystatechange','loadend',
            'online','offline','blur','focus','focusin','focusout','dblclick','mousedown','mouseup','mousemove','mouseenter','mouseleave','mouseover','mouseout',
            'pointerdown','pointermove','pointerup','pointercancel','pointerover','pointerout','pointerenter','pointerleave','keyup','keypress','abort','timeout','submit','invalid','reset','change','hashchange','finish','cancel','slotchange',
            'gotpointercapture','lostpointercapture','pointerlockchange','pointerlockerror','popstate','currententrychange','navigate','navigatesuccess','navigateerror','textupdate','characterboundsupdate','textformatupdate','screenschange','currentscreenchange',
            'fullscreenchange','fullscreenerror','enterpictureinpicture','leavepictureinpicture','end','enter','pagehide','cuechange','addtrack','removetrack',
            'open','message','close','progress','loadstart','loadedmetadata','loadeddata','durationchange','canplay','canplaythrough','waiting','playing','play','pause','timeupdate','seeking','seeked','ended','volumechange','ratechange']) {
            const key = 'on' + type;
            Object.defineProperty(EventTarget.prototype, key, {
              configurable: true, enumerable: true,
              get() { return listeners.get(this)?.find(r => r.type === type && r.handler)?.callback ?? null; },
              set(value) {
                const list = listeners.get(this), r = list?.find(r => r.type === type && r.handler);
                if (typeof value !== 'function') drop(list, r);
                else if (r) r.callback = value;
                else add(this, value, type, false, false, true);
              }
            });
            Object.defineProperty(globalThis, key, Object.getOwnPropertyDescriptor(EventTarget.prototype, key));
            Object.defineProperty(HTMLElement.prototype, key, Object.getOwnPropertyDescriptor(EventTarget.prototype, key));
          }
          Object.defineProperty(globalThis, 'onClick', Object.getOwnPropertyDescriptor(EventTarget.prototype, 'onClick'));
          const inlineHandlers = new WeakMap();
          function syncInlineHandler(el, type) {
            if (!el || el.nodeType !== 1) return;
            const target = (type === 'load' || type === 'online' || type === 'offline') && el === doc.body ? globalThis : el;
            const source = el.getAttribute('on' + type);
            let map = inlineHandlers.get(el);
            if (source === null) {
              const stale = map?.get(type);
              if (stale) { map.delete(type); if (stale.record) drop(listeners.get(target), stale.record); }
              return;
            }
            if (!map) inlineHandlers.set(el, map = new Map());
            const existing = map.get(type);
            if (existing) {
              if (existing.source === source) return;
              if (existing.record) drop(listeners.get(target), existing.record);
              map.delete(type);
            }
            let callback = null;
            try {
              callback = new Function('event', 'with(document){with(this instanceof Element?this:{}){\n' + source + '\n}}');
            } catch (error) { host.report(error); }
            if (!callback) { map.set(type, { source, record: null }); return; }
            let list = listeners.get(target);
            if (!list) listeners.set(target, list = []);
            if (count >= 16384) throw new RangeError('Event listener limit exceeded');
            const record = { callback, type, capture: false, once: false, handler: true, passive: false, removed: false };
            list.push(record);
            watchInput(type, 1);
            count++;
            map.set(type, { source, record });
          }
        """;

    // These notifications cannot be cancelled with script timer handles. The parser
    // completes once; repeated scroll changes share the next rendering opportunity.
    private bool _lifecyclePending, _scrollPending;
    private bool? _connectivity;
    internal void QueueConnectivity(bool online)
    {
        // Coalesce transitions before the next turn to the net change.
        if (_connectivity.HasValue) { _connectivity = null; return; }
        _connectivity = online;
        _requestFrame?.Invoke();
    }
    private Dictionary<int, bool>? _toggles, _delivering;
    internal void QueueToggle(int id, bool wasOpen)
    {
        var pending = _toggles ??= [];
        if (pending.Count >= 4096 && !pending.ContainsKey(id)) throw new InvalidOperationException("Toggle task limit exceeded.");
        if (pending.TryAdd(id, wasOpen) && pending.Count == 1) _requestFrame?.Invoke();
    }

    private void DeliverToggles(JsEngine engine)
    {
        if (_toggles is not { Count: > 0 } batch) return;
        (_toggles, _delivering) = (_delivering, batch);
        try
        {
            foreach (var (id, wasOpen) in batch) DispatchEvent(engine, "toggle", id, wasOpen ? 1 : 0);
        }
        finally { batch.Clear(); }
    }
    internal void QueueLifecycleEvents() => _lifecyclePending = true;
    private HashSet<int>? _elementScroll, _deliveringScroll;
    internal void QueueScroll(int id)
    {
        if (id == 0) { _scrollPending = true; return; }
        var pending = _elementScroll ??= [];
        if (pending.Count >= MaxFrames && !pending.Contains(id)) throw new InvalidOperationException("Scroll event limit exceeded.");
        pending.Add(id);
    }

    private void DeliverElementScroll(JsEngine engine)
    {
        if (_elementScroll is not { Count: > 0 } batch) return;
        (_elementScroll, _deliveringScroll) = (_deliveringScroll, batch);
        try
        {
            foreach (int id in batch)
            {
                if (!_imageDom.ComposedConnected(id))
                {
                    int root = _imageDom.Tag(id) == "#document" ? id : _imageDom.DocumentOwner(id);
                    if (root <= 0 || _imageDom.FrameForDocument(root) < 0 || !_imageDom.InDocumentTree(id)) continue;
                }
                DispatchEvent(engine, "scroll", id);
            }
        }
        finally { batch.Clear(); }
    }

    private PagePointer _pointer;
    private readonly Dictionary<string,int> _pointerListeners = new(StringComparer.Ordinal);
    private readonly Dictionary<int, int> _captures = [];
    private readonly HashSet<int> _pressedPointers = [];
    private int _pointerLock = -1;
    private int _wheelListeners;
    internal bool HasWheelListeners => _wheelListeners > 0;
    internal bool HasPointerListeners => _pointerListeners.Count != 0 || _captures.Count != 0 || _pointerLock >= 0;

    internal int PointerTarget(int pointerId) => _captures.GetValueOrDefault(pointerId, _pointerLock);

    private void BindPointer(JsEngine engine)
    {
        engine.SetFunction<int, int>("__page_capture", id => _captures.GetValueOrDefault(id, -1));
        engine.SetFunction<int, int, bool>("__page_setCapture", (id, element) =>
        {
            if (element < 0) return _captures.Remove(id);
            if (!_pressedPointers.Contains(id)) return false;
            _captures[id] = element;
            return true;
        });
        engine.SetFunction<int, int>("__page_lock", element => _pointerLock = element);
        engine.SetFunction<string, int, int>("__page_watchPointer", (type, delta) =>
        {
            // Wheel listeners do not require mouse movement or hover dispatch.
            if (type == "wheel") return _wheelListeners += delta;
            int count = _pointerListeners.GetValueOrDefault(type) + delta;
            if (count > 0) _pointerListeners[type] = count;
            else _pointerListeners.Remove(type);
            return count;
        });
        engine.SetFunction("__page_pointer", (ref JsCallContext c) =>
        {
            var p = _pointer;
            return c.CreateArray([p.X, p.Y, p.Id, p.Kind, p.Button, p.Buttons, p.Modifiers,
                p.Pressure, p.Primary, p.Detail, p.DeltaX, p.DeltaMode, p.Related]);
        });
    }

    internal bool DispatchPointer(string type, int id, PagePointer pointer, float deltaY = 0)
    {
        if (type == "pointerdown" && _pressedPointers.Count < 64) _pressedPointers.Add(pointer.Id);
        bool release = type is "pointerup" or "pointercancel";
        if (release) _pressedPointers.Remove(pointer.Id);
        if (type is not ("click" or "wheel") && !_pointerListeners.ContainsKey(type) &&
            !(release && _captures.ContainsKey(pointer.Id))) return true;
        _pointer = pointer;
        try { return DispatchInput(type, id, deltaY); }
        finally
        {
            if (release) _captures.Remove(pointer.Id);
            _pointer = default;
        }
    }

    private string _key = "", _code = "";
    internal bool DispatchKey(int id, string key, bool shift, bool control, bool up = false, string code = "", int modifiers = -1, int location = 0, bool repeat = false, bool composing = false)
    {
        _key = key;
        _code = code;
        if (modifiers < 0) modifiers = (shift ? 1 : 0) | (control ? 2 : 0);
        modifiers |= (location & 3) << 5 | (repeat ? 128 : 0) | (composing ? 256 : 0);
        try { return DispatchInput(up ? "keyup" : "keydown", id, modifiers); }
        finally { _key = _code = ""; }
    }

    internal bool DispatchInput(string type, int target, float deltaY = 0)
    {
        var engine = Enter();
        try
        {
            bool allowed = DispatchEvent(engine, type, target, deltaY);
            ReportErrors(type);
            return allowed;
        }
        finally { Exit(engine); }
    }

    internal bool DispatchControlInput(string type, int target, string inputType, string? data)
    {
        var engine = Enter();
        try
        {
            bool allowed = DispatchEvent(engine, type, target, 0, inputType, data);
            ReportErrors(type);
            return allowed;
        }
        finally { Exit(engine); }
    }

    private bool DispatchEvent(JsEngine engine, string type, int target, float deltaY = 0,
        string? inputType = null, string? data = null)
    {
        _operation = type;
        _operationId = target;
        JsValue result = inputType == null ? engine.Invoke(_dispatch!, type, target, deltaY) :
            engine.Invoke(_dispatch!, new JsValue[] { type, target, deltaY, inputType, data ?? "" });
        Checkpoint(engine);
        if (type is "click" or "@focus" or "@submit" or "@picker" or "@reveal" or "@pictureclosed" or "@media") return result.AsBoolean();
        var step = JsFunction.FromValue(engine, result);
        double state;
        do
        {
            state = engine.Invoke(step).AsNumber();
            Checkpoint(engine);
        } while (state > 0);
        return state == 0;
    }
}
