namespace Shone.Html5;

public sealed partial class BrowserPageHost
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
                var dialog = new WebDialog(owner, address, title, _cookies, group, TrackOpener(source), _viewer.ThemeStyle);
                dialog.Show(Release);
            }
            catch (Exception error)
            {
                Release();
                SetNavigationStatus("Could not open browser window " + error.Message);
            }
        });
    }

    private Func<Uri?> TrackOpener(HtmlDocument source)
    {
        // Do not keep a replaced document alive until its last child closes.
        var original = new WeakReference<HtmlDocument>(source);
        var address = source.Address;
        return () => IsCurrent && HostWindow is { IsClosed: false } &&
            original.TryGetTarget(out var page) && page == Document &&
            page.Address?.AbsoluteUri == address?.AbsoluteUri ? address : null;
    }
}
