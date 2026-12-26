namespace Shone.Html5;

internal sealed partial class CssCascade
{
    // A named layer keeps its first position even if a later sheet reopens it.
    // Order children before the implicit final sublayer of their parent.
    private sealed class Layer
    {
        internal readonly Dictionary<string, Layer> Children = new(StringComparer.Ordinal);
        internal int Order;
        internal void Number(ref int order)
        {
            foreach (var child in Children.Values) child.Number(ref order);
            Order = ++order;
        }
    }

    private Layer? _layerRoot;
    private int _layerCount;

    private Layer? ReadLayer(ReadOnlySpan<char> name)
    {
        var node = _guard?.CurrentLayer ?? (_layerRoot ??= new());
        int depth = 0;
        do
        {
            string key;
            if (name.IsEmpty && depth == 0) key = "\0" + _layerCount;
            else if (!SelectorIdentifierStart(name) || Identifier(ref name) is not { } word ||
                word.ToLowerInvariant() is "revert" or "revert-layer" or "initial" or "inherit" or "unset") return null;
            else key = word;
            if (++depth > 16) return null;
            if (!node.Children.TryGetValue(key, out var child))
            {
                if (_layerCount >= 510) return null;
                node.Children.Add(key, child = new());
                _layerCount++;
            }
            node = child;
            if (name.IsEmpty) return node;
        }
        while (Take(ref name, '.') && !name.IsEmpty);
        return null;
    }

    private void ReadLayerStatement(ReadOnlySpan<char> header)
    {
        if (header.Length is <= 7 or > 4096 || !header.StartsWith("@layer", StringComparison.OrdinalIgnoreCase) ||
            !Whitespace.Contains(header[6])) return;
        var list = header[7..].Trim();
        while (!list.IsEmpty)
        {
            int comma = FindTopLevel(list, ",");
            var name = list[..comma].Trim();
            if (name.IsEmpty || ReadLayer(name) == null || comma == list.Length) return;
            list = list[(comma + 1)..];
        }
    }

    private sealed record ScopeLimit(Group? Start, Group? End, ScopeLimit? Outer);

    private ScopeLimit? ReadScope(ReadOnlySpan<char> text, Group? parent)
    {
        Group? start = null, end = null;
        if (text.StartsWith('(') && (start = ReadScopeGroup(ref text, parent)) == null) return null;
        if (!text.IsEmpty)
        {
            if (!text.StartsWith("to", StringComparison.OrdinalIgnoreCase)) return null;
            text = text[2..].TrimStart();
            if ((end = ReadScopeGroup(ref text, parent)) == null || !text.IsEmpty) return null;
        }
        return new(start, end, _guard?.CurrentScope);
    }

    private Group? ReadScopeGroup(ref ReadOnlySpan<char> text, Group? parent)
    {
        if (!Take(ref text, '(')) return null;
        int close = FindTopLevel(text, ")");
        if (close == text.Length) return null;
        var group = CompileGroup(text[..close].Trim(), parent, 0, strict: true);
        text = text[(close + 1)..].TrimStart();
        if (group.Alternatives.Length == 0) return null;
        foreach (var parts in group.Alternatives) RegisterDependencies(parts, true);
        return group;
    }

    private bool ScopeRoot(ScopeLimit limit, int id, ref int budget, out int root, out int distance)
    {
        int outer = 0;
        root = distance = 0;
        if (limit.Outer != null && !ScopeRoot(limit.Outer, id, ref budget, out outer, out _)) return false;
        for (int node = id; _dom.IsElement(node) && --budget >= 0; node = _dom.Parent(node), distance++)
        {
            bool match = limit.Start == null ? node == outer || !_dom.IsElement(_dom.Parent(node)) :
                MatchesAny(_dom, limit.Start, node, outer, ref budget);
            if (match)
            {
                root = node;
                if (limit.End != null)
                    for (int child = id; child != node; child = _dom.Parent(child))
                        if (--budget < 0 || MatchesAny(_dom, limit.End, child, node, ref budget)) return false;
                return true;
            }
            if (node == outer) break;
        }
        return false;
    }

    // Parsing uses wide independent specificity counters. Pack them once for
    // comparison with layer order, scope proximity and bounded source order.
    private const ulong LayerMask = 511UL << 51, OuterPart = 1UL << 60;
    private static ulong RulePriority(ulong rank, Guard? guard, int proximity)
    {
        ulong layer = (ulong)(guard?.CurrentLayer?.Order ?? 511);
        return (layer << 51) | (Math.Min(511UL, rank >> 48) << 42) |
            (Math.Min(511UL, (rank >> 32) & 65535) << 33) | (Math.Min(511UL, (rank >> 16) & 65535) << 24) |
            ((ulong)(uint)proximity << 16) | (rank & 65535);
    }

    private bool RuleContext(Guard? guard, int id, ref int budget, out int root, out int proximity)
    {
        root = proximity = 0;
        if (guard == null) return true;
        if (!ConditionsMatch(guard, id)) return false;
        if (guard.CurrentScope == null) return true;
        if (!ScopeRoot(guard.CurrentScope, id, ref budget, out root, out int distance)) return false;
        proximity = Math.Max(1, 255 - distance);
        return true;
    }
}
