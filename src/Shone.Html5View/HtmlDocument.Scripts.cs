using System.Text;
using Jaunt;

namespace Shone.Html5;

public sealed partial class HtmlDocument
{
    private const int MaxExternalScriptRequests = 256;
    private const int MaxExternalScriptBytes = HtmlHostResponse.MaxResourceBytes;

    private sealed class PendingParserScript(int element)
    {
        internal readonly int Element = element;
        internal long Generation;
        internal HtmlHostRequestToken? Token;
        internal Task<PreparedClassic>? Preparation;
        internal bool ParserContinued;
    }

    private sealed class ScheduledScript(int index, DomTree.ParserScript item)
    {
        internal readonly int Index = index;
        internal readonly DomTree.ParserScript Item = item;
        internal bool Async = item.Async;
        internal bool Defer = !item.Async && (item.Module || item.Defer);
        internal bool Attempted;
        internal bool Completed;
        internal bool Executed;
        internal bool ModuleStarted;
        internal bool ModuleCompleted;
        internal bool Inserted;
        internal HtmlFetchOptions? Options;
        internal Exception? ModuleError;
        internal ReadOnlyMemory<byte>? ResponseBytes;
        internal ReadOnlyMemory<byte>? BlobSource;
        internal long Generation;
        internal HtmlHostRequestToken? Token;
        internal string? Source;
        internal Task<PreparedClassic>? Preparation;
        internal Uri? Address;
        internal ExternalModuleGraph? ModuleGraph;

        internal void MarkExecuted()
        {
            Executed = true;
            Source = null;
            Preparation = null;
            ResponseBytes = null;
            BlobSource = null;
            ModuleGraph = null;
        }
    }

    private sealed class ExternalModuleGraph(ScheduledScript scheduled)
    {
        internal readonly ScheduledScript Scheduled = scheduled;
        internal readonly Queue<(Uri Address, Uri Referrer, string? Type)> Pending = [];
        internal readonly HashSet<string> Discovered = new(StringComparer.Ordinal);
        internal readonly HashSet<string> Registered = new(StringComparer.Ordinal);
        internal string? RootId;
        internal int ModuleCount;
        internal long Bytes;
    }

    private sealed record ExternalModuleCache(Uri Address, IReadOnlyList<Jaunt.JsModuleRequest> Dependencies);

    private int _parserScriptIndex, _externalScriptRequests, _externalScriptBytes;
    private long _externalScriptGeneration;
    private PendingParserScript? _pendingParserScript;
    private readonly List<ScheduledScript> _scheduledScripts = [];
    private readonly List<ScheduledScript> _deferredScripts = [];
    private readonly Dictionary<string, ExternalModuleCache> _externalModuleCache = new(StringComparer.Ordinal);
    private const int MaxActiveScriptRequests = 12;
    private const int MaxModulesPerEntry = 256;
    private const int MaxExternalModuleCount = 256;
    private const int MaxExternalModuleBytes = 16 * 1024 * 1024;
    private int _externalModuleCount;
    private bool _drainingDeferred;
    private bool _deferredWakePending;
    private bool _inlineModuleRegistryReady;
    private bool _parserInteractive;
    private bool _lifecycleRequested;
    // Parser-blocking external classic scripts are admitted on the first frame
    // after initial layout. This keeps initial DOM construction synchronous while
    // preserving the host-owned fetch boundary.
    private bool _parserNetworkArmed;

