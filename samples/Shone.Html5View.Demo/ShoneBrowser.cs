using AwAUI.UI;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;

namespace Shone.Html5;

/// <summary>Local fixtures and explicitly requested trusted network documents.</summary>
public sealed partial class ShoneBrowser : Shone.WebViewer
{
    private readonly BrowserPageHost _pages;

    public ShoneBrowser(bool legacyPage = false) : this(BrowserPageHost.CreatePageClient(), legacyPage) { }

    internal ShoneBrowser(HttpClient http, bool legacyPage = false) : base(hasToolBars: true)
    {
        _pages = new BrowserPageHost(this, http, new CookieContainer(),
            (html, address) => ShowExternalPage(html, address, trusted: true), SetNavigationStatus, () => !UsesWebView);
        var allSites = SiteCatalog.AllSites;
        Sites = allSites.Select(site => site.Url).ToArray();
        SiteLabels = allSites.Select(site => $"{site.Category} · {site.Name}").ToArray();
        AddressSubmitted += _pages.LoadAddress;
        NavigationRequested += request =>
        {
            if (request.Method == "GET") Navigate(request.Address.AbsoluteUri);
            else SetNavigationStatus("Only GET navigation is enabled in this demo.");
        };
        ConfigurePopups();
        ShowDemo(legacyPage);
    }

    partial void ConfigurePopups();

    private void ShowDemo(bool legacy) =>
        ShowPage(legacy ? DemoPage.Content1 : G3DemoPage.Content, legacy ? "demo:DemoPage" : "demo:G3DemoPage");

    protected override NodeList BuildToolbarActions() =>
    [
        new Button("html1") { Id = "g3-demo-page", OnClick = _ => ShowDemo(false) },
        new Button("html2") { Id = "start-page", OnClick =  _ => ShowPage(StartHtml, "demo:StartPage") },
        new Button("html3") { Id = "demo-page", OnClick = _ => ShowDemo(true) },
        new Button("docnode") { Id = "docnode-page", OnClick = _ => ShowPage(DocNodeSource, "demo:DocNode") }
    ];

    protected override void OnNavigationStarting() => _pages.CancelNavigation();

    protected override void OnUnmount()
    {
        _pages.CancelNavigation();
        base.OnUnmount();
        _pages.Dispose();
    }

    internal static Task<string> FetchPageAsync(HttpClient http, Uri address, CancellationToken cancellation) =>
        BrowserPageHost.FetchPageAsync(http, address, cancellation);
}

/// <summary>Owns network and platform services for one trusted HTML viewport.</summary>
internal sealed partial class BrowserPageHost : IDisposable
{
    private readonly Shone.Html5Viewer _viewer;
    private readonly Action<string, string> _showPage;
    private readonly Action<string>? _status;
    private readonly Func<bool>? _isCurrent;
    private bool IsMounted => _viewer.IsMounted;
    private UIRoot? Root => _viewer.Root;
    private HtmlDocument? Document => _viewer.Document;
    private bool IsCurrent => IsMounted && (_isCurrent?.Invoke() ?? true);

    internal BrowserPageHost(Shone.Html5Viewer viewer, HttpClient http, CookieContainer cookies,
        Action<string, string> showPage, Action<string>? status = null, Func<bool>? isCurrent = null)
    {
        _viewer = viewer;
        _http = http;
        _cookies = cookies;
        _showPage = showPage;
        _status = status;
        _isCurrent = isCurrent;
    }

    private void SetNavigationStatus(string message) => _status?.Invoke(message);

    private readonly HttpClient _http;
    private AwAUI.Render.SoftwareRenderBackend? _readback;
    private readonly CookieContainer _cookies;
    private CancellationTokenSource? _loading;

