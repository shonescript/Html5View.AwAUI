using System.Numerics;

namespace Shone.Html5;

// A stylesheet snapshot. Only selectors and declarations are cached, never DOM matches:
// a class mutation or reparent is immediately visible on the next Compute for that node.
internal sealed partial class CssCascade
{
    private readonly DomTree _dom;
    private readonly Dictionary<string, List<Rule>> _ids = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Rule>> _classes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Rule>> _tags = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Rule>> _attributes = new(StringComparer.Ordinal);
    private readonly List<Rule> _universal = [];
    private readonly Dictionary<string, List<Rule>> _pseudoIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Rule>> _pseudoClasses = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Rule>> _pseudoTags = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Rule>> _pseudoAttributes = new(StringComparer.Ordinal);
    private readonly List<Rule> _pseudoUniversal = [];
    internal bool HasPseudoRules { get; private set; }
    private readonly HashSet<string> _ancestorAttributes = new(StringComparer.OrdinalIgnoreCase);
    private const string Whitespace = " \t\r\n\f";
    private const int MaxInlineLength = 65_536;
    private const ulong Important = 1UL << 63, Inline = 1UL << 62;

    private enum PseudoTarget : byte { None, Before, After, Invalid }
    private sealed record Rule(Part[] Parts, ulong Rank, Declaration[] Values, VariableBlock? Variables,
        PseudoTarget Target, string? Content, bool HasContent, bool ContentImportant);
    private sealed record Part(string? Tag, Test[] Tests, bool Direct, bool Adjacent);
    internal bool Structural { get; private set; }
    internal int AdjacentDepth { get; private set; }
    private readonly record struct Test(string Name, char Op, string Value, bool Negated = false);

    private readonly Func<int, BoxStyle> _containerStyleAt;

    internal CssCascade(DomTree dom) : this(dom, static _ => default) { }

    internal CssCascade(DomTree dom, Func<int, BoxStyle> containerStyleAt, string? scopedSheet = null)
    {
        _dom = dom;
        _containerStyleAt = containerStyleAt;
        string sheet = scopedSheet ?? dom.StyleText;
        Require(sheet.Length <= 2_097_152);
        ReadOnlySpan<char> css = WithoutComments(sheet);
        int order = 0;
        Span<Declaration> block = stackalloc Declaration[(int)Property.Count];
        ParseRules(css, block, ref order, false);
    }

    private void ParseRules(ReadOnlySpan<char> css, Span<Declaration> block, ref int order, bool inMedia)
    {
        while (!css.IsEmpty)
        {
            int open = FindTopLevel(css, "{;");
            if (open == css.Length) break;
            var selectors = css[..open].Trim();
            char boundary = css[open];
            css = css[(open + 1)..];
            if (boundary != '{') continue;
            int end = MatchingBrace(css);
            if (end < 0) break;
            var body = css[..end];
            css = css[(end + 1)..];
            if (selectors.IsEmpty) continue;
            if (selectors[0] == '@')
            {
                if (!inMedia)
                {
                    if (selectors.StartsWith("@media", StringComparison.OrdinalIgnoreCase)) ParseMedia(selectors, body, block, ref order);
                    else if (selectors.StartsWith("@container", StringComparison.OrdinalIgnoreCase)) ParseContainer(selectors, body, block, ref order);
                    else if (selectors.StartsWith("@keyframes", StringComparison.OrdinalIgnoreCase) &&
                        selectors.Length > 10 && char.IsWhiteSpace(selectors[10])) ParseKeyframes(selectors, body);
                }
                continue;
            }
            if (HasTopLevelBrace(body))
                ParseNested(selectors, body, block, ref order);
            else
                Emit(selectors, body, block, ref order);
        }
    }

