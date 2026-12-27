using AwAUI;
using System.Globalization;

namespace Shone.Html5;

public sealed partial class HtmlDocument
{
    public const string DefaultUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.6778.86 Safari/537.36";
    private string _userAgent = DefaultUserAgent;

    /// <summary>Compatibility string exposed to trusted scripts. Does not initiate requests.</summary>
    public string UserAgent
    {
        get => _userAgent;
        set
        {
            Check();
            if (Initialized) throw new InvalidOperationException("The realm is already initialized.");
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            if (value.Length > 1024 || value.Any(char.IsControl)) throw new ArgumentException("Invalid user agent.", nameof(value));
            _userAgent = value;
        }
    }

    private Uri? _address;
    private string _cookie = "";
    private string _referrer = "";
    private bool _cookiesEnabled;
    private bool _isOnline = true;
    private Size _screen;
    private int _maximumTimers = PageTasks.Capacity;
    private DocumentPreferences _preferences;
    private bool _explicitPreferences;

    /// <summary>Host connectivity hint for navigator.onLine and window online/offline events.
    /// Network permission and request handling remain separate.</summary>
    public bool IsOnline
    {
        get { Check(); return _isOnline; }
        set
        {
            Check();
            if (_isOnline == value) return;
            _isOnline = value;
            _script?.QueueConnectivity(value);
            foreach (var frame in _children.Values)
                if (!frame.Invalid && frame.Child is { } child) child.IsOnline = value;
        }
    }

    /// <summary>Updates CSS and matchMedia on the next layout or owner frame.</summary>
    public void SetMediaPreferences(bool reducedMotion, bool darkColorScheme) =>
        SetMediaPreferences(reducedMotion, darkColorScheme, _preferences.ForcedColors);

    /// <summary>Override automatic view preferences for this document, including after a host theme change.</summary>
    public void SetMediaPreferences(bool reducedMotion, bool darkColorScheme, bool forcedColors)
    {
        Check();
        _explicitPreferences = true;
        SetPreferences(new(reducedMotion, forcedColors, DocumentColors.Default(darkColorScheme)));
    }

    internal void ApplyHostPreferences(DocumentPreferences preferences)
    {
        if (!_explicitPreferences) SetPreferences(preferences);
    }

    private void SetPreferences(DocumentPreferences preferences)
    {
        if (_preferences == preferences) return;
        _preferences = preferences;
        Request();
    }

    private void ApplyMediaPreferences()
    {
        if (!Tree.SetMediaPreferences(_preferences)) return;
        ResizeImages();
        RunScriptTurn("matchMedia", static (script, page) => script.UpdateMedia(page.Tree.Media));
    }

    /// <summary>Host-supplied document identity. Changes neither access policy nor network permissions.</summary>
    public Uri? Address
    {
        get
        {
            Check();
            return _address == null || LocationHash.Length == 0 ? _address :
                new Uri(_address.AbsoluteUri + LocationHash);
        }
        set
        {
            Check();
            if (value != null && (!value.IsAbsoluteUri || value.Scheme is not ("https" or "http") ||
                value.UserInfo.Length != 0 || value.AbsoluteUri.Length > 8192))
                throw new ArgumentException("Expected an absolute HTTP(S) address without credentials.", nameof(value));
            string fragment = value?.Fragment is { Length: > 0 } hash ? hash[1..] : "";
            if (fragment.Length > MaxFragmentChars || Uri.UnescapeDataString(fragment).Any(char.IsControl))
                throw new ArgumentException("Invalid address fragment.", nameof(value));
            _address = value == null ? null : new Uri(value.GetLeftPart(UriPartial.Query));
            _styleBaseRevision=-1;
            if(_allowStyleResources && _layout is {BackgroundOwners.Count:>0})
            {
                _layout.BackgroundsChanged=true;
                Request();
            }
            _fragmentHistory.Clear();
            _fragmentHistory.Add(new(fragment, Address: _address, Key: ++_nextHistoryKey));
            _historyIndex = 0;
            _dom.SetTargetFragment(Uri.UnescapeDataString(fragment));
        }
    }

