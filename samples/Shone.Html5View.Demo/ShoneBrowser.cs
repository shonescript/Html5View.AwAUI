using AwAUI.UI;

namespace Shone.Html5;

/// <summary>Local fixtures and explicitly requested, inert external documents.</summary>
public sealed partial class ShoneBrowser : Shone.WebViewer
{
    private readonly HttpClient _http;
    private CancellationTokenSource? _loading;

    public ShoneBrowser(bool legacyPage = false) : this(new HttpClient(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseDefaultCredentials = false
    }), legacyPage)
    { }

    internal ShoneBrowser(HttpClient http, bool legacyPage = false) : base(hasToolBars: true)
    {
        _http = http;
        var allSites = SiteCatalog.AllSites;
        Sites = allSites.Select(site => site.Url).ToArray();
        SiteLabels = allSites.Select(site => $"{site.Category} · {site.Name}").ToArray();
        AddressSubmitted += LoadAddress;
        NavigationRequested += request =>
        {
            if (request.Method == "GET") Navigate(request.Address.AbsoluteUri);
            else SetNavigationStatus("Only GET navigation is enabled in this demo.");
        };
        ShowDemo(legacyPage);
    }

    private void ShowDemo(bool legacy) =>
        ShowPage(legacy ? DemoPage.Content : G3DemoPage.Content, legacy ? "demo:DemoPage" : "demo:G3DemoPage");

    protected override NodeList BuildToolbarActions() =>
    [
        new Button("Demo1") { Id = "demo-page", OnClick = _ => ShowDemo(true) },
        new Button("Demo2") { Id = "g3-demo-page", OnClick = _ => ShowDemo(false) },
        new Button("Demo3") { Id = "start-page", OnClick =  _ => ShowPage(StartHtml, "demo:StartPage") },
        new Button("DocNode") { Id = "docnode-page", OnClick = _ => ShowPage(DocNodeSource, "demo:DocNode") }
    ];

    protected override void OnNavigationStarting()
    {
        _loading?.Cancel();
        _loading = null;
    }

    private async void LoadAddress(string address)
    {
        var dispatcher = Root?.Host?.Dispatcher;
        if (dispatcher == null || !IsMounted) return;
        var loading = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        _loading = loading;
        SetNavigationStatus("Loading " + address);
        try
        {
            var html = await FetchPageAsync(_http, new Uri(address), loading.Token).ConfigureAwait(false);
            dispatcher.Post(() =>
            {
                if (!IsMounted || !ReferenceEquals(_loading, loading)) { loading.Dispose(); return; }
                _loading = null;
                loading.Dispose();
                ShowExternalPage(html, address, true);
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
    // total duration and response size are bounded. External HTML stays inert.
    internal static async Task<string> FetchPageAsync(HttpClient http, Uri address, CancellationToken cancellation)
    {
        const int maxBytes = 2_000_000;
        for (int redirects = 0; redirects <= 5; redirects++)
        {
            if (address.Scheme is not ("http" or "https") || address.UserInfo.Length != 0)
                throw new InvalidOperationException("Navigation scheme or credentials rejected.");
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } next)
            {
                address = new Uri(address, next);
                continue;
            }
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > maxBytes)
                throw new InvalidOperationException("Document exceeds the demo response budget.");
            await response.Content.LoadIntoBufferAsync(maxBytes, cancellation).ConfigureAwait(false);
            return await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false);
        }
        throw new InvalidOperationException("Too many redirects.");
    }

    protected override void OnUnmount()
    {
        OnNavigationStarting();
        _http.Dispose();
        base.OnUnmount();
    }
}
