using System.Text;
using Jaunt;

namespace Shone.Html5;

public sealed partial class HtmlDocument
{
    private const int MaxExternalScriptRequests = 512;
    private const int MaxExternalScriptBytes = 8 * 1024 * 1024;

    private sealed class PendingParserScript(int element)
    {
        internal readonly int Element = element;
        internal long Generation;
        internal HtmlHostRequestToken? Token;
    }

    private sealed class ScheduledScript(int index, DomTree.ParserScript item)
    {
        internal readonly int Index = index;
        internal readonly DomTree.ParserScript Item = item;
        internal bool Async = item.Async;
        internal bool Attempted;
        internal bool Completed;
        internal bool Executed;
        internal long Generation;
        internal HtmlHostRequestToken? Token;
        internal string? Source;
    }

    private int _parserScriptIndex, _externalScriptRequests, _externalScriptBytes;
    private long _externalScriptGeneration;
    private PendingParserScript? _pendingParserScript;
    private readonly List<ScheduledScript> _scheduledScripts = [];
    private readonly List<ScheduledScript> _deferredScripts = [];
    private const int MaxActiveScriptRequests = 12;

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
                if (item.Async || item.Defer)
                {
                    var scheduled = new ScheduledScript(_parserScriptIndex, item);
                    _scheduledScripts.Add(scheduled);
                    if (item.Defer) _deferredScripts.Add(scheduled);
                    StartScheduledScripts();
                    ContinueParserScript();
                    continue;
                }
                _pendingParserScript = new(item.Element);
                StartPendingParserScript();
                return;
            }

            if (_script != null && item.Source is { } source)
                EvaluateParserScript(source, $"script[{_parserScriptIndex + 1}]", item.Element);
            ContinueParserScript();
        }
        DrainDeferredScripts();
    }

    private void EvaluateParserScript(string source, string name, int element)
    {
        if (_script is not { } runtime) return;
        int previous = _dom.CurrentScript;
        _dom.SetCurrentScript(element);
        try { runtime.Evaluate(source, name); }
        catch (Exception error) when (error is JsCompileException or JsException or JsLimitExceededException or TimeoutException)
        {
            if (error is JsLimitExceededException or TimeoutException)
            {
                _dom.DisclosureChanged -= runtime.QueueToggle;
                runtime.Dispose();
                _script = null;
            }
            ReportScriptError(name, error);
        }
        finally { _dom.SetCurrentScript(previous); }
    }

    private void ContinueParserScript()
    {
        _parserScriptIndex++;
        _dom.ContinueAfterScript();
    }

    private void StartPendingParserScript()
    {
        if (_pendingParserScript is not { Token: null } pending) return;
        string? source = _dom.Attribute(pending.Element, "src")?.Trim();
        if (source is not { Length: > 0 and <= 4096 } || ContainsControl(source) || source.Contains('\\') ||
            _externalScriptRequests >= MaxExternalScriptRequests)
        {
            FinishPendingParserScript(pending, pending.Generation);
            return;
        }

        if (!TryScriptAddress(source, out string target))
        {
            FinishPendingParserScript(pending, pending.Generation);
            return;
        }

        long generation = pending.Generation = ++_externalScriptGeneration;
        _externalScriptRequests++;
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
        foreach (var scheduled in _scheduledScripts)
        {
            if (active >= MaxActiveScriptRequests) return;
            if (scheduled.Attempted || scheduled.Completed || scheduled.Token != null) continue;
            scheduled.Attempted = true;
            string? source = _dom.Attribute(scheduled.Item.Element, "src")?.Trim();
            if (source is not { Length: > 0 and <= 4096 } || ContainsControl(source) || source.Contains('\\') ||
                _externalScriptRequests >= MaxExternalScriptRequests || !TryScriptAddress(source, out string target))
            {
                CompleteScheduledScript(scheduled, scheduled.Generation, null, null);
                continue;
            }

            long generation = scheduled.Generation = ++_externalScriptGeneration;
            _externalScriptRequests++;
            try
            {
                var token = StartScriptFetch("GET", target, default,
                    [new("Accept", "text/javascript, application/javascript, */*;q=0.8")],
                    ScriptFetchOptions(scheduled.Item.Element),
                    (response, error) => CompleteScheduledScript(scheduled, generation, response, error));
                if (scheduled.Generation == generation && !scheduled.Completed) scheduled.Token = token;
                else CancelHostRequest(token);
                if (scheduled.Token != null) active++;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                CompleteScheduledScript(scheduled, generation, null, error);
            }
        }
    }

    private HtmlFetchOptions ScriptFetchOptions(int element)
    {
        string? crossOrigin = _dom.Attribute(element, "crossorigin")?.Trim().ToLowerInvariant();
        if (crossOrigin == null) return new(false, false, "strict-origin-when-cross-origin", "same-origin");
        return new(false, false, "strict-origin-when-cross-origin",
            crossOrigin == "use-credentials" ? "include" : "same-origin", CorsMode: true);
    }

    private void CompleteScheduledScript(ScheduledScript scheduled, long generation,
        HtmlHostResponse? response, Exception? error)
    {
        if (_disposed || scheduled.Generation != generation || scheduled.Completed || scheduled.Executed) return;
        scheduled.Token = null;
        bool success = error == null && response is { StatusCode: >= 200 and < 300 } &&
            response.Body.Length <= MaxExternalScriptBytes &&
            _externalScriptBytes <= MaxExternalScriptBytes - response.Body.Length;
        if (response != null) _externalScriptBytes = Math.Min(MaxExternalScriptBytes, _externalScriptBytes + response.Body.Length);
        scheduled.Completed = true;
        scheduled.Source = success && response is { } accepted ? DecodeExternalScript(accepted.Body.Span) : null;
        if (scheduled.Async)
        {
            if (scheduled.Source is { } source)
            {
                EvaluateParserScript(source, $"script[{scheduled.Index + 1}]", scheduled.Item.Element);
                scheduled.Executed = true;
            }
        }
        else DrainDeferredScripts();
        StartScheduledScripts();
        Request();
    }

    private void DrainDeferredScripts()
    {
        if (!_dom.ParserComplete || _deferredScripts.Count == 0) return;
        while (_deferredScripts.Count != 0 && _deferredScripts[0].Completed)
        {
            ScheduledScript script = _deferredScripts[0];
            _deferredScripts.RemoveAt(0);
            if (script.Source is { } source)
                EvaluateParserScript(source, $"script[{script.Index + 1}]", script.Item.Element);
            script.Executed = true;
        }
    }

    private bool TryScriptAddress(string raw, out string target)
    {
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
        if (_disposed || !ReferenceEquals(_pendingParserScript, pending) || pending.Generation != generation) return;
        pending.Token = null;
        bool success = error == null && response is { StatusCode: >= 200 and < 300 } &&
            response.Body.Length <= MaxExternalScriptBytes &&
            _externalScriptBytes <= MaxExternalScriptBytes - response.Body.Length;
        if (response != null) _externalScriptBytes = Math.Min(MaxExternalScriptBytes, _externalScriptBytes + response.Body.Length);
        if (success && response is { } accepted && _script is { } runtime)
        {
            string source = DecodeExternalScript(accepted.Body.Span);
            EvaluateParserScript(source, $"script[{_parserScriptIndex + 1}]", pending.Element);
        }
        FinishPendingParserScript(pending, generation);
    }

    private void FinishPendingParserScript(PendingParserScript pending, long generation)
    {
        if (!ReferenceEquals(_pendingParserScript, pending) || pending.Generation != generation) return;
        _pendingParserScript = null;
        ContinueParserScript();
        RunParserScripts();
        Request();
    }

    private void ParserScriptSourceChanged(int element)
    {
        if (_pendingParserScript is { } pending && pending.Element == element)
        {
            HtmlHostRequestToken? previous = pending.Token;
            pending.Token = null;
            pending.Generation = ++_externalScriptGeneration;
            if (previous != null) CancelHostRequest(previous);
            StartPendingParserScript();
            return;
        }
        foreach (var scheduled in _scheduledScripts)
        {
            if (scheduled.Item.Element != element || scheduled.Executed) continue;
            HtmlHostRequestToken? previous = scheduled.Token;
            scheduled.Token = null;
            scheduled.Generation = ++_externalScriptGeneration;
            scheduled.Attempted = false;
            scheduled.Completed = false;
            scheduled.Source = null;
            if (previous != null) CancelHostRequest(previous);
            StartScheduledScripts();
            return;
        }
    }

    private void ResumeParserScriptRequest()
    {
        if (_pendingParserScript is { Token: null }) StartPendingParserScript();
        StartScheduledScripts();
        DrainDeferredScripts();
    }

    private void SuspendParserScriptRequest()
    {
        if (_pendingParserScript is not { } pending) return;
        var token = pending.Token;
        pending.Token = null;
        pending.Generation = ++_externalScriptGeneration;
        if (token != null) CancelHostRequest(token);
        foreach (var scheduled in _scheduledScripts)
        {
            if (scheduled.Token is not { } pendingToken) continue;
            scheduled.Token = null;
            scheduled.Generation = ++_externalScriptGeneration;
            scheduled.Attempted = false;
            CancelHostRequest(pendingToken);
        }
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