    private void ParseNested(ReadOnlySpan<char> parents, ReadOnlySpan<char> body,
        Span<Declaration> buffer, ref int order)
    {
        // A nested rule with a parent selector list has non-trivial max-specificity
        // semantics; reject it instead of silently flattening it incorrectly.
        int parentComma = FindTopLevel(parents, ",");
        if (parentComma != parents.Length || parents.IsEmpty || parents[0] == '@') return;
        int runStart = 0;
        int cursor = 0;
        while (cursor < body.Length)
        {
            int boundary = FindTopLevel(body[cursor..], ";{}");
            int at = cursor + boundary;
            if (boundary == body.Length - cursor)
            {
                var tail = body[runStart..].Trim();
                if (!tail.IsEmpty) Emit(parents, tail, buffer, ref order);
                break;
            }
            char token = body[at];
            if (token == ';')
            {
                cursor = at + 1;
                continue;
            }
            if (token == '}') break;

            var declarations = body[runStart..at].Trim();
            if (!declarations.IsEmpty) Emit(parents, declarations, buffer, ref order);
            var nested = body[cursor..at].Trim();
            int close = MatchingBrace(body[(at + 1)..]);
            if (close < 0) return; // malformed child: do not consume following top-level rules
            var childBody = body.Slice(at + 1, close);
            if (!nested.IsEmpty && nested[0] != '@' && !HasTopLevelBrace(childBody))
            {
                int childStart = 0;
                while (childStart <= nested.Length)
                {
                    int comma = FindTopLevel(nested[childStart..], ",");
                    var child = nested.Slice(childStart, comma).Trim();
                    if (!child.IsEmpty && ExpandSelector(parents, child) is { } expanded)
                        Emit(expanded, childBody, buffer, ref order);
                    if (comma == nested.Length - childStart) break;
                    childStart += comma + 1;
                }
            }
            cursor = at + close + 2;
            runStart = cursor;
        }
    }

    private string? ExpandSelector(ReadOnlySpan<char> parent, ReadOnlySpan<char> child)
    {
        int amp = child.IndexOf('&');
        if (amp < 0) return parent.ToString() + " " + child.ToString();
        if (child[(amp + 1)..].Contains('&')) return null;
        // The supported subset is a single parent reference followed by a supported
        // descendant or child selector; unsupported pseudo/compound syntax is rejected
        // later by ParseSelector rather than broadening the match.
        return child[..amp].ToString() + parent.ToString() + child[(amp + 1)..].ToString();
    }

    private void Emit(ReadOnlySpan<char> selectors, ReadOnlySpan<char> declarations,
        Span<Declaration> buffer, ref int order)
    {
        int count = Prepare(declarations, buffer, out var variables);
        ReadContent(declarations, out bool hasContent, out string? content, out bool contentImportant);
        if (count == 0 && variables == null && !hasContent) return;
        var values = buffer[..count].ToArray();
        while (!selectors.IsEmpty)
        {
            int comma = FindTopLevel(selectors, ",");
            var selector = selectors[..comma].Trim();
            selectors = comma == selectors.Length ? default : selectors[(comma + 1)..];
            PseudoTarget target = StripPseudoTarget(ref selector);
            if (target == PseudoTarget.Invalid || target == PseudoTarget.None && count == 0 && variables == null) continue;
            Require(++order <= 32_768);
            Index(selector, (ulong)order, values, variables, target,
                target == PseudoTarget.None ? null : content, target != PseudoTarget.None && hasContent, contentImportant);
        }
    }

    private static PseudoTarget StripPseudoTarget(ref ReadOnlySpan<char> selector)
    {
        if (selector.EndsWith("::before", StringComparison.OrdinalIgnoreCase))
        {
            selector = selector[..^8].TrimEnd();
            return selector.Contains("::", StringComparison.Ordinal) ? PseudoTarget.Invalid : PseudoTarget.Before;
        }
        if (selector.EndsWith("::after", StringComparison.OrdinalIgnoreCase))
        {
            selector = selector[..^7].TrimEnd();
            return selector.Contains("::", StringComparison.Ordinal) ? PseudoTarget.Invalid : PseudoTarget.After;
        }
        return selector.Contains("::", StringComparison.Ordinal) ? PseudoTarget.Invalid : PseudoTarget.None;
    }

    private static bool HasTopLevelBrace(ReadOnlySpan<char> css) => FindTopLevel(css, "{") != css.Length;