    private void RunParserScripts()
    {
        while (_parserScriptIndex < _dom.Scripts.Count)
        {
            var item = _dom.Scripts[_parserScriptIndex];
            if (item.External)
            {
                if (_script == null)
                {
                    ContinueParserScript();
                    continue;
                }
                if (item.Async || item.Defer || item.Module)
                {
                    var scheduled = new ScheduledScript(_parserScriptIndex, item);
                    _scheduledScripts.Add(scheduled);
                    if (scheduled.Defer) _deferredScripts.Add(scheduled);
                    RefreshScriptLoadCounts();
                    StartScheduledScripts();
                    ContinueParserScript();
                    continue;
                }
                var pending = _pendingParserScript = new(item.Element);
                string? scriptSource = _dom.Attribute(item.Element, "src")?.Trim();
                bool deferrable = scriptSource is { Length: > 0 and <= 4096 } &&
                    !scriptSource.StartsWith("data:", StringComparison.OrdinalIgnoreCase) &&
                    !ContainsControl(scriptSource) && !scriptSource.Contains('\\') && TryScriptAddress(scriptSource, out _);
                // Invalid or local sources settle at parse time. Valid HTTP(S)
                // parser requests wait until the first frame owns the fetch turn.
                if (_parserNetworkArmed || !deferrable) StartPendingParserScript();
                else
                {
                    pending.ParserContinued = true;
                    ContinueParserScript();
                }
                return;
            }

            if (item.Module && item.InlineModuleIndex >= 0)
            {
                if (_script != null && _inlineModules)
                {
                    var scheduled = new ScheduledScript(_parserScriptIndex, item)
                    {
                        Attempted = true,
                        Completed = true,
                        Source = item.Source
                    };
                    _scheduledScripts.Add(scheduled);
                    _deferredScripts.Add(scheduled);
                    RefreshScriptLoadCounts();
                }
                ContinueParserScript();
                continue;
            }

            if (_script != null && item.Source is { } source)
                EvaluateParserScript(source, $"script[{_parserScriptIndex + 1}]", item.Element);
            ContinueParserScript();
        }
        DrainDeferredScripts();
    }

    // A hard Jaunt limit faults the entire realm. Release its callbacks and report the
    // failing turn, keeping the already parsed DOM available for layout and painting.
    private void ReportTurnError(string source, Exception error)
    {
        if (error is JsLimitExceededException or TimeoutException or JsEngineFaultedException && _script is { } runtime)
        {
            source += runtime.LimitContext;
            _script = null;
            _dom.DisclosureChanged -= runtime.QueueToggle;
            runtime.Dispose();
            _pending = true;
        }
        ReportScriptError(source, error);
    }

    private void RunScriptTurn(string source, Action<PageScript, HtmlDocument> action)
    {
        if (_script is not { } runtime) return;
        try { action(runtime, this); }
        catch (Exception error) when (error is JsException or JsLimitExceededException or TimeoutException or JsEngineFaultedException)
        {
            ReportTurnError(source, error);
        }
    }

    private void EvaluateParserScript(string source, string name, int element, Task<PreparedClassic>? preparation = null)
    {
        if (_script is not { } runtime) return;
        try
        {
            if (preparation is { IsCompletedSuccessfully: true } && preparation.Result is { } prepared &&
                prepared.Name == name && prepared.Source == source)
            {
                runtime.Evaluate(source, name, element, prepared.Script, prepared.Error);
            }
            else runtime.Evaluate(source, name, element);
        }
        catch (Exception error) when (error is JsCompileException or JsException or JsLimitExceededException or TimeoutException or JsEngineFaultedException)
        {
            if (error is JsLimitExceededException or TimeoutException or JsEngineFaultedException)
                name += $" (scriptBytes={Encoding.UTF8.GetByteCount(source)}, element={element})";
            ReportTurnError(name, error);
        }
    }

    private void ContinueParserScript()
    {
        // The tokenizer already read past async, defer and module scripts.
        // Advancing twice moves the next document.write past its consumer.
        if (_dom.Scripts[_parserScriptIndex++].ParserBlocking) _dom.ContinueAfterScript();
        _script?.InitializeImportMaps(_dom.InlineImportMaps);
    }

    private void StartPendingParserScript()
    {
        if (_pendingParserScript is not { Token: null } pending) return;
        _script?.FrameLoading(pending.Element);
        string? source = _dom.Attribute(pending.Element, "src")?.Trim();
        if (source is not { Length: > 0 and <= 4096 } || ContainsControl(source) || source.Contains('\\') ||
            _externalScriptRequests >= MaxExternalScriptRequests)
        {
            _script?.FrameEvent(pending.Element, false);
            FinishPendingParserScript(pending, pending.Generation);
            return;
        }

        if (!TryScriptAddress(source, out string target))
        {
            _script?.FrameEvent(pending.Element, false);
            FinishPendingParserScript(pending, pending.Generation);
            return;
        }

        long generation = pending.Generation = ++_externalScriptGeneration;
        _externalScriptRequests++;
        if (target.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            CompleteParserScriptRequest(pending, generation, ReadDataScript(target), null);
            return;
        }
        if (target.StartsWith("blob:", StringComparison.Ordinal))
        {
            CompleteParserScriptRequest(pending, generation, _script?.ReadBlobScript(target, false), null);
            return;
        }
        try
        {
            var token = StartScriptFetch("GET", target, default, [new("Accept", "text/javascript, application/javascript, */*;q=0.8")],
                ScriptFetchOptions(pending.Element),
                (response, error) => CompleteParserScriptRequest(pending, generation, response, error));
            if (ReferenceEquals(_pendingParserScript, pending) && pending.Generation == generation)
                pending.Token = token;
            else
                CancelHostRequest(token);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            CompleteParserScriptRequest(pending, generation, null, error);
        }
    }