    /// <summary>Host-supplied cookie string exposed to trusted scripts. This does not manage a cookie jar.</summary>
    public string Cookie
    {
        get { Check(); return _cookie; }
        set
        {
            Check();
            ArgumentNullException.ThrowIfNull(value);
            if (value.Length > 8192 || value.Any(char.IsControl))
                throw new ArgumentException("Invalid document cookie string.", nameof(value));
            _cookie = value;
        }
    }

    /// <summary>Host-supplied document referrer exposed to trusted scripts.</summary>
    public string Referrer
    {
        get { Check(); return _referrer; }
        set
        {
            Check();
            ArgumentNullException.ThrowIfNull(value);
            if (value.Length > 4096 || value.Any(char.IsControl))
                throw new ArgumentException("Invalid document referrer.", nameof(value));
            _referrer = value;
        }
    }

    /// <summary>Reports whether the host accepts document cookie writes and credentialed cookie requests.</summary>
    public bool CookiesEnabled
    {
        get { Check(); return _cookiesEnabled; }
        set
        {
            Check();
            if (Initialized) throw new InvalidOperationException("Configure cookie policy before first layout.");
            _cookiesEnabled = value;
        }
    }

    /// <summary>Raised when a trusted script assigns document.cookie. The host decides whether to store it.</summary>
    public event Action<string>? CookieWriteRequested;

    private string RequestCookieWrite(string value)
    {
        if (!_cookiesEnabled) return "";
        const string prefix = "cookie-write:";
        if (value.Length <= prefix.Length || value.Length > prefix.Length + 4096) return "";
        string cookie = value[prefix.Length..];
        if (cookie.Any(char.IsControl)) return "";
        try { CookieWriteRequested?.Invoke(cookie); }
        catch { /* Cookie storage is host-owned and cannot interrupt script execution. */ }
        return "";
    }

    /// <summary>Available display area in CSS pixels. With zero dimensions the script uses the viewport.</summary>
    public Size AvailableScreen
    {
        get => _screen;
        set
        {
            Check();
            if (!float.IsFinite(value.Width) || !float.IsFinite(value.Height) || value.Width < 0 || value.Height < 0)
                throw new ArgumentOutOfRangeException(nameof(value));
            _screen = value;
        }
    }

    /// <summary>Configure per-call DOMParser limits before layout. Input defaults to 1 MiB,
    /// configurable up to 4 MiB for large SVG documents. Input is counted in UTF-8
    /// bytes, the node count includes the document and depth starts at its children.
    /// Independent parses still share the document arena's cumulative limits.</summary>
    public void SetDomParserLimits(int maximumBytes = 1_048_576, int maximumNodes = 1_000_000, int maximumDepth = 256)
    {
        Check();
        if (Initialized || _frameParent != null) throw new InvalidOperationException("Configure DOMParser on the owning page before layout.");
        _dom.SetDomParserLimits(maximumBytes, maximumNodes, maximumDepth);
    }

    /// <summary>Per-realm timer quota. Can only lower the hard limit before first layout.</summary>
    public int MaximumTimers
    {
        get => _maximumTimers;
        set
        {
            Check();
            if (Initialized) throw new InvalidOperationException("The timer queue is already initialized.");
            if (value is < 0 or > PageTasks.Capacity) throw new ArgumentOutOfRangeException(nameof(value));
            _maximumTimers = value;
        }
    }

    /// <summary>Optional synchronous notification during a trusted click. Only the picker kind is exposed.</summary>
    public event Action<string>? InputPickerRequested;

