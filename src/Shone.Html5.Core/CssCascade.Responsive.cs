namespace Shone.Html5;

internal sealed partial class CssCascade
{
    private sealed class Condition(MediaQuery query)
    {
        internal readonly MediaQuery Query = query;
        internal bool Active;
    }
    private List<Condition>? _conditions;
    private Dictionary<int, Condition>? _conditionalRules;
    private Dictionary<int, ContainerQuery>? _containerRules;

    // Low 16 bits are the source order (bounded to 32,768). Specificity and
    // importance never participate in selecting the containing media block.
    private bool MediaActive(ulong rank) => _conditionalRules == null ||
        !_conditionalRules.TryGetValue((ushort)rank, out var condition) || condition.Active;

    private bool ContainerActive(ulong rank, int id)
    {
        if (_containerRules == null || !_containerRules.TryGetValue((ushort)rank, out var query)) return true;
        for (int ancestor = _dom.Parent(id); ancestor > 0; ancestor = _dom.Parent(ancestor))
        {
            var style = _containerStyleAt(ancestor);
            if (!style.ContainerInline) continue;
            // This slice only treats a direct px width with no intrinsic clamp or edges as definite.
            // The first eligible container owns the query, even when its width is unsupported.
            int parent = _dom.Parent(ancestor);
            var parentStyle = parent > 0 ? _containerStyleAt(parent) : default;
            if (style.Display != BoxDisplay.Block || style.Flow != null ||
                parentStyle.Display is BoxDisplay.Flex or BoxDisplay.InlineFlex or BoxDisplay.Grid or BoxDisplay.InlineGrid ||
                style.WidthSize.Unit != SizeUnit.Pixels || style.MinWidthSize.Unit != SizeUnit.Auto ||
                style.MaxWidthSize.Unit != SizeUnit.Auto || style.PaddingLeft != 0 || style.PaddingRight != 0)
                return false;
            return query.Matches(style.WidthSize.Value);
        }
        return false;
    }

    private void ParseContainer(ReadOnlySpan<char> header, ReadOnlySpan<char> body,
        Span<Declaration> block, ref int order)
    {
        const string atRule = "@container";
        if (header.Length <= atRule.Length || !header.StartsWith(atRule, StringComparison.OrdinalIgnoreCase) ||
            !char.IsWhiteSpace(header[atRule.Length])) return;
        Require((_containerRules?.Count ?? 0) < 1024 && header.Length <= 4096);
        var query = ContainerQuery.Parse(header[atRule.Length..]);
        int previous = order;
        ParseRules(body, block, ref order, true);
        for (int i = previous + 1; i <= order; i++) (_containerRules ??= []).Add(i, query);
    }

    private void ParseMedia(ReadOnlySpan<char> header, ReadOnlySpan<char> body, Span<Declaration> block, ref int order)
    {
        if (header.Length <= 6 || !header.StartsWith("@media", StringComparison.OrdinalIgnoreCase) ||
            !(char.IsWhiteSpace(header[6]) || header[6] == '(')) return;
        Require((_conditions?.Count ?? 0) < 1024 && header.Length <= 4096);
        var condition = new Condition(MediaQuery.Parse(header[6..].Trim().ToString()));
        (_conditions ??= []).Add(condition);
        int previous = order;
        ParseRules(body, block, ref order, true);
        for (int i = previous + 1; i <= order; i++) (_conditionalRules ??= []).Add(i, condition);
    }

    internal bool UpdateMedia(MediaViewport viewport)
    {
        bool changed = _hasBorder && viewport.Dpr != _dpr;
        _dpr = viewport.Dpr;
        if (_conditions == null) return changed;
        foreach (var condition in _conditions)
        {
            bool active = condition.Query.Matches(viewport);
            changed |= condition.Active != active;
            condition.Active = active;
        }
        return changed;
    }

    private static bool ReadPseudo(string name, ref ReadOnlySpan<char> selector, out Test test)
    {
        test = default;
        name = name.ToLowerInvariant();
        if (name == "not")
        {
            if (!Take(ref selector, '(')) return false;
            int depth = 1, end = -1;
            for (int i = 0; i < selector.Length; i++)
            {
                if (selector[i] == '(') depth++;
                else if (selector[i] == ')' && --depth == 0) { end = i; break; }
            }
            if (end < 0) return false;
            var inner = selector[..end].Trim();
            selector = selector[(end + 1)..];
            if (inner.IsEmpty || inner.ContainsAny("#.[>+~,")) return false;
            string innerName = "";
            string innerValue = "";
            if (inner[0] == ':')
            {
                inner = inner[1..];
                int open = inner.IndexOf('(');
                innerName = (open < 0 ? inner : inner[..open]).ToString().ToLowerInvariant();
                if (innerName == "nth-child" && open >= 0 && inner[^1] == ')')
                    innerValue = inner[(open + 1)..^1].Trim().ToString().ToLowerInvariant();
                else if (open >= 0 || innerName is not ("root" or "first-child" or "last-child" or "only-child" or "empty")) return false;
                if (innerName == "nth-child" && innerValue is not ("odd" or "even") && !int.TryParse(innerValue, out _)) return false;
            }
            else return false;
            test = new(innerName, ':', innerValue, true);
            return true;
        }
        string value = "";
        if (name == "nth-child")
        {
            if (!Take(ref selector, '(')) return false;
            int end = selector.IndexOf(')');
            if (end is < 1 or > 32) return false;
            value = selector[..end].Trim().ToString().ToLowerInvariant();
            if (value is not ("odd" or "even") && !int.TryParse(value, out _)) return false;
            selector = selector[(end + 1)..];
        }
        else if (name is not ("root" or "first-child" or "last-child" or "only-child" or "empty")) return false;
        test = new(name, ':', value);
        return true;
    }

    private static int ElementSibling(DomTree dom, int id, bool previous, ref int budget)
    {
        while ((id = previous ? dom.PreviousSibling(id) : dom.NextSibling(id)) >= 0)
        {
            Require(--budget >= 0);
            if (dom.IsElement(id)) return id;
        }
        return -1;
    }

    private static bool StructuralMatch(DomTree dom, int id, Test test, ref int budget)
    {
        switch (test.Name)
        {
            case "root": return dom.Parent(id) == 0;
            case "first-child": return ElementSibling(dom, id, true, ref budget) < 0;
            case "last-child": return ElementSibling(dom, id, false, ref budget) < 0;
            case "only-child": return ElementSibling(dom, id, true, ref budget) < 0 && ElementSibling(dom, id, false, ref budget) < 0;
            case "empty":
                for (int c = dom.FirstChild(id); c >= 0; c = dom.NextSibling(c))
                {
                    Require(--budget >= 0);
                    if (dom.IsElement(c) || dom.Tag(c) == "#text" && dom.TextContent(c).Length != 0) return false;
                }
                return true;
            default:
                int ordinal = dom.ElementOrdinal(id, ref budget);
                return test.Value switch
                {
                    "odd" => (ordinal & 1) != 0,
                    "even" => (ordinal & 1) == 0,
                    _ => int.TryParse(test.Value, out int expected) && ordinal == expected
                };
        }
    }
}
