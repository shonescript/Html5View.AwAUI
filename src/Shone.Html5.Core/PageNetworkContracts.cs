namespace Shone.Html5;

/// <summary>A validated, opaque request description for an explicitly opted-in host provider.</summary>
public sealed class HtmlHostRequest
{
    internal HtmlHostRequest(long generation, string method, string target, HtmlHostHeader[] headers, byte[] body)
    {
        Generation = generation;
        Method = method;
        Target = target;
        Headers = Array.AsReadOnly(headers);
        Body = body;
    }

    /// <summary>Opaque, document-local single-use generation used to reject stale completions.</summary>
    public long Generation { get; }
    /// <summary>Validated HTTP-token-shaped method; it is not interpreted by Html5View.</summary>
    public string Method { get; }
    /// <summary>Opaque bounded target text. Html5View does not parse, resolve, or follow it.</summary>
    public string Target { get; }
    public IReadOnlyList<HtmlHostHeader> Headers { get; }
    /// <summary>Request bytes, copied before dispatch. The host owns all transport and policy.</summary>
    public ReadOnlyMemory<byte> Body { get; }
}

/// <summary>A bounded header pair. Header names and values are validated, not interpreted.</summary>
public readonly record struct HtmlHostHeader(string Name, string Value);

/// <summary>A host-supplied response. Redirect handling, if any, belongs entirely to the host.</summary>
public sealed class HtmlHostResponse
{
    public HtmlHostResponse(int statusCode, IEnumerable<HtmlHostHeader>? headers, ReadOnlyMemory<byte> body)
    {
        if (statusCode is < 200 or > 599) throw new ArgumentOutOfRangeException(nameof(statusCode));
        var copiedHeaders = headers?.ToArray() ?? [];
        if (copiedHeaders.Length > 32 || body.Length > 2_000_000)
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
        Headers = Array.AsReadOnly(copiedHeaders);
        Body = body.ToArray();
    }

    private static bool Token(string value) => value.All(c => char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^_`|~".Contains(c));

    public int StatusCode { get; }
    public IReadOnlyList<HtmlHostHeader> Headers { get; }
    public ReadOnlyMemory<byte> Body { get; }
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
    internal Action<HtmlHostResponse?, Exception?>? Completion { get; private set; }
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
