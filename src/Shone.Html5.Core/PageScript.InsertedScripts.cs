using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    private List<(int Element, string Source)>? _insertedScripts;
    private JsFunction? _inlineRunner;

    internal void QueueInsertedScript(int element, string source)
    {
        (_insertedScripts ??= []).Add((element, source));
        _requestFrame?.Invoke();
    }

    private void BindInsertedScripts(JsEngine engine, DomTree dom)
    {
        engine.SetFunction<int, bool>("__page_scriptAsync", dom.ScriptAsync);
        engine.SetFunction<int, bool, JsValue>("__page_setScriptAsync", (id, value) =>
        {
            dom.SetScriptAsync(id, value);
            return default;
        });
        engine.SetFunction<JsValue>("__page_inlineRunner", runner => _inlineRunner = JsFunction.FromValue(engine, runner));
        engine.SetFunction("__page_evalInserted", (ref JsCallContext context) =>
        {
            int previous = dom.CurrentScript;
            dom.SetCurrentScript(context.GetInt32(0));
            try { context.EvaluateScript(context.GetString(1)!); }
            finally { dom.SetCurrentScript(previous); }
            return default;
        });
    }

    // Execute after the DOM operation has published its mutation and released
    // its traversal buffers. A nested insertion has its own independent batch.
    private JsValue RunInsertedScripts(ref JsCallContext context)
    {
        if (_insertedScripts is not { } batch) return default;
        _insertedScripts = null;
        foreach (var (element, source) in batch)
            context.Call(_inlineRunner!.Value, default, [element, source]);
        return default;
    }

    // A native DOM setter has no active JS context. Its work is delivered on
    // the next owner turn, never by entering the VM inside a DOM notification.
    private void RunInsertedScripts(JsEngine engine)
    {
        if (_insertedScripts is not { } batch) return;
        _insertedScripts = null;
        foreach (var (element, source) in batch)
        {
            engine.Invoke(_inlineRunner!, element, source);
            Checkpoint(engine);
        }
    }
}
