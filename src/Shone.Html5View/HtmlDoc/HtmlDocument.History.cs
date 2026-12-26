namespace Shone.Html5;

/// <summary>Same-document history. Full-document navigation remains host-owned.</summary>
public sealed partial class HtmlDocument
{
    private const int MaxHistoryEntries = 128, MaxFragmentChars = 4096;
    // Keep the serialized fragment in history. Hash routers distinguish '/'
    // from '%2F' and parse their own '?' and '&'. Only DOM targeting decodes it.
    private readonly record struct HistoryEntry(string Fragment, float X = 0, float Y = 0, Uri? Address = null, long Key = 0);
    private long _nextHistoryKey;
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
        fragment = SerializeFragment(fragment);
        string decoded = Uri.UnescapeDataString(fragment);
        if (fragment.Length > MaxFragmentChars || decoded.Any(char.IsControl)) return false;
        _navigation = null;
        _nextHtml = null;
        string old = _fragmentHistory[_historyIndex].Fragment;
        if (fragment == old) { RevealFragment(decoded); return true; }
        if (replace)
        {
            _fragmentHistory[_historyIndex] = _fragmentHistory[_historyIndex] with { Fragment = fragment };
            RevealFragment(decoded);
            _script?.QueueHashChange(Hash(old), Hash(fragment));
            return true;
        }
        CommitHistory(new(fragment, Address: _address, Key: ++_nextHistoryKey));
        RevealFragment(decoded);
        _script?.QueueHashChange(Hash(old), Hash(fragment));
        return true;
    }

    private void CommitHistory(HistoryEntry entry)
    {
        _fragmentHistory[_historyIndex] = _fragmentHistory[_historyIndex] with { X = ScrollX, Y = ScrollY };
        if (_historyIndex + 1 < _fragmentHistory.Count) _fragmentHistory.RemoveRange(_historyIndex + 1, _fragmentHistory.Count - _historyIndex - 1);
        if (_fragmentHistory.Count == MaxHistoryEntries)
        {
            _fragmentHistory.RemoveAt(0);
            _historyIndex--;
        }
        _fragmentHistory.Add(entry);
        _historyIndex = _fragmentHistory.Count - 1;
    }

    private bool WriteHistory(string url, bool replace)
    {
        Check();
        if (url.Length > 8192 || url.Any(char.IsControl)) return false;
        var target = _address;
        var fragment = _fragmentHistory[_historyIndex].Fragment;
        if (url.Length > 0)
        {
            if (url.StartsWith('#')) fragment = SerializeFragment(url[1..]);
            else
            {
                if (_address == null || !Uri.TryCreate(StyleBase() ?? _address, url, out var address) ||
                    address.UserInfo.Length != 0 || address.AbsoluteUri.Length > 8192 ||
                    address.GetLeftPart(UriPartial.Authority) != _address.GetLeftPart(UriPartial.Authority)) return false;
                target = new Uri(address.GetLeftPart(UriPartial.Query));
                fragment = address.Fragment.Length == 0 ? "" : address.Fragment[1..];
            }
        }
        if (fragment.Length > MaxFragmentChars || Uri.UnescapeDataString(fragment).Any(char.IsControl)) return false;
        var entry = new HistoryEntry(fragment, ScrollX, ScrollY, target, replace ? _fragmentHistory[_historyIndex].Key : ++_nextHistoryKey);
        if (replace) _fragmentHistory[_historyIndex] = entry;
        else CommitHistory(entry);
        _address = target;
        _styleBaseRevision = -1;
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
        string old = Hash(_fragmentHistory[_historyIndex].Fragment);
        _fragmentHistory[_historyIndex] = _fragmentHistory[_historyIndex] with { X = ScrollX, Y = ScrollY };
        _historyIndex = next;
        var entry = _fragmentHistory[next];
        _address = entry.Address;
        string decoded = Uri.UnescapeDataString(entry.Fragment);
        _dom.SetTargetFragment(decoded);
        _styleBaseRevision = -1;
        Tree.Scroll(entry.X, entry.Y);
        Tree.TextFragment(decoded);
        _script?.QueueHashChange(old, Hash(entry.Fragment), traverse: true);
        return true;
    }

    private static string SerializeFragment(string fragment) =>
        fragment.Length == 0 ? "" : new Uri("https://localhost/#" + fragment)
            .GetComponents(UriComponents.Fragment, UriFormat.UriEscaped);

    private string Hash(string fragment) => (_address?.AbsoluteUri ?? "about:blank") +
        (fragment.Length == 0 ? "" : "#" + fragment);

    private void RevealFragment(string fragment)
    {
        _dom.SetTargetFragment(fragment);
        _script?.QueueFragmentReveal(-1);
        int textTarget = Tree.TextFragment(fragment);
        if (textTarget > 0) { Tree.RevealElement(textTarget, true); return; }
        int directive = fragment.IndexOf(":~:", StringComparison.Ordinal);
        if (directive >= 0) fragment = fragment[..directive];
        if (fragment.Length == 0) { Tree.Scroll(0, 0); return; }
        int target = _dom.ById(fragment);
        for (int id = target; id > 0; id = _dom.Parent(id))
        {
            bool hidden = string.Equals(_dom.Attribute(id, "hidden"), "until-found", StringComparison.OrdinalIgnoreCase);
            bool closed = id != target && _dom.Tag(id) == "details" && _dom.Attribute(id, "open") == null;
            if (!hidden && !closed) continue;
            if (_script != null)
            {
                // Fragment navigation can be called from a running script. Fire beforematch
                // before changing visibility on the next owner turn, never re-entering it.
                _script.QueueFragmentReveal(target);
                return;
            }
            if (hidden) _dom.SetAttribute(id, "hidden", null);
            if (closed) _dom.SetAttribute(id, "open", "");
        }
        if (target > 0) Tree.RevealElement(target, true);
    }
}
