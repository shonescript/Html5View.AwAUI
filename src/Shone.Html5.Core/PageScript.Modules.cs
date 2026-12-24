using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    private readonly JsDictionaryModuleResolver? _modules;
    private int _openModules;
    private JsFunction? _importInline;

    // Import through the page job queue. An await on a host response can settle
    // in a later owner turn without blocking layout or entering a second realm.
    internal void RunInlineModules(List<string> modules)
    {
        for (int i = 0; i < modules.Count; i++)
        {
            string id = $"inline:{i}";
            try
            {
                _modules!.Add(id, JsCompiler.CompileModule(modules[i], CompileOptions));
                _openModules++;
                var engine = Enter();
                try
                {
                    engine.Invoke(_importInline!, id);
                    Checkpoint(engine);
                    ReportErrors(id);
                }
                finally { Exit(engine); }
            }
            catch (Exception error) when (error is JsCompileException or JsException)
            {
                if (OnError == null) throw;
                OnError(id,error);
            }
        }
    }

    private JsValue ModuleDone(ref JsCallContext context)
    {
        if (context.ArgumentCount != 0) _reported ??= JsException.FromThrownValue(context[0]);
        if (--_openModules == 0) _requestFrame?.Invoke();
        return default;
    }
}
