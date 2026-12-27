using System.Runtime.InteropServices;

namespace Shone.Html5;

public sealed partial class CssCascade
{
    // A single positive :is(), :where() or nesting reference constrains
    // the same node. Follow just one required path through the shared groups,
    // never a disjunction, negation, :has() anchor or filtered ordinal.
    private static Part[]? RequiredOption(Part subject)
    {
        foreach (ref readonly var test in subject.Tests.AsSpan())
            if (test is { Name: "", Op: ':' or '&', Negated: false, Nth: null,
                    Options.Alternatives: [{ Length: > 0 } option] })
                return option;
        return null;
    }

    // Each selector has one subject bucket. Pseudo-elements use the same matcher,
    // with separate indices so a content query never inspects the opposite side.
    private sealed class RuleIndex
    {
        public readonly Dictionary<string, RuleBucket> Ids = new(StringComparer.Ordinal);
        public readonly Dictionary<string, RuleBucket> Classes = new(StringComparer.Ordinal);
        public readonly Dictionary<string, RuleBucket> Tags = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, RuleBucket> Attributes = new(StringComparer.OrdinalIgnoreCase);
        public readonly RuleBucket Universal = new();
        public bool HasContent;

        public void Add(Part[] parts, ulong rank, Declaration[] values, VariableBlock? variables,
            ContentValue? content, bool hasContent, bool important, string? id, string? cls, string? attribute,
            Guard? guard, bool starting)
        {
            var subject = parts[0];
            // [id=x] and [class~=x] can use the same exact-token buckets as #x and .x.
            if (id == null) FindKey(subject, ref id, ref cls);
            bool simple = subject.Tests.Length == 0 || subject.Tests.Length == 1 && (id != null || cls != null);
            // Keep the full matcher for the wrapper and its combinators. The
            // inner key only rules out unrelated elements.
            for (var inner = subject; id == null && cls == null && RequiredOption(inner) is { } option;)
            {
                inner = option[0];
                FindKey(inner, ref id, ref cls);
            }
            var rule = new Rule(parts, rank, values, variables, content, hasContent ? (important ? Important | rank : rank) : 0,
                simple, id == null && cls == null && subject.Tag != null, guard, starting);
            HasContent |= hasContent;
            if (id != null) AddTo(Ids, id, rule);
            else if (cls != null) AddTo(Classes, cls, rule);
            else if (subject.Tag is { } tag) AddTo(Tags, tag, rule);
            else if (attribute != null)
            {
                AddTo(Attributes, attribute, rule);
                Require(Attributes.Count <= 256);
            }
            else Universal.Append(rule);
        }

        private static void FindKey(Part part, ref string? id, ref string? cls)
        {
            foreach (ref readonly var test in part.Tests.AsSpan())
            {
                if (test.Name == "id" && test.Op == '=') id = test.Value;
                if (test.Name == "class" && test.Op == '~') cls ??= test.Value;
            }
        }

        private static void AddTo(Dictionary<string, RuleBucket> index, string key, Rule rule)
        {
            if (!index.TryGetValue(key, out var rules)) index.Add(key, rules = new());
            rules.Append(rule);
        }
    }

    // Long lists such as all rules ending in "a" are often almost entirely
    // ancestor-dependent. Keep only the most recent mask's candidate list.
    // Each rule belongs to one bucket, so the extra references are bounded by
    // the rule count, independent of the number of DOM nodes or revisions.
    private sealed class RuleBucket : List<Rule>
    {
        private int _dependent;
        private Selection? _selection;
        public bool CanFilter => Count >= 16 && _dependent >= Count / 2;
        private sealed class Selection(int capacity)
        {
            public readonly Rule[] Rules = new Rule[capacity];
            public AncestorMask Mask;
            public int Count;
        }

        public void Append(Rule rule)
        {
            Add(rule);
            if (rule.Required != default) _dependent++;
        }

        public ReadOnlySpan<Rule> Filter(AncestorMask mask, ref int budget)
        {
            var selection = _selection;
            if (selection == null || selection.Mask != mask)
            {
                selection ??= _selection = new(Count);
                selection.Count = 0;
                selection.Mask = mask;
                foreach (var rule in this)
                    if (mask.Includes(rule.Required)) selection.Rules[selection.Count++] = rule;
            }
            // Charge the same number of candidate visits on a warm cache.
            budget -= Count - selection.Count;
            return selection.Rules.AsSpan(0, selection.Count);
        }
    }