    // Bracket/function-aware scanner shared by the bounded nesting pass. Quotes and
    // escapes protect punctuation in strings (including braces and commas).
    private static int FindTopLevel(ReadOnlySpan<char> css, ReadOnlySpan<char> separators)
    {
        int round = 0, square = 0;
        char quote = '\0';
        for (int i = 0; i < css.Length; i++)
        {
            char c = css[i];
            if (c == '\\') { i++; continue; }
            if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
            if (c is '\'' or '"') { quote = c; continue; }
            if (round == 0 && square == 0 && separators.Contains(c)) return i;
            if (c == '(') round++;
            else if (c == ')' && round > 0) round--;
            else if (c == '[') square++;
            else if (c == ']' && square > 0) square--;
        }
        return css.Length;
    }

    private static int MatchingBrace(ReadOnlySpan<char> css)
    {
        // A broken declaration (e.g. color:rgb( ) must not hide the rule boundary.
        // Balance braces independently of function/attribute delimiters, but keep
        // quoted and escaped braces literal. FindTopLevel still splits declarations.
        int depth = 1;
        char quote = '\0';
        for (int i = 0; i < css.Length; i++)
        {
            char c = css[i];
            if (c == '\\') { i++; continue; }
            if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
            if (c is '\'' or '"') { quote = c; continue; }
            if (c == '{') depth++;
            else if (c == '}' && --depth == 0) return i;
        }
        return -1;
    }

    internal bool AffectsDescendants(string attributeName) => _ancestorAttributes.Contains(attributeName);

    internal BoxStyle Compute(int id, BoxStyle inherited) => Compute(id, inherited, out _);

    internal BoxStyle Compute(int id, BoxStyle inherited, out bool variablesChanged)
    {
        variablesChanged = false;
        if (id == 0) return new() { Display = BoxDisplay.Block };
        string tag = _dom.Tag(id);
        if (tag is "#comment" or "#doctype") return new() { Display = BoxDisplay.None };
        if (tag == "#text") return new()
        {
            Display = BoxDisplay.Inline, Foreground = inherited.Foreground,
            FontSize = inherited.FontSize, LineHeight = inherited.LineHeight, LineScale = inherited.LineScale,
            Bold = inherited.Bold, FontStyle = inherited.FontStyle, Family = inherited.Family, WhiteSpace = inherited.WhiteSpace
        };
        Span<Declaration> winners = stackalloc Declaration[(int)Property.Count];
        winners.Clear();
        VariableWork work = default;
        int budget = 131_072;
        Match(_universal, id, winners, ref work, ref budget);
        if (_tags.TryGetValue(tag, out var rules)) Match(rules, id, winners, ref work, ref budget);
        if (_ids.Count != 0 && _dom.Attribute(id, "id") is { } key && _ids.TryGetValue(key, out rules))
            Match(rules, id, winners, ref work, ref budget);
        if (_classes.Count != 0 && _dom.Attribute(id, "class") is { } names)
        {
            var lookup = _classes.GetAlternateLookup<ReadOnlySpan<char>>();
            var classes = names.AsSpan();
            foreach (var range in classes.SplitAny(Whitespace))
                if (lookup.TryGetValue(classes[range], out rules)) Match(rules, id, winners, ref work, ref budget);
        }
        foreach (var (name, bucket) in _attributes)
            if (_dom.Attribute(id, name) != null) Match(bucket, id, winners, ref work, ref budget);
        if (_dom.Attribute(id, "style") is { Length: > 0 } inline)
        {
            Require(inline.Length <= MaxInlineLength);
            if (inline != _lastInline)
            {
                _inlineCount = Prepare(WithoutComments(inline), _inlineBuffer, out _inlineVariables, inline: true);
                _lastInline = inline;
            }
            Apply(_inlineBuffer.AsSpan(0, _inlineCount), Inline, winners);
            if (_inlineVariables != null) work.Add(_inlineVariables, Inline);
        }
        if (_environments != null || work.Defines || work.Deferred != null)
            variablesChanged = ResolveVariables(id, ref work, winners);
        if (tag is "table" or "td" or "th" or "tr" or "col" or "colgroup" or "thead" or "tbody" or "tfoot") TableHints(id, tag, winners);
        return Resolve(tag, _dom.Attribute(id, "hidden") != null, inherited, winners,
            tag is "ol" or "ul" or "li" ? _dom.Attribute(id, "type") : null,
            tag == "a" && _dom.Attribute(id, "href") != null);
    }

