namespace Shone.Html5;

public sealed partial class HtmlDocument
{
    private readonly Queue<ScheduledScript> _orderedScripts = [];
    private bool _drainingOrdered, _pendingInsertedScripts, _scheduleInsertedScripts;
    private int _insertedScriptCount, _insertedSourceChars, _insertedModuleCount;

    private void PrepareInsertedScript(int id)
    {
        if (_script == null || !_dom.CanStartScript(id)) return;
        bool module = string.Equals(_dom.Attribute(id, "type")?.Trim(), "module", StringComparison.OrdinalIgnoreCase);
        if (!module && !_dom.IsClassicScript(id)) return;
        string? src = _dom.Attribute(id, "src");
        string? text = src == null ? _dom.TextContent(id) : null;
        if (text is { Length: 0 }) return; // A later src or text mutation can prepare it.
        _dom.MarkScriptStarted(id);
        if (module && src == null && !_inlineModules) return;
        if (_insertedScriptCount >= 1024 || (text?.Length ?? 0) > 16 * 1024 * 1024 - _insertedSourceChars ||
            module && src == null && _insertedModuleCount >= 256)
        {
            _script.FrameEvent(id, false);
            return;
        }
        _insertedScriptCount++;
        _insertedSourceChars += text?.Length ?? 0;
        if (!module && text != null)
        {
            _script.QueueInsertedScript(id, text);
            return;
        }

        // A non-parser script is force-async unless its IDL async property was
        // set to false. defer never puts it on the parser's deferred queue.
        bool async = _dom.ScriptAsync(id);
        var item = new DomTree.ParserScript(id, null, src != null, async, false, Module: module);
        var scheduled = new ScheduledScript(_insertedScriptCount - 1, item)
        {
            Inserted = true,
            Source = text,
            Attempted = src == null,
            Completed = src == null
        };
        if (src != null)
        {
            // Freeze the URL and fetch options at preparation, before a script
            // can change its src, move the element or replace the document base.
            src = src.Trim();
            if (src.Length is > 0 and <= 4096 && !ContainsControl(src) && !src.Contains('\\') &&
                TryScriptAddress(src, out string address))
            {
                scheduled.Address = new Uri(address);
                // Capture the immutable backing data at insertion. A later
                // revokeObjectURL cannot cancel an already started request.
                if (scheduled.Address.Scheme == "blob")
                    scheduled.BlobSource = _script.BlobScriptSource(address, module);
            }
        }
        else
        {
            _insertedModuleCount++;
            scheduled.Address = StyleBase() ?? _address;
        }
        scheduled.Options = ScriptFetchOptions(id, module);
        _scheduledScripts.Add(scheduled);
        if (!async) _orderedScripts.Enqueue(scheduled);
        _pendingInsertedScripts = _scheduleInsertedScripts = true;
        _script.FrameLoading(id);
        RefreshScriptLoadCounts();
        if (_updating && !_commitDrained) _deferredWakePending = true;
        Request();
    }

    private void DrainOrderedScripts()
    {
        if (_drainingOrdered) return;
        _drainingOrdered = true;
        try
        {
            while (_orderedScripts.TryPeek(out var script) && script.Completed)
            {
                if (script.Item.Module && (script.Source != null || script.ResponseBytes.HasValue))
                {
                    if (!script.ModuleStarted)
                    {
                        if (_scheduledScripts.Count(s => s.Token != null) >= MaxActiveScriptRequests) break;
                        StartInsertedModule(script);
                    }
                    if (!script.ModuleCompleted) break;
                }
                _orderedScripts.Dequeue();
                bool loaded = script.Item.Module ? script.ModuleCompleted && script.ModuleError == null : script.Source != null;
                if (!script.Item.Module && script.Source != null)
                    EvaluateParserScript(script.Source, script.Address?.AbsoluteUri ?? "script", script.Item.Element, script.Preparation);
                script.MarkExecuted();
                _script?.FrameEvent(script.Item.Element, loaded);
                RefreshScriptLoadCounts();
            }
        }
        finally { _drainingOrdered = false; }
    }

    private void StartInsertedModule(ScheduledScript script)
    {
        if (script.Item.External) { StartExternalModuleGraph(script); return; }
        script.ModuleStarted = true;
        string id = $"inline:inserted:{script.Item.Element}";
        var graph = new ExternalModuleGraph(script) { RootId = id, ModuleCount = 1 };
        script.ModuleGraph = graph;
        try
        {
            if (_script == null) throw new InvalidOperationException("The script runtime is unavailable.");
            graph.Bytes = System.Text.Encoding.UTF8.GetByteCount(script.Source!);
            if (graph.Bytes > MaxExternalModuleBytes) throw new InvalidOperationException("Inline module graph byte budget exceeded.");
            var dependencies = _script.RegisterInsertedModule(id, script.Source!, script.Address);
            AddModuleDependencies(graph, script.Address, dependencies);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            CompleteExternalModuleGraph(graph, error);
        }
    }

    private void CompleteInsertedModule(ScheduledScript script)
    {
        if (script.Async)
        {
            script.MarkExecuted();
            _script?.FrameEvent(script.Item.Element, script.ModuleError == null);
            RefreshScriptLoadCounts();
        }
        else DrainOrderedScripts();
    }
}
