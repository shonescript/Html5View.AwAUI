using System.Text.Json;

namespace Shone.Html5;

/// <summary>Advisory only. Neither a request authorization nor permission to execute a script.</summary>
public sealed record HtmlResourceHint(Uri Address, string Relation, string Destination, string? MediaType,
    string? CrossOrigin, string? Integrity, string? ReferrerPolicy, string? Eagerness);

public sealed partial class HtmlDocument
{
    /// <summary>Opt-in notification on the document thread. The host chooses whether to warm
    /// its own cache, applying its usual access, redirect, integrity, lifetime and byte policies.</summary>
    public event Action<HtmlResourceHint>? ResourceHintRequested;

    private readonly HashSet<int> _pendingHints = [];
    private readonly HashSet<HtmlResourceHint> _sentHints = [];
    private int _parsedHints, _hintBytes, _hintAttempts;

    private void QueueHint(int id)
    {
        if (!_trusted || ResourceHintRequested == null || _pendingHints.Count >= 128 || _sentHints.Count >= 128 ||
            _hintAttempts >= 512 || !_dom.Connected(id) || _dom.IsSvg(id) || _dom.Tag(id) is not ("link" or "script")) return;
        _pendingHints.Add(id);
        Request();
    }

    private void DeliverResourceHints()
    {
        if (!_trusted || ResourceHintRequested == null || _disposed) return;
        if (_dom.SpeculationRules is { } rules)
            while (_parsedHints < rules.Count) QueueHint(rules[_parsedHints++]);
        if (_pendingHints.Count == 0) return;
        int[] batch = [.. _pendingHints];
        _pendingHints.Clear();
        foreach (int id in batch)
        {
            if (_disposed || ++_hintAttempts > 512 || _sentHints.Count >= 128) break;
            if (!_dom.Connected(id)) continue;
            if (_dom.Tag(id) == "script")
            {
                if (_script == null || !_allowNavigation || _dom.Attribute(id, "src") != null ||
                    !string.Equals(_dom.Attribute(id, "type")?.Trim(), "speculationrules", StringComparison.OrdinalIgnoreCase)) continue;
                ReadSpeculationRules(id);
                continue;
            }
            if (_dom.Attribute(id, "href")?.Trim() is not { Length: > 0 } href ||
                _dom.Attribute(id, "rel") is not { Length: <= 256 } rel ||
                _dom.Attribute(id, "disabled") != null ||
                _dom.Attribute(id, "media") is { } media && !MediaQuery.Parse(media).Matches(Tree.Media)) continue;
            foreach (var range in rel.AsSpan().SplitAny(" \t\r\n\f"))
            {
                string relation = rel[range].ToLowerInvariant();
                if (relation is not ("preload" or "modulepreload")) continue;
                string destination = _dom.Attribute(id, "as")?.Trim().ToLowerInvariant() ?? "";
                if (relation == "modulepreload" && destination.Length == 0) destination = "script";
                if (relation == "modulepreload" && destination is not ("script" or "worker" or "sharedworker" or "serviceworker" or "audioworklet" or "paintworklet") ||
                    relation == "preload" && destination is not ("audio" or "video" or "image" or "font" or "style" or "script" or "track" or "fetch" or "document") ||
                    _script == null && destination is "script" or "worker" or "sharedworker" or "serviceworker" or "audioworklet" or "paintworklet" ||
                    !_allowStyleResources && destination is "image" or "style" or "font") continue;
                NotifyHint(id, relation, destination, href, null);
            }
        }
    }

    private void ReadSpeculationRules(int id)
    {
        if (_hintBytes >= 524288) return;
        string text = _dom.TextContent(id);
        if (text.Length > 131072 || (_hintBytes += System.Text.Encoding.UTF8.GetByteCount(text)) > 524288) return;
        try
        {
            using var json = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 16 });
            if (json.RootElement.ValueKind != JsonValueKind.Object) return;
            foreach (var group in json.RootElement.EnumerateObject())
            {
                if (group.Name is not ("prefetch" or "prerender") || group.Value.ValueKind != JsonValueKind.Array) continue;
                foreach (var entry in group.Value.EnumerateArray())
                {
                    if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("urls", out var urls) ||
                        urls.ValueKind != JsonValueKind.Array || entry.TryGetProperty("source", out var source) &&
                        (source.ValueKind != JsonValueKind.String || source.GetString() != "list") || entry.TryGetProperty("requires", out _)) continue;
                    string? eagerness = entry.TryGetProperty("eagerness", out var level) && level.ValueKind == JsonValueKind.String
                        ? level.GetString() : "immediate";
                    if (eagerness is not ("immediate" or "eager" or "moderate" or "conservative")) continue;
                    foreach (var url in urls.EnumerateArray())
                    {
                        if (_disposed || _sentHints.Count >= 128 || !_dom.Connected(id)) return;
                        if (url.ValueKind == JsonValueKind.String) NotifyHint(id, group.Name, "document", url.GetString()!, eagerness);
                    }
                }
            }
        }
        catch (JsonException) { /* Invalid metadata has no effect on parsing or execution. */ }
    }

    private void NotifyHint(int id, string relation, string destination, string value, string? eagerness)
    {
        if (_sentHints.Count >= 128 || value.Length is 0 or > 8192 || value.StartsWith('#') ||
            value.Contains('\\') || ContainsControl(value)) return;
        if (StyleBase() is { } basis)
        {
            if (!Uri.TryCreate(basis,value,out var resolved)) return;
            value = resolved.AbsoluteUri;
        }
        if (!TryNavigationAddress(value, out var address)) return;
        bool sameOrigin = _address?.GetLeftPart(UriPartial.Authority) == address.GetLeftPart(UriPartial.Authority);
        if (!sameOrigin && (!_allowCrossOriginRequests || relation == "prerender")) return;
        var hint = new HtmlResourceHint(address, relation, destination, eagerness == null ? _dom.Attribute(id,"type") : null,
            _dom.Attribute(id,"crossorigin"), _dom.Attribute(id,"integrity"), _dom.Attribute(id,"referrerpolicy"), eagerness);
        if (!_sentHints.Add(hint)) return;
        try { ResourceHintRequested?.Invoke(hint); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { ReportScriptError("resource hint", ex); }
    }
}
