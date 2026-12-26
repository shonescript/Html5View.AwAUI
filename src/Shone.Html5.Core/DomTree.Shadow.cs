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
    private bool _slotsDirty;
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
        _slotsDirty = true;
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

    internal string ShadowStyles(int root)
    {
        var css = new StringBuilder();
        for (int i=FirstChild(root); i>=0; i=NextWithin(root,i))
            if (Tag(i)=="style" && !IsSvg(i))
            {
                if (css.Length != 0) css.Append('\n');
                AppendSheet(css, i, TextContent(i));
                if (css.Length>1048576) throw new InvalidOperationException("Shadow stylesheet budget exceeded.");
            }
        return FinishStyleText(css, root);
    }

    internal void InvalidateSlots() => _slotsDirty = true;

    private void Distribute()
    {
        if (!_slotsDirty) return;
        _assigned.Clear();
        _slotFirst.Clear();
        _slotNext.Clear();
        Dictionary<string,int> slots = new(StringComparer.Ordinal);
        Dictionary<int,int> last = [];
        foreach (var (host,root) in _shadowRoots)
        {
            slots.Clear();
            for (int i=FirstChild(root); i>=0; i=NextWithin(root,i))
                if (Tag(i)=="slot") slots.TryAdd(Attribute(i,"name")??"",i);
            for (int i=FirstChild(host); i>=0; i=NextSibling(i))
            {
                if (!IsElement(i) && Tag(i)!="#text") continue;
                if (!slots.TryGetValue(Attribute(i,"slot")??"",out int slot)) continue;
                _assigned[i]=slot;
                if (last.TryGetValue(slot,out int previous)) _slotNext[previous]=i;
                else _slotFirst[slot]=i;
                last[slot]=i;
                _slotNext[i]=-1;
            }
        }
        _slotsDirty = false;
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
    internal int FlatNext(int id) => HasShadow && _slotNext.TryGetValue(id,out int next) ? next : NextSibling(id);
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
