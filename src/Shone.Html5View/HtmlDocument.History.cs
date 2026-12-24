namespace Shone.Html5;

/// <summary>Same-document fragment history. Full-document navigation remains host-owned.</summary>
public sealed partial class HtmlDocument
{
    private const int MaxHistoryEntries = 128, MaxFragmentChars = 4096;
    private readonly record struct HistoryEntry(string Fragment, float X = 0, float Y = 0);
    private readonly List<HistoryEntry> _fragmentHistory = [new("")];
    private int _historyIndex;

    /// <summary>The current same-document fragment, including the leading '#'.</summary>
    public string LocationHash { get { Check(); return _fragmentHistory[_historyIndex].Fragment is { Length: > 0 } value ? "#" + value : ""; } }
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
        string old = _fragmentHistory[_historyIndex].Fragment;
        if (decoded == old) { RevealFragment(decoded); return true; }
        if (replace)
        {
            _fragmentHistory[_historyIndex] = new(decoded);
            RevealFragment(decoded);
            _script?.QueueHashChange(Hash(old), Hash(decoded));
            return true;
        }
        _fragmentHistory[_historyIndex] = new(old, ScrollX, ScrollY);
        if (_historyIndex + 1 < _fragmentHistory.Count) _fragmentHistory.RemoveRange(_historyIndex + 1, _fragmentHistory.Count - _historyIndex - 1);
        if (_fragmentHistory.Count == MaxHistoryEntries)
        {
            _fragmentHistory.RemoveAt(0);
            _historyIndex--;
        }
        _fragmentHistory.Add(new(decoded));
        _historyIndex = _fragmentHistory.Count - 1;
        RevealFragment(decoded);
        _script?.QueueHashChange(Hash(old), Hash(decoded));
        return true;
    }

    public bool Back() => TraverseHistory(-1);
    public bool Forward() => TraverseHistory(1);

    private bool TraverseHistory(int delta)
    {
        Check();
        int next = _historyIndex + delta;
        if ((uint)next >= (uint)_fragmentHistory.Count) return false;
        _navigation = null;
        _nextHtml = null;
        string old = _fragmentHistory[_historyIndex].Fragment;
        _fragmentHistory[_historyIndex] = new(old, ScrollX, ScrollY);
        _historyIndex = next;
        var entry = _fragmentHistory[next];
        Tree.Scroll(entry.X, entry.Y);
        _script?.QueueHashChange(Hash(old), Hash(entry.Fragment));
        return true;
    }

    private string Hash(string fragment) => (_address?.AbsoluteUri ?? "about:blank") +
        (fragment.Length == 0 ? "" : "#" + Uri.EscapeDataString(fragment));

    private void RevealFragment(string fragment)
    {
        if (fragment.Length == 0) Tree.Scroll(0, 0);
        else Tree.RevealElement(_dom.ById(fragment), true);
    }
}