    private void StartScheduledScripts()
    {
        int active = _scheduledScripts.Count(script => script.Token != null);
        for (int i = 0, count = _scheduledScripts.Count; i < count; i++)
        {
            var scheduled = _scheduledScripts[i];
            if (active >= MaxActiveScriptRequests) return;
            if (scheduled.Attempted || scheduled.Completed || scheduled.Token != null) continue;
            scheduled.Attempted = true;
            string? source = scheduled.Inserted ? scheduled.Address?.AbsoluteUri : _dom.Attribute(scheduled.Item.Element, "src")?.Trim();
            if (source is not { Length: > 0 and <= 4096 } || ContainsControl(source) || source.Contains('\\') ||
                _externalScriptRequests >= MaxExternalScriptRequests || !TryScriptAddress(source, out string target))
            {
                CompleteScheduledScript(scheduled, scheduled.Generation, null, null, scheduleMore: false);
                continue;
            }

            long generation = scheduled.Generation = ++_externalScriptGeneration;
            _externalScriptRequests++;
            scheduled.Address = new Uri(target);
            if (scheduled.Address.Scheme == "data")
            {
                _script?.FrameLoading(scheduled.Item.Element);
                CompleteScheduledScript(scheduled, generation, scheduled.Item.Module ? null : ReadDataScript(target),
                    null, scheduleMore: false);
                continue;
            }
            if (scheduled.Address.Scheme == "blob")
            {
                _script?.FrameLoading(scheduled.Item.Element);
                var response = scheduled.Inserted
                    ? scheduled.BlobSource is { } blob ? new HtmlHostResponse(200, null, blob) : null
                    : _script?.ReadBlobScript(target, scheduled.Item.Module);
                scheduled.BlobSource = null;
                CompleteScheduledScript(scheduled, generation, response, null, scheduleMore: false);
                continue;
            }
            try
            {
                _script?.FrameLoading(scheduled.Item.Element);
                var token = StartScriptFetch("GET", target, default,
                    [new("Accept", "text/javascript, application/javascript, */*;q=0.8")],
                    scheduled.Options ?? ScriptFetchOptions(scheduled.Item.Element, scheduled.Item.Module),
                    (response, error) => CompleteScheduledScript(scheduled, generation, response, error));
                if (scheduled.Generation == generation && !scheduled.Completed) scheduled.Token = token;
                else CancelHostRequest(token);
                if (scheduled.Token != null) active++;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                CompleteScheduledScript(scheduled, generation, null, error, scheduleMore: false);
            }
        }
    }

    private HtmlFetchOptions ScriptFetchOptions(int element, bool module = false, Uri? referrerSource = null)
    {
        string? crossOrigin = _dom.Attribute(element, "crossorigin")?.Trim().ToLowerInvariant();
        string? referrer = _dom.Attribute(element, "referrerpolicy")?.Trim().ToLowerInvariant();
        if (referrer is not ("no-referrer" or "no-referrer-when-downgrade" or "same-origin" or "origin" or
            "strict-origin" or "origin-when-cross-origin" or "strict-origin-when-cross-origin" or "unsafe-url"))
            referrer = "";
        string credentials = crossOrigin == "use-credentials" ? "include" : "same-origin";
        return new(false, false, referrer, credentials, CorsMode: module || crossOrigin != null,
            ReferrerSource: referrerSource);
    }