    internal static HttpClient CreatePageClient() => new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseDefaultCredentials = false,
        AutomaticDecompression = DecompressionMethods.All
    });

    internal void CancelNavigation()
    {
        _loading?.Cancel();
        _loading = null;
    }

    internal async void LoadAddress(string address)
    {
        var dispatcher = Root?.Host?.Dispatcher;
        if (dispatcher == null || !IsMounted) return;
        CancelNavigation();
        string referrer = Document?.Address is { } previousAddress
            ? previousAddress.GetLeftPart(UriPartial.Query) : "";
        var loading = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        _loading = loading;
        SetNavigationStatus("Loading " + address);
        try
        {
            var page = await FetchPageWithAddressAsync(_http, _cookies, new Uri(address), loading.Token).ConfigureAwait(false);
            dispatcher.Post(() =>
            {
                if (!IsMounted || !ReferenceEquals(_loading, loading)) { loading.Dispose(); return; }
                _loading = null;
                loading.Dispose();
                _showPage(page.Html, page.Address.AbsoluteUri);
                if (Document is { } document) ConfigureExternalDocument(document, page.Address, referrer);
                SetNavigationStatus("External HTML loaded in InProcessTrusted mode. Scripts and subresources are enabled.");
            });
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException or InvalidOperationException or ArgumentException)
        {
            string message = error.Message;
            dispatcher.Post(() =>
            {
                if (!IsMounted || !ReferenceEquals(_loading, loading)) { loading.Dispose(); return; }
                _loading = null;
                loading.Dispose();
                SetNavigationStatus("Navigation failed " + message);
            });
        }
    }

    // The demo host permits only explicit top-level GET requests. Redirects,
    // total duration and response size are bounded.
    internal static async Task<string> FetchPageAsync(HttpClient http, Uri address, CancellationToken cancellation)
    {
        var page = await FetchPageWithAddressAsync(http, new CookieContainer(), address, cancellation).ConfigureAwait(false);
        return page.Html;
    }

    private static async Task<(string Html, Uri Address)> FetchPageWithAddressAsync(HttpClient http,
        CookieContainer cookies, Uri address, CancellationToken cancellation)
    {
        const int maxBytes = HtmlHostResponse.MaxResourceBytes;
        for (int redirects = 0; redirects <= 5; redirects++)
        {
            if (address.Scheme is not ("http" or "https") || address.UserInfo.Length != 0)
                throw new InvalidOperationException("Navigation scheme or credentials rejected.");
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,image/webp,*/*;q=0.8");
            request.Headers.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.8");
            request.Headers.TryAddWithoutValidation("User-Agent", HtmlDocument.DefaultUserAgent);
            AddCookieHeader(request, cookies, address);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
            StoreCookies(cookies, address, response.Headers);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } next)
            {
                address = new Uri(address, next);
                continue;
            }
            if (response.Content.Headers.ContentLength > maxBytes)
                throw new InvalidOperationException("Document exceeds the demo response budget.");
            byte[] bytes = await ReadBoundedAsync(response.Content, maxBytes, cancellation).ConfigureAwait(false);
            return (DecodeDocument(bytes, response.Content.Headers.ContentType?.CharSet), address);
        }
        throw new InvalidOperationException("Too many redirects.");
    }

    partial void ConfigureScreen(HtmlDocument document);
    partial void ConfigureMedia(HtmlDocument document);

    private void ConfigureExternalDocument(HtmlDocument document, Uri address, string referrer)
    {
        if (ReferenceEquals(document, Document))
        {
            // Bundlers can pass a complete SVG symbol sheet to DOMParser.
            document.SetDomParserLimits(maximumBytes: 4 * 1024 * 1024);
            ConfigureScreen(document);
            ConfigureMedia(document);
        }
        document.SetCanvasReadbackBackend(_readback ??= new AwAUI.Render.SoftwareRenderBackend());
        document.Address = address;
        document.Referrer = referrer;
        document.CookiesEnabled = true;
        document.Cookie = VisibleCookies(address);
        document.CookieWriteRequested += value =>
        {
            if (document.Address is not { } current) return;
            try
            {
                _cookies.SetCookies(current, value);
                document.Cookie = VisibleCookies(current);
            }
            catch (CookieException) { }
        };
        document.SetRequestHandler(token => DispatchDocumentRequest(document, token));
        document.SetSynchronousRequestHandler(token =>
        {
            // All transport continuations run independently of the UI dispatcher.
            var response = FetchHostResponseAsync(document, token, token.Cancellation).GetAwaiter().GetResult();
            RefreshCookies(document, token);
            return response;
        });
        document.FrameRequested += request => DispatchFrameRequest(document, request);
    }

    private void DispatchFrameRequest(HtmlDocument parent, HtmlFrameRequest request)
    {
        var dispatcher = Root?.Host?.Dispatcher;
        if (dispatcher == null || !IsMounted)
        {
            parent.FailFrame(request);
            return;
        }
        _ = FetchFrameAsync(parent, request, action => dispatcher.Post(action));
    }

    private async Task FetchFrameAsync(HtmlDocument parent, HtmlFrameRequest request, Action<Action> post)
    {
        // Capture the initiating URL on the document owner thread. The HTTP
        // continuation runs on a worker and must not inspect the live parent.
        string referrer = parent.Address?.GetLeftPart(UriPartial.Query) ?? "";
        string? html = null;
        Uri? address = null;
        try
        {
            var page = await FetchPageWithAddressAsync(_http, _cookies, request.Address, request.Cancellation).ConfigureAwait(false);
            html = page.Html;
            address = page.Address;
        }
        catch (OperationCanceledException) when (request.Cancellation.IsCancellationRequested) { return; }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException or InvalidOperationException or ArgumentException) { }
        if (request.Cancellation.IsCancellationRequested) return;
        post(() =>
        {
            if (!IsMounted || request.Cancellation.IsCancellationRequested) return;
            if (html is null || address is null) { parent.FailFrame(request); return; }
            parent.CompleteTrustedFrame(request, html, child => ConfigureExternalDocument(child, address, referrer));
        });
    }

    private string VisibleCookies(Uri address) => string.Join("; ",
        _cookies.GetCookies(address).Cast<Cookie>().Where(cookie => !cookie.HttpOnly).Select(cookie => cookie.Name + "=" + cookie.Value));

    internal void DispatchDocumentRequest(HtmlDocument document, HtmlHostRequestToken token)
    {
        var dispatcher = Root?.Host?.Dispatcher;
        if (dispatcher == null || !IsMounted)
        {
            document.FailHostRequest(token, "The browser host is unavailable.");
            return;
        }
        _ = SendDocumentRequestAsync(document, token, action => dispatcher.Post(action));
    }

    private async Task SendDocumentRequestAsync(HtmlDocument document, HtmlHostRequestToken token, Action<Action> post)
    {
        HtmlHostResponse? response = null;
        Exception? failure = null;
        try
        {
            response = await FetchHostResponseAsync(document, token, token.Cancellation).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.Cancellation.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException or InvalidOperationException or ArgumentException or CookieException)
        {
            failure = error;
        }

        if (token.Cancellation.IsCancellationRequested) return;
        post(() =>
        {
            if (!IsMounted) return;
            if (response is not null)
            {
                RefreshCookies(document, token);
                document.CompleteHostRequest(token, response);
            }
            else document.FailHostRequest(token, failure?.Message ?? "The host request failed.");
        });
    }

    private void RefreshCookies(HtmlDocument document, HtmlHostRequestToken token)
    {
        var target = new Uri(token.Request.Target);
        if (ShouldSendCookies(token.Request.FetchPolicy, target))
            document.Cookie = VisibleCookies(document.Address ?? target);
    }

    private async Task<HtmlHostResponse> FetchHostResponseAsync(HtmlDocument document, HtmlHostRequestToken token,
        CancellationToken cancellation)
    {
        var requestInfo = token.Request;
        var policy = requestInfo.FetchPolicy;
        var address = new Uri(requestInfo.Target);
        HashSet<string> preflighted = new(StringComparer.OrdinalIgnoreCase);
        for (int redirects = 0; redirects <= 5; redirects++)
        {
            if (address.Scheme is not ("http" or "https") || address.UserInfo.Length != 0)
                throw new InvalidOperationException("Request URL was rejected by the host.");
            if (policy?.SameOrigin == true && address.GetLeftPart(UriPartial.Authority) != policy.Origin)
                throw new InvalidOperationException("Cross-origin request was rejected by the host.");
            if (policy is { CorsMode: true } && address.GetLeftPart(UriPartial.Authority) != policy.Origin &&
                NeedsPreflight(requestInfo) && preflighted.Add(address.GetLeftPart(UriPartial.Authority)))
                await SendCorsPreflightAsync(address, requestInfo, policy, cancellation).ConfigureAwait(false);

            using var request = new HttpRequestMessage(new HttpMethod(requestInfo.Method), address);
            request.Headers.TryAddWithoutValidation("User-Agent", document.UserAgent);
            request.Headers.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.8");
            if (policy?.CorsMode == true && address.GetLeftPart(UriPartial.Authority) != policy.Origin)
                request.Headers.TryAddWithoutValidation("Origin", policy.Origin);
            if (policy?.Referrer is { Length: > 0 } referrer && Uri.TryCreate(referrer, UriKind.Absolute, out var referrerAddress))
                request.Headers.Referrer = referrerAddress;
            bool credentials = ShouldSendCookies(policy, address);
            if (credentials) AddCookieHeader(request, _cookies, address);
            foreach (var header in requestInfo.Headers)
            {
                if (header.Name.Equals("user-agent", StringComparison.OrdinalIgnoreCase) ||
                    header.Name.Equals("cookie", StringComparison.OrdinalIgnoreCase) ||
                    header.Name.Equals("referer", StringComparison.OrdinalIgnoreCase)) continue;
                if (!request.Headers.TryAddWithoutValidation(header.Name, header.Value) && request.Content != null)
                    request.Content.Headers.TryAddWithoutValidation(header.Name, header.Value);
            }
            if (!requestInfo.Body.IsEmpty)
            {
                request.Content = new ByteArrayContent(requestInfo.Body.ToArray());
                foreach (var header in requestInfo.Headers)
                    if (!request.Headers.Contains(header.Name)) request.Content.Headers.TryAddWithoutValidation(header.Name, header.Value);
            }

            HttpResponseMessage received;
            try
            {
                received = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
            }
            catch (HttpRequestException error) when (redirects == 0 && !credentials &&
                CanRetryPackageAsset(requestInfo, address, error))
            {
                // Rebuild the request for the provider's alternate endpoint.
                // Charge a redirect and run the host policy again for this URL.
                address = new UriBuilder(address) { Host = "fastly.jsdelivr.net" }.Uri;
                continue;
            }
            using var response = received;
            if (credentials) StoreCookies(_cookies, address, response.Headers);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } next)
            {
                if (policy?.RejectRedirects == true)
                    return new HtmlHostResponse((int)response.StatusCode, CopyHeaders(response), ReadOnlyMemory<byte>.Empty, address);
                address = new Uri(address, next);
                continue;
            }
            if (policy is { CorsMode: true } && !CorsResponseAllowed(response.Headers, policy, address))
                throw new InvalidOperationException("Cross-origin response was rejected by CORS policy.");
            if (response.Content.Headers.ContentLength > HtmlHostResponse.MaxResourceBytes)
                throw new InvalidOperationException("Response exceeds the browser host byte budget.");
            using var stream = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
            byte[] body = await document.ReadResourceAsync(stream, cancellation).ConfigureAwait(false);
            return new HtmlHostResponse((int)response.StatusCode, CopyHeaders(response), body, address,
                response.ReasonPhrase);
        }
        throw new InvalidOperationException("Too many redirects.");
    }

    // Only anonymous, version-pinned public npm styles and classic scripts.
    // HTTP failures, certificate errors, fetch/XHR and navigations never opt in.
    private static bool CanRetryPackageAsset(HtmlHostRequest request, Uri address, HttpRequestException error)
    {
        if (address is not { Scheme: "https", Host: "cdn.jsdelivr.net", IsDefaultPort: true, Query: "" } ||
            request.Method != "GET" || !request.Body.IsEmpty ||
            request.FetchPolicy is not { SameOrigin: false, RejectRedirects: false, CorsMode: false,
                Credentials: "same-origin", Origin: not "https://fastly.jsdelivr.net" } ||
            request.Headers is not [{ Name: "Accept", Value: var accept }] ||
            accept != "text/css" && !accept.StartsWith("text/javascript,", StringComparison.Ordinal))
            return false;
        if (error.HttpRequestError is not (HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError) &&
            !(error.HttpRequestError == HttpRequestError.SecureConnectionError &&
              error.GetBaseException() is System.Net.Sockets.SocketException or IOException)) return false;
        return Regex.IsMatch(address.AbsolutePath,
            @"^/npm/(?:@[\w.-]+/)?[\w.-]+@[0-9]+\.[0-9]+\.[0-9]+/[\w./-]+\.(?:css|js)$",
            RegexOptions.CultureInvariant);
    }

    private async Task SendCorsPreflightAsync(Uri address, HtmlHostRequest requestInfo, HtmlFetchPolicy policy,
        CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Options, address);
        request.Headers.TryAddWithoutValidation("Origin", policy.Origin);
        request.Headers.TryAddWithoutValidation("Access-Control-Request-Method", requestInfo.Method);
        string[] names = requestInfo.Headers.Select(header => header.Name.ToLowerInvariant())
            .Where(name => !IsCorsSafelistedHeader(name, requestInfo.Headers.First(header =>
                header.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Value))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        if (names.Length != 0) request.Headers.TryAddWithoutValidation("Access-Control-Request-Headers", string.Join(", ", names));
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
        if ((int)response.StatusCode is < 200 or >= 300 || !CorsResponseAllowed(response.Headers, policy, address) ||
            !AllowsToken(response.Headers, "Access-Control-Allow-Methods", requestInfo.Method, policy.Credentials == "include") ||
            names.Any(name => !AllowsToken(response.Headers, "Access-Control-Allow-Headers", name, policy.Credentials == "include")))
            throw new InvalidOperationException("Cross-origin request failed its CORS preflight.");
    }

    private static bool NeedsPreflight(HtmlHostRequest request)
    {
        if (request.Method is not ("GET" or "HEAD" or "POST")) return true;
        foreach (var header in request.Headers)
            if (!IsCorsSafelistedHeader(header.Name.ToLowerInvariant(), header.Value)) return true;
        return false;
    }

    private static bool IsCorsSafelistedHeader(string name, string value) => name switch
    {
        "accept" or "accept-language" or "content-language" => value.Length <= 128 && !value.Any(c => c is '\r' or '\n' or '"'),
        "content-type" => value.Length <= 128 &&
            (value.Split(';', 2)[0].Trim().Equals("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase) ||
             value.Split(';', 2)[0].Trim().Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase) ||
             value.Split(';', 2)[0].Trim().Equals("text/plain", StringComparison.OrdinalIgnoreCase)),
        _ => false
    };

    private static bool AllowsToken(HttpResponseHeaders headers, string name, string token, bool credentials)
    {
        if (!headers.TryGetValues(name, out var values)) return false;
        return values.SelectMany(value => value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .Any(value => value.Equals(token, StringComparison.OrdinalIgnoreCase) || !credentials && value == "*");
    }

    private static bool ShouldSendCookies(HtmlFetchPolicy? policy, Uri address) => policy switch
    {
        null => false,
        { Credentials: "include" } => true,
        { Credentials: "same-origin" } => address.GetLeftPart(UriPartial.Authority) == policy.Origin,
        _ => false
    };

    private static bool CorsResponseAllowed(HttpResponseHeaders headers, HtmlFetchPolicy policy, Uri address)
    {
        if (address.GetLeftPart(UriPartial.Authority) == policy.Origin) return true;
        string? allowedOrigin = headers.TryGetValues("Access-Control-Allow-Origin", out var origins) ? origins.FirstOrDefault() : null;
        bool credentials = policy.Credentials == "include";
        if (credentials)
            return allowedOrigin == policy.Origin && headers.TryGetValues("Access-Control-Allow-Credentials", out var values) &&
                values.Any(value => value.Equals("true", StringComparison.OrdinalIgnoreCase));
        return allowedOrigin == "*" || allowedOrigin == policy.Origin;
    }

    private static void AddCookieHeader(HttpRequestMessage request, CookieContainer cookies, Uri address)
    {
        string value = cookies.GetCookieHeader(address);
        if (value.Length != 0) request.Headers.TryAddWithoutValidation("Cookie", value);
    }

    private static void StoreCookies(CookieContainer cookies, Uri address, HttpResponseHeaders headers)
    {
        if (!headers.TryGetValues("Set-Cookie", out var values)) return;
        foreach (var value in values)
            try { cookies.SetCookies(address, value); }
            catch (CookieException) { }
    }

    private static HtmlHostHeader[] CopyHeaders(HttpResponseMessage response)
    {
        var headers = new List<HtmlHostHeader>(16);
        foreach (var header in response.Headers.Concat(response.Content.Headers))
        foreach (var value in header.Value)
        {
            if (headers.Count == 32 || header.Key.Length > 256 || value.Length > 8192) return headers.ToArray();
            headers.Add(new HtmlHostHeader(header.Key, value));
        }
        return headers.ToArray();
    }

    private static async Task<byte[]> ReadBoundedAsync(HttpContent content, int maximumBytes, CancellationToken cancellation,
        Action<double>? progress = null)
    {
        await using var input = await content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
        long? contentLength = content.Headers.ContentLength;
        int initialCapacity = contentLength is > 0 && contentLength <= maximumBytes ? (int)contentLength.Value : 16_384;
        using var output = new MemoryStream(Math.Min(maximumBytes, initialCapacity));
        byte[] buffer = new byte[16_384];
        int reported = 0;
        while (true)
        {
            int read = await input.ReadAsync(buffer, cancellation).ConfigureAwait(false);
            if (read == 0) break;
            if (output.Length + read > maximumBytes) throw new InvalidOperationException("Response exceeds the browser host byte budget.");
            output.Write(buffer, 0, read);
            if (progress != null && contentLength > 0)
            {
                int step = (int)(output.Length * 10 / contentLength.Value);
                if (step > reported && step < 10)
                {
                    reported = step;
                    progress((double)output.Length / contentLength.Value);
                }
            }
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

    public void Dispose()
    {
        CancelNavigation();
        _http.Dispose();
        _readback?.Dispose();
        _readback = null;
    }
}
