using AwAUI;
using AwAUI.Platform;
using AwAUI.UI;

namespace Shone.Html5;

public sealed partial class ShoneBrowser
{
    partial void ConfigurePopups() => _pages.EnablePopups();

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
}

internal sealed partial class BrowserPageHost
{
    private Window? HostWindow => Root?.Host?.TopLevel;

    internal void AttachInputPickers(HtmlDocument document)
    {
        document.UseInlineSuggestions = true;
        if (HostWindow is { } window && Root?.Host?.Dispatcher is { } dispatcher)
            ConfigureInputPickers(document, window, dispatcher);
    }

    partial void ConfigureScreen(HtmlDocument document)
    {
        document.UsePrimaryScrollbar = true;
        if (HostWindow is not { } window || Root?.Host?.Dispatcher is not { } dispatcher) return;
        var platformWindow = Root.Host.Window;
        document.SetMediaPreferences(
            platformWindow.GetFeature<IReducedMotionPreference>()?.PrefersReducedMotion ?? false,
            platformWindow.GetFeature<IAppearancePreference>()?.PrefersDark ?? false);
        ConfigureDisplayDevices(document, window, dispatcher);
        document.SetDocumentWindowHandler((child, size, closed) =>
        {
            if (!IsMounted || window.IsClosed || !ReferenceEquals(document, Document)) return null;
            var popup = new Window(new WindowOptions
            {
                Title = "Shone.Html5View  /  " + document.Address?.Host, Topmost = true,
                Size = size, ShowInTaskbar = false, Resizable = false
            }) { Content = new Shone.Html5View { Document = child } };
            popup.Closed += _ => closed();
            try { popup.Show(window); }
            catch
            {
                if (!popup.IsClosed) popup.Close();
                return null;
            }
            return () => { if (!popup.IsClosed) popup.Close(); };
        });
        WindowState? previous = null;
        bool requested = false;
        document.SetScreenHandlers(fullscreen: enter =>
        {
            if (window.IsClosed || enter && (!IsMounted || !ReferenceEquals(document, Document))) return false;
            requested = enter;
            // Do not resize the host synchronously while a script is dispatching a click.
            dispatcher.Post(() =>
            {
                if (requested != enter || window.IsClosed) return;
                if (enter)
                {
                    if (!IsMounted || !ReferenceEquals(document, Document)) return;
                    previous ??= window.WindowState;
                    window.WindowState = WindowState.FullScreen;
                }
                else if (previous is { } restore)
                {
                    if (window.WindowState == WindowState.FullScreen) window.WindowState = restore;
                    previous = null;
                }
            });
            return true;
        }, allowVideoWindows: OperatingSystem.IsWindows());
    }

    private sealed partial class BrowserPlayer
    {
        internal Window? WindowOwner { get; init; }
        private Window? _pictureWindow;

        public Size? OpenPictureInPicture(Action closed)
        {
            if (_disposed || !_ready || _slot == null || _player == null || WindowOwner is not { IsClosed: false } owner) return null;
            if (_pictureWindow is { } current) return current.ClientSize;
            var size = new Size(360, Math.Clamp(360f * _size.Height / Math.Max(1, _size.Width), 120, 480));
            var window = new Window(new WindowOptions
            {
                Title = "Shone.Html5View  /  Picture in Picture", Topmost = true, Size = size,
                ShowInTaskbar = false, Resizable = false
            });
            try
            {
                window.Show(owner);
                var host = window.Host ?? throw new InvalidOperationException();
                var manager = host.Window.GetFeature<NativeViewHostManager>() ?? throw new NotSupportedException();
                // Detach the native child before either clip window goes away. The player
                // retains ownership of its native handle and its playback position.
                window.Closing += () =>
                {
                    if (_pictureWindow != window) return true;
                    _pictureWindow = null;
                    _slot?.Dispose();
                    _slot = null;
                    if (!_disposed && !owner.IsClosed)
                    {
                        try
                        {
                            _slot = _window.GetFeature<NativeViewHostManager>()?.Attach(_player.NativeHandle);
                            SetPresentation(_bounds, _clip, false);
                        }
                        catch (Exception) { _session.Fail(); }
                        closed();
                    }
                    return true;
                };
                _pictureWindow = window;
                _slot.Dispose();
                _slot = null;
                _slot = manager.Attach(_player.NativeHandle);
                var bounds = new Rect(0, 0, window.ClientSize.Width, window.ClientSize.Height);
                _slot.UpdateLayout(new NativeViewLayout(bounds, bounds, default, 0, true, host.Window.RenderScale));
                return window.ClientSize;
            }
            catch (Exception)
            {
                if (!window.IsClosed) window.Close();
                return null;
            }
        }

        public void ClosePictureInPicture() => _pictureWindow?.Close();
    }
}
