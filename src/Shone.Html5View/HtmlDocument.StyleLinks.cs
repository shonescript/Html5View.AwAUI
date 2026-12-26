using System.Text;

namespace Shone.Html5;

public sealed partial class HtmlDocument
{
    // A transfer is shared. Each node still has its own generation, CSSOM and event.
    private sealed class StyleTransfer
    {
        internal readonly Dictionary<int, int> Owners = [];
        internal HtmlHostRequestToken? Token;
    }

    private readonly Dictionary<string, StyleTransfer> _styleTransfers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (Uri Address, string Text, bool Opaque)> _styleCache = new(StringComparer.Ordinal);
    private readonly Dictionary<int, string> _styleOwners = [];
    private int _styleGeneration, _styleBytes;
    // Trusted pages run with external CSS and CSS image/font resources enabled by
    // default.  The request handler still owns transport and may reject each
    // request.  Keep an explicit opt-out for hosts that want to tighten this
    // capability without disabling script fetches or navigation as a whole.
    private bool _allowStyleResources, _scheduleStyles;

    /// <summary>Retained for source compatibility. Trusted documents already allow stylesheet
    /// and CSS resource requests by default. The configured request handler still owns transport,
    /// final URL authorization, redirects and response access.</summary>
    public void EnableStyleResources()
    {
        Check();
        if (Initialized) throw new InvalidOperationException("Configure style resources before first layout.");
        _allowStyleResources = true;
    }

    /// <summary>Disables linked stylesheets, CSS external images and web fonts for this document.
    /// This is an explicit host restriction and must be set before the first layout.</summary>
    public void DisableStyleResources()
    {
        Check();
        if (Initialized) throw new InvalidOperationException("Configure style resources before first layout.");
        _allowStyleResources = false;
    }

    private void ChangeStyleLink(int id)
    {
        QueueHint(id);
        _script?.FrameEvent(id, null);
        if (_styleOwners.Remove(id, out var previous))
        {
            var transfer = _styleTransfers[previous];
            transfer.Owners.Remove(id);
            if (transfer.Owners.Count == 0)
            {
                _styleTransfers.Remove(previous);
                if (transfer.Token != null) CancelHostRequest(transfer.Token);
            }
            if (_script != null) _script.PendingStyleLinks = _styleOwners.Count;
        }
        if (!_dom.Connected(id) || _dom.Attribute(id, "disabled") != null ||
            _dom.Attribute(id, "href")?.Trim() is not { Length: > 0 } href ||
            _dom.Attribute(id, "type")?.Trim() is { Length: > 0 } type && !type.Equals("text/css", StringComparison.OrdinalIgnoreCase) ||
            _dom.Attribute(id, "rel") is not { } relation) return;
        bool sheet = false;
        foreach (var range in relation.AsSpan().SplitAny(" \t\r\n\f"))
        {
            if (relation.AsSpan(range).Equals("alternate", StringComparison.OrdinalIgnoreCase)) return;
            sheet |= relation.AsSpan(range).Equals("stylesheet", StringComparison.OrdinalIgnoreCase);
        }
        if (!sheet) return;
        if (!_allowStyleResources || _styleGeneration >= 128 || !StyleAddress(href, out var target))
        {
            _script?.FrameEvent(id, false);
            return;
        }
        if (!_styleTransfers.TryGetValue(target, out var pending)) _styleTransfers.Add(target, pending = new());
        pending.Owners.Add(id, ++_styleGeneration);
        _styleOwners.Add(id, target);
        if (_script != null) _script.PendingStyleLinks = _styleOwners.Count;
        _scheduleStyles = true;
        Request();
    }

    private double _styleBaseRevision=-1;
    private Uri? _styleBase;
    private Uri? StyleBase()
    {
        // URL tokens in linked sheets have already been resolved against their
        // final response URL. Inline CSS and link href use the document base.
        if(_styleBaseRevision!=_dom.QueryRevision)
        {
            _styleBaseRevision=_dom.QueryRevision;
            _styleBase=null;
            if(_dom.Head>0)
                for(int i=_dom.FirstChild(_dom.Head);i>0;i=_dom.NextSibling(i))
                {
                    if(_dom.Tag(i)!="base" || _dom.IsSvg(i) || _dom.Attribute(i,"href") is not {} href)continue;
                    if(href.Length<=8192 && !ContainsControl(href) && TryNavigationAddress(href.Trim(),out var basis))
                        _styleBase=basis;
                    break;
                }
        }
        return _styleBase;
    }

