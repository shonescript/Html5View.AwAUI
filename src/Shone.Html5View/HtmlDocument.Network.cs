namespace Shone.Html5;

public sealed partial class HtmlDocument
{
    internal const int NetworkMaxBodyBytes = 1 * 1024 * 1024;
    private const int NetworkMaxTargetChars = 8192, NetworkMaxMethodChars = 32, NetworkMaxPending = 64;
    private const int NetworkMaxPageResources = 1024;
    private const int NetworkMaxHeaders = 32, NetworkMaxHeaderChars = 16_384;
    private static long s_networkGeneration;
    private readonly Dictionary<long, HtmlHostRequestToken> _hostRequests = [];
    private int _receivedResourceBytes;
    private int _startedResourceRequests;
    private long _transportBytes;

    // The demo and comparison hosts read concurrently. Charge decoded bytes as
    // they arrive so simultaneous downloads cannot each reserve the page limit.
    internal async Task<byte[]> ReadResourceAsync(Stream input, CancellationToken cancellation,
        int maximumResponseBytes = HtmlHostResponse.MaxResourceBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumResponseBytes);
        if (maximumResponseBytes > HtmlHostResponse.MaxResourceBytes)
            throw new ArgumentOutOfRangeException(nameof(maximumResponseBytes));
        using var data = new MemoryStream();
        var buffer = new byte[16_384];
        while (true)
        {
            int count = await input.ReadAsync(buffer, cancellation).ConfigureAwait(false);
            if (count == 0) return data.ToArray();
            if (data.Length + count > maximumResponseBytes)
                throw new InvalidOperationException("Response byte budget exceeded.");
            if (Interlocked.Add(ref _transportBytes, count) > HtmlHostResponse.MaxResourceBytes)
                throw new InvalidOperationException("Page resource byte budget exceeded.");
            data.Write(buffer, 0, count);
        }
    }
    private readonly Queue<(HtmlHostRequestToken Token, HtmlHostResponse? Response, Exception? Error)> _hostCompletions = [];
    private Action<HtmlHostRequestToken>? _requestHandler;
    private Func<HtmlHostRequestToken, HtmlHostResponse>? _synchronousRequestHandler;
    // Trusted pages permit cross-origin fetch/XHR by default.  The transport
    // host still enforces CORS and may opt this document into a same-origin-only
    // mode before layout.
    private bool _allowCrossOriginRequests = true;
    public event Action<HtmlHostRequestToken, HtmlHostResponse>? HostRequestCompleted;
    public event Action<HtmlHostRequestToken, string>? HostRequestFailed;

    /// <summary>
    /// Supplies the host transport for the trusted page. Network capabilities are enabled by
    /// default, while the host remains responsible for authorization, transport and completion
    /// dispatch. Host work must be nonblocking and completions must be marshalled to this
    /// document's owner thread.
    /// </summary>
    public void SetRequestHandler(Action<HtmlHostRequestToken> handler)
    {
        Check();
        if (Initialized) throw new InvalidOperationException("Configure request handling before first layout.");
        _requestHandler = handler ?? throw new ArgumentNullException(nameof(handler));
    }

    // Legacy XHR blocks its caller. Opt in only when the host transport honors
    // cancellation and can finish without dispatching work to the owner thread.
    internal void SetSynchronousRequestHandler(Func<HtmlHostRequestToken, HtmlHostResponse> handler)
    {
        Check();
        if (Initialized) throw new InvalidOperationException("Configure request handling before first layout.");
        _synchronousRequestHandler = handler ?? throw new ArgumentNullException(nameof(handler));
    }

    /// <summary>Restricts script fetch and XHR targets to the document origin.
    /// Call before the first layout to tighten the trusted-network default.</summary>
    public void DisableCrossOriginRequests()
    {
        Check();
        if (Initialized) throw new InvalidOperationException("Configure network permissions before first layout.");
        _allowCrossOriginRequests = false;
    }

    /// <summary>Restores the trusted-network default for cross-origin script requests.</summary>
    public void EnableCrossOriginRequests()
    {
        Check();
        if (Initialized) throw new InvalidOperationException("Configure network permissions before first layout.");
        _allowCrossOriginRequests = true;
    }

    /// <summary>
    /// Dispatches bounded opaque metadata to the host. No transport is built into Html5View. A
    /// caller supplied handler owns external work and can reject requests as part of host policy.
    /// </summary>
    public HtmlHostRequestToken BeginHostRequest(string method, string target,
        IEnumerable<HtmlHostHeader>? headers = null, ReadOnlyMemory<byte> body = default) =>
        StartHostRequest(method, target, headers, body, null);

    private HtmlHostRequestToken StartHostRequest(string method, string target,
        IEnumerable<HtmlHostHeader>? headers, ReadOnlyMemory<byte> body,
        Action<HtmlHostResponse?, Exception?>? completion, HtmlFetchPolicy? fetchPolicy = null, bool synchronous = false)
    {
        Check();
        var handler = _requestHandler ?? throw new InvalidOperationException("No request handler was explicitly configured.");
        if (method is null || method.Length is < 1 or > NetworkMaxMethodChars || !IsToken(method))
            throw new ArgumentException("The method must be a bounded HTTP token.", nameof(method));
        if (target is null || target.Length is < 1 or > NetworkMaxTargetChars || ContainsControl(target))
            throw new ArgumentException("The opaque target must be nonempty, bounded, and contain no control characters.", nameof(target));
        var copiedHeaders = headers?.Take(NetworkMaxHeaders + 1).ToArray() ?? [];
        ValidateNetworkHeaders(copiedHeaders);
        if (body.Length > NetworkMaxBodyBytes) throw new ArgumentOutOfRangeException(nameof(body));

        // The iterator may call back into this document. Admit only after reading it,
        // reserving space for completions even when the host answers synchronously.
        Check();
        if (_startedResourceRequests >= NetworkMaxPageResources)
            throw new InvalidOperationException("Page resource count limit was exceeded.");
        if (_hostRequests.Count + _hostCompletions.Count >= NetworkMaxPending)
            throw new InvalidOperationException("Host request budget exceeded.");
        _startedResourceRequests++;
        var request = new HtmlHostRequest(Interlocked.Increment(ref s_networkGeneration), method,
            target, copiedHeaders, body.ToArray(), fetchPolicy);
        var token = new HtmlHostRequestToken(request, completion);
        _hostRequests.Add(request.Generation, token);
        try
        {
            if (synchronous)
            {
                var send = _synchronousRequestHandler ?? throw new InvalidOperationException("Synchronous XHR is disabled.");
                token.CancelAfter(TimeSpan.FromSeconds(2));
                var response = send(token);
                token.Cancellation.ThrowIfCancellationRequested();
                if (_hostRequests.GetValueOrDefault(request.Generation) != token)
                    throw new OperationCanceledException("Retired synchronous request.");
                if (ResponsePolicyError(token, response) is { } reason) throw new IOException(reason);
                _hostRequests.Remove(request.Generation);
                token.Finish(cancel: false);
                token.Deliver(response, null);
            }
            else handler(token);
        }
        catch
        {
            if (_hostRequests.Remove(request.Generation)) token.Finish(cancel: true);
            // A provider can publish a result synchronously and then throw. The
            // failed start owns no completion, even if a queue entry still exists.
            token.DiscardCompletion();
            throw;
        }
        return token;
    }

    /// <summary>Cancels a live request on the document owner thread. False means stale or consumed.</summary>
    public bool CancelHostRequest(HtmlHostRequestToken token)
    {
        if (_disposed) return false;
        Check();
        ArgumentNullException.ThrowIfNull(token);
        long generation = token.Request.Generation;
        if (_hostRequests.GetValueOrDefault(generation) != token) return false;
        _hostRequests.Remove(generation);
        token.Finish(cancel: true);
        if (token.Completion != null) token.Deliver(null, new OperationCanceledException());
        return true;
    }

    private string? ResponsePolicyError(HtmlHostRequestToken token, HtmlHostResponse response)
    {
        if (token.Request.FetchPolicy is { } policy)
        {
            if (response.Body.Length > HtmlHostResponse.MaxResourceBytes - _receivedResourceBytes)
                return "Page resource byte budget exceeded.";
            _receivedResourceBytes += response.Body.Length;
            if (policy.RejectRedirects && (response.StatusCode is 301 or 302 or 303 or 307 or 308 ||
                response.FinalUrl != null && response.FinalUrl.AbsoluteUri != token.Request.Target))
                return "Redirect denied by fetch policy.";
            if (policy.SameOrigin && response.FinalUrl is { } final && final.GetLeftPart(UriPartial.Authority) != policy.Origin)
                return "Cross-origin redirect denied by fetch policy.";
        }
        return null;
    }

    /// <summary>Completes a live request once, on the document owner thread. False means stale or consumed.</summary>
    public bool CompleteHostRequest(HtmlHostRequestToken token, HtmlHostResponse response)
    {
        if (_disposed) return false;
        Check();
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(response);
        long generation = token.Request.Generation;
        if (_hostRequests.GetValueOrDefault(generation) != token) return false;
        if (ResponsePolicyError(token, response) is { } reason) return FailHostRequest(token, reason);
        if (token.Completion != null && _hostCompletions.Count >= NetworkMaxPending)
            throw new InvalidOperationException("Host completion queue budget exceeded.");
        _hostRequests.Remove(generation);
        token.Finish(cancel: false);
        if (token.Completion != null)
        {
            PrepareClassic(token, response);
            _hostCompletions.Enqueue((token, response, null));
            Request();
        }
        else HostRequestCompleted?.Invoke(token, response);
        return true;
    }

    /// <summary>Rejects one live opted-in request on the owner thread.</summary>
    public bool FailHostRequest(HtmlHostRequestToken token, string reason)
    {
        if (_disposed) return false;
        Check();
        ArgumentNullException.ThrowIfNull(token);
        if (reason is null || reason.Length > 4096) throw new ArgumentOutOfRangeException(nameof(reason));
        long generation = token.Request.Generation;
        if (_hostRequests.GetValueOrDefault(generation) != token) return false;
        if (token.Completion != null && _hostCompletions.Count >= NetworkMaxPending)
            throw new InvalidOperationException("Host completion queue budget exceeded.");
        _hostRequests.Remove(generation);
        token.Finish(cancel: false);
        if (token.Completion != null)
        {
            _hostCompletions.Enqueue((token, null, new IOException(reason)));
            Request();
        }
        else HostRequestFailed?.Invoke(token, reason);
        return true;
    }

    internal HtmlHostRequestToken StartScriptFetch(string method, string target, ReadOnlyMemory<byte> body, HtmlHostHeader[] headers,
        HtmlFetchOptions options, Action<HtmlHostResponse?, Exception?> completion)
    {
        if (target.Length > NetworkMaxTargetChars || ContainsControl(target) ||
            !Uri.TryCreate(target, UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https") ||
            address.UserInfo.Length != 0 || address.Fragment.Length != 0)
            throw new ArgumentException("Invalid script request URL.");
        if (method is "CONNECT" or "TRACE" or "TRACK" || method is "GET" or "HEAD" && !body.IsEmpty)
            throw new ArgumentException("Invalid script request method or body.");
        foreach (var header in headers)
        {
            string key = header.Name.ToLowerInvariant();
            if (key.StartsWith("proxy-", StringComparison.Ordinal) || key.StartsWith("sec-", StringComparison.Ordinal) ||
                key is "accept-charset" or "accept-encoding" or "access-control-request-headers" or "access-control-request-method" or
                "connection" or "content-length" or "cookie" or "cookie2" or "date" or "dnt" or "expect" or "host" or "keep-alive" or
                "origin" or "referer" or "set-cookie" or "te" or "trailer" or "transfer-encoding" or "upgrade" or "via" or
                "authorization" or "user-agent" or "x-http-method" or "x-http-method-override" or "x-method-override")
                throw new ArgumentException("Script supplied a host-managed header.");
        }
        string origin = _address?.GetLeftPart(UriPartial.Authority) ?? "null";
        bool sameOrigin = address.GetLeftPart(UriPartial.Authority) == origin;
        if (!sameOrigin && (options.SameOrigin || !_allowCrossOriginRequests))
            throw new InvalidOperationException("Cross-origin request denied.");
        string? referrer = FetchReferrer(options.ReferrerSource ?? _address, address, sameOrigin,
            options.ReferrerPolicy.Length == 0 ? DocumentReferrerPolicy() : options.ReferrerPolicy);
        var policy = new HtmlFetchPolicy(origin, referrer, options.SameOrigin, options.RejectRedirects,
            options.Credentials, options.CorsMode);
        return StartHostRequest(method, address.AbsoluteUri, headers, body, completion, policy, options.Synchronous);
    }

    private string DocumentReferrerPolicy()
    {
        string policy = "strict-origin-when-cross-origin";
        for (int id = _dom.FirstChild(_dom.Head); id >= 0; id = _dom.NextSibling(id))
        {
            if (_dom.Tag(id) != "meta" || !string.Equals(_dom.Attribute(id, "name"), "referrer", StringComparison.OrdinalIgnoreCase))
                continue;
            string? value = _dom.Attribute(id, "content")?.Trim().ToLowerInvariant();
            if (value is "no-referrer" or "no-referrer-when-downgrade" or "same-origin" or "origin" or "strict-origin" or
                "origin-when-cross-origin" or "strict-origin-when-cross-origin" or "unsafe-url") policy = value;
        }
        return policy;
    }

    private static string? FetchReferrer(Uri? source, Uri target, bool sameOrigin, string policy)
    {
        if (source == null || policy == "no-referrer" || !sameOrigin && policy == "same-origin") return null;
        if (source.Scheme == "https" && target.Scheme == "http" &&
            policy is not ("origin" or "origin-when-cross-origin" or "unsafe-url")) return null;
        string full = source.GetLeftPart(UriPartial.Query);
        if (full.Length > 4096 || policy is "origin" or "strict-origin" ||
            !sameOrigin && policy is not ("unsafe-url" or "no-referrer-when-downgrade"))
            return source.GetLeftPart(UriPartial.Authority) + "/";
        return full;
    }

    private void DrainHostCompletions()
    {
        int count = _hostCompletions.Count;
        if (count == 0) return;
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        while (count-- > 0 && _hostCompletions.TryPeek(out var item))
        {
            if (_preparing.TryGetValue(item.Token, out var work))
            {
                if (!work.Task.IsCompleted) break;
                _preparing.Remove(item.Token);
                work.Cancellation.Dispose();
                if (work.Task.IsFaulted) _ = work.Task.Exception; // Fall back to owner-thread compilation.
            }
            _hostCompletions.Dequeue();
            item.Token.Deliver(item.Response, item.Error);
            // Yield between network tasks, never in the middle of a script
            // or its Promise checkpoint. Headless delivery stays synchronous.
            if (_notify != null && System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds >= 6) break;
        }
    }

    private static void ValidateNetworkHeaders(HtmlHostHeader[] headers)
    {
        if (headers.Length > NetworkMaxHeaders) throw new ArgumentOutOfRangeException(nameof(headers));
        int total = 0;
        foreach (var header in headers)
        {
            if (header.Name is null || header.Name.Length is < 1 or > 256 || !IsToken(header.Name) ||
                header.Value is null || header.Value.Length > 8192 || ContainsControl(header.Value, allowTab: true))
                throw new ArgumentException("Request headers must contain bounded valid names and values.", nameof(headers));
            total = checked(total + header.Name.Length + header.Value.Length);
            if (total > NetworkMaxHeaderChars) throw new ArgumentOutOfRangeException(nameof(headers));
        }
    }

    private static bool IsToken(string value)
    {
        foreach (char c in value)
            if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' || "!#$%&'*+-.^_`|~".Contains(c)))
                return false;
        return true;
    }

    private static bool ContainsControl(string value, bool allowTab = false)
    {
        foreach (char c in value)
            if ((c < 0x20 && !(allowTab && c == '\t')) || c == 0x7f) return true;
        return false;
    }

    private void CancelHostRequests()
    {
        _script?.RetireFetchReplies();
        if (_hostRequests.Count == 0 && _hostCompletions.Count == 0) return;
        var requests = _hostRequests.Values.ToArray();
        _hostRequests.Clear();
        var completions = _hostCompletions.ToArray();
        _hostCompletions.Clear();
        foreach (var token in requests)
        {
            token.Finish(cancel: true);
            if (token.Completion != null) token.Deliver(null, new OperationCanceledException("Document detached or disposed."));
        }
        foreach (var item in completions)
            item.Token.Deliver(null, new OperationCanceledException("Document detached or disposed."));
    }
}