    private void CompleteScheduledScript(ScheduledScript scheduled, long generation,
        HtmlHostResponse? response, Exception? error, bool scheduleMore = true)
    {
        bool withinBudget = ChargeExternalScriptResponse(response);
        if (_disposed || scheduled.Generation != generation || scheduled.Completed || scheduled.Executed) return;
        scheduled.Token = null;
        bool success = error == null && response is { StatusCode: >= 200 and < 300 } &&
            withinBudget;
        scheduled.Completed = true;
        // RegisterModuleSource decodes modules on demand, after its cache lookup.
        // Keep only the response snapshot until then, including across suspension.
        // A null byte[] implicitly converts to a non-null, empty ReadOnlyMemory.
        // Keep failure distinct from a successful zero-byte module.
        scheduled.ResponseBytes = success && scheduled.Item.Module ? response!.Body : (ReadOnlyMemory<byte>?)null;
        scheduled.Source = success && !scheduled.Item.Module ? ClassicSource(response!, scheduled.Preparation) : null;
        if (response?.FinalUrl is { } finalUrl) scheduled.Address = finalUrl;
        if (scheduled.Inserted && !scheduled.Async)
        {
            DrainOrderedScripts();
        }
        else if (scheduled.Item.Module)
        {
            if (scheduled.Async && scheduled.ResponseBytes.HasValue) StartExternalModuleGraph(scheduled);
            else if (scheduled.Async)
            {
                scheduled.MarkExecuted();
                _script?.FrameEvent(scheduled.Item.Element, false);
            }
        }
        else if (scheduled.Async)
        {
            if (scheduled.Source is { } source)
            {
                EvaluateParserScript(source, ScriptName(scheduled), scheduled.Item.Element, scheduled.Preparation);
            }
            scheduled.MarkExecuted();
            _script?.FrameEvent(scheduled.Item.Element, success);
        }
        RefreshScriptLoadCounts();
        if (!scheduled.Async && !scheduled.Inserted) DrainDeferredScripts();
        if (scheduleMore) StartScheduledScripts();
        Request();
    }

    private void DrainDeferredScripts()
    {
        if (_drainingDeferred || !_dom.ParserComplete || _pendingParserScript != null ||
            _parserScriptIndex < _dom.Scripts.Count) return;
        if (_inlineModules && !_inlineModuleRegistryReady && _dom.InlineModules is { } modules && _script is { } runtime)
        {
            runtime.RegisterInlineModules(modules);
            _inlineModuleRegistryReady = true;
        }
        if (_parserInteractive && _deferredScripts.Count == 0) return;
        _drainingDeferred = true;
        try
        {
            // Parsing finishes before deferred scripts run, even if their requests are still in flight.
            if (!_parserInteractive)
            {
                _parserInteractive = true;
                RunScriptTurn("readystatechange", static (runtime, _) => runtime.DispatchInput("@interactive", 0));
            }
            while (_deferredScripts.Count != 0)
            {
                ScheduledScript script = _deferredScripts[0];
                if (!script.Completed) break;
                if (script.Item.Module && (script.ModuleStarted || script.Item.InlineModuleIndex >= 0 ||
                    script.ResponseBytes.HasValue))
                {
                    if (!script.ModuleStarted)
                    {
                        if (script.Item.InlineModuleIndex >= 0) StartInlineModule(script);
                        else StartExternalModuleGraph(script);
                    }
                    if (!script.ModuleCompleted) break;
                    _deferredScripts.RemoveAt(0);
                    script.MarkExecuted();
                    _script?.FrameEvent(script.Item.Element, script.ModuleError == null);
                    RefreshScriptLoadCounts();
                    continue;
                }
                _deferredScripts.RemoveAt(0);
                bool loaded = script.Source != null;
                if (script.Source is { } source)
                    EvaluateParserScript(source, ScriptName(script), script.Item.Element, script.Preparation);
                script.MarkExecuted();
                _script?.FrameEvent(script.Item.Element, loaded);
                RefreshScriptLoadCounts();
            }
        }
        finally { _drainingDeferred = false; }
    }

    private void StartInlineModule(ScheduledScript scheduled)
    {
        scheduled.ModuleStarted = true;
        if (_script is not { } runtime)
        {
            CompleteInlineModule(scheduled, new InvalidOperationException("The script runtime is unavailable."));
            return;
        }
        try { runtime.RunInlineModule(scheduled.Item.InlineModuleIndex, error => CompleteInlineModule(scheduled, error)); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (error is JsLimitExceededException or TimeoutException or JsEngineFaultedException)
                ReportTurnError($"inline:{scheduled.Item.InlineModuleIndex}", error);
            CompleteInlineModule(scheduled, error);
        }
    }

