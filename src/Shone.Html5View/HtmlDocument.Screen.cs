using AwAUI;

namespace Shone.Html5;

public sealed partial class HtmlDocument
{
    private Func<bool,bool>? _fullscreen;
    private Func<string?>? _eyedropper;
    private Func<string,bool>? _orientation;
    private bool _inFullscreen, _orientationLocked;
    private Func<HtmlDocument,Size,Action,Action?>? _openPictureDocument;
    private HtmlDocument? _pictureDocument;
    private Action? _closePictureDocument;

    /// <summary>Opt in to one trusted picture-in-picture document at a time. Mount the borrowed
    /// document in a separate viewport on the same thread, invoke closed after unmounting,
    /// and return an action closing that viewport synchronously. Return null to decline.</summary>
    public void SetDocumentWindowHandler(Func<HtmlDocument,Size,Action,Action?> open)
    {
        Check();
        if (Initialized || _frameParent != null) throw new InvalidOperationException("Configure the owning page before layout.");
        _openPictureDocument = open ?? throw new ArgumentNullException(nameof(open));
    }

    private bool OpenPictureDocument(int root, int width, int height)
    {
        if (root == 0) { ClosePictureDocument(); return true; }
        if (_disposed || !_trusted || _openPictureDocument == null || _frameRoot != 0 ||
            _dom.Tag(root) != "#document" || _dom.ContentType(root) != "text/html" ||
            width is < 1 or > 2048 || height is < 1 or > 2048 || _embeddedText == null) return false;
        ClosePictureDocument();
        _budget ??= new();
        if (_budget.Count >= 16) return false;
        // Share the arena, canvas and script realm exactly like a same-origin blank frame.
        var child = _pictureDocument = new HtmlDocument(this, root);
        _budget.Count++;
        var size = new Size(width, height);
        try
        {
            child.Layout(_embeddedText, size, Tree.Dpr);
            Action? close = _openPictureDocument(child, size, () => RetirePictureDocument(child));
            if (_pictureDocument != child) return false;
            if (close == null) { RetirePictureDocument(child); return false; }
            _closePictureDocument = close;
            return true;
        }
        catch { RetirePictureDocument(child); throw; }
    }

    private void RetirePictureDocument(HtmlDocument child)
    {
        if (_pictureDocument != child) return;
        _budget!.Count--;
        _pictureDocument = null;
        _closePictureDocument = null;
        if (!_disposed) _script?.QueuePictureWindowClosed(child._frameRoot);
        child.Dispose();
    }

    private void ClosePictureDocument()
    {
        if (_pictureDocument is not { } child) return;
        try { _closePictureDocument?.Invoke(); }
        finally { RetirePictureDocument(child); }
    }

    /// <summary>Optional page-local display permissions. The color picker must show a user-controlled
    /// selection surface and return #RRGGBB or null on cancellation. Empty orientation releases a lock.
    /// The callbacks run on the owner thread and must not re-enter script.</summary>
    public void SetScreenHandlers(Func<bool,bool>? fullscreen = null, Func<string?>? eyedropper = null,
        Func<string,bool>? orientation = null, bool allowVideoWindows = false)
    {
        Check();
        if (Initialized) throw new InvalidOperationException("Configure display capabilities before layout.");
        (_fullscreen, _eyedropper, _orientation) = (fullscreen, eyedropper, orientation);
        if (allowVideoWindows || _channels != null) Channels.AllowPictureInPicture = allowVideoWindows;
    }

    private string ScreenCommand(string command)
    {
        switch (command)
        {
            case "document-window": return _openPictureDocument == null ? "" : "1";
            case "fullscreen-supported": return _fullscreen == null ? "" : "1";
            case "fullscreen":
                if (!_inFullscreen) _inFullscreen = _fullscreen?.Invoke(true) == true;
                return _inFullscreen ? "1" : "";
            case "exit":
                if (_inFullscreen && _fullscreen?.Invoke(false) != true) return "";
                _inFullscreen = false;
                return "1";
            case "picker-supported": return _eyedropper == null ? "" : "1";
            case "pick":
                if (_eyedropper?.Invoke() is { Length: 7 } color && color[0] == '#' && color.Skip(1).All(char.IsAsciiHexDigit))
                    return color;
                return "";
            case "unlock":
                if (_orientationLocked) _orientation?.Invoke("");
                _orientationLocked = false;
                return "1";
            case "any" or "natural" or "landscape" or "portrait" or "landscape-primary" or "landscape-secondary" or
                "portrait-primary" or "portrait-secondary":
                if (_orientation?.Invoke(command) != true) return "";
                _orientationLocked = true;
                return "1";
            default: return "";
        }
    }

    private void ReleaseScreen()
    {
        try { ClosePictureDocument(); } catch (Exception) { /* Continue owner teardown. */ }
        if (_disposed) _openPictureDocument = null;
        try { ScreenCommand("unlock"); } catch (Exception) { _orientationLocked = false; }
        try { ScreenCommand("exit"); } catch (Exception) { _inFullscreen = false; }
        if (_disposed) (_fullscreen, _orientation, _eyedropper) = (null, null, null);
    }
}
