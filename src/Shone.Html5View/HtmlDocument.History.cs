namespace Shone.Html5;

/// <summary>Same-document fragment history. Full-document navigation remains host-owned.</summary>
public sealed partial class HtmlDocument
{
    private const int MaxHistoryEntries = 128, MaxFragmentChars = 4096;
    private readonly List<string> _fragmentHistory = [""];
    private int _historyIndex;

    /// <summary>The current same-document fragment, including the leading '#'.</summary>
    public string LocationHash { get { Check(); return _fragmentHistory[_historyIndex] is { Length: > 0 } value ? "#" + value : ""; } }
    public int HistoryLength { get { Check(); return _fragmentHistory.Count; } }
    public bool CanGoBack { get { Check(); return _historyIndex > 0; } }
    public bool CanGoForward { get { Check(); return _historyIndex + 1 < _fragmentHistory.Count; } }

    /// <summary>Navigate to a same-document fragment and append one bounded history entry.</summary>
    public bool NavigateFragment(string fragment) => SetFragment(fragment, false);

    private bool SetFragment(string fragment, bool replace)
    {
        Check();
        ArgumentNullException.ThrowIfNull(fragment);
        if (!Initialized || fragment.Length > MaxFragmentChars || fragment.Any(char.IsControl)) return false;
        if (fragment.StartsWith('#')) fragment = fragment[1..];
        string decoded;
        try { decoded = Uri.UnescapeDataString(fragment); }
        catch (UriFormatException) { return false; }
        if (decoded.Length > MaxFragmentChars || decoded.Any(char.IsControl)) return false;
        _navigation = null;
        _nextHtml = null;
        if (decoded == _fragmentHistory[_historyIndex]) return true;
        string old = _fragmentHistory[_historyIndex];
        if (replace)
        {
            _fragmentHistory[_historyIndex] = decoded;
            RevealFragment(decoded);
            _script?.QueueHashChange(Hash(old), Hash(decoded));
            return true;
        }
        if (_historyIndex + 1 < _fragmentHistory.Count) _fragmentHistory.RemoveRange(_historyIndex + 1, _fragmentHistory.Count - _historyIndex - 1);
        if (_fragmentHistory.Count == MaxHistoryEntries)
        {
            _fragmentHistory.RemoveAt(0);
            _historyIndex--;
        }
        _fragmentHistory.Add(decoded);
        _historyIndex = _fragmentHistory.Count - 1;
        RevealFragment(decoded);
        _script?.QueueHashChange(Hash(old), Hash(decoded));
        return true;
    }

    public bool Back()
    {
        Check();
        if (_historyIndex == 0) return false;
        _navigation = null;
        _nextHtml = null;
        string old = _fragmentHistory[_historyIndex];
        string value = _fragmentHistory[--_historyIndex];
        RevealFragment(value);
        _script?.QueueHashChange(Hash(old), Hash(value));
        return true;
    }

    public bool Forward()
    {
        Check();
        if (_historyIndex + 1 >= _fragmentHistory.Count) return false;
        _navigation = null;
        _nextHtml = null;
        string old = _fragmentHistory[_historyIndex];
        string value = _fragmentHistory[++_historyIndex];
        RevealFragment(value);
        _script?.QueueHashChange(Hash(old), Hash(value));
        return true;
    }

    private static string Hash(string fragment) => fragment.Length == 0 ? "" : "#" + fragment;

    private void RevealFragment(string fragment)
    {
        if (fragment.Length == 0) ScrollTo(0);
        else Tree.RevealElement(_dom.ById(fragment), true);
    }
}