    /// <summary>Open a host picker without blocking a script turn. Call CompleteInputPicker on the
    /// owner thread, including on cancellation. A newer request supersedes an unfinished one.</summary>
    public event Action<HtmlInputPickerRequest>? InputPickerOpening;
    private HtmlInputPickerRequest? _pickerRequest;
    private CancellationTokenSource? _pickerCancellation;

    public bool IsInputPickerCurrent(HtmlInputPickerRequest request) =>
        !_disposed && _script != null && ReferenceEquals(request, _pickerRequest) &&
        _dom.ComposedConnected(request.Control) && !_dom.Disabled(request.Control) &&
        _dom.InputRevision(request.Control) == request.Revision && _dom.InputType(request.Control) == request.Type;

    private void PickerControlChanged(int id)
    {
        if (_pickerRequest is { } picker && picker.Control == id && !IsInputPickerCurrent(picker))
            ReleaseInputPicker(true);
    }

    private void ReleaseInputPicker(bool cancel)
    {
        _pickerRequest = null;
        if (_pickerCancellation is not { } source) return;
        _dom.FormValueChanged -= PickerControlChanged;
        _pickerCancellation = null;
        if (cancel) _ = CancelAsync(source);
        else source.Dispose();

        static async Task CancelAsync(CancellationTokenSource source)
        {
            try { await source.CancelAsync().ConfigureAwait(false); }
            catch (AggregateException) { /* The request is already retired. */ }
            finally { source.Dispose(); }
        }
    }

    /// <summary>Returns false for stale requests and invalid results. Up to 128 files,
    /// 1 MiB per file and 4 MiB per selection. Never provide absolute paths.</summary>
    public bool CompleteInputPicker(HtmlInputPickerRequest request, HtmlInputPickerResult? result)
    {
        if (_disposed || _script == null || request == null || !ReferenceEquals(_pickerRequest, request)) return false;
        Check();
        if (!IsInputPickerCurrent(request))
        {
            ReleaseInputPicker(true);
            return false;
        }
        if (!_script.QueueInputPicker(request, result)) return false;
        ReleaseInputPicker(false);
        return true;
    }