    private void CompleteInlineModule(ScheduledScript scheduled, Exception? error)
    {
        if (_disposed || scheduled.ModuleCompleted) return;
        scheduled.ModuleCompleted = true;
        scheduled.ModuleError = error;
        if (!_updating && !_drainingDeferred) DrainDeferredScripts();
        if (_updating && !_commitDrained) _deferredWakePending = true;
        Request();
    }

    private void StartExternalModuleGraph(ScheduledScript scheduled)
    {
        if (scheduled.ModuleStarted || scheduled.ResponseBytes is not { } bytes || scheduled.Address == null) return;
        scheduled.ModuleStarted = true;
        var graph = new ExternalModuleGraph(scheduled);
        scheduled.ModuleGraph = graph;
        try
        {
            RegisterModuleSource(graph, scheduled.Address, bytes, null);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            CompleteExternalModuleGraph(graph, error);
        }
    }

    private void RegisterModuleSource(ExternalModuleGraph graph, Uri address, ReadOnlyMemory<byte> bytes,
        string? type, Uri? requestedAddress = null)
    {
        string id = PageScript.ModuleAddressId(address);
        string? requestedId = requestedAddress == null ? null : PageScript.ModuleAddressId(requestedAddress);
        string moduleKey = ModuleGraphKey(id, type);
        if (!graph.Registered.Add(moduleKey))
        {
            if (requestedId != null && _script is { } existingRuntime)
                existingRuntime.RegisterExternalModuleAlias(id, requestedId, type);
            ContinueModuleGraph(graph);
            return;
        }
        if (bytes.Length > MaxExternalModuleBytes - graph.Bytes)
            throw new InvalidOperationException("External module graph byte budget exceeded.");
        graph.Bytes += bytes.Length;
        graph.Discovered.Add(moduleKey);
        if (type == null) graph.RootId ??= id;
        if (graph.ModuleCount >= MaxModulesPerEntry)
            throw new InvalidOperationException("External module graph budget exceeded.");
        graph.ModuleCount++;
        if (!_externalModuleCache.TryGetValue(moduleKey, out var cached))
        {
            if (_externalModuleCount >= MaxExternalModuleCount)
                throw new InvalidOperationException("External module graph budget exceeded.");
            if (_script is not { } runtime) throw new InvalidOperationException("The script runtime is unavailable.");
            string source = DecodeExternalScript(bytes.Span);
            cached = new(address, runtime.RegisterExternalModule(id, bytes, source, type, requestedId));
            _externalModuleCache.Add(moduleKey, cached);
            _externalModuleCount++;
        }
        else if (requestedId != null && _script is { } existingRuntime)
            existingRuntime.RegisterExternalModuleAlias(id, requestedId, type);
        AddModuleDependencies(graph, cached.Address, cached.Dependencies);
    }

    private void AddModuleDependencies(ExternalModuleGraph graph, Uri? address, IReadOnlyList<JsModuleRequest> dependencies)
    {
        foreach (var request in dependencies)
        {
            if (_script == null || !_script.TryResolveDynamicModuleAddress(request.Specifier, address?.AbsoluteUri, out var dependency))
                throw new InvalidOperationException("Cannot resolve module specifier: " + request.Specifier);
            request.Attributes.TryGetValue("type", out string? dependencyType);
            string dependencyKey = ModuleGraphKey(PageScript.ModuleAddressId(dependency), dependencyType);
            if (graph.Discovered.Contains(dependencyKey)) continue;
            if (graph.ModuleCount + graph.Pending.Count >= MaxModulesPerEntry)
                throw new InvalidOperationException("External module graph budget exceeded.");
            if (graph.Discovered.Add(dependencyKey)) graph.Pending.Enqueue((dependency, address ?? dependency, dependencyType));
        }
        ContinueModuleGraph(graph);
    }

    private void ContinueModuleGraph(ExternalModuleGraph graph)
    {
        if (graph.Pending.TryDequeue(out var next)) StartModuleDependency(graph, next.Address, next.Referrer, next.Type);
        else StartExternalModuleEvaluation(graph, graph.RootId!);
    }

