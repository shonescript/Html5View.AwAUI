namespace Shone.Html5;

internal readonly record struct HtmlFetchOptions(bool SameOrigin, bool RejectRedirects, string ReferrerPolicy,
    string Credentials = "omit", bool CorsMode = false, Uri? ReferrerSource = null, bool Synchronous = false);

/// <summary>Requested policy for a script fetch. The host authorizes every hop, applies CORS,
/// owns transport, and decides how an explicitly requested credentials mode is fulfilled.</summary>
public sealed record HtmlFetchPolicy(string Origin, string? Referrer, bool SameOrigin, bool RejectRedirects,
    string Credentials = "omit", bool CorsMode = false);

/// <summary>A validated, opaque request description for an explicitly opted-in host provider.</summary>
public sealed class HtmlHostRequest
{
    internal HtmlHostRequest(long generation, string method, string target, HtmlHostHeader[] headers, byte[] body,
        HtmlFetchPolicy? fetchPolicy)
    {
        Generation = generation;
        Method = method;
        Target = target;
        Headers = Array.AsReadOnly(headers);
        Body = body;
        FetchPolicy = fetchPolicy;
    }

    /// <summary>Opaque, document-local single-use generation used to reject stale completions.</summary>
    public long Generation { get; }
    /// <summary>Validated HTTP-token-shaped method; it is not interpreted by Html5View.</summary>
    public string Method { get; }
    /// <summary>Opaque for direct host requests. Script fetch targets are absolute HTTP(S) URLs.</summary>
    public string Target { get; }
    /// <summary>Null for direct host requests. Hosts must never infer permission from this metadata.</summary>
    public HtmlFetchPolicy? FetchPolicy { get; }
    public IReadOnlyList<HtmlHostHeader> Headers { get; }
    /// <summary>Request bytes, copied before dispatch. The host owns all transport and policy.</summary>
    public ReadOnlyMemory<byte> Body { get; }
}

/// <summary>A bounded header pair. Header names and values are validated, not interpreted.</summary>
public readonly record struct HtmlHostHeader(string Name, string Value);

/// <summary>A host-supplied response. Redirect handling, if any, belongs entirely to the host.</summary>
public sealed class HtmlHostResponse
{
    // HTTP resources can contain large script bundles. Opaque host messages
    // without a validated final URL keep the smaller direct-response limit.
    internal const int MaxResourceBytes = 64 * 1024 * 1024;
    public HtmlHostResponse(int statusCode, IEnumerable<HtmlHostHeader>? headers, ReadOnlyMemory<byte> body)
        : this(statusCode, headers, body, null) { }

    public HtmlHostResponse(int statusCode, IEnumerable<HtmlHostHeader>? headers, ReadOnlyMemory<byte> body, Uri? finalUrl,
        string? statusText = null)
    {
        if (statusCode is < 200 or > 599) throw new ArgumentOutOfRangeException(nameof(statusCode));
        if (finalUrl != null && (!finalUrl.IsAbsoluteUri || finalUrl.Scheme is not ("http" or "https") ||
            finalUrl.UserInfo.Length != 0 || finalUrl.AbsoluteUri.Length > 8192))
            throw new ArgumentException("Expected a bounded HTTP(S) URL without credentials.", nameof(finalUrl));
        if (statusText is { Length: > 512 } || statusText != null &&
            statusText.Any(c => c < 0x20 && c != '\t' || c == 0x7f || c > 0xff))
            throw new ArgumentException("Expected a bounded HTTP reason phrase.", nameof(statusText));
        var copiedHeaders = headers?.Take(33).ToArray() ?? [];
        if (copiedHeaders.Length > 32 || body.Length > MaxResourceBytes)
            throw new ArgumentOutOfRangeException(nameof(body));
        int total = 0;
        foreach (var header in copiedHeaders)
        {
            if (header.Name is null || header.Name.Length is < 1 or > 256 || !Token(header.Name) ||
                header.Value is null || header.Value.Length > 8192 || header.Value.Any(c => c < 0x20 && c != '\t' || c == 0x7f))
                throw new ArgumentException("Response headers exceed their limits.", nameof(headers));
            total = checked(total + header.Name.Length + header.Value.Length);
            if (total > 16_384) throw new ArgumentOutOfRangeException(nameof(headers));
        }
        StatusCode = statusCode;
        StatusText = statusText ?? "";
        FinalUrl = finalUrl == null ? null : new Uri(finalUrl.GetLeftPart(UriPartial.Query));
        Headers = Array.AsReadOnly(copiedHeaders);
        BodyBytes = body.ToArray();
    }

    private static bool Token(string value) => value.All(c => char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^_`|~".Contains(c));

    public int StatusCode { get; }
    /// <summary>Host-provided HTTP reason phrase. Empty if not supplied by the transport.</summary>
    public string StatusText { get; }
    /// <summary>Final absolute HTTP(S) address, supplied by the host after it authorized any redirects.</summary>
    public Uri? FinalUrl { get; }
    public IReadOnlyList<HtmlHostHeader> Headers { get; }
    // The host's buffer was copied by the constructor. Array-only image
    // decoders can read that snapshot directly and must never mutate it.
    internal byte[] BodyBytes { get; }
    public ReadOnlyMemory<byte> Body => BodyBytes;
}

/// <summary>Opaque single-use host request token. Cancellation is advisory; stale completion is rejected.</summary>
public sealed class HtmlHostRequestToken
{
    private readonly CancellationTokenSource _cancellation = new();
    internal HtmlHostRequestToken(HtmlHostRequest request, Action<HtmlHostResponse?, Exception?>? completion)
    {
        Request = request;
        Completion = completion;
        Cancellation = _cancellation.Token;
    }

    public HtmlHostRequest Request { get; }
    public CancellationToken Cancellation { get; }
    internal void CancelAfter(TimeSpan delay) => _cancellation.CancelAfter(delay);
    internal Action<HtmlHostResponse?, Exception?>? Completion { get; private set; }
    internal void DiscardCompletion() => Completion = null;
    internal void Deliver(HtmlHostResponse? response, Exception? error)
    {
        var callback = Completion;
        Completion = null;
        callback?.Invoke(response, error);
    }
    internal void Finish(bool cancel)
    {
        if (cancel) _ = CancelAsync();
        else _cancellation.Dispose();
    }

    private async Task CancelAsync()
    {
        try { await _cancellation.CancelAsync().ConfigureAwait(false); }
        catch (AggregateException) { /* Cancellation callbacks cannot revive a retired request. */ }
        finally { _cancellation.Dispose(); }
    }
}
