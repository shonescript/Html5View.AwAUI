namespace Shone.Html5;

public sealed partial class HtmlDocument
{
    internal const int NetworkMaxBodyBytes = 2_000_000;
    private const int NetworkMaxTargetChars = 4096, NetworkMaxMethodChars = 32, NetworkMaxPending = 64;
    private const int NetworkMaxHeaders = 32, NetworkMaxHeaderChars = 16_384;
    private static long s_networkGeneration;
    private readonly Dictionary<long, HtmlHostRequestToken> _hostRequests = [];
    private readonly Queue<(HtmlHostRequestToken Token, HtmlHostResponse? Response, Exception? Error)> _hostCompletions = [];
    private Action<HtmlHostRequestToken>? _requestHandler;
    public event Action<HtmlHostRequestToken, HtmlHostResponse>? HostRequestCompleted;
    public event Action<HtmlHostRequestToken, string>? HostRequestFailed;

    /// <summary>
    /// Explicitly enables host requests before first layout. No transport is provided.
    /// Host work must be nonblocking; marshal completions to this document's owner thread.
    /// </summary>
    public void SetRequestHandler(Action<HtmlHostRequestToken> handler)
    {
        Check();
        if (Initialized) throw new InvalidOperationException("Configure request handling before first layout.");
        _requestHandler = handler ?? throw new ArgumentNullException(nameof(handler));
    }

    /// <summary>
    /// Dispatches bounded opaque metadata to the opted-in host. No network activity occurs without
    /// a caller supplied handler; the handler owns transport policy and external work.
    /// </summary>
    public HtmlHostRequestToken BeginHostRequest(string method, string target,
        IEnumerable<HtmlHostHeader>? headers = null, ReadOnlyMemory<byte> body = default) =>
        StartHostRequest(method, target, headers, body, null);

    private HtmlHostRequestToken StartHostRequest(string method, string target,
        IEnumerable<HtmlHostHeader>? headers, ReadOnlyMemory<byte> body,
        Action<HtmlHostResponse?, Exception?>? completion)
    {
        Check();
        var handler = _requestHandler ?? throw new InvalidOperationException("No request handler was explicitly configured.");
        if (_hostRequests.Count >= NetworkMaxPending) throw new InvalidOperationException("Host request budget exceeded.");
        if (method is null || method.Length is < 1 or > NetworkMaxMethodChars || !IsToken(method))
            throw new ArgumentException("The method must be a bounded HTTP token.", nameof(method));
        if (target is null || target.Length is < 1 or > NetworkMaxTargetChars || ContainsControl(target))
            throw new ArgumentException("The opaque target must be nonempty, bounded, and contain no control characters.", nameof(target));
        var copiedHeaders = headers?.ToArray() ?? [];
        ValidateNetworkHeaders(copiedHeaders);
        if (body.Length > NetworkMaxBodyBytes) throw new ArgumentOutOfRangeException(nameof(body));

        var request = new HtmlHostRequest(Interlocked.Increment(ref s_networkGeneration), method,
            target, copiedHeaders, body.ToArray());
        var token = new HtmlHostRequestToken(request, completion);
        _hostRequests.Add(request.Generation, token);
        try { handler(token); }
        catch
        {
            _hostRequests.Remove(request.Generation);
            token.Finish(cancel: true);
            token.Deliver(null, new OperationCanceledException());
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

    /// <summary>Completes a live request once, on the document owner thread. False means stale or consumed.</summary>
    public bool CompleteHostRequest(HtmlHostRequestToken token, HtmlHostResponse response)
    {
        if (_disposed) return false;
        Check();
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(response);
        long generation = token.Request.Generation;
        if (_hostRequests.GetValueOrDefault(generation) != token) return false;
        if (token.Completion != null && _hostCompletions.Count >= NetworkMaxPending)
            throw new InvalidOperationException("Host completion queue budget exceeded.");
        _hostRequests.Remove(generation);
        token.Finish(cancel: false);
        if (token.Completion != null)
        {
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

    internal HtmlHostRequestToken StartScriptFetch(string method, string target, string body, HtmlHostHeader[] headers,
        Action<HtmlHostResponse?, Exception?> completion) =>
        StartHostRequest(method, target, headers, System.Text.Encoding.UTF8.GetBytes(body), completion);

    private void DrainHostCompletions()
    {
        int count = _hostCompletions.Count;
        while (count-- > 0 && _hostCompletions.TryDequeue(out var item))
            item.Token.Deliver(item.Response, item.Error);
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
        foreach (var token in _hostRequests.Values)
        {
            if (token.Completion != null) token.Deliver(null, new OperationCanceledException("Document detached or disposed."));
            token.Finish(cancel: true);
        }
        _hostRequests.Clear();
        while (_hostCompletions.TryDequeue(out var item))
            item.Token.Deliver(null, new OperationCanceledException("Document detached or disposed."));
    }
}
