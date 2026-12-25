using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    private readonly JsDictionaryModuleResolver? _modules;
    private readonly IJsModuleResolver? _moduleResolver;
    private readonly HashSet<string> _openModules = [];
    private readonly Dictionary<string, List<Action<Exception?>>> _moduleCompletions = new(StringComparer.Ordinal);
    private JsFunction? _importInline;

    private sealed class PageModuleResolver(JsDictionaryModuleResolver modules) : IJsModuleResolver
    {
        public JsModuleSource? Resolve(string specifier, string? referrerId)
        {
            if (TryExternalModuleId(specifier, referrerId, out string id)) return modules.Resolve(id, null);
            return modules.Resolve(specifier, referrerId);
        }

        public JsModuleSource? Resolve(string specifier, string? referrerId,
            IReadOnlyDictionary<string, string> attributes)
        {
            // Jaunt's dictionary resolver currently exposes the two-argument
            // overload. Import attributes are accepted by the page resolver so
            // the engine can use the common resolver contract, but do not alter
            // module lookup here.
            if (TryExternalModuleId(specifier, referrerId, out string id)) return modules.Resolve(id, null);
            return modules.Resolve(specifier, referrerId);
        }

        private static bool TryExternalModuleId(string specifier, string? referrerId, out string id)
        {
            id = "";
            Uri? basis = Uri.TryCreate(referrerId, UriKind.Absolute, out var referrer) &&
                referrer.Scheme is "http" or "https" ? referrer : null;
            bool absolute = Uri.TryCreate(specifier, UriKind.Absolute, out var requested);
            bool external = absolute && requested!.Scheme is "http" or "https" || basis != null;
            if (!external) return false;
            bool valid = basis == null
                ? absolute
                : Uri.TryCreate(basis, specifier, out requested);
            if (!valid || requested == null || requested.Scheme is not ("http" or "https") ||
                requested.Host.Length == 0 || requested.UserInfo.Length != 0) return false;
            id = requested.GetLeftPart(UriPartial.Query);
            return true;
        }
    }

    internal IReadOnlyList<string> RegisterExternalModule(string id, string source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(source);
        var module = JsCompiler.CompileModule(source, new JsCompileOptions
        {
            SourceName = id,
            MaxSourceLength = CompileOptions.MaxSourceLength,
            MaxNestingDepth = CompileOptions.MaxNestingDepth,
            MaxNodes = CompileOptions.MaxNodes,
            Timeout = Deadline
        });
        _modules!.Add(id, module);
        return module.RequestedModules;
    }

    internal void RunExternalModule(string id, Action<Exception?> completed)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(completed);
        var engine = Enter();
        try
        {
            if (_moduleCompletions.TryGetValue(id, out var waiting))
            {
                waiting.Add(completed);
                return;
            }
            _moduleCompletions.Add(id, [completed]);
            _openModules.Add(id);
            try { engine.Invoke(_importInline!, id); }
            catch
            {
                _openModules.Remove(id);
                _moduleCompletions.Remove(id);
                throw;
            }
            Checkpoint(engine);
            ReportErrors(id);
        }
        catch (Exception error)
        {
            if (_moduleCompletions.Remove(id, out var callbacks))
                foreach (var callback in callbacks) callback(error);
            throw;
        }
        finally { Exit(engine); }
    }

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
        string id = context.GetString(0)!;
        if (!_openModules.Remove(id)) return default;
        Exception? error = null;
        if (context.ArgumentCount > 1)
        {
            error = JsException.FromThrownValue(context[1]);
            _reported ??= error;
        }
        if (_moduleCompletions.Remove(id, out var callbacks))
            foreach (var completed in callbacks) completed(error);
        if (_openModules.Count == 0) _requestFrame?.Invoke();
        return default;
    }
}
