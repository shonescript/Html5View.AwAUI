using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using System.Text.Json;
using Jaunt;

namespace Shone.Html5;

public sealed partial class PageScript
{
    private readonly JsDictionaryModuleResolver? _modules;
    private readonly Dictionary<string, ExternalModuleSource> _externalModules = new(StringComparer.Ordinal);
    private readonly Dictionary<string, JsModule> _compiledExternalModules = new(StringComparer.Ordinal);
    private readonly PageModuleResolver _moduleResolver;
    private readonly HashSet<string> _openModules = [];
    private readonly Dictionary<string, List<Action<Exception?>>> _moduleCompletions = new(StringComparer.Ordinal);
    private Queue<(string Id, List<Action<Exception?>> Callbacks, Exception? Error)>? _settledModules;
    private bool _deliveringModules;
    private JsFunction? _importInline;
    private readonly Dictionary<string, string?> _importMapImports = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, string?>> _importMapScopes = new(StringComparer.Ordinal);
    private readonly Dictionary<int, Exception> _inlineModuleCompileErrors = [];
    private readonly Dictionary<string, string> _insertedModuleBases = new(StringComparer.Ordinal);
    private Uri? _importMapBase;
    private int _processedImportMaps;

    public sealed record ExternalModuleSource(string Id, byte[] Bytes, string Source);
    public static string ModuleCacheKey(string id, string? type) => id + "\0" + (type ?? "");

    private sealed class DynamicModuleNode(Uri address, Uri referrer, string? type, bool root)
    {
        public readonly Uri Address = address;
        public readonly Uri Referrer = referrer;
        public readonly string? Type = type;
        public readonly bool Root = root;
        public HtmlHostRequestToken? Token;
    }

    private sealed class DynamicModuleGraph(
        string specifier, JsDynamicImportPhase phase, Action<JsModuleSource?, Exception?> complete)
    {
        public readonly string Specifier = specifier;
        public readonly JsDynamicImportPhase Phase = phase;
        public readonly Action<JsModuleSource?, Exception?> Complete = complete;
        public readonly Queue<DynamicModuleNode> Pending = [];
        public readonly HashSet<string> Discovered = new(StringComparer.Ordinal);
        public readonly HashSet<DynamicModuleNode> Active = [];
        public JsModuleSource? RootSource;
        public CancellationTokenRegistration CancellationRegistration;
        public long Bytes;
        public int CancellationQueued;
        public volatile bool IsCompleted;
    }

    private readonly LinkedList<DynamicModuleGraph> _dynamicModuleGraphs = new();
    private readonly ConcurrentQueue<(DynamicModuleGraph Graph, DynamicModuleNode? Node,
        HtmlHostResponse? Response, Exception? Error)> _dynamicModuleCompletions = new();
    private readonly ConcurrentQueue<DynamicModuleGraph> _dynamicModuleCancellations = new();
    private int _activeDynamicModuleRequests;
    private bool _modulePumpDeferred;
    private int _dynamicModuleCacheCount;
    private long _dynamicModuleCacheBytes;
    // The engine also owns static and inline modules. Keep room for those when
    // a page has filled its dynamic cache.
    private const int MaxPageModules = 2048;
    private const int MaxDynamicModuleGraphs = 16;
    private const int MaxDynamicRequestsPerGraph = 8;
    private const int MaxDynamicRequestsPerPage = 16;
    private const int MaxDynamicModulesPerGraph = 512;
    private const int MaxDynamicModuleBytesPerGraph = 16 * 1024 * 1024;
    private const int MaxDynamicModulesPerPage = 1024;
    private const int MaxDynamicModuleCacheBytesPerPage = 32 * 1024 * 1024;

    private sealed class PageModuleResolver(PageScript page) : IJsDynamicModuleResolver
    {
        public JsModuleSource? Resolve(string specifier, string? referrerId)
        {
            return Resolve(specifier, referrerId, EmptyAttributes);
        }

        public JsModuleSource? Resolve(string specifier, string? referrerId,
            IReadOnlyDictionary<string, string> attributes)
        {
            if (referrerId != null && page._insertedModuleBases.TryGetValue(referrerId, out var documentBase))
                referrerId = documentBase;
            if (page.TryResolveImportMap(specifier, referrerId, out string? mapped, out bool blocked))
            {
                if (blocked) return null;
                specifier = mapped!;
            }
            if (TryExternalModuleId(specifier, referrerId, out string id))
            {
                string? type = null;
                if (attributes.TryGetValue("type", out string? requestedType)) type = requestedType;
                string cacheKey = ModuleCacheKey(id, type);
                if (!page._externalModules.TryGetValue(cacheKey, out var external))
                    return page._modules!.Resolve(specifier, referrerId);
                return GetOrCompile(external, type);
            }
            return page._modules!.Resolve(specifier, referrerId);
        }

