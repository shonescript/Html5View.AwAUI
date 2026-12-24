using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    private readonly JsDictionaryModuleResolver? _modules;
    private readonly HashSet<string> _openModules = [];
    private JsFunction? _importInline;

    // Import through the page job queue. An await on a host response can settle
    // in a later owner turn without blocking layout or entering a second realm.
    internal void RunInlineModules(List<string> modules)
    {
        // Register every successfully compiled module before linking the graph.
        // A module may import a later inline module by its page-local identifier.
        var entries = new List<string>(modules.Count);
        for (int i = 0; i < modules.Count; i++)
        {
            string id = $"inline:{i}";
            try
            {
                _modules!.Add(id, JsCompiler.CompileModule(modules[i], CompileOptions));
                entries.Add(id);
            }
            catch (JsCompileException error)
            {
                if (OnError == null) throw;
                OnError(id,error);
            }
        }
        foreach (string id in entries)
        {
            try
            {
                var engine = Enter();
                try
                {
                    _openModules.Add(id);
                    try { engine.Invoke(_importInline!, id); }
                    catch
                    {
                        _openModules.Remove(id);
                        throw;
                    }
                    Checkpoint(engine);
                    ReportErrors(id);
                }
                finally { Exit(engine); }
            }
            catch (JsException error)
            {
                if (OnError == null) throw;
                OnError(id,error);
            }
        }
    }

    private JsValue ModuleDone(ref JsCallContext context)
    {
        if (!_openModules.Remove(context.GetString(0)!)) return default;
        if (context.ArgumentCount > 1) _reported ??= JsException.FromThrownValue(context[1]);
        if (_openModules.Count == 0) _requestFrame?.Invoke();
        return default;
    }
}