    private bool StyleAddress(string raw, out string target)
    {
        target = "";
        if (!_allowStyleResources || raw.Length is 0 or > 8192 || raw[0]=='#' || ContainsControl(raw) || raw.Contains('\\'))return false;
        if(StyleBase() is { } baseUrl)
        {
            if(!Uri.TryCreate(baseUrl,raw,out var resolved) || resolved.AbsoluteUri.Length>8192)return false;
            raw=resolved.AbsoluteUri;
        }
        if(!TryNavigationAddress(raw, out var uri))return false;
        target = uri.GetLeftPart(UriPartial.Query);
        return target.Length <= 8192;
    }

    private void SendStyleRequests()
    {
        if (!_scheduleStyles) return;
        _scheduleStyles = false;
        int active = _styleTransfers.Values.Count(t => t.Token != null);
        foreach (var (target, transfer) in _styleTransfers.ToArray())
        {
            if (transfer.Token != null || _styleTransfers.GetValueOrDefault(target) != transfer) continue;
            if (_styleCache.ContainsKey(target))
            {
                FinishStyle(target, transfer, null);
                continue;
            }
            if (active >= 4) continue;
            try
            {
                var token = StartScriptFetch("GET", target, default, [new("Accept", "text/css")],
                    new(false, false, "strict-origin-when-cross-origin", "same-origin"), (response, _) => FinishStyle(target, transfer, response));
                if (_styleTransfers.GetValueOrDefault(target) != transfer) CancelHostRequest(token);
                else { transfer.Token = token; active++; }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (_styleTransfers.GetValueOrDefault(target) == transfer) FinishStyle(target, transfer, null);
            }
        }
    }

    private void FinishStyle(string target, StyleTransfer transfer, HtmlHostResponse? response)
    {
        // Bytes already accepted by the host count even if the link was
        // replaced between completion and owner-thread delivery.
        if (response != null) _styleBytes += response.Body.Length;
        if (_disposed || _styleTransfers.GetValueOrDefault(target) != transfer) return;
        _styleTransfers.Remove(target);
        if (response is { StatusCode: >= 200 and < 300, Body.Length: <= 524288 } && _styleBytes <= 2097152 &&
            response.Headers.All(h => !h.Name.Equals("content-type", StringComparison.OrdinalIgnoreCase) ||
                h.Value.Split(';', 2)[0].Trim().Equals("text/css", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                string css = new UTF8Encoding(false, true).GetString(response.Body.Span).TrimStart('\uFEFF');
                Uri initial = new(target), final = response.FinalUrl ?? initial;
                string? origin = transfer.Token?.Request.FetchPolicy?.Origin;
                bool opaque = origin != initial.GetLeftPart(UriPartial.Authority) ||
                    origin != final.GetLeftPart(UriPartial.Authority);
                _styleCache[target] = (final, css, opaque);
            }
            catch (DecoderFallbackException) { }
        }
        bool success = _styleCache.TryGetValue(target, out var data);
        foreach (var (id, generation) in transfer.Owners)
        {
            _styleOwners.Remove(id);
            bool installed = false;
            if (success)
            {
                bool opaque = data.Opaque || data.Address.GetLeftPart(UriPartial.Authority) != _address?.GetLeftPart(UriPartial.Authority);
                try { _dom.InstallStyleLink(id, generation, data.Address, data.Text, opaque); installed = true; }
                catch (InvalidOperationException) { }
            }
            _script?.FrameEvent(id, installed);
        }
        if (_script != null) _script.PendingStyleLinks = _styleOwners.Count;
        _scheduleStyles = _styleTransfers.Count != 0;
        Request();
    }

    private void SuspendStyles()
    {
        if (!_disposed)
        {
            // Preserve consumers and the original admission charge on remount.
            // Retired completions refer to a different transfer instance.
            foreach (var (key, previous) in _styleTransfers)
            {
                if (previous.Token == null) continue;
                var queued = new StyleTransfer();
                foreach (var (id, generation) in previous.Owners) queued.Owners.Add(id, generation);
                _styleTransfers[key] = queued;
            }
            _scheduleStyles = _styleTransfers.Count != 0;
            return;
        }
        _scheduleStyles = false;
        _styleTransfers.Clear();
        _styleOwners.Clear();
        _styleCache.Clear();
        if (_script != null) _script.PendingStyleLinks = 0;
    }
}