        // Jaunt binds each ID to the same template for the lifetime of the
        // realm. The bounded source registry owns one template per URL/type,
        // including modules reached through redirect aliases or another graph.
        public JsModuleSource GetOrCompile(ExternalModuleSource external, string? type)
        {
            string canonicalKey = ModuleCacheKey(external.Id, type);
            if (!page._compiledExternalModules.TryGetValue(canonicalKey, out JsModule? module))
            {
                var options = ExternalOptions(external.Id);
                module = type switch
                {
                    "json" => JsCompiler.CompileJsonModule(DecodeUtf8(external.Bytes), options),
                    "text" => JsCompiler.CreateTextModule(DecodeUtf8(external.Bytes), options),
                    "bytes" => JsCompiler.CreateBytesModule(external.Bytes, options),
                    not null => JsCompiler.CreateTextModule("", options),
                    _ => JsCompiler.CompileModule(external.Source, options)
                };
                page._compiledExternalModules.Add(canonicalKey, module);
            }
            return new(type is null ? external.Id : external.Id + "#" + type, module);
        }

        public void ResolveDynamicImport(string specifier, string? referrerId,
            IReadOnlyDictionary<string, string> attributes, JsDynamicImportPhase phase,
            CancellationToken cancellationToken, Action<JsModuleSource?, Exception?> complete) =>
            page.StartDynamicModuleGraph(specifier, referrerId, attributes, phase, cancellationToken, complete);

        private static readonly IReadOnlyDictionary<string, string> EmptyAttributes =
            new Dictionary<string, string>(StringComparer.Ordinal);

        private static JsCompileOptions ExternalOptions(string id) => new()
        {
            SourceName = id,
            MaxSourceLength = CompileOptions.MaxSourceLength,
            MaxNestingDepth = CompileOptions.MaxNestingDepth,
            MaxNodes = CompileOptions.MaxNodes,
            Timeout = CompileDeadline
        };

        private static string DecodeUtf8(ReadOnlySpan<byte> bytes)
        {
            if (bytes.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) bytes = bytes[3..];
            return System.Text.Encoding.UTF8.GetString(bytes);
        }