    private void StartModuleDependency(ExternalModuleGraph graph, Uri address, Uri referrer, string? type)
    {
        ScheduledScript scheduled = graph.Scheduled;
        if (_externalScriptRequests >= MaxExternalScriptRequests)
        {
            CompleteExternalModuleGraph(graph, new InvalidOperationException("External script request budget exceeded."));
            return;
        }
        long generation = scheduled.Generation = ++_externalScriptGeneration;
        _externalScriptRequests++;
        if (address.Scheme == "blob")
        {
            CompleteModuleDependency(graph, generation, address, type,
                _script?.ReadBlobScript(address.AbsoluteUri, true, type), null);
            return;
        }
        if (referrer.Scheme == "blob") referrer = _address ?? address;
        try
        {
            var token = StartScriptFetch("GET", address.GetLeftPart(UriPartial.Query), default,
                [new("Accept", ModuleAccept(type))],
                scheduled.Options is { } options ? options with { ReferrerSource = referrer } :
                    ScriptFetchOptions(scheduled.Item.Element, module: true, referrerSource: referrer),
                (response, error) => CompleteModuleDependency(graph, generation, address, type, response, error));
            if (ReferenceEquals(scheduled.ModuleGraph, graph) && scheduled.Generation == generation)
                scheduled.Token = token;
            else CancelHostRequest(token);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            CompleteExternalModuleGraph(graph, error);
        }
    }

