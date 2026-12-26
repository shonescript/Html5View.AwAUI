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
    // Preloads share requests and cached responses with stylesheets. They do
    // not install a CSSOM sheet or block the window load event.
    private readonly HashSet<int> _stylePreloads = [];
    private int BlockingStyleLinks => _styleOwners.Count - _stylePreloads.Count;
    private int _styleGeneration;
    private long _styleBytes;
    // Trusted pages run with external CSS and CSS image/font resources enabled by
    // default.  The request handler still owns transport and may reject each
    // request.  Keep an explicit opt-out for hosts that want to tighten this
    // capability without disabling script fetches or navigation as a whole.
    private bool _allowStyleResources, _scheduleStyles;
    private bool _collectingInitialStyles;
    private HashSet<int>? _initialStyleErrors;

    private void StyleEvent(int id, bool loaded)
    {
        if (_collectingInitialStyles && !loaded) (_initialStyleErrors ??= []).Add(id);
        else _script?.FrameEvent(id, loaded);
    }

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
        _initialStyleErrors?.Remove(id);
        _script?.FrameEvent(id, null);
        if (_styleOwners.Remove(id, out var previous))
        {
            _stylePreloads.Remove(id);
            var transfer = _styleTransfers[previous];
            transfer.Owners.Remove(id);
            if (transfer.Owners.Count == 0)
            {
                _styleTransfers.Remove(previous);
                if (transfer.Token != null)
                {
                    CancelHostRequest(transfer.Token);
                    _scheduleStyles = _styleTransfers.Values.Any(t => t.Token == null);
                }
            }
            if (_script != null) _script.PendingStyleLinks = BlockingStyleLinks;
        }
        if (!_dom.Connected(id) || _dom.Attribute(id, "disabled") != null ||
            _dom.Attribute(id, "href")?.Trim() is not { Length: > 0 } href ||
            _dom.Attribute(id, "type")?.Trim() is { Length: > 0 } type && !type.Equals("text/css", StringComparison.OrdinalIgnoreCase) ||
            _dom.Attribute(id, "rel") is not { } relation) return;
        bool sheet = false, preload = false;
        foreach (var range in relation.AsSpan().SplitAny(" \t\r\n\f"))
        {
            if (relation.AsSpan(range).Equals("alternate", StringComparison.OrdinalIgnoreCase)) return;
            sheet |= relation.AsSpan(range).Equals("stylesheet", StringComparison.OrdinalIgnoreCase);
            preload |= relation.AsSpan(range).Equals("preload", StringComparison.OrdinalIgnoreCase);
        }
        if (!sheet && (!preload || !_trusted ||
            !string.Equals(_dom.Attribute(id, "as")?.Trim(), "style", StringComparison.OrdinalIgnoreCase) ||
            _dom.Attribute(id, "media")?.Trim() is { Length: > 0 } media && !MediaQuery.Parse(media).Matches(Tree.Media))) return;
        if (!_allowStyleResources || _styleGeneration >= 128 || !StyleAddress(href, out var target))
        {
            StyleEvent(id, false);
            return;
        }
        if (!_styleTransfers.TryGetValue(target, out var pending)) _styleTransfers.Add(target, pending = new());
        pending.Owners.Add(id, ++_styleGeneration);
        _styleOwners.Add(id, target);
        if (!sheet) _stylePreloads.Add(id);
        if (_script != null) _script.PendingStyleLinks = BlockingStyleLinks;
        _scheduleStyles = true;
        Request();
    }

    private int _styleBaseHead;
    private double _styleBaseRevision = -1;
    private Uri? _styleBase;
    private Uri? StyleBase()
    {
        // URL tokens in linked sheets have already been resolved against their
        // final response URL. Inline CSS and link href use the document base.
        // Only direct children of head and changes to base[href] affect this
        // lookup. Adding body nodes while the parser runs is very common.
        int head = _dom.Head;
        double version = head > 0 ? _dom.ChildVersion(head) : 0;
        if (_styleBaseHead != head || _styleBaseRevision != version)
        {
            _styleBaseHead = head;
            _styleBaseRevision = version;
            _styleBase=null;
            if(head>0)
                for(int i=_dom.FirstChild(head);i>0;i=_dom.NextSibling(i))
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
        List<(string Target, StyleTransfer Transfer)>? deferred = null;
        foreach (var (target, transfer) in _styleTransfers.ToArray())
        {
            if (transfer.Token != null || _styleTransfers.GetValueOrDefault(target) != transfer) continue;
            if (_styleCache.ContainsKey(target))
            {
                FinishStyle(target, transfer, null);
                continue;
            }
            if (active >= 4) continue;
            // Screen styles go first. A shared response is critical if any
            // current owner matches. Always use spare slots for other media.
            if (_styleTransfers.Count > 4 && !AppliesToViewport(transfer))
            {
                (deferred ??= []).Add((target, transfer));
                continue;
            }
            Start(target, transfer);
        }
        if (deferred != null)
            foreach (var (target, transfer) in deferred)
            {
                if (active >= 4) break;
                if (transfer.Token == null && _styleTransfers.GetValueOrDefault(target) == transfer)
                    Start(target, transfer);
            }

        bool AppliesToViewport(StyleTransfer transfer)
        {
            foreach (int id in transfer.Owners.Keys)
                if (!_stylePreloads.Contains(id) && (_dom.Attribute(id, "media")?.Trim() is not { Length: > 0 } media ||
                    MediaQuery.Parse(media).Matches(Tree.Media))) return true;
            return false;
        }

        void Start(string target, StyleTransfer transfer)
        {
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
        // A single bundled sheet can legitimately account for most of the
        // document's CSS. Charge it against the same bounded aggregate budget.
        if (response is { StatusCode: >= 200 and < 300 } && _styleBytes <= DomTree.MaxStyleSheetBytes &&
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
        string? resolved = null;
        bool opaqueSheet = false;
        bool cached = _styleCache.TryGetValue(target, out var data);
        if (cached && transfer.Owners.Keys.Any(id => !_stylePreloads.Contains(id)))
        {
            opaqueSheet = data.Opaque || data.Address.GetLeftPart(UriPartial.Authority) != _address?.GetLeftPart(UriPartial.Authority);
            try { resolved = CssCascade.ResolveSheetUrls(data.Text, data.Address); }
            catch (CssCascade.CssComplexityLimitException) { }
            catch (InvalidOperationException) { }
        }
        foreach (var (id, generation) in transfer.Owners)
        {
            _styleOwners.Remove(id);
            if (_stylePreloads.Remove(id))
            {
                StyleEvent(id, cached);
                continue;
            }
            bool installed = false;
            if (resolved != null)
            {
                try { _dom.InstallStyleLink(id, generation, data.Address, data.Text, resolved, opaqueSheet, Tree.Media); installed = true; }
                catch (InvalidOperationException) { }
            }
            StyleEvent(id, installed);
        }
        if (_script != null) _script.PendingStyleLinks = BlockingStyleLinks;
        _scheduleStyles = _styleTransfers.Values.Any(t => t.Token == null);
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
        _stylePreloads.Clear();
        _styleCache.Clear();
        _initialStyleErrors = null;
        if (_script != null) _script.PendingStyleLinks = 0;
    }
}