    // HTML presentational hints have lower priority than any author declaration, including auto.
    private void TableHints(int id, string tag, Span<Declaration> winners)
    {
        if (tag is "table" or "td" or "th" or "col" or "colgroup") Hint(winners, Property.Width, _dom.Attribute(id, "width"), true);
        if (tag is "table" or "td" or "th" or "tr") Hint(winners, Property.Height, _dom.Attribute(id, "height"), true);
        if (tag is not ("col" or "colgroup"))
        {
            Span<char> token = stackalloc char[32];
            if (winners[(int)Property.Background].Rank == 0 && _dom.Attribute(id, "bgcolor") is { Length: <= 32 } background)
            {
                int length = background.AsSpan().ToLowerInvariant(token);
                if (length > 0 && TryColor(token[..length], out var color)) Put(winners, Property.Background, 0, new() { Color = color });
            }
            if (tag != "table")
            {
                if (winners[(int)Property.Vertical].Rank == 0 && _dom.Attribute(id, "valign") is { } valign)
                {
                    int count = valign.AsSpan().ToLowerInvariant(token);
                    if (count > 0 && token[..count] is "top" or "middle" or "bottom" or "baseline")
                        ParseDeclaration("vertical-align", token[..count], 0, winners);
                }
                if (winners[(int)Property.Align].Rank == 0 && _dom.Attribute(id, "align") is { } align)
                {
                    int count = align.AsSpan().ToLowerInvariant(token);
                    if (count > 0 && token[..count] is "left" or "center" or "right" or "justify")
                        ParseDeclaration("text-align", token[..count], 0, winners);
                }
            }
        }
        if (tag == "table" && _dom.Attribute(id, "cellspacing") is { } gap)
        {
            Hint(winners, Property.SpacingX, gap, false);
            Hint(winners, Property.SpacingY, gap, false);
        }
        if (tag is "td" or "th")
        {
            if (winners[(int)Property.WhiteSpace].Rank == 0 && _dom.Attribute(id, "nowrap") != null)
                ParseDeclaration("white-space", "nowrap", 0, winners);
            int ancestor = _dom.Parent(id);
            while (ancestor > 0 && _dom.Tag(ancestor) != "table") ancestor = _dom.Parent(ancestor);
            if (ancestor > 0 && _dom.Attribute(ancestor, "cellpadding") is { } padding)
                for (var p = Property.PaddingTop; p <= Property.PaddingLeft; p++) Hint(winners, p, padding, false);
        }

        static void Hint(Span<Declaration> values, Property key, string? raw, bool percent)
        {
            if (raw == null || values[(int)key].Rank != 0) return;
            var s = raw.AsSpan().Trim();
            bool fraction = percent && s.EndsWith("%");
            if (!Number(fraction ? s[..^1] : s, out float n) || n < 0) return;
            Put(values, key, 0, new() { Unit = fraction ? Unit.Fraction : Unit.Px, Number = fraction ? n / 100 : n });
        }
    }

    // One reusable buffer handles both runs of identical inline styles and constantly
    // changing transforms, without retaining animation history or allocating per update.
    private readonly Declaration[] _inlineBuffer = new Declaration[(int)Property.Count];
    private int _inlineCount;
    private string? _lastInline;

    private void Match(List<Rule> rules, int id, Span<Declaration> winners, ref VariableWork work, ref int budget)
    {
        foreach (var rule in rules)
        {
            if (rule.Target != PseudoTarget.None || !MediaActive(rule.Rank) || !ContainerActive(rule.Rank, id)) continue;
            if (!Matches(_dom, rule.Parts, id, ref budget)) continue;
            Apply(rule.Values, rule.Rank, winners);
            if (rule.Variables != null) work.Add(rule.Variables, rule.Rank);
        }
    }