    private sealed class Rule(Part[] parts, ulong rank, Declaration[] values, VariableBlock? variables,
        ContentValue? content, ulong contentRank, bool simple, bool tagBucket, Guard? guard, bool starting)
    {
        public readonly Part[] Parts = parts;
        public readonly ulong Rank = rank, ContentRank = contentRank;
        public readonly Declaration[] Values = values;
        public readonly VariableBlock? Variables = variables;
        public readonly ContentValue? Content = content;
        public readonly bool Simple = simple;
        public readonly Guard? Guard = guard;
        public readonly bool Starting = starting;
        public readonly bool TagBucket = tagBucket;
        public readonly AncestorMask Required = RequiredAncestors(parts);
        public readonly bool ShareAncestors = StaticAncestors(parts);
        public double Revision;
        public int Parent = -1;
        public bool Matched;
    }

    // Two 64-bit banks with independent bit positions. False positives merely
    // invoke the full selector matcher. A negative must be conclusive.
    private readonly record struct AncestorMask(ulong Low, ulong High)
    {
        public static AncestorMask All => new(ulong.MaxValue, ulong.MaxValue);
        public bool Includes(AncestorMask required) =>
            (Low & required.Low) == required.Low && (High & required.High) == required.High;
        public AncestorMask Add(ReadOnlySpan<char> name, char kind)
        {
            int hash = string.GetHashCode(name, kind == 't' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            hash ^= kind * 0x45d9f3b;
            return new(Low | 1UL << hash, High | 1UL << (hash >> 12));
        }
    }

    private static AncestorMask RequiredAncestors(Part[] parts)
    {
        AncestorMask mask = default;
        // In :is(.parent > *), .parent is still required even though the
        // outer subject has neither a class nor an explicit combinator.
        for (Part[]? path = parts; path != null; path = RequiredOption(path[0]))
        for (int i = 1; i < path.Length; ++i)
        {
            var part = path[i];
            // For A + B C, B is an ancestor of C but A is not. A selector
            // inside a functional pseudo-class can be optional or negated.
            if (part.Adjacent || IsHostPart(part)) continue;
            if (part.Tag != null) mask = mask.Add(part.Tag, 't');
            foreach (ref readonly var test in part.Tests.AsSpan())
            {
                if (test.Op == '=' && test.Name == "id") mask = mask.Add(test.Value, '#');
                if (test.Op == '~' && test.Name == "class") mask = mask.Add(test.Value, '.');
            }
        }
        return mask;
    }

    // Consecutive siblings can share just the left-hand selector match. Never
    // retain computed styles or variable environments, and never cache state,
    // :has(), nested selectors, or a subject's own sibling combinator.
    private static bool StaticAncestors(Part[] parts)
    {
        if (parts.Length < 2 || parts[1].Adjacent) return false;
        for (int i = 1; i < parts.Length; ++i)
            foreach (ref readonly var test in parts[i].Tests.AsSpan())
                if (test.Options != null || test.Op is ':' or '@' or 'S') return false;
        return true;
    }

    private struct AncestorEntry
    {
        public double Revision;
        public int Id;
        public AncestorMask Mask;
    }
    private AncestorEntry[]? _ancestorCache;
    private const int CacheSlots = 256;

    private AncestorMask Ancestors(int parent, double revision)
    {
        if (parent <= 0) return default;
        var cache = _ancestorCache ??= new AncestorEntry[CacheSlots];
        ref readonly var first = ref cache[parent % CacheSlots];
        if (first.Id == parent && first.Revision == revision) return first.Mask;
        Span<int> path = stackalloc int[64];
        int count = 0;
        AncestorMask mask = default;
        for (int id = parent; id > 0 && _dom.IsElement(id); id = _dom.Parent(id))
        {
            ref readonly var entry = ref cache[id % CacheSlots];
            if (entry.Id == id && entry.Revision == revision) { mask = entry.Mask; break; }
            if (count == path.Length) return AncestorMask.All;
            path[count++] = id;
        }
        while (count != 0)
        {
            int id = path[--count];
            var tag = _dom.Tag(id);
            if (tag.Length > 256 || _dom.ExactCase(id)) mask = AncestorMask.All;
            if (mask != AncestorMask.All)
            {
                mask = mask.Add(tag, 't');
                if (_dom.Attribute(id, "id") is { } key)
                    mask = key.Length > 4096 ? AncestorMask.All : mask.Add(key, '#');
                if (_dom.Attribute(id, "class") is { } names)
                {
                    if (names.Length > 4096) mask = AncestorMask.All;
                    else
                    {
                        var classes = names.AsSpan();
                        foreach (var range in classes.SplitAny(Whitespace))
                            if (!classes[range].IsEmpty) mask = mask.Add(classes[range], '.');
                    }
                }
            }
            cache[id % CacheSlots] = new() { Id = id, Revision = revision, Mask = mask };
        }
        return mask;
    }

    private struct MatchState
    {
        public int Id, Parent, Budget;
        public double Revision;
        public bool Starting, MaskReady;
        public AncestorMask Mask;
        public ContentValue? Content;
        public ulong WinningRank;
    }

    private string? MatchIndex(RuleIndex index, int id, string tag, Span<Declaration> winners,
        ref VariableWork work, int budget, bool starting) =>
        MatchIndex(index, id, tag, winners, ref work, budget, starting, out _);

    private string? MatchIndex(RuleIndex index, int id, string tag, Span<Declaration> winners,
        ref VariableWork work, int budget, bool starting, out bool contentSet)
    {
        MatchState state = new()
        {
            Id = id, Parent = _dom.Parent(id), Budget = budget, Starting = starting, Revision = _dom.QueryRevision
        };
        if (index.Universal.Count != 0) Match(index.Universal, winners, ref work, ref state);
        if (index.Tags.TryGetValue(tag, out var rules)) Match(rules, winners, ref work, ref state);
        int attributes = _dom.AttributeCount(id);
        if (attributes == 0) { contentSet = state.WinningRank != 0; return state.Content?.Resolve(_dom, id); }
        if (index.Ids.Count != 0 && _dom.Attribute(id, "id") is { } key && index.Ids.TryGetValue(key, out rules))
            Match(rules, winners, ref work, ref state);
        if (index.Classes.Count != 0 && _dom.Attribute(id, "class") is { Length: > 0 } names)
        {
            var lookup = index.Classes.GetAlternateLookup<ReadOnlySpan<char>>();
            var classes = names.AsSpan();
            foreach (var range in classes.SplitAny(Whitespace))
            {
                if (state.Budget <= 0) break;
                var name = classes[range];
                if (!name.IsEmpty && lookup.TryGetValue(name, out rules)) Match(rules, winners, ref work, ref state);
            }
        }
        if (index.Attributes.Count != 0)
            for (int i = 0; i < attributes && state.Budget > 0; i++)
                if (index.Attributes.TryGetValue(_dom.AttributeName(id, i), out rules))
                    Match(rules, winners, ref work, ref state);
        contentSet = state.WinningRank != 0;
        return state.Content?.Resolve(_dom, id);
    }

    private AncestorMask MaskFor(ref MatchState state)
    {
        if (!state.MaskReady)
        {
            state.Mask = Ancestors(state.Parent, state.Revision);
            state.MaskReady = true;
        }
        return state.Mask;
    }

    private void Match(RuleBucket rules, Span<Declaration> winners, ref VariableWork work, ref MatchState state)
    {
        bool filter = rules.CanFilter && state.Budget >= rules.Count;
        ReadOnlySpan<Rule> candidates = filter ? rules.Filter(MaskFor(ref state), ref state.Budget) :
            CollectionsMarshal.AsSpan(rules);
        foreach (var rule in candidates)
        {
            if (--state.Budget < 0) break;
            if (winners.IsEmpty && rule.ContentRank == 0) continue;
            if (!state.Starting && rule.Starting) continue;
            if (!filter && rule.Required != default && !MaskFor(ref state).Includes(rule.Required)) continue;
            if (!RuleContext(rule.Guard, state.Id, ref state.Budget, out int scope, out int proximity)) continue;
            if (scope == 0 ? !SubjectMatches(rule, ref state) :
                !Matches(_dom, rule.Parts, state.Id, ref state.Budget, host: _host, scope: scope)) continue;
            ulong rank = RulePriority(rule.Rank, rule.Guard, proximity);
            if (!winners.IsEmpty)
            {
                Apply(rule.Values, rank, winners);
                if (rule.Variables != null) work.Add(rule.Variables, rank);
            }
            if (rule.ContentRank != 0 && Priority(rule.ContentRank, rank) > state.WinningRank)
            {
                state.WinningRank = Priority(rule.ContentRank, rank);
                state.Content = rule.Content;
            }
        }
    }

    private bool SubjectMatches(Rule rule, ref MatchState state)
    {
        var parts = rule.Parts;
        // The bucket already checked the subject for the common *, tag, #id
        // and .class cases. Retain the general matcher for complex subject tests.
        if (!rule.Simple || _host >= 0 || parts.Length > 1 && parts[1].Adjacent)
            return Matches(_dom, parts, state.Id, ref state.Budget, host: _host);
        if (parts[0].Tag is { } tag && (!rule.TagBucket || _dom.ExactCase(state.Id)) &&
            !_dom.MatchesType(state.Id, tag)) return false;
        if (parts.Length == 1) return true;
        if (state.Parent <= 0) return false;
        if (rule.ShareAncestors && rule.Parent == state.Parent && rule.Revision == state.Revision)
            return rule.Matched;
        bool matched = Matches(_dom, parts, state.Parent, ref state.Budget, start: 1);
        if (rule.ShareAncestors && state.Budget > 0)
        {
            rule.Parent = state.Parent;
            rule.Revision = state.Revision;
            rule.Matched = matched;
        }
        return matched;
    }
}
