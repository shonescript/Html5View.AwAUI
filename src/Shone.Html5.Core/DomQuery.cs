using Jaunt;

namespace Shone.Html5;

internal sealed partial class CssCascade
{
    // The supports grammar takes a single complex selector. Unsupported
    // branches inside normally forgiving :is() / :where() count as unsupported.
    private static bool SupportsOrdinarySelector(ReadOnlySpan<char> selector)
    {
        selector = selector.Trim();
        if (selector.IsEmpty || selector.Length > 4096 || FindTopLevel(selector, ",") < selector.Length) return false;
        ulong rank = 0;
        try { return ParseSelector(selector, ref rank, out _, out _, out _, ScopeParent, supports: true) != null; }
        catch (CssComplexityLimitException) { return false; }
    }

    // Outside a nested style rule, & refers to the current scoping root.
    private static readonly Group ScopeParent = new([[new Part(null, [new("scope", ':', "")], true, false, false)]], 1UL << 32);

    private static bool ValidRelativeList(ReadOnlySpan<char> list)
    {
        while (!list.IsEmpty)
        {
            int comma = FindTopLevel(list, ",");
            if (list[..comma].Trim().IsEmpty || comma == list.Length - 1) return false;
            if (comma == list.Length) return true;
            list = list[(comma + 1)..];
        }
        return false;
    }

    private static bool SelectorIdentifierStart(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty) return false;
        if (text[0] == '-') text = text[1..];
        return !text.IsEmpty && (text[0] is '-' or '_' or >= '\u0080' || char.IsAsciiLetter(text[0]) ||
            text[0] == '\\' && text.Length > 1 && text[1] is not ('\n' or '\r' or '\f'));
    }

    // Reuse CSS parsing and right-to-left matching, not the stylesheet's matched nodes.
    internal sealed class Selector
    {
        private readonly List<Part[]> _groups = [];
        internal readonly string? Id;

        internal Selector(string selector)
        {
            var rest = selector.AsSpan();
            Require(rest.Length <= 4096);
            while (true)
            {
                int boundary = Boundary(rest, ",");
                ulong rank = 0;
                var part = rest[..boundary].Trim();
                var parts = ParseSelector(part, ref rank, out var id, out _, out _);
                // A valid pseudo-element has no corresponding DOM element.
                if (parts == null && part.Contains("::", StringComparison.Ordinal) && SupportsSelector(part))
                    parts = [];
                if (parts == null) throw new ArgumentException("Invalid or unsupported selector.");
                Require(_groups.Count < 64);
                _groups.Add(parts);
                if (boundary == rest.Length)
                {
                    if (_groups.Count == 1 && parts.Length == 1 && parts[0] is { Tag: null, Tests.Length: 1 }) Id = id;
                    break;
                }
                rest = rest[(boundary + 1)..];
            }
        }

        internal bool Test(DomTree tree, int id, ref int budget, int scope = 0)
        {
            foreach (var parts in _groups)
                if (parts.Length != 0 && Matches(tree, parts, id, ref budget, scope: scope)) return true;
            return false;
        }
    }
}

internal sealed partial class DomTree
{
    private readonly Dictionary<string, CssCascade.Selector> _selectors = new(StringComparer.Ordinal);

    // One lazy ordinal per queried element, validated against its current sibling
    // list. Walking in tree order is linear even for a long :nth-child list.
    private Dictionary<int, (int Parent, double Version, int Number)>? _ordinals;
    internal int ElementOrdinal(int id, ref int budget)
    {
        int parent = Parent(id);
        if (parent < 0) return 1;
        double version = ChildVersion(parent);
        _ordinals ??= [];
        int n = 0;
        for (int i = id; i >= 0; i = PreviousSibling(i))
        {
            if (--budget < 0) throw new CssCascade.CssComplexityLimitException();
            if (!IsElement(i)) continue;
            if (_ordinals.TryGetValue(i, out var entry) && entry.Parent == parent && entry.Version == version)
            {
                n += entry.Number;
                break;
            }
            n++;
        }
        _ordinals[id] = (parent, version, n);
        return n;
    }

