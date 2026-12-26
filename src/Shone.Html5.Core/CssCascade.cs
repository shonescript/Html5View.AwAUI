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
    private const int MaxSheetLength = 2_097_152;
    private const ulong Important = 1UL << 63, Inline = 1UL << 62;
    // Reserve a bit above specificity for encapsulation. A host declaration
    // loses to outer author declarations, except when both are important.
    private const ulong Inner = 1UL << 61;
    private static ulong Priority(ulong declaration, ulong rank)
    {
        ulong important = declaration & Important;
        if (important != 0) return important | ((rank & Inner) != 0 ? Inline | rank : rank);
        return (rank & Inner) == 0 ? rank | Inner : rank & ~Inner;
    }

    private sealed record HostRule(Part[] Parts, ulong Rank, VariableBlock Block);
    private List<HostRule>? _hostRules;
    private readonly int _host;
    internal CssCascade? HostScope { get; set; }
    internal CssVariableEnvironment? HostVariables { get; set; }

    private enum PseudoTarget : byte { None, Before, After, Invalid }
    private sealed record Rule(Part[] Parts, ulong Rank, Declaration[] Values, VariableBlock? Variables,
        PseudoTarget Target, string? Content, bool HasContent, bool ContentImportant);
    private sealed record Part(string? Tag, Test[] Tests, bool Direct, bool Adjacent, bool General);
    internal bool Relational { get; private set; }
    private static readonly Group Anchor = new([], 0);
    internal bool Structural { get; private set; }
    internal int AdjacentDepth { get; private set; }
    private readonly record struct Test(string Name, char Op, string Value, bool Negated = false, Group? Options = null);
    private sealed record Group(Part[][] Alternatives, ulong Specificity);

    private readonly Func<int, BoxStyle> _containerStyleAt;

    internal CssCascade(DomTree dom) : this(dom, static _ => default) { }

    internal CssCascade(DomTree dom, Func<int, BoxStyle> containerStyleAt, string? scopedSheet = null, int host = -1)
    {
        _dom = dom;
        if (dom.RegisteredProperties != null) _registrations = new(dom.RegisteredProperties, StringComparer.Ordinal);
        _host = host;
        _containerStyleAt = containerStyleAt;
        string sheet = scopedSheet ?? dom.StyleText;
        if (sheet.Length > MaxSheetLength) sheet = sheet[..MaxSheetLength];
        ReadOnlySpan<char> css = WithoutComments(sheet);
        int order = 0;
        Span<Declaration> block = stackalloc Declaration[(int)Property.Count];
        // A pathological selector must not abort layout for the whole document.
        // Keep rules successfully parsed before the complexity boundary.
        try { ParseRules(css, block, ref order); }
        catch (CssComplexityLimitException) { }
    }

    // A group shares its compiled parent across every occurrence of &. Only the
    // source selectors are stored, even for deep rules containing && or & + &.
    private void ParseRules(ReadOnlySpan<char> css, Span<Declaration> block, ref int order,
        int depth = 0, ReadOnlySpan<char> scope = default, Group? parent = null)
    {
        if (depth > 32) return;
        int cursor = 0;
        Group? group = null;
        while (cursor < css.Length)
        {
            int open = cursor + FindTopLevel(css[cursor..], "{;");
            if (open == css.Length) break;
            if (css[open] == ';') { cursor = open + 1; continue; }
            if (cursor != 0 && !scope.IsEmpty) Emit(scope, css[..cursor], block, ref order, parent);
            var header = css[cursor..open].Trim();
            int length = MatchingBrace(css[(open + 1)..]);
            if (length < 0) return;
            var body = css.Slice(open + 1, length);
            css = css[(open + 2 + length)..];
            cursor = 0;
            if (header.IsEmpty) continue;
            if (scope.IsEmpty && ReadDescriptor(header, body)) continue;
            if (header[0] == '@')
            {
                ParseConditional(header, body, block, ref order, depth, scope, parent);
                continue;
            }
            if (!scope.IsEmpty) group ??= CompileGroup(scope, parent, 0);
            if (group is { Alternatives.Length: 0 }) continue;
            if (group != null) header = RelativeSelectors(header);
            if (HasTopLevelBrace(body)) ParseRules(body, block, ref order, depth + 1, header, group);
            else Emit(header, body, block, ref order, group);
        }
        if (!scope.IsEmpty && !css.Trim().IsEmpty) Emit(scope, css, block, ref order, parent);
    }

    private static string RelativeSelectors(ReadOnlySpan<char> list)
    {
        var result = new System.Text.StringBuilder();
        while (!list.IsEmpty)
        {
            int comma = FindTopLevel(list, ",");
            var selector = list[..comma].Trim();
            list = comma == list.Length ? default : list[(comma + 1)..];
            if (selector.IsEmpty) continue;
            if (result.Length != 0) result.Append(',');
            bool relative = false;
            char quote = '\0';
            for (int i = 0; i < selector.Length; i++)
            {
                char c = selector[i];
                if (c == '\\') { i++; continue; }
                if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
                if (c is '\'' or '"') quote = c;
                if (c == '&') { relative = true; break; }
            }
            if (!relative) result.Append("& ");
            result.Append(selector);
        }
        return result.ToString();
    }

    private static Group CompileGroup(ReadOnlySpan<char> list, Group? parent, int depth)
    {
        Require(depth <= 16);
        ulong maximum = 0;
        List<Part[]> options = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        while (!list.IsEmpty)
        {
            int comma = FindTopLevel(list, ",");
            var selector = list[..comma].Trim();
            list = comma == list.Length ? default : list[(comma + 1)..];
            if (!seen.Add(selector.ToString())) continue;
            Require(seen.Count <= 1024);
            ulong rank = 0;
            var parts = ParseSelector(selector, ref rank, out _, out _, out _, parent, depth);
            if (parts == null) continue;
            options.Add(parts);
            maximum = Math.Max(maximum, rank);
        }
        return new(options.ToArray(), maximum);
    }

    private static ulong AddSpecificity(ulong value, ulong extra) =>
        (value & 65535) | (Math.Min(65535UL, ((value >> 16) & 65535) + ((extra >> 16) & 65535)) << 16) |
        (Math.Min(65535UL, ((value >> 32) & 65535) + ((extra >> 32) & 65535)) << 32) |
        (Math.Min(8191UL, (value >> 48) + (extra >> 48)) << 48);

    private void Emit(ReadOnlySpan<char> selectors, ReadOnlySpan<char> declarations,
        Span<Declaration> buffer, ref int order, Group? parent)
    {
        int count = Prepare(declarations, buffer, out var variables);
        ReadContent(declarations, out bool hasContent, out string? content, out bool contentImportant);
        if (count == 0 && variables == null && !hasContent) return;
        var values = buffer[..count].ToArray();
        VariableBlock? hostBlock = null;
        while (!selectors.IsEmpty)
        {
            int comma = FindTopLevel(selectors, ",");
            var selector = selectors[..comma].Trim();
            selectors = comma == selectors.Length ? default : selectors[(comma + 1)..];
            PseudoTarget target = StripPseudoTarget(ref selector);
            if (target == PseudoTarget.Invalid || target == PseudoTarget.None && count == 0 && variables == null) continue;
            Require(++order <= 32_768);
            if (_readingStart && target == PseudoTarget.None) (_startRules ??= []).Add(order);
            else if (_readingStart) continue;
            if (_guard != null) (_guards ??= []).Add(order, _guard);
            if (selector.StartsWith(":host", StringComparison.Ordinal))
            {
                if (_host < 0) continue;
                ulong rank = (ulong)order;
                var parts = ParseSelector(selector, ref rank, out _, out _, out _, parent);
                if (parts == null) continue;
                if (parts.Length == 1)
                {
                    if (target != PseudoTarget.None || !IsHostPart(parts[0])) continue;
                    // Compile into the outer cascade at substitution time. Handles
                    // for fonts, gradients, grid tracks, etc. are snapshot-local.
                    hostBlock ??= new(variables?.Custom ?? [], variables?.Deferred ?? declarations.ToString());
                    (_hostRules ??= []).Add(new(parts, rank, hostBlock));
                    continue;
                }
            }
            Index(selector, (ulong)order, values, variables, target,
                target == PseudoTarget.None ? null : content, target != PseudoTarget.None && hasContent, contentImportant, parent);
        }
    }

    private static PseudoTarget StripPseudoTarget(ref ReadOnlySpan<char> selector)
    {
        if (selector.EndsWith(":before", StringComparison.OrdinalIgnoreCase))
        {
            selector = selector[..^(selector.EndsWith("::before", StringComparison.OrdinalIgnoreCase) ? 8 : 7)].TrimEnd();
            if (selector.IsEmpty) selector = "*";
            return selector.Contains("::", StringComparison.Ordinal) ? PseudoTarget.Invalid : PseudoTarget.Before;
        }
        if (selector.EndsWith(":after", StringComparison.OrdinalIgnoreCase))
        {
            selector = selector[..^(selector.EndsWith("::after", StringComparison.OrdinalIgnoreCase) ? 7 : 6)].TrimEnd();
            if (selector.IsEmpty) selector = "*";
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

    private Dictionary<string, int>? _svgPaintValues;
    private List<string>? _svgPaints;
    internal readonly record struct SvgPaint(string? Fill, string? Stroke, string? Width);
    internal SvgPaint VectorPaint(int id)
    {
        Compute(id, default, out _, out var paint);
        return paint;
    }

    internal BoxStyle Compute(int id, BoxStyle inherited, out bool variablesChanged) =>
        Compute(id, inherited, out variablesChanged, out _);

    internal BoxStyle StartingStyle(int id, BoxStyle inherited) =>
        Compute(id, inherited, out _, out _, starting: true);

    private BoxStyle Compute(int id, BoxStyle inherited, out bool variablesChanged, out SvgPaint paint, bool starting = false)
    {
        paint = default;
        variablesChanged = false;
        if (id == 0 || _dom.Tag(id) == "#document") return new() { Display = BoxDisplay.Block };
        string tag = _dom.Tag(id);
        if (tag is "#comment" or "#doctype") return new() { Display = BoxDisplay.None };
        if (tag == "#text") return new()
        {
            Display = inherited.Options?.Get("content-visibility") == "hidden" ? BoxDisplay.None : BoxDisplay.Inline,
            Inert = inherited.Inert, Invisible = inherited.Invisible, IgnorePointer = inherited.IgnorePointer, Foreground = inherited.Foreground,
            FontSize = inherited.FontSize, LineHeight = inherited.LineHeight, LineScale = inherited.LineScale, TextShadow = inherited.TextShadow,
            LetterSpacing = inherited.LetterSpacing, WordSpacing = inherited.WordSpacing, Visual = inherited.Visual, Options = inherited.Options,
            WordBreak = inherited.WordBreak, OverflowWrap = inherited.OverflowWrap, TextIndent = inherited.TextIndent,
            FontWeight = inherited.FontWeight, FontList = inherited.FontList, FontStyle = inherited.FontStyle, Family = inherited.Family, WhiteSpace = inherited.WhiteSpace
        };
        Span<Declaration> winners = stackalloc Declaration[(int)Property.Count];
        winners.Clear();
        VariableWork work = default;
        // Utility-heavy production stylesheets can require hundreds of
        // thousands of selector checks for one element. Keep the work bounded
        // while allowing the stylesheet to degrade only after this larger scan.
        int budget = 1_048_576;
        if (HostScope is { _hostRules: { } hosts } inner && inner._host == id)
            foreach (var rule in hosts)
            {
                if (budget <= 0) break;
                if (!starting && inner._startRules?.Contains((ushort)rule.Rank) == true ||
                    !inner.ConditionsMatch(rule.Rank, id) || !Matches(_dom, rule.Parts, id, ref budget, host: id)) continue;
                work.Add(rule.Block, rule.Rank | Inner);
            }
        Match(_universal, id, winners, ref work, ref budget, starting);
        if (_tags.TryGetValue(tag, out var rules)) Match(rules, id, winners, ref work, ref budget, starting);
        if (_ids.Count != 0 && _dom.Attribute(id, "id") is { } key && _ids.TryGetValue(key, out rules))
            Match(rules, id, winners, ref work, ref budget, starting);
        if (_classes.Count != 0 && _dom.Attribute(id, "class") is { } names)
        {
            var lookup = _classes.GetAlternateLookup<ReadOnlySpan<char>>();
            var classes = names.AsSpan();
            foreach (var range in classes.SplitAny(Whitespace))
                if (lookup.TryGetValue(classes[range], out rules)) Match(rules, id, winners, ref work, ref budget, starting);
        }
        foreach (var (name, bucket) in _attributes)
        {
            if (budget <= 0) break;
            if (_dom.Attribute(id, name) != null) Match(bucket, id, winners, ref work, ref budget, starting);
        }
        if (_dom.Attribute(id, "style") is { Length: > 0 } inline)
        {
            if (inline.Length <= MaxInlineLength && inline != _lastInline)
            {
                _inlineCount = Prepare(WithoutComments(inline), _inlineBuffer, out _inlineVariables, inline: true);
                _lastInline = inline;
            }
            if (inline.Length <= MaxInlineLength)
            {
                Apply(_inlineBuffer.AsSpan(0, _inlineCount), Inline, winners);
                if (_inlineVariables != null) work.Add(_inlineVariables, Inline);
            }
        }
        if (starting)
        {
            var variables = work.Compute(EnvironmentAt(_dom.Parent(id)));
            if (work.Deferred != null) ApplyDeferred(work.Deferred, work.Rank, variables, winners);
            if (work.Extra != null)
                foreach (var (css, rank) in work.Extra) ApplyDeferred(css, rank, variables, winners);
        }
        else if (_registrations != null || _environments != null || work.Defines || work.Deferred != null)
            variablesChanged = ResolveVariables(id, ref work, winners);
        if (tag is "table" or "td" or "th" or "tr" or "col" or "colgroup" or "thead" or "tbody" or "tfoot") TableHints(id, tag, winners);
        if (_svgPaints != null && _dom.IsSvg(id))
        {
            string? Read(Declaration value) => value.Number > 0 ? _svgPaints[(int)value.Number - 1] : null;
            paint = new(Read(winners[(int)Property.SvgFill]), Read(winners[(int)Property.SvgStroke]),
                Read(winners[(int)Property.SvgStrokeWidth]));
        }
        _element = id;
        var hiddenAttribute = _dom.Attribute(id, "hidden");
        bool untilFound = string.Equals(hiddenAttribute, "until-found", StringComparison.OrdinalIgnoreCase);
        if (untilFound && winners[(int)Property.ContentVisibility].Rank == 0)
            ParseLayoutDeclaration("content-visibility", "hidden", 0, winners, this);
        bool hidden = hiddenAttribute != null && !untilFound || tag == "dialog" && _dom.Attribute(id, "open") == null && !_dom.PopoverOpen(id) ||
            tag == "input" && string.Equals(_dom.Attribute(id, "type"), "hidden", StringComparison.OrdinalIgnoreCase);
        return Resolve(tag, hidden, inherited, winners,
            tag is "ol" or "ul" or "li" ? _dom.Attribute(id, "type") : null,
            tag == "a" && _dom.Attribute(id, "href") != null, tag == "html" && _dom.Tag(_dom.Parent(id)) == "#document");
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
            if (ancestor > 0 && int.TryParse(_dom.Attribute(ancestor, "border"), out int border) && border > 0)
            {
                _mayHaveEdges = true;
                for (int side = 0; side < 4; side++) Hint(winners, SideStyle(side), "1", false);
                for (var p = Property.BorderTop; p <= Property.BorderLeft; p++) Hint(winners, p, "1", false);
            }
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

    private void Match(List<Rule> rules, int id, Span<Declaration> winners, ref VariableWork work, ref int budget, bool starting)
    {
        foreach (var rule in rules)
        {
            if (budget <= 0) break;
            if (rule.Target != PseudoTarget.None || !starting && _startRules?.Contains((ushort)rule.Rank) == true || !ConditionsMatch(rule.Rank, id)) continue;
            if (!Matches(_dom, rule.Parts, id, ref budget, host: _host)) continue;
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
            ulong priority = Priority(value.Rank, rank);
            if (priority >= winner.Rank)
            {
                winner = value;
                winner.Rank = priority;
            }
        }
    }

    // One bit per pending compound, rightmost first. Keep descendant alternatives
    // alive when a nearer ancestor matches but its own parent later fails a '>' test.
    private static bool IsHostPart(Part part) => part.Tests.Length > 0 && part.Tests[0].Op == '@';

    private static bool Matches(DomTree dom, Part[] parts, int id, ref int budget, int start = 0, int anchor = -1, int host = -1)
    {
        try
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
                    if (id == host && !IsHostPart(part)) continue;
                    if (!part.Direct) next |= 1u << index;
                    if (IsHostPart(part) && id != host) continue;
                    if (part.Tag != null && !dom.MatchesType(id, part.Tag)) continue;
                    if (!TestAttributes(dom, part.Tests, id, ref budget, anchor)) continue;
                    if (index + 1 == parts.Length) return true;
                    if (parts[index + 1].Adjacent)
                    {
                        int previous = ElementSibling(dom, id, true, ref budget);
                        while (previous >= 0)
                        {
                            if (Matches(dom, parts, previous, ref budget, index + 1, anchor, host)) return true;
                            if (!parts[index + 1].General) break;
                            previous = ElementSibling(dom, previous, true, ref budget);
                        }
                    }
                    else next |= 1u << (index + 1);
                }
                active = next;
                if (id == host) break;
                if (active != 0)
                {
                    id = dom.Parent(id);
                    if (host >= 0 && dom.ShadowHost(id) == host) id = host;
                }
            }
            return false;
        }
        catch (CssComplexityLimitException)
        {
            budget = 0;
            return false;
        }
    }

    private static bool RelativeMatch(DomTree dom, Part[] parts, int anchor, ref int budget)
    {
        if (parts.Length < 2) return false;
        var relation = parts[^1];
        int node = relation.Adjacent ? ElementSibling(dom, anchor, false, ref budget) : dom.FirstChild(anchor);
        while (node >= 0)
        {
            int root = node;
            while (true)
            {
                Require(--budget >= 0);
                if (dom.IsElement(node) && Matches(dom, parts, node, ref budget, anchor: anchor)) return true;
                if (parts.Length > 2 || !relation.Direct)
                {
                    int child = dom.FirstChild(node);
                    if (child >= 0) { node = child; continue; }
                }
                while (node != root && dom.NextSibling(node) < 0) node = dom.Parent(node);
                if (node == root) break;
                node = dom.NextSibling(node);
            }
            if (relation.Adjacent && !relation.General && parts.Length == 2) break;
            node = dom.NextSibling(root);
        }
        return false;
    }

    private static bool TestAttributes(DomTree dom, Test[] tests, int id, ref int budget, int anchor)
    {
        foreach (var test in tests)
        {
            if (test.Op == '@' && test.Options == null) continue;
            if (test.Options is { } group)
            {
                if (ReferenceEquals(group, Anchor))
                {
                    if (id != anchor) return false;
                    continue;
                }
                bool found = false;
                foreach (var option in group.Alternatives)
                {
                    if (test.Op == 'H' ? RelativeMatch(dom, option, id, ref budget) :
                        Matches(dom, option, id, ref budget, anchor: anchor)) { found = true; break; }
                }
                if (found == test.Negated) return false;
                continue;
            }
            if (test.Op == 'S')
            {
                if (!dom.HasCustomState(id, test.Value)) return false;
                continue;
            }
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
        PseudoTarget target, string? content, bool hasContent, bool contentImportant, Group? parent)
    {
        var parts = ParseSelector(selector, ref rank, out string? id, out string? cls, out string? attribute, parent);
        if (parts == null) return;
        if (target is PseudoTarget.Before or PseudoTarget.After)
        {
            rank += 1UL << 16;
            HasPseudoRules = true;
        }
        RegisterDependencies(parts, false);
        var rule = new Rule(parts, rank, values, variables, target, content, hasContent, contentImportant);
        bool pseudo = target != PseudoTarget.None;
        if (id != null) Add(pseudo ? _pseudoIds : _ids, id, rule);
        else if (cls != null) Add(pseudo ? _pseudoClasses : _classes, cls, rule);
        else if (parts[0].Tag is { } tagKey) Add(pseudo ? _pseudoTags : _tags, tagKey.ToLowerInvariant(), rule);
        else if (attribute != null)
        {
            var index = pseudo ? _pseudoAttributes : _attributes;
            Add(index, attribute, rule);
            Require(index.Count <= 256);
        }
        else (pseudo ? _pseudoUniversal : _universal).Add(rule);
    }

    private readonly HashSet<Group> _registered = new(ReferenceEqualityComparer.Instance);

    internal bool UsesControlState { get; private set; }
    internal bool UsesFocus { get; private set; }
    internal bool UsesPointerState { get; private set; }
    internal bool UsesFocusWithin { get; private set; }

    private void RegisterDependencies(Part[] parts, bool nested)
    {
        for (int i = 0; i < parts.Length; i++)
        {
            int first = i;
            while (first > 0 && parts[first].Adjacent) first--;
            AdjacentDepth = parts[i].General || nested && parts[i].Adjacent
                ? int.MaxValue : Math.Max(AdjacentDepth, i - first);
            foreach (var test in parts[i].Tests)
            {
                if (test.Options is { } group)
                {
                    Relational |= test.Op == 'H';
                    if (_registered.Add(group))
                        foreach (var option in group.Alternatives) RegisterDependencies(option, true);
                }
                else if (test.Op == ':')
                {
                    Structural |= test.Name != "root";
                    UsesPointerState |= test.Name is "hover" or "active";
                    UsesFocus |= test.Name == "focus";
                    UsesFocusWithin |= test.Name == "focus-within";
                    UsesControlState |= test.Name is "checked" or "enabled" or "disabled" or "required" or "optional" or
                        "placeholder-shown" or "link" or "any-link";
                }
                else if (nested || i > 0) _ancestorAttributes.Add(test.Name);
            }
        }
    }

    private static Part[]? ParseSelector(ReadOnlySpan<char> selector, ref ulong rank,
        out string? id, out string? cls, out string? attribute, Group? parent = null, int depth = 0)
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
                tag = type;
                rank += 1UL << 16;
            }
            var tests = new List<Test>();
            while (!selector.IsEmpty && selector[0] is '#' or '.' or '[' or ':' or '&')
            {
                Require(tests.Count < 32);
                char kind = selector[0];
                selector = selector[1..];
                if (kind == '&')
                {
                    if (parent == null) return null;
                    rank = AddSpecificity(rank, parent.Specificity);
                    if (!tests.Exists(t => ReferenceEquals(t.Options, parent))) tests.Add(new("", '&', "", Options: parent));
                    continue;
                }
                if (kind == '[') selector = selector.TrimStart();
                if (Identifier(ref selector) is not { } name) return null;
                if (kind == ':' && name is "is" or "where" or "not" or "has" && Take(ref selector, '('))
                {
                    int end = FindTopLevel(selector, ")");
                    if (end == selector.Length) return null;
                    bool has = name == "has";
                    if (has && ReferenceEquals(parent, Anchor)) return null;
                    var group = has ? CompileGroup(RelativeSelectors(selector[..end]), Anchor, depth + 1) :
                        CompileGroup(selector[..end], parent, depth + 1);
                    if (group.Alternatives.Length == 0) return null;
                    if (name != "where") rank = AddSpecificity(rank, group.Specificity);
                    tests.Add(new("", has ? 'H' : ':', "", name == "not", group));
                    selector = selector[(end + 1)..];
                    continue;
                }
                rank = AddSpecificity(rank, kind == '#' ? 1UL << 48 : 1UL << 32);
                if (kind == ':')
                {
                    if (name == "host")
                    {
                        if (parts.Count != 0 || tests.Count != 0 || tag != null) return null;
                        Group? condition = null;
                        if (Take(ref selector, '('))
                        {
                            int end = FindTopLevel(selector, ")");
                            if (end == selector.Length) return null;
                            condition = CompileGroup(selector[..end], null, depth + 1);
                            if (condition.Alternatives is not [{ Length: 1 }]) return null;
                            selector = selector[(end + 1)..];
                            rank = AddSpecificity(rank, condition.Specificity);
                        }
                        tests.Add(new("", '@', "", Options: condition));
                        continue;
                    }
                    if (name == "state" && Take(ref selector, '('))
                    {
                        selector = selector.TrimStart();
                        if (Identifier(ref selector) is not { } key) return null;
                        selector = selector.TrimStart();
                        if (!Take(ref selector, ')')) return null;
                        tests.Add(new(":state", 'S', key));
                        continue;
                    }
                    if (!ReadPseudo(name, ref selector, out var pseudo)) return null;
                    tests.Add(pseudo);
                }
                else if (kind == '#') tests.Add(new("id", '=', id = name));
                else if (kind == '.') tests.Add(new("class", '~', cls = name));
                else
                {
                    attribute = name;
                    if (!ReadAttribute(ref selector, attribute, out var test)) return null;
                    tests.Add(test);
                }
            }
            if (selector.Length == start) return null;
            bool space = !selector.IsEmpty && char.IsWhiteSpace(selector[0]);
            selector = selector.TrimStart();
            bool direct = selector.IsEmpty;
            bool general = Take(ref selector, '~');
            bool adjacent = general || Take(ref selector, '+');
            if (!direct && (adjacent || Take(ref selector, '>')))
            {
                selector = selector.TrimStart();
                if (selector.IsEmpty) return null;
                direct = true;
            }
            if (!direct && !space) return null;
            parts.Add(new(tag, tests.ToArray(), direct, adjacent, general));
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
        if (i < s.Length && s[i] == '\\')
        {
            var token = new System.Text.StringBuilder(s[..i].ToString());
            while (i < s.Length)
            {
                if (s[i] == '\\' && i + 1 < s.Length)
                {
                    i++;
                    if (char.IsAsciiHexDigit(s[i]))
                    {
                        int start = i;
                        while (i < s.Length && i - start < 6 && char.IsAsciiHexDigit(s[i])) i++;
                        int code = int.Parse(s[start..i], System.Globalization.NumberStyles.HexNumber,
                            System.Globalization.CultureInfo.InvariantCulture);
                        token.Append(code == 0 || !System.Text.Rune.IsValid(code) ? "\uFFFD" : char.ConvertFromUtf32(code));
                        if (i < s.Length && Whitespace.Contains(s[i])) i++;
                        continue;
                    }
                }
                else if (!(char.IsAsciiLetterOrDigit(s[i]) || s[i] is '-' or '_' or >= '\u0080')) break;
                token.Append(s[i++]);
            }
            if (i == 0) return null;
            s = s[i..];
            return token.ToString();
        }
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

    internal sealed class CssComplexityLimitException : Exception { }

    private static void Require(bool withinLimit)
    {
        if (!withinLimit) throw new CssComplexityLimitException();
    }
}
