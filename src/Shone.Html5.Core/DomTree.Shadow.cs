using System.Text;

namespace Shone.Html5;

internal sealed partial class DomTree
{
    // A single feed card may compose several custom elements. Root count is
    // independent of nesting depth, which is limited by CheckAncestry.
    internal const int MaxShadowRoots = 1024;
    private readonly Dictionary<int,int> _shadowRoots = [], _shadowHosts = [];
    [Flags]
    internal enum ShadowOptions { None = 0, Closed = 1, DelegatesFocus = 2, Clonable = 4, Serializable = 8 }
    private readonly Dictionary<int, ShadowOptions> _shadowOptions = [];
    internal ShadowOptions ShadowFlags(int root) => _shadowOptions.GetValueOrDefault(root);
    private readonly Dictionary<int,int> _assigned = [], _slotFirst = [], _slotNext = [];
    private readonly Dictionary<int, Dictionary<string, int>> _slotsByName = [];
    private readonly HashSet<int> _dirtyAssignments = [], _dirtySlotNames = [];
    private readonly Dictionary<int, int> _slotTail = [];
    private readonly Dictionary<int, long> _slotVersions = [];
    internal event Action<int>? CompositionChanged;
    internal readonly List<(int Root, int Owner, string Mode)> DeclaredRoots = [];
    internal bool CanHostShadow(int id) => IsElement(id) && !IsSvg(id) &&
        (Tag(id).Contains('-') || Tag(id) is "article" or "aside" or "blockquote" or "body" or "div" or
         "footer" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "header" or "main" or "nav" or "p" or "section" or "span");
    internal bool HasShadow => _shadowRoots.Count != 0;
    internal bool IsShadowHost(int id) => _shadowRoots.ContainsKey(id);
    internal int ShadowRootOf(int id) => _shadowRoots.GetValueOrDefault(id, -1);
    internal int ShadowHost(int root) => _shadowHosts.GetValueOrDefault(root,-1);

    internal int AttachShadow(int host, ShadowOptions options = ShadowOptions.None)
    {
        if (!IsElement(host) || _shadowRoots.ContainsKey(host) || _shadowRoots.Count >= MaxShadowRoots)
            throw new InvalidOperationException("Invalid shadow host or shadow root limit exceeded.");
        int root = CreateFragment();
        _shadowRoots.Add(host,root);
        _shadowHosts.Add(root,host);
        _shadowOptions.Add(root,options);
        CompositionChanged?.Invoke(host);
        Changed?.Invoke(host,DomChange.Children,null);
        return root;
    }

    internal int ShadowScope(int id)
    {
        if (!HasShadow || !Exists(id) || At(id).Connected) return -1;
        while (Parent(id) >= 0) id = Parent(id);
        return _shadowHosts.ContainsKey(id) ? id : -1;
    }

    internal bool ComposedConnected(int id)
    {
        while (!Connected(id) && HasShadow && id >= 0) id = ShadowHost(ShadowScope(id));
        return Connected(id);
    }

    private void ValidateShadowInsertion(int parent,int child)
    {
        if (_shadowHosts.ContainsKey(child)) throw new InvalidOperationException("Cannot insert a shadow root.");
        CheckAncestry(parent,child);
    }

    private Dictionary<int, string>? _skippedShadowSheets;
    internal IEnumerable<string> SkippedShadowSheets => _skippedShadowSheets?.Values ?? Enumerable.Empty<string>();

    internal string ShadowStyles(int root)
    {
        var css = new StringBuilder();
        int bytes = 0;
        bool Admit(int owner, int cost)
        {
            if (cost <= MaxStyleSheetBytes - bytes)
            {
                bytes += cost;
                return true;
            }
            // Keep the first rejection per scope, without invoking script or
            // retaining CSS text during layout. CSSOM edits still use ScopeBytes.
            if ((_skippedShadowSheets ??= []).Count < 64 && !_skippedShadowSheets.ContainsKey(root))
                _skippedShadowSheets.Add(root, $"root={root} owner={owner} usedBytes={bytes} skippedBytes={cost}");
            return false;
        }
        for (int i=FirstChild(root); i>=0; i=NextWithin(root,i))
            if (Tag(i)=="style" && !IsSvg(i))
            {
                string sheet = EffectiveSheetText(i);
                int cost = SheetCost(i, sheet, _disabledSheets.Contains(i));
                if (cost == 0 || !Admit(i, cost + (css.Length == 0 ? 0 : 1))) continue;
                if (css.Length != 0) css.Append('\n');
                AppendSheet(css, i, sheet);
            }
        if (_adopted.TryGetValue(root, out var adopted) && Admit(root, ByteCount(adopted) + 1))
            css.Append('\n').Append(adopted);
        return css.ToString();
    }