    private CssCascade.Selector Compile(string selector)
    {
        if (_selectors.TryGetValue(selector, out var result)) return result;
        result = new(selector);
        if (_selectors.Count == 64) _selectors.Clear();
        return _selectors[selector] = result;
    }

    internal bool Matches(int id, string selector)
    {
        int budget = 1_048_576;
        return Compile(selector).Test(this, id, ref budget, id);
    }

    internal int ScopedId(int root, string key)
    {
        if (key.Length == 0) return -1;
        for (int i = FirstChild(root); i >= 0; i = NextWithin(root, i))
            if (Attribute(i, "id") == key) return i;
        return -1;
    }

    internal int QueryWithin(int root, string selector) => Select(root, selector, null);

    internal int Select(int root, string selector, List<JsValue>? matches)
    {
        var compiled = Compile(selector);
        if (matches == null && compiled.Id is { } key) return root == 0 ? ById(key) : ScopedId(root, key);
        int budget = 4_000_000;
        for (int i = FirstChild(root); i >= 0; i = NextWithin(root, i))
        {
            if (!IsElement(i) || !compiled.Test(this, i, ref budget, root)) continue;
            if (matches == null) return i;
            matches.Add(i);
        }
        return -1;
    }

    internal int Clone(int source, bool deep, List<(int Owner, int Root)>? roots = null) => CopyNode(source, deep, 0, roots);

    private int CopyNode(int source, bool deep, int depth, List<(int Owner, int Root)>? roots)
    {
        if (Tag(source) == "#document" || depth > MaxDepth) throw new InvalidOperationException("Unsupported document or clone depth.");
        ref var original = ref At(source);
        if (original.Tag == "#doctype")
        {
            var info = DoctypeInfo(source);
            return NewDoctype(info.Name, info.PublicId, info.SystemId);
        }
        int copy = Add(original.Tag, original.Text);
        At(copy).Svg = original.Svg;
        At(copy).CanStartScript = original.CanStartScript;
        At(copy).ForceAsync = original.ForceAsync;
        if (_qualified.TryGetValue(source,out var qualified)) _qualified[copy] = qualified;
        if (_attributeNamespaces.Count != 0 && original.Attributes is { } attributes)
            foreach (var attr in attributes) SetClonedNamespace(attr.Name);

        void SetClonedNamespace(string name)
        {
            if (_attributeNamespaces.TryGetValue((source,name),out var ns)) _attributeNamespaces[(copy,name)] = ns;
        }
        if (original.Attributes is { } attrs)
        {
            if (attrs.Length > MaxAttributes - _attributeCount) throw new InvalidOperationException("DOM attribute budget exceeded.");
            foreach (var attr in attrs) ReserveValues(attr.Value.Length);
            _attributeCount += attrs.Length;
            At(copy).Attributes = (Attr[])attrs.Clone();
            if (_inlineWheel?.Contains(source) == true) TrackInlineWheel(copy);
            At(copy).PendingResource = !original.Svg && original.Tag is "img" or "canvas" or "video";
        }
        if (HasShadow && ShadowRootOf(source) is >= 0 and var shadow && (ShadowFlags(shadow) & ShadowOptions.Clonable) != 0)
        {
            int root = AttachShadow(copy, ShadowFlags(shadow));
            roots?.Add((copy,root));
            if (deep) CopyChildren(shadow, root, depth, roots);
        }
        if (!deep) return copy;
        CopyChildren(source, copy, depth, roots);
        if (original.Tag == "template") CopyChildren(TemplateContent(source), TemplateContent(copy), depth, roots);
        return copy;
    }

    private void CopyChildren(int source, int copy, int depth, List<(int Owner, int Root)>? roots)
    {
        for (int i = FirstChild(source); i >= 0; i = NextSibling(i))
        {
            int child = CopyNode(i, true, depth + 1, roots);
            Move(child, copy);
        }
    }
}
