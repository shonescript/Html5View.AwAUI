using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    private const string HandlerBindings = """
          for (const type of ['click','load','error','input','beforeinput','compositionstart','compositionupdate','compositionend','scroll','wheel','toggle','keydown','resize','readystatechange','loadend',
            'blur','focus','focusin','focusout','dblclick','mousedown','mouseup','mousemove','mouseenter','mouseleave','mouseover','mouseout',
            'pointerdown','pointermove','pointerup','pointercancel','keyup','keypress','abort','timeout','submit','invalid','reset','change','hashchange','finish','cancel','slotchange',
            'open','message','close','loadstart','loadedmetadata','playing','play','pause','timeupdate','seeking','seeked','ended']) {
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
          }
          Object.defineProperty(globalThis, 'onClick', Object.getOwnPropertyDescriptor(EventTarget.prototype, 'onClick'));
        """;

    // These notifications cannot be cancelled with script timer handles. The parser
    // completes once; repeated scroll changes share the next rendering opportunity.
    private bool _lifecyclePending, _scrollPending;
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
        try { foreach (int id in batch) DispatchEvent(engine, "scroll", id); }
        finally { batch.Clear(); }
    }

    private string _key = "";
    internal bool DispatchKey(int id, string key, bool shift, bool control)
    {
        _key = key;
        try { return DispatchInput("keydown", id, (shift ? 1 : 0) | (control ? 2 : 0)); }
        finally { _key = ""; }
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
        JsValue result = inputType == null ? engine.Invoke(_dispatch!, type, target, deltaY) :
            engine.Invoke(_dispatch!, new JsValue[] { type, target, deltaY, inputType, data ?? "" });
        Checkpoint(engine);
        if (type == "click") return result.AsBoolean();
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
