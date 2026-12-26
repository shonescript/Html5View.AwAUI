using AwAUI;
using System.Text;
using System.Text.Json;
using HostScreen = AwAUI.Platform.Screen;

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
    private Func<CancellationToken, Task<string?>>? _pickScreenColor;
    private Func<CancellationToken, Task<bool>>? _authorizeScreens;
    private Func<(IReadOnlyList<HostScreen> Screens, HostScreen? Current)>? _readScreens;
    private sealed record DisplayRequest(string Id, bool Color, CancellationTokenSource Stop, Task<string?> Result);
    private DisplayRequest? _displayRequest;
    private int _displayGeneration;
    private bool _screensAllowed;

    /// <summary>Opt in to one explicitly selected pixel or to a user-approved monitor list.
    /// Presentations start on the owner thread and must honor cancellation on navigation.
    /// The monitor permission is scoped to the current document.</summary>
    public void SetDisplayDeviceHandlers(Func<CancellationToken, Task<string?>>? pickColor = null,
        Func<CancellationToken, Task<bool>>? authorizeScreens = null,
        Func<(IReadOnlyList<HostScreen> Screens, HostScreen? Current)>? readScreens = null)
    {
        Check();
        if (Initialized || _frameParent != null) throw new InvalidOperationException("Configure the owning page before layout.");
        if ((authorizeScreens == null) != (readScreens == null)) throw new ArgumentException("Supply both monitor callbacks.");
        (_pickScreenColor, _authorizeScreens, _readScreens) = (pickColor, authorizeScreens, readScreens);
    }

    private bool DisplayAccess => !_disposed && _trusted && _frameRoot == 0 && IsPotentiallyTrustworthy(_address);
    private static bool ValidPixel(string? color) =>
        color is { Length: 7 } && color[0] == '#' && color.Skip(1).All(char.IsAsciiHexDigit);

    private string RequestDisplayAccess(bool color)
    {
        if (!DisplayAccess || _displayRequest != null) return "";
        if (!color && _screensAllowed) return "granted";
        if (!color && _authorizeScreens == null) return "";
        if (color && _pickScreenColor == null)
        {
            string? pixel = _eyedropper?.Invoke();
            return ValidPixel(pixel) ? pixel! : "";
        }
        var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            var task = color ? _pickScreenColor!(stop.Token) : Ask(_authorizeScreens!(stop.Token));
            string id = "pending-" + checked(++_displayGeneration).ToString(System.Globalization.CultureInfo.InvariantCulture);
            _displayRequest = new(id, color, stop, task);
            return id;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { stop.Dispose(); return ""; }

        static async Task<string?> Ask(Task<bool> permission) =>
            await permission.ConfigureAwait(false) ? "granted" : null;
    }

    private string PollDisplayRequest(string id, bool cancel)
    {
        if (_displayRequest is not { } request || request.Id != id) return "";
        bool stale = cancel || !DisplayAccess || request.Stop.IsCancellationRequested;
        if (!stale && !request.Result.IsCompleted) return id;
        _displayRequest = null;
        using var stop = request.Stop;
        if (stale)
        {
            try { stop.Cancel(); } catch (AggregateException) { }
            return "";
        }
        if (!request.Result.IsCompletedSuccessfully) { _ = request.Result.Exception; return ""; }
        string? value = request.Result.Result;
        if (request.Color) return ValidPixel(value) ? value! : "";
        _screensAllowed = value == "granted";
        return _screensAllowed ? "granted" : "";
    }

    private string MonitorDescription()
    {
        if (!DisplayAccess || !_screensAllowed || _readScreens == null) return "";
        var (screens, current) = _readScreens();
        if (screens.Count is 0 or > 32 || current == null) return "";
        using var output = new MemoryStream();
        using (var json = new Utf8JsonWriter(output))
        {
            json.WriteStartArray();
            foreach (var screen in screens)
            {
                var b = screen.Bounds;
                var w = screen.WorkingArea;
                if (!b.IsFinite || b.IsEmpty || !w.IsFinite || screen.Name.Length > 256) return "";
                json.WriteStartObject();
                json.WriteString("label",screen.Name);
                json.WriteBoolean("current",screen == current);
                json.WriteBoolean("isPrimary",screen.IsPrimary);
                json.WriteBoolean("isExtended",screens.Count > 1);
                json.WriteNumber("devicePixelRatio",screen.Scaling);
                json.WriteNumber("left",Math.Round(b.X));
                json.WriteNumber("top",Math.Round(b.Y));
                json.WriteNumber("width",Math.Round(b.Width));
                json.WriteNumber("height",Math.Round(b.Height));
                json.WriteNumber("availLeft",Math.Round(w.X));
                json.WriteNumber("availTop",Math.Round(w.Y));
                json.WriteNumber("availWidth",Math.Round(w.Width));
                json.WriteNumber("availHeight",Math.Round(w.Height));
                json.WriteEndObject();
            }
            json.WriteEndArray();
        }
        return Encoding.UTF8.GetString(output.GetBuffer(),0,(int)output.Length);
    }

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
        if (command.StartsWith("poll-", StringComparison.Ordinal)) return PollDisplayRequest(command[5..],false);
        if (command.StartsWith("cancel-", StringComparison.Ordinal)) return PollDisplayRequest(command[7..],true);
        switch (command)
        {
            case "allow-monitors": return RequestDisplayAccess(false);
            case "monitors": return MonitorDescription();
            case "document-window": return _openPictureDocument == null ? "" : "1";
            case "fullscreen-supported": return _fullscreen == null ? "" : "1";
            case "fullscreen":
                if (!_inFullscreen) _inFullscreen = _fullscreen?.Invoke(true) == true;
                return _inFullscreen ? "1" : "";
            case "exit":
                if (_inFullscreen && _fullscreen?.Invoke(false) != true) return "";
                _inFullscreen = false;
                return "1";
            case "picker-supported": return _eyedropper == null && _pickScreenColor == null ? "" : "1";
            case "pick": return RequestDisplayAccess(true);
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
        if (_displayRequest is { } request) PollDisplayRequest(request.Id,true);
        _screensAllowed = false;
        if (_disposed) (_pickScreenColor, _authorizeScreens, _readScreens) = (null, null, null);
        try { ClosePictureDocument(); } catch (Exception) { /* Continue owner teardown. */ }
        if (_disposed) _openPictureDocument = null;
        try { ScreenCommand("unlock"); } catch (Exception) { _orientationLocked = false; }
        try { ScreenCommand("exit"); } catch (Exception) { _inFullscreen = false; }
        if (_disposed) (_fullscreen, _orientation, _eyedropper) = (null, null, null);
    }
}
