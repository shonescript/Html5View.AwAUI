using AwAUI;
using AwAUI.Platform;
using AwAUI.UI;
using Shone.Html5;

namespace Shone;

/// <summary>A compact trusted-document browser surface. Network transport is supplied by the host.</summary>
public class Html5Viewer : Component
{
    private HtmlDocument? _document;
    private readonly Action<HtmlNavigationRequest> _navigation;

    public Html5Viewer() : this(null) { }

    public Html5Viewer(string? startUrl)
    {
        StartUrl = startUrl;
        _navigation = request => NavigationRequested?.Invoke(request);
    }

    public string? StartUrl { get; }
    public HtmlDocument? Document => _document;
    public Html5View? View { get; private set; }
    public event Action<HtmlNavigationRequest>? NavigationRequested;
    public event Action<Uri>? PopupRequested;
    internal event Action<Uri, string>? NamedPopupRequested;

    /// <summary>Loads application-supplied trusted HTML and enables its Jaunt scripts.</summary>
    public void LoadHtml(string html, bool trusted = true)
    {
        ArgumentNullException.ThrowIfNull(html);
        var next = new HtmlDocument(html, trusted);
        next.NavigationRequested += _navigation;
        ReplaceDocument(next);
    }

    /// <summary>Loads host-supplied external HTML without enabling scripts or resource access.</summary>
    public void LoadUntrustedHtml(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        var next = HtmlDocument.ParseUntrusted(html);
        next.NavigationRequested += _navigation;
        ReplaceDocument(next);
    }

    /// <summary>Raises a popup request for a trusted host policy to handle.</summary>
    public void RequestPopup(Uri address) => RequestPopup(address, "");

    /// <summary>Requests a custom-engine popup with an initial window caption.</summary>
    public void RequestPopup(Uri address, string title)
    {
        ArgumentNullException.ThrowIfNull(address);
        NamedPopupRequested?.Invoke(address, title);
        PopupRequested?.Invoke(address);
    }

    protected override Node Build()
    {
        View = _document == null ? null : new Html5View { Document = _document };
        return (Node?)View ?? new Div { Style = "width:100%;height:100%;" };
    }

    protected override void OnMount()
    {
        if (_document != null) return;
        if (StartUrl is { Length: > 0 }) NavigationRequested?.Invoke(new HtmlNavigationRequest(new Uri(StartUrl), "GET", "", false));
    }

    protected void ReplaceDocument(HtmlDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (View != null) View = null;
        _document?.Dispose();
        _document = document;
        document.NamedPopupRequested += RequestPopup;
        OnDocumentReplaced(document);
        if (IsMounted) Invalidate();
    }

    /// <summary>Called before the replacement document's first layout and script execution.</summary>
    protected virtual void OnDocumentReplaced(HtmlDocument document) { }

    protected override void OnUnmount()
    {
        if (_document != null) _document.NavigationRequested -= _navigation;
        _document?.Dispose();
        _document = null;
        View = null;
    }
}
