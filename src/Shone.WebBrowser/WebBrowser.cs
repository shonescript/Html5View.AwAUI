using System.Net;
using Shone.Html5;

namespace Shone;

/// <summary>Local fixtures and explicitly requested trusted network documents.</summary>
public class WebBrowser : WebViewer
{
    protected BrowserPageHost _pages;

    /// <summary>Opt in only for trusted media endpoints whose complete redirect and
    /// streaming policy can be delegated to Media Foundation. Other HTTP assets
    /// use this browser's bounded download and its own redirect policy.</summary>
    public Func<Uri, bool>? UseNativeMediaStreaming
    {
        get => _pages.UseNativeMediaStreaming;
        init => _pages.UseNativeMediaStreaming = value;
    }

    public WebBrowser() : this(BrowserPageHost.CreatePageClient())
    {
    }

    public WebBrowser(HttpClient http, bool hasToolBars=true) : base(hasToolBars)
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
    }

    // Local fixtures have no HTTP origin. Absolute subresource URLs still use
    // the browser's normal bounded transport, without assigning a synthetic base.
    protected override void ConfigureLocalDocument(HtmlDocument document) =>
        document.SetRequestHandler(token => _pages.DispatchDocumentRequest(document, token));

    protected void ConfigurePopups() => _pages.EnablePopups();

    protected override void OnMount()
    {
        base.OnMount();
        // The initial local document is created by the browser constructor.
        if (Document is { } page) _pages.AttachInputPickers(page);
    }

    protected override void OnDocumentReplaced(HtmlDocument document)
    {
        base.OnDocumentReplaced(document);
        if (IsMounted) _pages.AttachInputPickers(document);
    }

    protected override void OnNavigationStarting() => _pages.CancelNavigation();

    protected override void OnUnmount()
    {
        _pages.CancelNavigation();
        base.OnUnmount();
        _pages.Dispose();
    }

    public static Task<string> FetchPageAsync(HttpClient http, Uri address, CancellationToken cancellation) =>
        BrowserPageHost.FetchPageAsync(http, address, cancellation);
}
