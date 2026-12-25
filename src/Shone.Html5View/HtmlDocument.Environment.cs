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
    private Size _screen;
    private int _maximumTimers = PageTasks.Capacity;
    private bool _reducedMotion, _darkScheme;

    /// <summary>Updates CSS and matchMedia on the next layout or owner frame.</summary>
    public void SetMediaPreferences(bool reducedMotion, bool darkColorScheme)
    {
        Check();
        if ((_reducedMotion, _darkScheme) == (reducedMotion, darkColorScheme)) return;
        (_reducedMotion, _darkScheme) = (reducedMotion, darkColorScheme);
        Request();
    }

    private void ApplyMediaPreferences()
    {
        if (!Tree.SetMediaPreferences(_reducedMotion, _darkScheme)) return;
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
                new Uri(_address.AbsoluteUri + "#" + Uri.EscapeDataString(LocationHash[1..]));
        }
        set
        {
            Check();
            if (value != null && (!value.IsAbsoluteUri || value.Scheme is not ("https" or "http") ||
                value.UserInfo.Length != 0 || value.AbsoluteUri.Length > 8192))
                throw new ArgumentException("Expected an absolute HTTP(S) address without credentials.", nameof(value));
            string fragment = Uri.UnescapeDataString(value?.Fragment is { Length: > 0 } hash ? hash[1..] : "");
            if (fragment.Any(char.IsControl) || fragment.Length > MaxFragmentChars)
                throw new ArgumentException("Invalid address fragment.", nameof(value));
            _address = value == null ? null : new Uri(value.GetLeftPart(UriPartial.Query));
            _styleBaseRevision=-1;
            if(_allowStyleResources && _layout is {BackgroundOwners.Count:>0})
            {
                _layout.BackgroundsChanged=true;
                Request();
            }
            _fragmentHistory.Clear();
            _fragmentHistory.Add(new(fragment));
            _historyIndex = 0;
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

    /// <summary>Lower the per-call DOMParser limits before layout. Input is counted in UTF-8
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

    private bool RequestPicker(int id)
    {
        if (InputPickerRequested is not { } handler || !_dom.Connected(id) || _dom.Tag(id) != "input") return false;
        string? kind = _dom.Attribute(id, "type")?.ToLowerInvariant();
        if (kind is not ("color" or "date" or "datetime-local" or "file" or "month" or "time" or "week")) return false;
        handler(kind);
        return true;
    }

    private string BrowserEnvironment(string key)
    {
        if (key.StartsWith("cookie-write:", StringComparison.Ordinal)) return RequestCookieWrite(key);
        return key switch
        {
            "agent" => _userAgent,
            "href" => Address?.AbsoluteUri ?? "about:blank" + LocationHash,
            "base" => StyleBase()?.AbsoluteUri ?? _address?.AbsoluteUri ?? "about:blank",
            "domain" => _address?.Host ?? "",
            "origin" => _address?.GetLeftPart(UriPartial.Authority) ?? "null",
            "secure" => IsPotentiallyTrustworthy(_address) ? "true" : "false",
            "cores" => Math.Max(1, Environment.ProcessorCount).ToString(CultureInfo.InvariantCulture),
            "cookie" => _cookiesEnabled ? _cookie : "",
            "cookies" => _cookiesEnabled ? "true" : "false",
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
