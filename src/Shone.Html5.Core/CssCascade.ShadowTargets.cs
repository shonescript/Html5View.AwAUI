namespace Shone.Html5;

internal sealed partial class CssCascade
{
    // Match in the sheet's tree, but compile in the styled element's cascade:
    // numeric indices for fonts, images, options and grids are snapshot-local.
    private sealed record BoundaryRule(Part[] Origin, Part[]? Assigned, string[]? Names,
        VariableBlock Block, ulong Rank, Guard? Guard, bool Starting);
    private List<BoundaryRule>? _partRules, _slotRules;
    internal bool HasPartRules => _partRules != null;
    internal Func<int, CssCascade>? CascadeForElement { get; set; }

    private void AddBoundaryRule(PseudoTarget target, string argument, ReadOnlySpan<char> selector,
        Group? parent, ulong rank, VariableBlock block)
    {
        bool slot = target == PseudoTarget.Slotted;
        if (slot && _host < 0) return;
        var origin = ParseSelector(selector, ref rank, out _, out _, out _, parent);
        if (origin == null) return;
        rank = AddSpecificity(rank, 1UL << 16);
        Part[]? assigned = null;
        if (slot)
        {
            assigned = ParseSelector(argument, ref rank, out _, out _, out _);
            if (assigned is not { Length: 1 }) return;
            RegisterDependencies(assigned, false);
        }
        RegisterDependencies(origin, true);
        var rules = slot ? (_slotRules ??= []) : (_partRules ??= []);
        Require(rules.Count < 4096);
        rules.Add(new(origin, assigned, slot ? null : argument.Split(' '), block, rank, _guard, _readingStart));
    }

    private void ApplyBoundaryRules(int id, ref VariableWork work, ref int budget, bool starting)
    {
        if (CascadeForElement == null) return;
        int slot = _dom.AssignedSlot(id);
        if (slot >= 0)
        {
            var inner = CascadeForElement(slot);
            if (inner._slotRules is { } slots)
                inner.MatchBoundary(slots, slot, id, null, ref work, ref budget, starting);
        }
        if (_host < 0 || _dom.Attribute(id, "part") is not { Length: > 0 and <= 4096 } names) return;
        for (int host = _host, depth = 0; host > 0 && depth < 32 && budget > 0; depth++)
        {
            var outer = CascadeForElement(host);
            if (outer._partRules is { } parts)
                outer.MatchBoundary(parts, host, id, names, ref work, ref budget, starting);
            if (outer._host <= 0 || _dom.Attribute(host, "exportparts") is not { Length: > 0 and <= 4096 } map) break;
            var forwarded = new System.Text.StringBuilder();
            foreach (var range in map.AsSpan().Split(','))
            {
                var entry = map.AsSpan(range).Trim();
                int colon = entry.IndexOf(':');
                var source = colon < 0 ? entry : entry[..colon].TrimEnd();
                if (source.IsEmpty || !HasWord(names, source.ToString())) continue;
                var exported = colon < 0 ? entry : entry[(colon + 1)..].TrimStart();
                if (!exported.IsEmpty && !exported.ContainsAny(Whitespace)) forwarded.Append(exported).Append(' ');
            }
            if (forwarded.Length == 0) break;
            names = forwarded.ToString();
            host = outer._host;
        }
    }

    private void MatchBoundary(List<BoundaryRule> rules, int origin, int id, string? names,
        ref VariableWork work, ref int budget, bool starting)
    {
        foreach (var rule in rules)
        {
            if (--budget < 0) return;
            if (rule.Starting && !starting) continue;
            if (rule.Assigned != null)
            {
                if (!Matches(_dom, rule.Assigned, id, ref budget)) continue;
            }
            else
            {
                bool exposed = true;
                foreach (string part in rule.Names!)
                    if (!HasWord(names!, part)) { exposed = false; break; }
                if (!exposed) continue;
            }
            if (!RuleContext(rule.Guard, origin, ref budget, out int root, out int proximity) ||
                !Matches(_dom, rule.Origin, origin, ref budget, host: _host, scope: root)) continue;
            work.Add(rule.Block, RulePriority(rule.Rank, rule.Guard, proximity) | (rule.Assigned != null ? Inner : OuterPart));
        }
    }
}