        private static bool TryExternalModuleId(string specifier, string? referrerId, out string id)
        {
            id = "";
            if (TryBlobAddress(specifier, out var blob)) { id = blob.AbsoluteUri; return true; }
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

    public void InitializeImportMaps(IReadOnlyList<string>? maps)
    {
        if (maps is null || maps.Count <= _processedImportMaps) return;
        string baseText = _environment?.Invoke("base") ?? "";
        if (!Uri.TryCreate(baseText, UriKind.Absolute, out Uri? mapBase) ||
            mapBase.Scheme is not ("http" or "https")) _importMapBase = null;
        else _importMapBase = mapBase;
        // The parser can resume several times between creating the realm and
        // reaching an import map. Install each map once, with its current base.
        while (_processedImportMaps < maps.Count)
        {
            string source = maps[_processedImportMaps++];
            if (source.Length > 262_144) continue;
            try
            {
                using JsonDocument json = JsonDocument.Parse(source, new JsonDocumentOptions { MaxDepth = 32 });
                JsonElement root = json.RootElement;
                if (root.ValueKind != JsonValueKind.Object) continue;
                if (root.TryGetProperty("imports", out JsonElement imports) && imports.ValueKind == JsonValueKind.Object)
                    ReadImportMapEntries(imports, _importMapImports);
                if (root.TryGetProperty("scopes", out JsonElement scopes) && scopes.ValueKind == JsonValueKind.Object)
                {
                    foreach (JsonProperty scope in scopes.EnumerateObject())
                    {
                        if (scope.Value.ValueKind != JsonValueKind.Object || scope.Name.Length == 0 || scope.Name.Length > 4096) continue;
                        string? key = ResolveMapUrl(scope.Name);
                        if (key == null) continue;
                        if (!_importMapScopes.TryGetValue(key, out var table))
                        {
                            if (_importMapScopes.Count >= 2048) break;
                            _importMapScopes[key] = table = new(StringComparer.Ordinal);
                        }
                        ReadImportMapEntries(scope.Value, table);
                    }
                }
            }
            catch (JsonException) { }
            catch (InvalidOperationException) { }
        }
    }

    private void ReadImportMapEntries(JsonElement objectValue, Dictionary<string, string?> destination)
    {
        foreach (JsonProperty property in objectValue.EnumerateObject())
        {
            string key = property.Name;
            if (key.Length == 0 || key.Length > 4096 || key.Any(char.IsControl) || key.Contains('\\')) continue;
            string? target = property.Value.ValueKind switch
            {
                JsonValueKind.Null => null,
                JsonValueKind.String => property.Value.GetString(),
                _ => ""
            };
            if (target is { Length: 0 or > 4096 } || target?.Any(char.IsControl) == true || target?.Contains('\\') == true) continue;
            if (destination.Count >= 2048) break;
            if (target != null)
            {
                target = ResolveMapUrl(target);
                if (target == null || key.EndsWith('/') && !target.EndsWith('/')) continue;
            }
            destination.TryAdd(key, target);
        }
    }

    private string? ResolveMapUrl(string raw)
    {
        if (raw.Length == 0 || raw.Contains('\\') || HasControlCharacter(raw)) return null;
        if (TryBlobAddress(raw, out var blob)) return blob.AbsoluteUri;
        bool parsed = _importMapBase == null ? Uri.TryCreate(raw, UriKind.Absolute, out var result) :
            Uri.TryCreate(_importMapBase, raw, out result);
        if (!parsed || result == null || result.Scheme is not ("http" or "https") ||
            result.Host.Length == 0 || result.UserInfo.Length != 0 || result.AbsoluteUri.Length > 4096) return null;
        return result.GetLeftPart(UriPartial.Query);
    }

    private bool TryResolveImportMap(string specifier, string? referrerId, out string? mapped, out bool blocked)
    {
        mapped = null;
        blocked = false;
        if (_importMapImports.Count == 0 && _importMapScopes.Count == 0) return false;
        string referrer = referrerId ?? _importMapBase?.AbsoluteUri ?? "";
        if (referrer.StartsWith("inline:", StringComparison.Ordinal)) referrer = _importMapBase?.AbsoluteUri ?? referrer;
        Dictionary<string, string?>? table = null;
        string? scopeMatch = null;
        foreach (var entry in _importMapScopes)
            if (referrer.StartsWith(entry.Key, StringComparison.Ordinal) && (scopeMatch == null || entry.Key.Length > scopeMatch.Length))
            {
                scopeMatch = entry.Key;
                table = entry.Value;
            }
        if (!TryImportMapEntry(table, specifier, out string? target) && !TryImportMapEntry(_importMapImports, specifier, out target))
            return false;
        if (target == null) { blocked = true; return true; }
        if (target.Length == 0) { blocked = true; return true; }
        mapped = target;
        return true;
    }

    private static bool TryImportMapEntry(Dictionary<string, string?>? table, string specifier, out string? target)
    {
        target = null;
        if (table == null) return false;
        if (table.TryGetValue(specifier, out target)) return true;
        string? best = null;
        foreach (string key in table.Keys)
            if (key.EndsWith('/') && specifier.StartsWith(key, StringComparison.Ordinal) && (best == null || key.Length > best.Length)) best = key;
        if (best == null) return false;
        target = table[best];
        if (target != null)
        {
            var prefix = target;
            if (!Uri.TryCreate(new Uri(prefix), specifier[best.Length..], out var expanded) ||
                !expanded.AbsoluteUri.StartsWith(prefix, StringComparison.Ordinal) || expanded.AbsoluteUri.Length > 4096)
                target = null;
            else target = expanded.AbsoluteUri;
        }
        return true;
    }

    public IReadOnlyList<Jaunt.JsModuleRequest> RegisterExternalModule(string id, ReadOnlyMemory<byte> bytes,
        string source, string? type = null, string? requestedId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(source);
        var external = GetOrRegisterExternalModule(id, type, requestedId, bytes, source);
        return type == null ? _moduleResolver.GetOrCompile(external, type).Module.RequestedModuleRequests : [];
    }

    private ExternalModuleSource GetOrRegisterExternalModule(string id, string? type, string? requestedId,
        ReadOnlyMemory<byte> bytes, string? source = null, DynamicModuleGraph? graph = null)
    {
        // Separate graphs can finish requests for the same module in either
        // order. A late reply must not replace the original bytes or template.
        string key = ModuleCacheKey(id, type);
        string? alias = requestedId is { Length: > 0 } && requestedId != id ? ModuleCacheKey(requestedId, type) : null;
        ExternalModuleSource? external = alias == null ? null : _externalModules.GetValueOrDefault(alias);
        external ??= _externalModules.GetValueOrDefault(key);
        if (graph != null)
            ChargeDynamicModuleBytes(graph, Math.Max(bytes.Length, external?.Bytes.Length ?? 0));
        if (external == null)
        {
            if (_externalModules.Count >= MaxPageModules)
                throw new InvalidOperationException("External module registry limit exceeded.");
            if (graph != null) ReserveDynamicModuleCache(bytes.Length);
            external = new ExternalModuleSource(id, bytes.ToArray(), source ?? DecodeDynamicModuleSource(bytes.Span));
            _externalModules.Add(key, external);
        }
        if (alias != null) RegisterExternalModuleAlias(external.Id, requestedId!, type);
        return external;
    }

    public void RegisterExternalModuleAlias(string id, string requestedId, string? type)
    {
        if (id == requestedId || !_externalModules.TryGetValue(ModuleCacheKey(id, type), out var source)) return;
        string alias = ModuleCacheKey(requestedId, type);
        if (_externalModules.ContainsKey(alias)) return;
        if (_externalModules.Count >= MaxPageModules)
            throw new InvalidOperationException("External module registry limit exceeded.");
        _externalModules.Add(alias, source);
    }

    private void StartDynamicModuleGraph(string specifier, string? referrerId,
        IReadOnlyDictionary<string, string> attributes, JsDynamicImportPhase phase,
        CancellationToken cancellationToken, Action<JsModuleSource?, Exception?> complete)
    {
        CheckOwner();
        ArgumentNullException.ThrowIfNull(attributes);
        ArgumentNullException.ThrowIfNull(complete);
        if (_dynamicModuleGraphs.Count >= MaxDynamicModuleGraphs)
        {
            complete(null, new InvalidOperationException("Dynamic module graph limit exceeded."));
            return;
        }
        if (cancellationToken.IsCancellationRequested)
        {
            complete(null, new OperationCanceledException("Dynamic module import was cancelled.", cancellationToken));
            return;
        }
        // Inline modules are already compiled in the page-owned resolver. The
        // asynchronous resolver is also installed for external dynamic imports,
        // so preserve the local module path before applying HTTP(S) URL policy.
        if (_modules?.Resolve(specifier, referrerId) is { } local)
        {
            complete(local, null);
            return;
        }
        if (!TryResolveDynamicModuleAddress(specifier, referrerId, out Uri address))
        {
            complete(null, new InvalidOperationException($"Cannot resolve module '{specifier}'"));
            return;
        }

        var copiedAttributes = attributes.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        var graph = new DynamicModuleGraph(specifier, phase, complete);
        _dynamicModuleGraphs.AddLast(graph);
        if (cancellationToken.CanBeCanceled)
            graph.CancellationRegistration = cancellationToken.Register(static state =>
            {
                var (owner, current) = ((PageScript Owner, DynamicModuleGraph Graph))state!;
                if (Interlocked.Exchange(ref current.CancellationQueued, 1) != 0) return;
                owner._dynamicModuleCancellations.Enqueue(current);
                owner._requestFrame?.Invoke();
            }, (this, graph));

        string? type = copiedAttributes.GetValueOrDefault("type");
        EnqueueDynamicModule(graph, address, DynamicModuleReferrer(referrerId, address), type, root: true);
        PumpDynamicModuleGraphs();
    }

    private Uri DynamicModuleReferrer(string? referrerId, Uri fallback)
    {
        if (referrerId != null && _insertedModuleBases.TryGetValue(referrerId, out var documentBase))
            referrerId = documentBase;
        if (Uri.TryCreate(referrerId, UriKind.Absolute, out var referrer) && referrer.Scheme is "http" or "https")
            return new Uri(referrer.GetLeftPart(UriPartial.Query));
        if (_environment?.Invoke("base") is { } baseAddress &&
            Uri.TryCreate(baseAddress, UriKind.Absolute, out var parsedBase) && parsedBase.Scheme is "http" or "https")
            return new Uri(parsedBase.GetLeftPart(UriPartial.Query));
        return fallback;
    }

    public bool TryResolveDynamicModuleAddress(string specifier, string? referrerId, out Uri address)
    {
        address = null!;
        if (referrerId != null && _insertedModuleBases.TryGetValue(referrerId, out var documentBase))
            referrerId = documentBase;
        if (specifier.Length is 0 or > 4096 || HasControlCharacter(specifier) || specifier.Contains('\\')) return false;
        if (TryResolveImportMap(specifier, referrerId, out string? mapped, out bool blocked))
        {
            if (blocked || mapped is null) return false;
            specifier = mapped;
        }
        if (TryBlobAddress(specifier, out address)) return true;
        // Blob URLs are opaque. An absolute URL or import map can supply a
        // dependency, but a relative path cannot be based on the parent page.
        Uri? basis = Uri.TryCreate(referrerId, UriKind.Absolute, out Uri? referrer) &&
            referrer.Scheme is "http" or "https" ? referrer : null;
        if (basis == null && _environment?.Invoke("base") is { } baseAddress &&
            Uri.TryCreate(baseAddress, UriKind.Absolute, out var parsedBase) && parsedBase.Scheme is "http" or "https")
            basis = parsedBase;
        bool absolute = Uri.TryCreate(specifier, UriKind.Absolute, out Uri? requested) && requested.Scheme is "http" or "https";
        if (!absolute && referrerId?.StartsWith("blob:", StringComparison.OrdinalIgnoreCase) == true) return false;
        bool supported = absolute ||
            specifier.StartsWith("./", StringComparison.Ordinal) || specifier.StartsWith("../", StringComparison.Ordinal) ||
            specifier.StartsWith('/', StringComparison.Ordinal) || specifier.StartsWith("//", StringComparison.Ordinal);
        if (!supported) return false;
        bool valid = absolute
            ? true
            : basis != null && Uri.TryCreate(basis, specifier, out requested);
        if (!valid || requested == null || requested.Scheme is not ("http" or "https") ||
            requested.Host.Length == 0 || requested.UserInfo.Length != 0 || requested.AbsoluteUri.Length > 4096)
            return false;
        address = new Uri(requested.GetLeftPart(UriPartial.Query));
        return true;
    }

    private static bool HasControlCharacter(string value)
    {
        foreach (char character in value)
            if (char.IsControl(character)) return true;
        return false;
    }

    public static bool TryBlobAddress(string raw, out Uri address)
    {
        address = null!;
        if (!raw.StartsWith("blob:", StringComparison.OrdinalIgnoreCase) || raw.Length > 4096) return false;
        int fragment = raw.IndexOf('#');
        if (!Uri.TryCreate(fragment < 0 ? raw : raw[..fragment], UriKind.Absolute, out var parsed) || parsed.Scheme != "blob")
            return false;
        address = parsed;
        return true;
    }

    // TryBlobAddress already strips the fragment. Keep the opaque object URL
    // intact so the resolver, module graphs and object registry use one key.
    public static string ModuleAddressId(Uri address) =>
        address.Scheme == "blob" ? address.AbsoluteUri : address.GetLeftPart(UriPartial.Query);

    // Object URLs never reach an HTTP handler. Resolve only in this page's
    // registry, using the same snapshot and module budgets as external code.
    public ReadOnlyMemory<byte>? BlobScriptSource(string url, bool module, string? moduleType = null)
    {
        if (!TryReadBlobUrl(url, out var bytes, out var type) || bytes.Length > MaxDynamicModuleBytesPerGraph) return null;
        int end = type.IndexOf(';');
        string mime = (end < 0 ? type : type[..end]).Trim().ToLowerInvariant();
        bool supported = moduleType switch
        {
            "json" => mime is "application/json" or "text/json" || mime.EndsWith("+json", StringComparison.Ordinal),
            "text" or "bytes" => true,
            null => DomTree.JavaScriptMime(mime) || !module && (mime is "" or "text/plain"),
            _ => false
        };
        return supported ? bytes : null;
    }

    public HtmlHostResponse? ReadBlobScript(string url, bool module, string? moduleType = null) =>
        BlobScriptSource(url, module, moduleType) is { } source ? new HtmlHostResponse(200, null, source) : null;

    private void EnqueueDynamicModule(DynamicModuleGraph graph, Uri address, Uri referrer, string? type, bool root = false)
    {
        string id = ModuleAddressId(address);
        string key = ModuleCacheKey(id, type);
        if (!graph.Discovered.Add(key)) return;
        if (graph.Discovered.Count > MaxDynamicModulesPerGraph)
            throw new InvalidOperationException($"Dynamic module graph module limit exceeded. Maximum: {MaxDynamicModulesPerGraph}.");
        graph.Pending.Enqueue(new(address, referrer, type, root));
    }

    private void PumpDynamicModuleGraphs()
    {
        if (_engine == null || _modulePumpDeferred) return;
        // Give each graph one turn per round. Keep the cursor between batches
        // so the graph that just freed a slot cannot monopolize it.
        int stalled = 0;
        bool worked = false;
        while (stalled < _dynamicModuleGraphs.Count)
        {
            var first = _dynamicModuleGraphs.First!;
            var graph = first.Value;
            if (worked && graph.Pending.Count != 0 && Stopwatch.GetElapsedTime(_start) >= TaskSlice)
            {
                // A long cache-only traversal has no transport completion to
                // wake the next turn. A null node resumes this same cursor.
                _modulePumpDeferred = true;
                _dynamicModuleCompletions.Enqueue((graph, null, null, null));
                _requestFrame?.Invoke();
                return;
            }
            _dynamicModuleGraphs.RemoveFirst();
            _dynamicModuleGraphs.AddLast(first);
            stalled++;
            if (Volatile.Read(ref graph.CancellationQueued) != 0 || !graph.Pending.TryPeek(out var node)) continue;
            string key = ModuleCacheKey(ModuleAddressId(node.Address), node.Type);
            if (!_externalModules.TryGetValue(key, out var cached) &&
                (graph.Active.Count >= MaxDynamicRequestsPerGraph || _activeDynamicModuleRequests >= MaxDynamicRequestsPerPage))
                continue;
            graph.Pending.Dequeue();
            stalled = 0;
            worked = true;
            try
            {
                if (cached != null)
                {
                    ChargeDynamicModuleBytes(graph, cached.Bytes.Length);
                    ProcessDynamicModuleSource(graph, node, cached);
                    FinishDynamicModuleGraphIfReady(graph);
                }
                else StartDynamicModuleFetch(graph, node);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                CompleteDynamicModuleGraph(graph, null, error);
            }
        }
    }

    private void FinishDynamicModuleGraphIfReady(DynamicModuleGraph graph)
    {
        // Only loading overlaps. Jaunt links and evaluates the complete graph
        // in source order even when sibling responses arrive in reverse.
        if (graph.Pending.Count != 0 || graph.Active.Count != 0 || Volatile.Read(ref graph.CancellationQueued) != 0) return;
        if (graph.RootSource == null)
            throw new InvalidOperationException($"Cannot find module '{graph.Specifier}'");
        CompleteDynamicModuleGraph(graph, graph.RootSource, null);
    }

    private void StartDynamicModuleFetch(DynamicModuleGraph graph, DynamicModuleNode node)
    {
        graph.Active.Add(node);
        _activeDynamicModuleRequests++;
        if (node.Address.Scheme == "blob")
        {
            var response = ReadBlobScript(node.Address.AbsoluteUri, true, node.Type);
            _dynamicModuleCompletions.Enqueue((graph, node, response,
                response == null ? new IOException("Unknown, revoked or incompatible object URL.") : null));
            _requestFrame?.Invoke();
            return;
        }
        string target = node.Address.GetLeftPart(UriPartial.Query);
        var headers = new[] { new HtmlHostHeader("Accept", DynamicModuleAccept(node.Type)) };
        Uri referrer = node.Referrer;
        var options = new HtmlFetchOptions(false, false, "", "same-origin", CorsMode: true, ReferrerSource: referrer);
        HtmlHostRequestToken? token = _startFetch?.Invoke("GET", target, default, headers, options, (response, error) =>
        {
            if (graph.IsCompleted) return;
            _dynamicModuleCompletions.Enqueue((graph, node, response, error));
            _requestFrame?.Invoke();
        });
        if (token == null) throw new InvalidOperationException("No explicit module request handler is configured.");
        node.Token = token;
        if (graph.IsCompleted) _cancelFetch?.Invoke(token);
    }

    private void DeliverDynamicModuleCompletions(JsEngine engine)
    {
        if (_dynamicModuleCancellations.IsEmpty && _dynamicModuleCompletions.IsEmpty) return;
        // Completing a resolver can evaluate the linked module synchronously.
        // Give it a bounded engine execution, then drain import() reactions
        // before the document can go idle waiting for unrelated page work.
        using (var execution = engine.BeginExecution())
        {
            DeliverModuleBatch();
            execution.Complete();
        }
        Checkpoint(engine);
    }

    private void DeliverModuleBatch()
    {
        while (_dynamicModuleCancellations.TryDequeue(out var cancelled))
        {
            CompleteDynamicModuleGraph(cancelled, null,
                new OperationCanceledException("Dynamic module import was cancelled."));
        }

        int count = Math.Min(64, _dynamicModuleCompletions.Count);
        while (count-- > 0 && _dynamicModuleCompletions.TryDequeue(out var item))
        {
            if (item.Node == null)
            {
                _modulePumpDeferred = false;
                continue;
            }
            DynamicModuleGraph graph = item.Graph;
            DynamicModuleNode node = item.Node;
            // A node belongs to exactly one request. Removing that identity
            // makes late or duplicate completions harmless after cancellation.
            if (graph.IsCompleted || !graph.Active.Remove(node)) continue;
            _activeDynamicModuleRequests--;
            if (item.Error != null || item.Response is not { StatusCode: >= 200 and < 300 } response)
            {
                CompleteDynamicModuleGraph(graph, null, item.Error ?? new IOException("Dynamic module request failed."));
                continue;
            }
            try
            {
                var external = GetOrRegisterExternalModule(ModuleAddressId(response.FinalUrl ?? node.Address),
                    node.Type, ModuleAddressId(node.Address), response.Body, graph: graph);
                ProcessDynamicModuleSource(graph, node, external);
                FinishDynamicModuleGraphIfReady(graph);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                CompleteDynamicModuleGraph(graph, null, error);
            }
            if (Stopwatch.GetElapsedTime(_start) >= TaskSlice) break;
        }
        PumpDynamicModuleGraphs();
    }

    private static void ChargeDynamicModuleBytes(DynamicModuleGraph graph, int bytes)
    {
        if (bytes > MaxDynamicModuleBytesPerGraph - graph.Bytes)
            throw new InvalidOperationException("Dynamic module graph byte limit exceeded.");
        graph.Bytes += bytes;
    }

    private void ReserveDynamicModuleCache(int bytes)
    {
        if (_dynamicModuleCacheCount >= MaxDynamicModulesPerPage ||
            bytes > MaxDynamicModuleCacheBytesPerPage - _dynamicModuleCacheBytes)
            throw new InvalidOperationException("Dynamic module page cache limit exceeded.");
        _dynamicModuleCacheCount++;
        _dynamicModuleCacheBytes += bytes;
    }

    private void ProcessDynamicModuleSource(DynamicModuleGraph graph, DynamicModuleNode node, ExternalModuleSource external)
    {
        JsModuleSource source = _moduleResolver.GetOrCompile(external, node.Type);
        if (node.Root) graph.RootSource = source;
        if (graph.Phase == JsDynamicImportPhase.Source || node.Type != null) return;
        Uri referrer = DynamicModuleReferrer(source.Id, node.Referrer);
        foreach (JsModuleRequest request in source.Module.RequestedModuleRequests)
        {
            if (!TryResolveDynamicModuleAddress(request.Specifier, source.Id, out Uri child))
                throw new InvalidOperationException($"Cannot resolve module '{request.Specifier}' imported from '{source.Id}'");
            request.Attributes.TryGetValue("type", out string? dependencyType);
            EnqueueDynamicModule(graph, child, referrer, dependencyType);
        }
    }

    private void CompleteDynamicModuleGraph(DynamicModuleGraph graph, JsModuleSource? source, Exception? error)
    {
        if (graph.IsCompleted) return;
        RetireDynamicModuleGraph(graph);
        try { graph.Complete(source, error); }
        catch (Exception callbackError) when (callbackError is not OutOfMemoryException) { _reported ??= callbackError; }
    }

    private void RetireDynamicModuleGraph(DynamicModuleGraph graph)
    {
        graph.IsCompleted = true;
        graph.CancellationRegistration.Dispose();
        _dynamicModuleGraphs.Remove(graph);
        _activeDynamicModuleRequests -= graph.Active.Count;
        foreach (var node in graph.Active)
            if (node.Token is { } token) _cancelFetch?.Invoke(token);
        graph.Active.Clear();
        graph.Pending.Clear();
    }

    private static string DynamicModuleAccept(string? type) => type switch
    {
        "json" => "application/json, */*;q=0.8",
        "text" => "text/plain, */*;q=0.8",
        "bytes" => "application/octet-stream, */*;q=0.8",
        _ => "text/javascript, application/javascript, */*;q=0.8"
    };

    private static string DecodeDynamicModuleSource(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf)
            return System.Text.Encoding.UTF8.GetString(bytes[3..]);
        if (bytes.Length >= 2 && bytes[0] == 0xff && bytes[1] == 0xfe)
            return System.Text.Encoding.Unicode.GetString(bytes[2..]);
        if (bytes.Length >= 2 && bytes[0] == 0xfe && bytes[1] == 0xff)
            return System.Text.Encoding.BigEndianUnicode.GetString(bytes[2..]);
        return System.Text.Encoding.UTF8.GetString(bytes);
    }

