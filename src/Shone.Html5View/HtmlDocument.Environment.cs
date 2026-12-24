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
    private Size _screen;
    private int _maximumTimers = PageTasks.Capacity;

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
            _fragmentHistory.Clear();
            _fragmentHistory.Add(fragment);
            _historyIndex = 0;
        }
    }

    /// <summary>Available display area in CSS pixels. Defaults to unknown (zero).</summary>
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

    private string BrowserEnvironment(string key) => key switch
    {
        "agent" => _userAgent,
        "href" => Address?.AbsoluteUri ?? "about:blank" + LocationHash,
        "domain" => _address?.Host ?? "",
        "origin" => _address?.GetLeftPart(UriPartial.Authority) ?? "null",
        "width" => _screen.Width.ToString(CultureInfo.InvariantCulture),
        "height" => _screen.Height.ToString(CultureInfo.InvariantCulture),
        _ => ""
    };
}