    private void Apply(ReadOnlySpan<Declaration> values, ulong rank, Span<Declaration> winners)
    {
        foreach (ref readonly var value in values)
        {
            ref var winner = ref winners[(int)value.Key];
            if (value.Key == Property.Grid)
            {
                _grid!.Apply((int)value.Number, rank, winner.Rank == 0);
                winner = value;
                continue;
            }
            ulong priority = (value.Rank & Important) | rank;
            if (priority >= winner.Rank)
            {
                winner = value;
                winner.Rank = priority;
            }
        }
    }

    // One bit per pending compound, rightmost first. Keep descendant alternatives
    // alive when a nearer ancestor matches but its own parent later fails a '>' test.
    private static bool Matches(DomTree dom, Part[] parts, int id, ref int budget, int start = 0)
    {
        uint active = 1u << start;
        while (active != 0 && dom.IsElement(id))
        {
            uint next = 0;
            for (; active != 0; active &= active - 1)
            {
                Require(--budget >= 0);
                int index = BitOperations.TrailingZeroCount(active);
                var part = parts[index];
                if (!part.Direct) next |= 1u << index;
                if (part.Tag != null && dom.Tag(id) != part.Tag) continue;
                if (!TestAttributes(dom, part.Tests, id, ref budget)) continue;
                if (index + 1 == parts.Length) return true;
                if (parts[index + 1].Adjacent)
                {
                    int previous = ElementSibling(dom, id, true, ref budget);
                    if (previous >= 0 && Matches(dom, parts, previous, ref budget, index + 1)) return true;
                }
                else next |= 1u << (index + 1);
            }
            active = next;
            if (active != 0) id = dom.Parent(id);
        }
        return false;
    }

    private static bool TestAttributes(DomTree dom, Test[] tests, int id, ref int budget)
    {
        foreach (var test in tests)
        {
            if (test.Op == ':')
            {
                bool matched = StructuralMatch(dom, id, test, ref budget);
                if (test.Negated ? matched : !matched) return false;
                continue;
            }
            if (dom.Attribute(id, test.Name) is not { } actual) return false;
            bool ok = test.Op switch
            {
                '?' => true,
                '=' => actual == test.Value,
                '~' => HasWord(actual, test.Value),
                '^' => actual.StartsWith(test.Value, StringComparison.Ordinal),
                '$' => actual.EndsWith(test.Value, StringComparison.Ordinal),
                '*' => actual.Contains(test.Value, StringComparison.Ordinal),
                '|' => actual == test.Value || (actual.StartsWith(test.Value, StringComparison.Ordinal) && actual[test.Value.Length] == '-'),
                _ => false
            };
            if (!ok) return false;
        }
        return true;
    }

    private static bool HasWord(ReadOnlySpan<char> words, string word)
    {
        foreach (var range in words.SplitAny(Whitespace))
            if (words[range].SequenceEqual(word)) return true;
        return false;
    }

    private void Index(ReadOnlySpan<char> selector, ulong rank, Declaration[] values, VariableBlock? variables,
        PseudoTarget target, string? content, bool hasContent, bool contentImportant)
    {
        var parts = ParseSelector(selector, ref rank, out string? id, out string? cls, out string? attribute);
        if (parts == null) return;
        if (target is PseudoTarget.Before or PseudoTarget.After)
        {
            rank += 1UL << 16;
            HasPseudoRules = true;
        }
        for (int i = 0; i < parts.Length; i++)
        {
            int first = i;
            while (first > 0 && parts[first].Adjacent) first--;
            AdjacentDepth = Math.Max(AdjacentDepth, i - first);
            foreach (var test in parts[i].Tests)
                if (test.Op == ':') Structural |= test.Name != "root";
                else if (i > 0) _ancestorAttributes.Add(test.Name);
        }
        var rule = new Rule(parts, rank, values, variables, target, content, hasContent, contentImportant);
        bool pseudo = target != PseudoTarget.None;
        if (id != null) Add(pseudo ? _pseudoIds : _ids, id, rule);
        else if (cls != null) Add(pseudo ? _pseudoClasses : _classes, cls, rule);
        else if (parts[0].Tag is { } tagKey) Add(pseudo ? _pseudoTags : _tags, tagKey, rule);
        else if (attribute != null)
        {
            var index = pseudo ? _pseudoAttributes : _attributes;
            Add(index, attribute, rule);
            Require(index.Count <= 256);
        }
        else (pseudo ? _pseudoUniversal : _universal).Add(rule);
    }

