namespace Shone.Html5;

internal sealed partial class DomTree
{
    // Only the main HTML document publishes Window properties. Reuse its ID
    // chains and index the much smaller set of eligible name attributes separately.
    private const int WindowKeyLimit = 4096;
    private Dictionary<string, int>? _namedElements;
    private Dictionary<string, HashSet<int>>? _duplicateNames;
    private HashSet<string>? _windowKeys;
    private HashSet<int>? _windowFrames;
    private int[] _orderedFrames = [];
    private long _frameOrder = -1;
    private bool _frameCountDirty, _refreshWindowKeys;
    private bool HtmlNode(int id) => !IsSvg(id) &&
        (!_qualified.TryGetValue(id, out var qualified) || qualified.Namespace == "http://www.w3.org/1999/xhtml");
    private bool NamedTag(int id) => Tag(id) is "form" or "iframe" or "img" or "embed" or "object" && HtmlNode(id);

    private void TrackNamedElement(int id, bool add)
    {
        if (!NamedTag(id)) return;
        if (Tag(id) == "iframe")
        {
            if (add) (_windowFrames ??= []).Add(id);
            else _windowFrames?.Remove(id);
            _frameCountDirty = true;
            _frameOrder = -1;
        }
        TrackName(id, Attribute(id, "name"), add);
    }

    private void TrackName(int id, string? key, bool add)
    {
        if (string.IsNullOrEmpty(key)) return;
        QueueWindowKey(key);
        if (add)
        {
            _namedElements ??= new(StringComparer.Ordinal);
            if (_namedElements.TryAdd(key, id)) return;
            _duplicateNames ??= new(StringComparer.Ordinal);
            if (!_duplicateNames.TryGetValue(key, out var ids))
                _duplicateNames.Add(key, ids = [_namedElements[key]]);
            ids.Add(id);
        }
        else if (_duplicateNames != null && _duplicateNames.TryGetValue(key, out var ids))
        {
            if (!ids.Remove(id)) return;
            if (ids.Count == 1)
            {
                _namedElements![key] = ids.First();
                _duplicateNames.Remove(key);
            }
        }
        else _namedElements?.Remove(key);
    }

    internal int WindowFrameCount => _windowFrames?.Count ?? 0;
    internal int WindowFrameAt(int index)
    {
        if ((uint)index >= (uint)WindowFrameCount) return -1;
        if (_frameOrder != _order)
        {
            _orderedFrames = _windowFrames!.ToArray();
            Array.Sort(_orderedFrames, CompareTreeOrder);
            _frameOrder = _order;
        }
        return _orderedFrames[index];
    }

    private int CompareTreeOrder(int a, int b) => a == b ? 0 : Precedes(a, b) ? -1 : 1;
    private void QueueWindowKey(string key)
    {
        if (_refreshWindowKeys || key.Length > 256) return;
        _windowKeys ??= new(StringComparer.Ordinal);
        if (_windowKeys.Count == WindowKeyLimit && !_windowKeys.Contains(key))
        {
            // A bulk replacement can retire the entire previous set in one edit.
            // Reconcile against the live indices instead of losing removals.
            _windowKeys.Clear();
            _refreshWindowKeys = true;
            return;
        }
        _windowKeys.Add(key);
    }

    internal bool HasWindowKeys => _frameCountDirty || _refreshWindowKeys || _windowKeys is { Count: > 0 };
    internal (string[] Added, string[] Removed, bool Reset, int Frames) TakeWindowKeys()
    {
        int frames = _frameCountDirty ? WindowFrameCount : -1;
        bool reset = _refreshWindowKeys;
        _refreshWindowKeys = _frameCountDirty = false;
        if (_windowKeys == null) return ([], [], reset, frames);
        if (reset)
        {
            if (_namedElements != null)
                foreach (string key in _namedElements.Keys)
                {
                    if (_windowKeys.Count >= WindowKeyLimit) break;
                    if (key.Length <= 256) _windowKeys.Add(key);
                }
            foreach (string key in _ids.Keys)
            {
                if (_windowKeys.Count >= WindowKeyLimit) break;
                if (key.Length <= 256) _windowKeys.Add(key);
            }
        }
        List<string> added = [], removed = [];
        foreach (string key in _windowKeys)
        {
            bool active = _namedElements?.ContainsKey(key) == true;
            for (int i = _ids.GetValueOrDefault(key, -1); !active && i >= 0; i = At(i).NextId)
                active = HtmlNode(i);
            if (active) added.Add(key);
            else if (!reset) removed.Add(key);
        }
        _windowKeys.Clear();
        return (added.ToArray(), removed.ToArray(), reset, frames);
    }

    private int _namedDocument = -1;
    private double _namedRevision = -1;
    private readonly Dictionary<string, List<int>> _secondaryNames = new(StringComparer.Ordinal);

    private bool DocumentId(int id) => Tag(id) == "object" ||
        Tag(id) == "img" && Attribute(id, "name") is { Length: > 0 };

    // Secondary documents never enter the main ID chains. Cache one document at
    // a time to avoid pinning a separate index for every detached parse result.
    private List<int>? SecondaryNames(int root, string key)
    {
        if (_namedDocument != root || _namedRevision != QueryRevision)
        {
            _secondaryNames.Clear();
            for (int i = FirstChild(root); i >= 0; i = NextWithin(root, i))
            {
                if (!NamedTag(i)) continue;
                string? name = Attribute(i, "name");
                Add(name, i);
                if (DocumentId(i) && Attribute(i, "id") is { } id && id != name) Add(id, i);
            }
            _namedDocument = root;
            _namedRevision = QueryRevision;
        }
        return _secondaryNames.GetValueOrDefault(key);

        void Add(string? name, int id)
        {
            if (string.IsNullOrEmpty(name)) return;
            if (!_secondaryNames.TryGetValue(name, out var ids)) _secondaryNames.Add(name, ids = []);
            ids.Add(id);
        }
    }

    // A single match is returned directly, including an iframe selected by
    // Window name. Groups are ordered only when duplicate keys actually occur.
    internal (int Single, int[]? Group) NamedNodes(int root, string key, bool window)
    {
        if (root != 0)
        {
            if (window || !_documents.ContainsKey(root) || ContentType(root) != "text/html") return (-1, null);
            var list = SecondaryNames(root, key);
            return list == null ? (-1, null) : list.Count == 1 ? (list[0], null) : (-1, list.ToArray());
        }
        int first = -1, frame = -1;
        List<int>? matches = null;
        int named = _namedElements?.GetValueOrDefault(key, -1) ?? -1;
        var duplicates = _duplicateNames?.GetValueOrDefault(key);
        if (duplicates != null)
        {
            foreach (int id in duplicates)
            {
                if (window && Tag(id) == "iframe")
                {
                    if (frame < 0 || Precedes(id, frame)) frame = id;
                }
                else Add(id);
            }
            if (frame >= 0) return (frame, null);
        }
        else if (named >= 0)
        {
            if (window && Tag(named) == "iframe") return (named, null);
            first = named;
        }
        for (int id = _ids.GetValueOrDefault(key, -1); id >= 0; id = At(id).NextId)
        {
            if (duplicates != null ? duplicates.Contains(id) : named == id) continue;
            if ((window || DocumentId(id)) && HtmlNode(id)) Add(id);
        }
        if (matches == null) return (first, null);
        matches.Sort(CompareTreeOrder);
        return (-1, matches.ToArray());

        void Add(int id)
        {
            if (first < 0) first = id;
            else (matches ??= [first]).Add(id);
        }
    }
}