    public void DisposeDynamicModuleGraphs()
    {
        foreach (DynamicModuleGraph graph in _dynamicModuleGraphs.ToArray())
            RetireDynamicModuleGraph(graph);
        _modulePumpDeferred = false;
        _dynamicModuleCacheCount = 0;
        _dynamicModuleCacheBytes = 0;
        while (_dynamicModuleCancellations.TryDequeue(out _)) { }
        while (_dynamicModuleCompletions.TryDequeue(out _)) { }
    }

    public void CancelDynamicModuleGraphs()
    {
        CheckOwner();
        if (_engine == null || _dynamicModuleGraphs.Count == 0) return;
        var engine = Enter();
        try
        {
            foreach (DynamicModuleGraph graph in _dynamicModuleGraphs.ToArray())
                CompleteDynamicModuleGraph(graph, null,
                    new OperationCanceledException("Document detached during dynamic module import."));
            _modulePumpDeferred = false;
            _dynamicModuleCancellations.Clear();
            _dynamicModuleCompletions.Clear();
        }
        finally { Exit(engine); }
    }

    public void RunExternalModule(string id, Action<Exception?> completed)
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
            engine.Invoke(_importInline!, id);
            Checkpoint(engine);
            ReportErrors(id);
        }
        catch (Exception error)
        {
            _openModules.Remove(id);
            if (_moduleCompletions.Remove(id, out var callbacks))
                (_settledModules ??= []).Enqueue((id, callbacks, error));
            throw;
        }
        finally { Exit(engine); }
    }

    // Register the complete inline-module set before any module is evaluated so
    // imports can resolve regardless of source order.
    public void RegisterInlineModules(List<string> modules)
    {
        for (int i = 0; i < modules.Count; i++)
        {
            string id = $"inline:{i}";
            try
            {
                _modules!.Add(id, JsCompiler.CompileModule(modules[i], CompileOptions));
            }
            catch (JsCompileException error)
            {
                _inlineModuleCompileErrors[i] = error;
                if (OnError == null) throw;
                OnError(id, error);
            }
        }
    }

    // Import through the page job queue. An await on a host response can settle
    // in a later owner turn without blocking layout or entering a second realm.
    public void RunInlineModule(int index, Action<Exception?> completed)
    {
        ArgumentNullException.ThrowIfNull(completed);
        if (_inlineModuleCompileErrors.TryGetValue(index, out Exception? compileError))
        {
            completed(compileError);
            return;
        }
        RunExternalModule($"inline:{index}", completed);
    }

    public IReadOnlyList<JsModuleRequest> RegisterInsertedModule(string id, string source, Uri? address)
    {
        var module = JsCompiler.CompileModule(source, new JsCompileOptions
        {
            SourceName = id,
            MaxSourceLength = CompileOptions.MaxSourceLength,
            MaxNestingDepth = CompileOptions.MaxNestingDepth,
            MaxNodes = CompileOptions.MaxNodes,
            Timeout = CompileDeadline
        });
        if (address != null) _insertedModuleBases[id] = address.AbsoluteUri;
        _modules!.Add(id, module);
        return module.RequestedModuleRequests;
    }

    private JsValue ModuleDone(ref JsCallContext context)
    {
        string id = context.GetString(0)!;
        if (!_openModules.Remove(id)) return default;
        Exception? error = null;
        if (context.ArgumentCount > 1)
        {
            try { error = JsException.FromThrownValue(context[1]); }
            catch (Exception failure) when (failure is not OutOfMemoryException) { error = failure; }
        }
        if (_moduleCompletions.Remove(id, out var callbacks))
            (_settledModules ??= []).Enqueue((id, callbacks, error));
        return default;
    }

    // Completing a module can run the next ordered/deferred script, including
    // another import. Never re-enter the VM from a Promise reaction. Preserve
    // the original rejection and its JS stack independently of callback errors.
    private void DeliverSettledModules()
    {
        if (_deliveringModules || _settledModules is not { Count: > 0 } queue) return;
        _deliveringModules = true;
        try
        {
            while (queue.TryDequeue(out var result))
            {
                if (result.Error != null) OnError?.Invoke(result.Id, result.Error);
                foreach (var callback in result.Callbacks)
                {
                    try { callback(result.Error); }
                    catch (Exception error) when (error is not OutOfMemoryException) { OnError?.Invoke(result.Id, error); }
                }
            }
            if (_openModules.Count == 0) _requestFrame?.Invoke();
        }
        finally { _deliveringModules = false; }
    }
}
