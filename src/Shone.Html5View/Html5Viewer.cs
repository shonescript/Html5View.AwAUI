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
    /// <summary>AwAUI CSS declarations for this viewer, its viewport and newly opened windows.
    /// Set color-scheme or override individual --html5-* variables. Null follows the host.</summary>
    public string? ThemeStyle
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            if (View != null) View.ThemeStyle = value;
            if (IsMounted) Invalidate();
        }
    }
    public event Action<HtmlNavigationRequest>? NavigationRequested;
    public event Action<Uri>? PopupRequested;
    public event Action<Uri, string>? NamedPopupRequested;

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

    protected override bool PropsEqual(Component other) => other is Html5Viewer viewer && ThemeStyle == viewer.ThemeStyle;
    protected override void AdoptProps(Component other) => ThemeStyle = ((Html5Viewer)other).ThemeStyle;

    protected override Node Build()
    {
        if (_document == null)
            return new Div { Style = "width:100%;height:100%;" + Html5View.CanvasStyle + ThemeStyle };
        if (View is not { IsMounted: true })
            View = new Html5View { Document = _document, ThemeStyle = ThemeStyle };
        return View;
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