    private static Part[]? ParseSelector(ReadOnlySpan<char> selector, ref ulong rank,
        out string? id, out string? cls, out string? attribute)
    {
        id = cls = attribute = null;
        if (selector.IsEmpty) return null;
        var parts = new List<Part>();
        while (!selector.IsEmpty)
        {
            Require(parts.Count < 32);
            id = cls = attribute = null;
            int start = selector.Length;
            string? tag = null;
            if (!Take(ref selector, '*') && Identifier(ref selector) is { } type)
            {
                tag = type.ToLowerInvariant();
                rank += 1UL << 16;
            }
            var tests = new List<Test>();
            while (!selector.IsEmpty && selector[0] is '#' or '.' or '[' or ':')
            {
                Require(tests.Count < 32);
                char kind = selector[0];
                selector = selector[1..];
                rank += kind == '#' ? 1UL << 48 : 1UL << 32;
                if (kind == '[') selector = selector.TrimStart();
                if (Identifier(ref selector) is not { } name) return null;
                if (kind == ':')
                {
                    if (!ReadPseudo(name, ref selector, out var pseudo)) return null;
                    tests.Add(pseudo);
                }
                else if (kind == '#') tests.Add(new("id", '=', id = name));
                else if (kind == '.') tests.Add(new("class", '~', cls = name));
                else
                {
                    attribute = name.ToLowerInvariant();
                    if (!ReadAttribute(ref selector, attribute, out var test)) return null;
                    tests.Add(test);
                }
            }
            if (selector.Length == start) return null;
            bool space = !selector.IsEmpty && char.IsWhiteSpace(selector[0]);
            selector = selector.TrimStart();
            bool direct = selector.IsEmpty;
            bool adjacent = Take(ref selector, '+');
            if (!direct && (adjacent || Take(ref selector, '>')))
            {
                selector = selector.TrimStart();
                if (selector.IsEmpty) return null;
                direct = true;
            }
            if (!direct && !space) return null;
            parts.Add(new(tag, tests.ToArray(), direct, adjacent));
        }
        parts.Reverse();
        return parts.ToArray();
    }

    private static void Add(Dictionary<string, List<Rule>> index, string key, Rule rule)
    {
        if (!index.TryGetValue(key, out var rules)) index.Add(key, rules = []);
        rules.Add(rule);
    }

    private static bool ReadAttribute(ref ReadOnlySpan<char> s, string name, out Test test)
    {
        test = new(name, '?', "");
        s = s.TrimStart();
        if (Take(ref s, ']')) return true;
        char op = '=';
        if (!s.IsEmpty && s[0] is '~' or '^' or '$' or '*' or '|')
        {
            op = s[0];
            s = s[1..];
        }
        if (!Take(ref s, '=')) return false;
        s = s.TrimStart();
        if (s.IsEmpty) return false;
        string value;
        if (s[0] is '\'' or '"')
        {
            int count = s[1..].IndexOf(s[0]);
            if (count < 0) return false;
            value = s.Slice(1, count).ToString();
            s = s[(count + 2)..];
        }
        else if (Identifier(ref s) is { } token) value = token;
        else return false;
        if (value.Length == 0 && op is not ('=' or '|')) return false;
        test = new(name, op, value);
        s = s.TrimStart();
        return Take(ref s, ']');
    }

    private static string? Identifier(ref ReadOnlySpan<char> s)
    {
        int i = 0;
        while (i < s.Length && (char.IsAsciiLetterOrDigit(s[i]) || s[i] is '-' or '_' or >= '\u0080')) i++;
        if (i == 0) return null;
        var result = s[..i].ToString();
        s = s[i..];
        return result;
    }

    private static bool Take(ref ReadOnlySpan<char> s, char c)
    {
        if (s.IsEmpty || s[0] != c) return false;
        s = s[1..];
        return true;
    }

    private static void Require(bool withinLimit)
    {
        if (!withinLimit) throw new InvalidOperationException("CSS complexity limit exceeded.");
    }
}