    // A subtree can move between roots without changing connectedness. Track
    // both ends at link time, before any reader can inspect the new flat tree.
    private void ShadowChildrenChanged(int parent, int child)
    {
        if (IsShadowHost(parent)) InvalidateSlots(parent, names: false);
        int root = ShadowScope(parent);
        if (root < 0) return;
        bool slots = false, styles = false;
        for (int i = child; i >= 0 && !(slots && styles); i = NextWithin(child, i))
        {
            if (Tag(i) == "slot") slots = true;
            if (Tag(i) == "style" && !IsSvg(i)) styles = true;
        }
        if (slots) InvalidateSlots(ShadowHost(root), names: true);
        if (styles)
        {
            _scopeBytes.Remove(root);
            ScopeSheetsChanged?.Invoke(root);
        }
    }

    private void ShadowAttributeChanged(int id, string name)
    {
        if (name == "slot" && IsShadowHost(Parent(id))) InvalidateSlots(Parent(id), names: false);
        if (name == "name" && Tag(id) == "slot" && ShadowScope(id) is >= 0 and var root)
            InvalidateSlots(ShadowHost(root), names: true);
    }

    private void InvalidateSlots(int host, bool names)
    {
        if (names) _dirtySlotNames.Add(host);
        else if (!_slotsByName.ContainsKey(host) && !_dirtySlotNames.Contains(host)) return;
        _dirtyAssignments.Add(host);
        _slotVersions[host] = _slotVersions.GetValueOrDefault(host) + 1;
        CompositionChanged?.Invoke(host);
    }

    internal double SlotVersion(int host) => _slotVersions.GetValueOrDefault(host);

    internal bool HasAssignedChildren(int host)
    {
        Distribute();
        if (_slotsByName.TryGetValue(host, out var slots))
            foreach (int slot in slots.Values)
                if (_slotFirst.ContainsKey(slot)) return true;
        return false;
    }

    private void Distribute()
    {
        if (_dirtyAssignments.Count == 0) return;
        // Unlink every affected old chain first. A slot or a light child
        // may already belong to a different host in this same batch.
        foreach (int host in _dirtyAssignments)
        {
            if (!_slotsByName.TryGetValue(host, out var previous)) continue;
            foreach (int slot in previous.Values)
            {
                if (!_slotFirst.Remove(slot, out int child)) continue;
                while (child >= 0)
                {
                    _assigned.Remove(child);
                    if (!_slotNext.Remove(child, out int next)) break;
                    child = next;
                }
            }
        }
        foreach (int host in _dirtyAssignments)
        {
            if (_dirtySlotNames.Contains(host))
            {
                int root = ShadowRootOf(host);
                _slotsByName.Remove(host);
                Dictionary<string, int>? names = null;
                for (int i = FirstChild(root); i >= 0; i = NextWithin(root, i))
                    if (Tag(i) == "slot") (names ??= new(StringComparer.Ordinal)).TryAdd(Attribute(i, "name") ?? "", i);
                if (names != null) _slotsByName[host] = names;
            }
            if (!_slotsByName.TryGetValue(host, out var slots)) continue;
            _slotTail.Clear();
            for (int i=FirstChild(host); i>=0; i=NextSibling(i))
            {
                if (!IsElement(i) && Tag(i)!="#text") continue;
                if (!slots.TryGetValue(Attribute(i,"slot")??"",out int slot)) continue;
                _assigned[i]=slot;
                if (_slotTail.TryGetValue(slot,out int previous)) _slotNext[previous]=i;
                else _slotFirst[slot]=i;
                _slotTail[slot]=i;
                _slotNext[i]=-1;
            }
        }
        _dirtySlotNames.Clear();
        _dirtyAssignments.Clear();
    }

    internal int[] AssignedNodes(int slot)
    {
        Distribute();
        if (!_slotFirst.TryGetValue(slot, out int child)) return [];
        List<int> result = [];
        for (; child >= 0; child = _slotNext[child]) result.Add(child);
        return result.ToArray();
    }

    internal int AssignedSlot(int id)
    {
        Distribute();
        return _assigned.GetValueOrDefault(id,-1);
    }
    internal int FlatFirst(int id)
    {
        if (!HasShadow) return FirstChild(id);
        Distribute();
        if (_shadowRoots.TryGetValue(id,out int root)) return FirstChild(root);
        return _slotFirst.TryGetValue(id,out int child) ? child : FirstChild(id);
    }
    internal int FlatNext(int id)
    {
        if (!HasShadow) return NextSibling(id);
        Distribute();
        return _slotNext.TryGetValue(id, out int next) ? next : NextSibling(id);
    }
    internal int FlatParent(int id)
    {
        int parent=Parent(id);
        if (!HasShadow) return parent;
        if (AssignedSlot(id) is >=0 and var slot) return slot;
        return _shadowHosts.GetValueOrDefault(parent,parent);
    }
    internal bool InComposition(int id)
    {
        if (!HasShadow) return Connected(id);
        Distribute();
        for (int i=id; i>0; i=FlatParent(i))
        {
            int parent=Parent(i);
            if (_slotFirst.ContainsKey(parent) || _shadowRoots.ContainsKey(parent) && !_assigned.ContainsKey(i)) return false;
        }
        return ComposedConnected(id);
    }
}