    private bool RequestPicker(int id)
    {
        if (!_dom.ComposedConnected(id) || _dom.Tag(id) != "input" || _dom.Disabled(id)) return false;
        if (InlineSuggestionsEnabled && Tree.SuggestionList(id) >= 0)
            return ShowChoices(id);
        if (InputPickerRequested == null && InputPickerOpening == null) return false;
        string kind = _dom.InputType(id);
        List<HtmlInputSuggestion> suggestions = [];
        if (kind is not ("hidden" or "password" or "checkbox" or "radio" or "file" or "button" or "reset" or "submit" or "image")
            && _dom.Attribute(id, "list") is { Length: > 0 } key)
        {
            int root = id;
            while (_dom.Parent(root) >= 0) root = _dom.Parent(root);
            int list = _dom.ScopedId(root, key);
            if (_dom.Tag(list) == "datalist")
            {
                int remaining = 65536, scanned = 0;
                foreach (int option in _dom.Options(list))
                {
                    if (++scanned > 4096) break;
                    if (_dom.OptionDisabled(option)) continue;
                    string? value = _dom.Attribute(option, "value"), label = _dom.Attribute(option, "label");
                    if (value == null || label == null)
                    {
                        string text = string.Join(' ', _dom.TextContent(option).Split([' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries));
                        value ??= text;
                        label ??= text;
                    }
                    if (value.Length == 0 || value.Length + label.Length > remaining) continue;
                    if (kind == "color" && (value.Length != 7 || value[0] != '#' || !value.Skip(1).All(char.IsAsciiHexDigit)) ||
                        kind == "range" && !double.IsFinite(HtmlInputValue.Number(kind, value))) continue;
                    value = _dom.SanitizeInput(id, value);
                    if (value.Length == 0 || value.Length + label.Length > remaining) continue;
                    suggestions.Add(new(value, label));
                    remaining -= value.Length + label.Length;
                    if (suggestions.Count == 512 || remaining == 0) break;
                }
            }
        }
        if (suggestions.Count == 0 && kind is not ("color" or "date" or "datetime-local" or "file" or "month" or "time" or "week")) return false;
        if (InputPickerOpening is { } open)
        {
            string Attr(string name) => _dom.Attribute(id, name) is { Length: <= 4096 } text ? text : "";
            string initial = kind == "file" ? "" : _dom.ScriptValue(id);
            if (initial.Length > 65536) return false;
            ReleaseInputPicker(true);
            _pickerCancellation = new();
            _dom.FormValueChanged += PickerControlChanged;
            _pickerRequest = new HtmlInputPickerRequest(kind, initial,
                Attr("min"), Attr("max"), Attr("step"), Attr("accept"), Attr("capture"),
                _dom.Attribute(id, "multiple") != null, _dom.Attribute(id, "webkitdirectory") != null, suggestions.AsReadOnly())
                { Control = id, Revision = _dom.InputRevision(id), Cancellation = _pickerCancellation.Token };
            try { open(_pickerRequest); }
            catch { ReleaseInputPicker(true); throw; }
        }
        InputPickerRequested?.Invoke(kind);
        return true;
    }

    private string BrowserEnvironment(string key)
    {
        if (key.StartsWith("display:", StringComparison.Ordinal)) return ScreenCommand(key[8..]);
        if (key.StartsWith("cookie-write:", StringComparison.Ordinal)) return RequestCookieWrite(key);
        if (key.StartsWith("history-entry:", StringComparison.Ordinal) && int.TryParse(key.AsSpan(14), out int index) &&
            (uint)index < (uint)_fragmentHistory.Count)
        {
            var entry = _fragmentHistory[index];
            return entry.Key.ToString(CultureInfo.InvariantCulture) + " " + (entry.Address?.AbsoluteUri ?? "about:blank") +
                (entry.Fragment.Length == 0 ? "" : "#" + entry.Fragment);
        }
        return key switch
        {
            "history-index" => _historyIndex.ToString(CultureInfo.InvariantCulture),
            "history-key" => _fragmentHistory[_historyIndex].Key.ToString(CultureInfo.InvariantCulture),
            "agent" => _userAgent,
            "href" => Address?.AbsoluteUri ?? "about:blank" + LocationHash,
            "base" => StyleBase()?.AbsoluteUri ?? _address?.AbsoluteUri ?? "about:blank",
            "domain" => _address?.Host ?? "",
            "origin" => _address?.GetLeftPart(UriPartial.Authority) ?? "null",
            "ancestor-origins" => _ancestorOrigins,
            "secure" => IsPotentiallyTrustworthy(_address) ? "true" : "false",
            "online" => _isOnline ? "true" : "false",
            "cores" => Math.Max(1, Environment.ProcessorCount).ToString(CultureInfo.InvariantCulture),
            "cookie" => _cookiesEnabled ? _cookie : "",
            "cookies" => _cookiesEnabled ? "true" : "false",
            "sandbox-forms" => _sandboxForms ? "true" : "",
            "referrer" => _referrer,
            "width" => (_screen.Width > 0 ? _screen.Width : _layout?.Viewport.Width ?? 0).ToString(CultureInfo.InvariantCulture),
            "height" => (_screen.Height > 0 ? _screen.Height : _layout?.Viewport.Height ?? 0).ToString(CultureInfo.InvariantCulture),
            _ => ""
        };
    }

    private static bool IsPotentiallyTrustworthy(Uri? address)
    {
        if (address is not { IsAbsoluteUri: true }) return false;
        if (address.Scheme == Uri.UriSchemeHttps) return true;
        if (address.Scheme != Uri.UriSchemeHttp) return false;
        string host = address.DnsSafeHost.TrimEnd('.');
        return address.IsLoopback || host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
    }
}
