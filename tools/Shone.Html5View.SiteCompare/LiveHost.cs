using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Shone.Html5;

namespace Shone.Html5View.SiteCompare;

/// <summary>Host-equivalent network wiring for live site rendering, mirroring ShoneBrowser.</summary>
internal sealed class LiveHost : IDisposable
{
    private const int MaxSiteResponseBytes = 16 * 1024 * 1024;
    private readonly HttpClient _http;
    private readonly CookieContainer _cookies = new();
    private readonly Queue<(HtmlDocument Document, HtmlHostRequestToken Token)> _pending = new();
    private readonly Queue<(HtmlNavigationRequest Request, Uri? Referrer)> _navigations = new();
    private readonly Queue<(HtmlDocument Parent, HtmlFrameRequest Request, Uri? Referrer)> _frames = new();
    private readonly List<string> _errors = new();
    private int _requests;
    private long _bytes;
    public int Requests => Volatile.Read(ref _requests);
    public long Bytes => Interlocked.Read(ref _bytes);
    public IReadOnlyList<string> Errors => _errors;

    public LiveHost()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseDefaultCredentials = false,
            AutomaticDecompression = DecompressionMethods.All
        };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
    }

    public void Dispose() => _http.Dispose();

    public async Task<(string Html, Uri Address, int Status)> FetchPageAsync(Uri address, CancellationToken cancellation)
    {
        const int maxBytes = MaxSiteResponseBytes;
        for (int redirects = 0; redirects <= 5; redirects++)
        {
            if (address.Scheme is not ("http" or "https") || address.UserInfo.Length != 0)
                throw new InvalidOperationException("Navigation scheme or credentials rejected.");
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.TryAddWithoutValidation("User-Agent", HtmlDocument.DefaultUserAgent);
            request.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,image/webp,*/*;q=0.8");
            request.Headers.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.8");
            string cookie = _cookies.GetCookieHeader(address);
            if (cookie.Length != 0) request.Headers.TryAddWithoutValidation("Cookie", cookie);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
            StoreCookies(address, response.Headers);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } next)
            {
                address = new Uri(address, next);
                continue;
            }
            byte[] bytes = await ReadBoundedAsync(response.Content, maxBytes, cancellation).ConfigureAwait(false);
            return (DecodeDocument(bytes, response.Content.Headers.ContentType?.CharSet), address, (int)response.StatusCode);
        }
        throw new InvalidOperationException("Too many redirects.");
    }

    public void Configure(HtmlDocument document, Uri address, string referrer)
    {
        document.Address = address;
        document.Referrer = referrer;
        document.CookiesEnabled = true;
        document.Cookie = VisibleCookies(address);
        document.CookieWriteRequested += value =>
        {
            try
            {
                _cookies.SetCookies(document.Address ?? address, value);
                document.Cookie = VisibleCookies(document.Address ?? address);
            }
            catch (CookieException) { }
        };
        document.SetRequestHandler(token => _pending.Enqueue((document, token)));
        document.NavigationRequested += request => _navigations.Enqueue((request, document.Address));
        document.FrameRequested += request => _frames.Enqueue((document, request, document.Address));
    }

    public HtmlDocument Pump(HtmlDocument document, CancellationToken cancellation, int maxFrames = 300, int settleMs = 2500)
    {
        var clock = Stopwatch.StartNew();
        int idleFrames = 0;
        for (int frame = 0; frame < maxFrames; frame++)
        {
            document.AdvanceFrame(frame * 16.0);
            if (_navigations.TryDequeue(out var pendingNavigation))
            {
                var result = FetchNavigationAsync(pendingNavigation.Request, pendingNavigation.Referrer, cancellation)
                    .GetAwaiter().GetResult();
                if (document.CompleteTrustedNavigation(pendingNavigation.Request, result.Html) && document.TakeNavigation() is { } next)
                {
                    _pending.Clear();
                    _navigations.Clear();
                    next.Address = result.Address;
                    next.Referrer = pendingNavigation.Referrer?.AbsoluteUri ?? "";
                    return next;
                }
            }
            if (_pending.Count > 0)
            {
                idleFrames = 0;
                var batch = _pending.ToArray();
                _pending.Clear();
                using var batchCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                batchCancellation.CancelAfter(TimeSpan.FromSeconds(8));
                var tasks = batch.Select(entry => Task.Run(() => ServeAsync(entry.Document, entry.Token, batchCancellation.Token), batchCancellation.Token)).ToArray();
                try { Task.WaitAll(tasks); }
                catch (AggregateException) { }
                for (int i = 0; i < batch.Length; i++)
                {
                    if (!tasks[i].IsCompletedSuccessfully)
                    {
                        batch[i].Document.FailHostRequest(batch[i].Token, "Resource request timed out or was cancelled.");
                        continue;
                    }
                    var (response, error) = tasks[i].Result;
                    if (response is not null) batch[i].Document.CompleteHostRequest(batch[i].Token, response);
                    else batch[i].Document.FailHostRequest(batch[i].Token, error ?? "Resource request failed.");
                }
            }
            while (_frames.TryDequeue(out var pendingFrame))
            {
                if (pendingFrame.Request.Cancellation.IsCancellationRequested) continue;
                idleFrames = 0;
                try
                {
                    var page = FetchPageAsync(pendingFrame.Request.Address, pendingFrame.Request.Cancellation)
                        .GetAwaiter().GetResult();
                    if (pendingFrame.Request.Cancellation.IsCancellationRequested) continue;
                    Uri? referrer = pendingFrame.Referrer;
                    Uri childAddress = page.Address;
                    pendingFrame.Parent.CompleteTrustedFrame(pendingFrame.Request, page.Html,
                        child => Configure(child, childAddress, referrer?.AbsoluteUri ?? ""));
                }
                catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException or InvalidOperationException or ArgumentException or CookieException)
                {
                    pendingFrame.Parent.FailFrame(pendingFrame.Request);
                }
            }
            if (_pending.Count > 0)
            {
                // Child frames may have queued their own subresources during the frame pass.
                continue;
            }
            if (!document.NeedsFrame)
            {
                idleFrames++;
                if (idleFrames >= 4 && clock.ElapsedMilliseconds >= settleMs) break;
            }
            else idleFrames = 0;
            if (clock.ElapsedMilliseconds > 20_000) break;
            Thread.Sleep(8);
        }
        return document;
    }

    private async Task<(string Html, Uri Address)> FetchNavigationAsync(HtmlNavigationRequest navigation, Uri? referrer,
        CancellationToken cancellation)
    {
        const int maxBytes = MaxSiteResponseBytes;
        Uri address = navigation.Address;
        string method = navigation.Method;
        byte[] body = method == "POST" ? Encoding.UTF8.GetBytes(navigation.Body) : [];
        for (int redirects = 0; redirects <= 5; redirects++)
        {
            if (address.Scheme is not ("http" or "https") || address.UserInfo.Length != 0)
                throw new InvalidOperationException("Navigation scheme or credentials rejected.");
            using var request = new HttpRequestMessage(new HttpMethod(method), address);
            request.Headers.TryAddWithoutValidation("User-Agent", HtmlDocument.DefaultUserAgent);
            request.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,image/webp,*/*;q=0.8");
            request.Headers.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.8");
            if (referrer is { Scheme: "http" or "https" }) request.Headers.Referrer = referrer;
            string cookie = _cookies.GetCookieHeader(address);
            if (cookie.Length != 0) request.Headers.TryAddWithoutValidation("Cookie", cookie);
            if (method == "POST")
            {
                request.Content = new ByteArrayContent(body);
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/x-www-form-urlencoded")
                { CharSet = "utf-8" };
            }
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
            StoreCookies(address, response.Headers);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } next)
            {
                HttpStatusCode status = response.StatusCode;
                address = new Uri(address, next);
                if (status == HttpStatusCode.SeeOther || status is HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect && method == "POST")
                {
                    method = "GET";
                    body = [];
                }
                continue;
            }
            byte[] bytes = await ReadBoundedAsync(response.Content, maxBytes, cancellation).ConfigureAwait(false);
            return (DecodeDocument(bytes, response.Content.Headers.ContentType?.CharSet), address);
        }
        throw new InvalidOperationException("Too many redirects.");
    }

    private async Task<(HtmlHostResponse? Response, string? Error)> ServeAsync(HtmlDocument document, HtmlHostRequestToken token, CancellationToken cancellation)
    {
        var info = token.Request;
        var policy = info.FetchPolicy;
        var address = new Uri(info.Target);
        try
        {
            for (int redirects = 0; redirects <= 5; redirects++)
            {
                if (address.Scheme is not ("http" or "https") || address.UserInfo.Length != 0)
                    throw new InvalidOperationException("Subresource URL rejected.");
                if (policy?.SameOrigin == true && address.GetLeftPart(UriPartial.Authority) != policy.Origin)
                    throw new InvalidOperationException("Same-origin subresource policy denied cross-origin URL.");
                using var request = new HttpRequestMessage(new HttpMethod(info.Method), address);
                request.Headers.TryAddWithoutValidation("User-Agent", HtmlDocument.DefaultUserAgent);
                request.Headers.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.8");
                if (policy?.Referrer is { Length: > 0 } referrer && Uri.TryCreate(referrer, UriKind.Absolute, out var referrerAddress))
                    request.Headers.Referrer = referrerAddress;
                bool credentials = policy?.Credentials == "include" || policy?.Credentials == "same-origin" &&
                    address.GetLeftPart(UriPartial.Authority) == policy.Origin;
                if (credentials)
                {
                    string cookie = _cookies.GetCookieHeader(address);
                    if (cookie.Length != 0) request.Headers.TryAddWithoutValidation("Cookie", cookie);
                }
                foreach (var header in info.Headers)
                {
                    if (header.Name.Equals("user-agent", StringComparison.OrdinalIgnoreCase) ||
                        header.Name.Equals("cookie", StringComparison.OrdinalIgnoreCase) ||
                        header.Name.Equals("referer", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!request.Headers.TryAddWithoutValidation(header.Name, header.Value) && request.Content != null)
                        request.Content.Headers.TryAddWithoutValidation(header.Name, header.Value);
                }
                if (!info.Body.IsEmpty)
                {
                    request.Content = new ByteArrayContent(info.Body.ToArray());
                    foreach (var header in info.Headers)
                        if (!request.Headers.Contains(header.Name)) request.Content.Headers.TryAddWithoutValidation(header.Name, header.Value);
                }
                using var linkedCancellation = token.Cancellation.CanBeCanceled
                    ? CancellationTokenSource.CreateLinkedTokenSource(token.Cancellation, cancellation)
                    : null;
                CancellationToken requestCancellation = linkedCancellation?.Token ?? cancellation;
                Interlocked.Increment(ref _requests);
                using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                    requestCancellation).ConfigureAwait(false);
                if (credentials) StoreCookies(address, response.Headers);
                if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } next)
                {
                    if (policy?.RejectRedirects == true)
                        return (new HtmlHostResponse((int)response.StatusCode, CopyHeaders(response), ReadOnlyMemory<byte>.Empty, address), null);
                    address = new Uri(address, next);
                    continue;
                }
                await using var stream = await response.Content.ReadAsStreamAsync(requestCancellation).ConfigureAwait(false);
                byte[] body = await document.ReadResourceAsync(stream, requestCancellation, MaxSiteResponseBytes).ConfigureAwait(false);
                Interlocked.Add(ref _bytes, body.Length);
                return (new HtmlHostResponse((int)response.StatusCode, CopyHeaders(response), body, address, response.ReasonPhrase), null);
            }
            return (null, "Too many redirects.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or InvalidOperationException or ArgumentException or CookieException)
        {
            return (null, ex.GetBaseException().Message);
        }
    }

    private string VisibleCookies(Uri address) => string.Join("; ",
        _cookies.GetCookies(address).Cast<Cookie>().Where(c => !c.HttpOnly).Select(c => c.Name + "=" + c.Value));

    private void StoreCookies(Uri address, HttpResponseHeaders headers)
    {
        if (!headers.TryGetValues("Set-Cookie", out var values)) return;
        foreach (var value in values)
            try { _cookies.SetCookies(address, value); }
            catch (CookieException) { }
    }

    private static HtmlHostHeader[] CopyHeaders(HttpResponseMessage response)
    {
        var headers = new List<HtmlHostHeader>(16);
        foreach (var header in response.Headers.Concat(response.Content.Headers))
        foreach (var value in header.Value)
        {
            if (headers.Count >= 32 || header.Key.Length > 256 || value.Length > 8192) return headers.ToArray();
            headers.Add(new HtmlHostHeader(header.Key, value));
        }
        return headers.ToArray();
    }

    private static async Task<byte[]> ReadBoundedAsync(HttpContent content, int maximumBytes, CancellationToken cancellation)
    {
        await using var input = await content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
        byte[] buffer = new byte[16_384];
        using var output = new MemoryStream();
        while (true)
        {
            int read = await input.ReadAsync(buffer, cancellation).ConfigureAwait(false);
            if (read == 0) break;
            if (output.Length + read > maximumBytes) throw new InvalidOperationException("Response exceeds the byte budget.");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    private static string DecodeDocument(byte[] bytes, string? contentCharset)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        if (bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.AsSpan().StartsWith(new byte[] { 0xff, 0xfe })) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.AsSpan().StartsWith(new byte[] { 0xfe, 0xff })) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        string charset = contentCharset?.Trim().Trim('"', '\'') ?? "";
        if (charset.Length == 0)
        {
            string head = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 2048));
            Match match = Regex.Match(head, "<meta[^>]+charset\\s*=\\s*['\\\"]?([^\\s'\\\"/>;]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!match.Success) match = Regex.Match(head, "<meta[^>]+content=['\\\"][^'\\\"]*charset\\s*=\\s*([^\\s'\\\";]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (match.Success) charset = match.Groups[1].Value;
        }
        if (charset.Equals("gb2312", StringComparison.OrdinalIgnoreCase) || charset.Equals("x-gbk", StringComparison.OrdinalIgnoreCase))
            charset = "gbk";
        try { return Encoding.GetEncoding(charset.Length == 0 ? "utf-8" : charset).GetString(bytes); }
        catch (ArgumentException) { return Encoding.UTF8.GetString(bytes); }
    }
}