    private void CompleteModuleDependency(ExternalModuleGraph graph, long generation, Uri requested, string? type,
        HtmlHostResponse? response, Exception? error)
    {
        bool withinBudget = ChargeExternalScriptResponse(response);
        ScheduledScript scheduled = graph.Scheduled;
        if (_disposed || !ReferenceEquals(scheduled.ModuleGraph, graph) || scheduled.Generation != generation) return;
        scheduled.Token = null;
        if (error != null || response is not { StatusCode: >= 200 and < 300 } || !withinBudget)
        {
            CompleteExternalModuleGraph(graph, error ?? new IOException("External module request failed."));
            return;
        }
        Uri finalAddress = response.FinalUrl ?? requested;
        try { RegisterModuleSource(graph, finalAddress, response.Body, type, requested); }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            CompleteExternalModuleGraph(graph, failure);
        }
    }

    private static string ModuleGraphKey(string id, string? type) => id + "\0" + (type ?? "");

    private static string ModuleAccept(string? type) => type switch
    {
        "json" => "application/json, */*;q=0.8",
        "text" => "text/plain, */*;q=0.8",
        "bytes" => "application/octet-stream, */*;q=0.8",
        _ => "text/javascript, application/javascript, */*;q=0.8"
    };

    private void StartExternalModuleEvaluation(ExternalModuleGraph graph, string rootId)
    {
        if (_script is not { } runtime)
        {
            CompleteExternalModuleGraph(graph, new InvalidOperationException("The script runtime is unavailable."));
            return;
        }
        try { runtime.RunExternalModule(rootId, error => CompleteExternalModuleGraph(graph, error)); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (error is JsLimitExceededException or TimeoutException or JsEngineFaultedException)
                ReportTurnError(rootId, error);
            CompleteExternalModuleGraph(graph, error);
        }
    }

    private void CompleteExternalModuleGraph(ExternalModuleGraph graph, Exception? error)
    {
        ScheduledScript scheduled = graph.Scheduled;
        if (_disposed || !ReferenceEquals(scheduled.ModuleGraph, graph) || scheduled.ModuleCompleted) return;
        if (error is JsCompileException) ReportScriptError(graph.RootId ?? "module", error);
        scheduled.Token = null;
        scheduled.ModuleCompleted = true;
        scheduled.ModuleError = error;
        if (scheduled.Inserted) CompleteInsertedModule(scheduled);
        else if (scheduled.Async)
        {
            scheduled.MarkExecuted();
            _script?.FrameEvent(scheduled.Item.Element, error == null);
            RefreshScriptLoadCounts();
        }
        else if (!_updating) DrainDeferredScripts();
        if (_updating && !_commitDrained) _deferredWakePending = true;
        Request();
    }

    private static string ScriptName(ScheduledScript script) =>
        script.Address is { Scheme: not "data" } address ? address.AbsoluteUri : $"script[{script.Index + 1}]";

    // Classic script data URLs use the same URL length, request and response
    // budgets as other script sources. Never send their contents to the host.
    private static HtmlHostResponse? ReadDataScript(string url)
    {
        int comma = url.IndexOf(',');
        if (comma < 5) return null;
        var metadata = url.AsSpan(5, comma - 5).Trim();
        int separator = metadata.IndexOf(';');
        string type = (separator < 0 ? metadata : metadata[..separator]).Trim().ToString().ToLowerInvariant();
        if (type is not ("text/javascript" or "application/javascript" or "text/ecmascript" or
            "application/ecmascript" or "application/x-javascript")) return null;
        var data = url.AsSpan(comma + 1);
        if (data.IndexOf('#') is >= 0 and var fragment) data = data[..fragment];
        if (metadata.EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
            return DataUrl.TryBase64(data, MaxExternalScriptBytes, out var bytes) ? new(200, null, bytes) : null;
        return new(200, null, Encoding.UTF8.GetBytes(Uri.UnescapeDataString(data.ToString())));
    }

    private bool TryScriptAddress(string raw, out string target)
    {
        if (raw.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            target = raw;
            return Uri.TryCreate(raw, UriKind.Absolute, out var data) && data.AbsoluteUri.Length <= 4096;
        }
        if (PageScript.TryBlobAddress(raw, out var blob))
        {
            target = blob.AbsoluteUri;
            return true;
        }
        target = "";
        Uri? basis = StyleBase() ?? _address;
        bool valid = basis != null
            ? Uri.TryCreate(basis, raw, out var address)
            : Uri.TryCreate(raw, UriKind.Absolute, out address);
        if (!valid || address == null ||
            address.Scheme is not ("http" or "https") || address.Host.Length == 0 || address.UserInfo.Length != 0 ||
            address.AbsoluteUri.Length > 4096)
            return false;
        target = address.GetLeftPart(UriPartial.Query);
        return target.Length is > 0 and <= 4096;
    }

    private void CompleteParserScriptRequest(PendingParserScript pending, long generation,
        HtmlHostResponse? response, Exception? error)
    {
        bool withinBudget = ChargeExternalScriptResponse(response);
        if (_disposed || !ReferenceEquals(_pendingParserScript, pending) || pending.Generation != generation) return;
        pending.Token = null;
        bool success = error == null && response is { StatusCode: >= 200 and < 300 } &&
            withinBudget;
        if (success && response is { } accepted && _script is { } runtime)
        {
            string source = ClassicSource(accepted, pending.Preparation);
            string? name = accepted.FinalUrl?.AbsoluteUri ?? _dom.Attribute(pending.Element, "src")?.Trim();
            if (name == null || name.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                name = $"script[{_parserScriptIndex + 1}]";
            EvaluateParserScript(source, name, pending.Element, pending.Preparation);
        }
        _script?.FrameEvent(pending.Element, success);
        FinishPendingParserScript(pending, generation);
    }

    private void FinishPendingParserScript(PendingParserScript pending, long generation)
    {
        if (!ReferenceEquals(_pendingParserScript, pending) || pending.Generation != generation) return;
        _pendingParserScript = null;
        if (!pending.ParserContinued) ContinueParserScript();
        RunParserScripts();
        QueueParserLifecycle();
        Request();
    }

    private void ParserScriptSourceChanged(int element)
    {
        if (_pendingParserScript is { } pending && pending.Element == element)
        {
            HtmlHostRequestToken? previous = pending.Token;
            pending.Token = null;
            pending.Generation = ++_externalScriptGeneration;
            pending.Preparation = null;
            if (previous != null)
            {
                CancelPreparation(previous);
                CancelHostRequest(previous);
            }
            StartPendingParserScript();
            return;
        }
        foreach (var scheduled in _scheduledScripts)
        {
            if (scheduled.Item.Element != element || scheduled.Executed || scheduled.Inserted) continue;
            if (scheduled.Item.Module && scheduled.ModuleStarted && scheduled.Token == null) return;
            HtmlHostRequestToken? previous = scheduled.Token;
            scheduled.Token = null;
            scheduled.Generation = ++_externalScriptGeneration;
            scheduled.Attempted = false;
            scheduled.Completed = false;
            scheduled.Source = null;
            scheduled.Preparation = null;
            scheduled.ResponseBytes = null;
            scheduled.ModuleGraph = null;
            scheduled.ModuleStarted = false;
            scheduled.ModuleCompleted = false;
            scheduled.ModuleError = null;
            if (previous != null)
            {
                CancelPreparation(previous);
                CancelHostRequest(previous);
            }
            StartScheduledScripts();
            return;
        }
    }

    private void ResumeParserScriptRequest()
    {
        _scheduleInsertedScripts = false;
        if (_lifecycleRequested && !_pendingInsertedScripts && (_script?.PendingExternalScripts is null or 0)) return;
        if (_pendingParserScript is { Token: null }) StartPendingParserScript();
        StartScheduledScripts();
        for (int i = 0, count = _scheduledScripts.Count; i < count; i++)
        {
            var scheduled = _scheduledScripts[i];
            if (!scheduled.Item.Module || !scheduled.Async || !scheduled.Completed || scheduled.ModuleStarted || scheduled.Executed) continue;
            if (scheduled.Inserted)
            {
                if (_scheduledScripts.Count(s => s.Token != null) >= MaxActiveScriptRequests) break;
                StartInsertedModule(scheduled);
            }
            else if (scheduled.ResponseBytes.HasValue) StartExternalModuleGraph(scheduled);
        }
        DrainOrderedScripts();
        DrainDeferredScripts();
        QueueParserLifecycle();
    }

    private void SuspendParserScriptRequest()
    {
        CancelPreparations();
        if (_pendingParserScript is { } pending)
        {
            var token = pending.Token;
            pending.Token = null;
            pending.Generation = ++_externalScriptGeneration;
            if (token != null) CancelHostRequest(token);
        }
        foreach (var scheduled in _scheduledScripts)
        {
            if (scheduled.Token is not { } pendingToken) continue;
            scheduled.Token = null;
            scheduled.Generation = ++_externalScriptGeneration;
            scheduled.Attempted = false;
            if (scheduled.Item.Module)
            {
                scheduled.ModuleGraph = null;
                scheduled.ModuleStarted = false;
                scheduled.ModuleCompleted = false;
                scheduled.ModuleError = null;
            }
            CancelHostRequest(pendingToken);
        }
    }

    private void RefreshScriptLoadCounts()
    {
        if (_pendingInsertedScripts) _pendingInsertedScripts = _scheduledScripts.Any(s => s.Inserted && !s.Executed);
        if (_script is not { } runtime) return;
        runtime.PendingDeferScripts = _deferredScripts.Count;
        runtime.PendingExternalScripts = _scheduledScripts.Count(script => !script.Executed);
    }

    private bool ChargeExternalScriptResponse(HtmlHostResponse? response)
    {
        if (response == null) return false;
        int length = response.Body.Length;
        bool withinBudget = length <= 16 * 1024 * 1024 && _externalScriptBytes <= MaxExternalScriptBytes - length;
        _externalScriptBytes = Math.Min(MaxExternalScriptBytes, _externalScriptBytes + length);
        return withinBudget;
    }

    private void QueueParserLifecycle()
    {
        // Async downloads delay window.load (via PendingExternalScripts), but
        // DOMContentLoaded listeners can run once the deferred queue drains.
        if (_lifecycleRequested || !_dom.ParserComplete || _pendingParserScript != null ||
            _deferredScripts.Count != 0)
            return;
        _lifecycleRequested = true;
        // A parser-blocking script may have preceded the title in the head.
        TitleChanged?.Invoke(Title);
        _script?.QueueLifecycleEvents();
    }

    private void DisposeParserScripts()
    {
        _pendingParserScript = null;
        _scheduledScripts.Clear();
        _orderedScripts.Clear();
        _deferredScripts.Clear();
        _externalModuleCache.Clear();
        _externalModuleCount = 0;
    }

    private static string DecodeExternalScript(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf)
            return Encoding.UTF8.GetString(bytes[3..]);
        if (bytes.Length >= 2 && bytes[0] == 0xff && bytes[1] == 0xfe)
            return Encoding.Unicode.GetString(bytes[2..]);
        if (bytes.Length >= 2 && bytes[0] == 0xfe && bytes[1] == 0xff)
            return Encoding.BigEndianUnicode.GetString(bytes[2..]);
        return Encoding.UTF8.GetString(bytes);
    }

    private static bool ContainsControl(string value)
    {
        foreach (char c in value)
            if (char.IsControl(c)) return true;
        return false;
    }
}
