using AwAUI;
using AwAUI.Platform;
using AwAUI.UI;
using System.Net;

namespace Shone.Html5;

/// <summary>A modeless HTML window. The viewer is its entire client area.</summary>
internal sealed class Html5Dialog
{
    private readonly Shone.Html5Viewer _viewer = new();
    private readonly Window _window;
    private readonly Window _owner;
    private readonly BrowserPageHost _pages;
    private readonly Func<Uri?> _openerAddress;
    private string _initialTitle;

    internal Html5Dialog(Window owner, Uri address, string title, CookieContainer cookies,
        BrowserPageHost.PopupGroup group, Func<Uri?> openerAddress)
    {
        _owner = owner;
        _openerAddress = openerAddress;
        _initialTitle = Caption(title);
        _window = new Window(new WindowOptions
        {
            Title = _initialTitle.Length == 0 ? address.Host : _initialTitle,
            Size = new Size(1180, 800)
        }) { Content = _viewer };
        _pages = new BrowserPageHost(_viewer, BrowserPageHost.CreatePageClient(), cookies, ShowPage);
        _pages.EnablePopups(group);
        _viewer.NavigationRequested += Navigate;
        _window.Opened += _ => _pages.LoadAddress(address.AbsoluteUri);
        _window.Closed += _ => _pages.Dispose();
    }

    internal void Show(Action closed)
    {
        _window.Closed += _ => closed();
        try { _window.Show(_owner); }
        catch
        {
            if (!_window.IsClosed) _window.Close();
            _pages.Dispose();
            throw;
        }
    }

    private static string Caption(string title)
    {
        if (title.Length > 256) title = title[..256];
        return string.Join(' ', title.Replace('\0', ' ').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private void ShowPage(string html, string address)
    {
        _viewer.LoadHtml(html, trusted: true);
        var document = _viewer.Document!;
        _pages.AttachInputPickers(document);
        document.CloseRequested += () => PostClose(document);
        string fallback = new Uri(address).Host;
        void UpdateTitle(string title)
        {
            if (_window.IsClosed || _viewer.Document != document) return;
            string caption = Caption(title);
            _window.Title = caption.Length == 0 ? fallback : caption;
        }
        UpdateTitle(_initialTitle.Length == 0 ? document.Title : _initialTitle);
        _initialTitle = "";
        document.TitleChanged += UpdateTitle;
    }

    private void Navigate(HtmlNavigationRequest request)
    {
        if (request.Method != "GET" || _window.IsClosed || _viewer.Document is not { } document) return;
        // A login window may navigate back to the existing opener instead of
        // calling close(). Never intercept a reload or a different route.
        var target = request.Address;
        if (target.AbsoluteUri != document.Address?.AbsoluteUri && target.AbsoluteUri == _openerAddress()?.AbsoluteUri)
            PostClose(document, target);
        else
            _pages.LoadAddress(target.AbsoluteUri);
    }

    private void PostClose(HtmlDocument document, Uri? returnAddress = null)
    {
        _window.Host?.Dispatcher?.Post(() =>
        {
            if (_window.IsClosed || _viewer.Document != document) return;
            if (returnAddress != null && returnAddress.AbsoluteUri != _openerAddress()?.AbsoluteUri)
            {
                _pages.LoadAddress(returnAddress.AbsoluteUri);
                return;
            }
            _window.Close();
            if (!_owner.IsClosed) _owner.Activate();
        });
    }
}

internal sealed partial class BrowserPageHost
{
    // Keep the same window limit across all descendants of one main browser.
    internal sealed class PopupGroup
    {
        internal int Count;
    }

    internal void EnablePopups(PopupGroup? group = null)
    {
        group ??= new PopupGroup();
        _viewer.NamedPopupRequested += (address, title) => OpenPopup(group, address, title);
    }

    private void OpenPopup(PopupGroup group, Uri address, string title)
    {
        if (!IsCurrent || HostWindow is not { IsClosed: false } owner ||
            Root?.Host?.Dispatcher is not { } dispatcher || Document is not { } source) return;
        if (!address.IsAbsoluteUri || address.Scheme is not ("http" or "https") || address.UserInfo.Length != 0) return;
        if (group.Count >= 8)
        {
            SetNavigationStatus("Close a browser window before opening another one.");
            return;
        }
        group.Count++;
        dispatcher.Post(() =>
        {
            if (!IsCurrent || owner.IsClosed || source != Document)
            {
                group.Count--;
                return;
            }
            bool released = false;
            void Release()
            {
                if (released) return;
                released = true;
                group.Count--;
            }
            try
            {
                var dialog = new Html5Dialog(owner, address, title, _cookies, group,
                    () => IsCurrent && !owner.IsClosed && source == Document ? source.Address : null);
                dialog.Show(Release);
            }
            catch (Exception error)
            {
                Release();
                SetNavigationStatus("Could not open browser window " + error.Message);
            }
        });
    }
}
