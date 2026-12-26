namespace Shone.Html5;

internal sealed partial class CssCascade
{
    private sealed class Condition(MediaQuery query)
    {
        internal readonly MediaQuery Query = query;
        internal bool Active;
    }
    private List<Condition>? _conditions;
    private sealed record Guard(Guard? Outer, Condition? Media, ContainerQuery? Container);
    private Guard? _guard;
    private bool _readingStart;
    private HashSet<int>? _startRules;
    internal bool HasStartingStyle => _startRules != null;
    private Dictionary<int, Guard>? _guards;
    private int _element;
    private List<string>? _containerNames;
    internal bool UsesContainers { get; private set; }
    internal Func<int, ScrollState>? GetScrollState { get; init; }

    private bool ConditionsMatch(ulong rank, int id)
    {
        if (_guards == null || !_guards.TryGetValue((ushort)rank, out var guard)) return true;
        for (; guard != null; guard = guard.Outer)
        {
            if (guard.Media is { Active: false }) return false;
            if (guard.Container is not { } query) continue;
            if (query.State != ScrollState.None)
            {
                int parent = _dom.FlatParent(id);
                for (; parent > 0; parent = _dom.FlatParent(parent))
                {
                    var style = _containerStyleAt(parent);
                    if (style.ContainerScroll && (query.Name == null ||
                        style.ContainerName != null && HasWord(style.ContainerName, query.Name))) break;
                }
                if (parent <= 0 || GetScrollState == null || ((GetScrollState(parent) & query.State) != 0) == query.Negate)
                    return false;
            }
            else if (ContainerWidth(id, query.Name) is not float w || !query.Matches(w)) return false;
        }
        return true;
    }

    private float? ContainerWidth(int id, string? name)
    {
        for (int ancestor = _dom.Parent(id); ancestor > 0; ancestor = _dom.Parent(ancestor))
        {
            var style = _containerStyleAt(ancestor);
            if (!style.ContainerInline || name != null &&
                (style.ContainerName == null || !HasWord(style.ContainerName, name))) continue;
            return ContentWidth(ancestor, 0);
        }
        return null;
    }

    // During top-down style resolution only ancestors are available. Derive the
    // content box for normal flow without forcing a reentrant layout.
    private float ContentWidth(int id, int depth)
    {
        if (id <= 0) return _viewport.Width;
        if (depth >= 128) return float.NaN;
        var style = _containerStyleAt(id);
        float basis = style.WidthSize.Unit == SizeUnit.Pixels && style.MinWidthSize.Unit == SizeUnit.Auto &&
            style.MaxWidthSize.Unit == SizeUnit.Auto ? 0 : ContentWidth(_dom.Parent(id), depth + 1);
        float edges = style.PaddingLeft + style.PaddingRight;
        float inset = style.BorderBox ? edges : 0;
        float width = style.WidthSize.Resolve(basis) is float w ? w - inset :
            basis - edges - style.MarginLeft - style.MarginRight;
        if (style.MaxWidthSize.Resolve(basis) is float max) width = Math.Min(width, max - inset);
        if (style.MinWidthSize.Resolve(basis) is float min) width = Math.Max(width, min - inset);
        return Math.Max(0, width);
    }

    private void ParseConditional(ReadOnlySpan<char> header, ReadOnlySpan<char> body,
        Span<Declaration> block, ref int order, int depth, ReadOnlySpan<char> scope, Group? parent)
    {
        if (header.Length > 4096) return;
        int at = header.IndexOfAny(" (\t\r\n\f");
        if (at < 0) at = header.Length;
        var value = header[at..].Trim();
        var previous = _guard;
        switch (header[..at].ToString().ToLowerInvariant())
        {
            case "@font-face":
                if (scope.IsEmpty && value.IsEmpty && !_readingStart) ReadFontFace(body);
                return;
            case "@starting-style":
                if (_readingStart || !value.IsEmpty) return;
                _readingStart = true;
                try { ParseRules(body, block, ref order, depth + 1, scope, parent); }
                finally { _readingStart = false; }
                return;
            case "@keyframes":
                if (scope.IsEmpty && depth == 0 && !value.IsEmpty) ParseKeyframes(header, body);
                return;
            case "@media":
                Require((_conditions?.Count ?? 0) < 1024);
                var condition = new Condition(MediaQuery.Parse(value.ToString()));
                (_conditions ??= []).Add(condition);
                _guard = new(previous, condition, null);
                break;
            case "@container":
                if (ContainerQuery.Parse(value) is not { } query) return;
                UsesContainers = _usesViewport = true;
                _guard = new(previous, null, query);
                break;
            case "@supports":
                if (!Supports(value, !scope.IsEmpty)) return;
                break;
            case "@layer": break;
            default: return;
        }
        ParseRules(body, block, ref order, depth + 1, scope, parent);
        _guard = previous;
    }

    internal static bool SupportedCondition(string expression)
    {
        if (expression.Length is 0 or > 4096) return false;
        return Supports(expression.AsSpan().Trim(), false);
    }

    private static bool Supports(ReadOnlySpan<char> expression, bool nested)
    {
        try { return SupportCondition(expression.Trim(), nested, 0) == true; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; }
    }

    // Preserve invalid syntax through negation. Parenthesized groups may
    // combine one kind of operator at each level of the expression.
    private static bool? SupportCondition(ReadOnlySpan<char> text, bool nested, int depth)
    {
        if (depth > 16 || text.IsEmpty) return null;
        bool invert = text.Length > 3 && text[..3].Equals("not", StringComparison.OrdinalIgnoreCase) && char.IsWhiteSpace(text[3]);
        if (invert) text = text[3..].TrimStart();
        bool? conjunction = null;
        bool result = false;
        while (!text.IsEmpty)
        {
            bool selector = text.StartsWith("selector(", StringComparison.OrdinalIgnoreCase);
            if (text[0] != '(' && !selector)
                return !invert && conjunction == null && depth == 0 ? SupportsDeclaration(text) : null;
            text = text[(selector ? 9 : 1)..];
            int close = FindTopLevel(text, ")");
            if (close == text.Length) return null;
            var test = text[..close].Trim();
            if (test.IsEmpty) return null;
            bool? matches;
            if (selector)
            {
                if (test is "&") matches = nested;
                else
                {
                    try { _ = new Selector(test.ToString()); matches = true; }
                    catch (ArgumentException) { matches = false; }
                }
            }
            else matches = FindTopLevel(test, ":") < test.Length ? SupportsDeclaration(test) :
                SupportCondition(test, nested, depth + 1);
            if (!matches.HasValue) return null;
            result = conjunction == null ? matches.Value : conjunction.Value ? result && matches.Value : result || matches.Value;
            text = text[(close + 1)..];
            if (text.Trim().IsEmpty) return invert ? !result : result;
            if (invert || !char.IsWhiteSpace(text[0])) return null;
            text = text.TrimStart();
            int end = text.IndexOfAny(Whitespace);
            if (end < 0) return null;
            bool and = text[..end].Equals("and", StringComparison.OrdinalIgnoreCase);
            if (!and && !text[..end].Equals("or", StringComparison.OrdinalIgnoreCase) ||
                conjunction != null && conjunction != and) return null;
            conjunction = and;
            text = text[end..].TrimStart();
        }
        return null;
    }

    private static bool? SupportsDeclaration(ReadOnlySpan<char> text)
    {
        int colon = FindTopLevel(text, ":");
        if (colon < 1 || colon == text.Length || FindTopLevel(text, ";{}") < text.Length) return null;
        var key = text[..colon].Trim().ToString().ToLowerInvariant().AsSpan();
        var value = text[(colon + 1)..].Trim();
        if (key.IsEmpty || value.IsEmpty) return null;
        if (VariableName(key)) return true;
        if (key.ContainsAny(Whitespace)) return null;
        var grid = GridProperty(key);
        if (grid != GridKey.None && value.Length <= GridTemplate.MaxLength && ParseGrid(grid, value.ToString()).Length > 0) return true;
        var lower = value.ToString().ToLowerInvariant().AsSpan();
        if (key is "filter" or "backdrop-filter") return lower is "none" or "initial" or "inherit" or "unset" || ParseDrawingFilter(lower) != null;
        if (key is "content") return TryContent(value, out _);
        Span<Declaration> buffer = stackalloc Declaration[(int)Property.Count];
        buffer.Clear();
        if (!key.StartsWith("background") || !ParseBackground(key, value, 0, buffer, null))
        {
            buffer.Clear();
            if (lower.Length > 512) return false;
            if (key is "mask" or "mask-image" or "background-image") return ParseImage(lower, 0, buffer, null);
            if (key is "background" && ParseImage(lower, 0, buffer, null)) return true;
            ParseDeclaration(key, lower, 0, buffer);
        }
        foreach (var item in buffer) if (item.Rank != 0) return true;
        return false;
    }
    internal bool UpdateMedia(MediaViewport viewport)
    {
        bool changed = viewport.ForcedColors != _viewport.ForcedColors ||
            (_usesColorScheme || viewport.ForcedColors) && viewport.Dark != _viewport.Dark ||
            (_hasBorder || _imageSets.Count!=0) && viewport.Dpr != _dpr ||
            _usesViewport && (viewport.Width != _viewport.Width || viewport.Height != _viewport.Height);
        _viewport = viewport;
        _dpr = viewport.Dpr;
        if (_conditions == null)
        {
            if (ActiveFonts.Count == 0) RefreshFonts();
            return changed;
        }
        foreach (var condition in _conditions)
        {
            bool active = condition.Query.Matches(viewport);
            changed |= condition.Active != active;
            condition.Active = active;
        }
        RefreshFonts();
        return changed;
    }

    private static bool ReadPseudo(string name, ref ReadOnlySpan<char> selector, out Test test)
    {
        test = default;
        name = name.ToLowerInvariant();
        string value = "";
        if (name == "nth-child")
        {
            if (!Take(ref selector, '(')) return false;
            int end = FindTopLevel(selector, ")");
            if (end is < 1 or > 256) return false;
            var argument = selector[..end].Trim();
            int of = NthOfIndex(argument);
            var formula = of < 0 ? argument : argument[..of].TrimEnd();
            if (!TryParseAnB(formula, out int a, out int b)) return false;
            value = $"{a},{b}";
            Group? options = null;
            if (of >= 0)
            {
                var filter = argument[(of + 2)..].Trim();
                if (filter.IsEmpty) return false;
                options = CompileGroup(filter, null, 0);
                if (options.Alternatives.Length == 0) return false;
            }
            selector = selector[(end + 1)..];
            test = new(name, ':', value, Options: options);
            return true;
        }
        else if (name is "lang" or "dir")
        {
            if (!Take(ref selector, '(')) return false;
            int end = FindTopLevel(selector, ")");
            if (end is < 1 or > 256) return false;
            var argument = selector[..end].Trim();
            if (name == "dir")
            {
                value = argument.ToString().ToLowerInvariant();
                if (value is not ("ltr" or "rtl")) return false;
            }
            else
            {
                if (!TryParseLanguageRanges(argument, out value)) return false;
            }
            selector = selector[(end + 1)..];
        }
        else if (name is not ("root" or "first-child" or "last-child" or "only-child" or "empty" or "hover" or "active" or "focus" or "focus-within" or
            "enabled" or "disabled" or "checked" or "required" or "optional" or "placeholder-shown" or "link" or "any-link" or "popover-open")) return false;
        test = new(name, ':', value);
        return true;
    }

    private static int NthOfIndex(ReadOnlySpan<char> argument)
    {
        int round = 0, square = 0;
        char quote = '\0';
        for (int i = 0; i + 1 < argument.Length; i++)
        {
            char c = argument[i];
            if (c == '\\') { i++; continue; }
            if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
            if (c is '\'' or '"') { quote = c; continue; }
            if (round == 0 && square == 0 && char.IsWhiteSpace(c))
            {
                int word = i;
                while (word < argument.Length && char.IsWhiteSpace(argument[word])) word++;
                if (word + 2 <= argument.Length && argument[word..].StartsWith("of", StringComparison.OrdinalIgnoreCase) &&
                    (word + 2 == argument.Length || char.IsWhiteSpace(argument[word + 2])))
                    return word;
                i = word - 1;
                continue;
            }
            if (c == '(') round++;
            else if (c == ')' && round > 0) round--;
            else if (c == '[') square++;
            else if (c == ']' && square > 0) square--;
        }
        return -1;
    }

    private static bool TryParseAnB(ReadOnlySpan<char> formula, out int a, out int b)
    {
        a = 0;
        b = 0;
        Span<char> compact = stackalloc char[64];
        int length = 0;
        foreach (char c in formula)
        {
            if (char.IsWhiteSpace(c)) continue;
            if (length == compact.Length) return false;
            compact[length++] = char.ToLowerInvariant(c);
        }
        var text = compact[..length];
        if (text.SequenceEqual("odd")) { a = 2; b = 1; return true; }
        if (text.SequenceEqual("even")) { a = 2; b = 0; return true; }
        int n = text.IndexOf('n');
        if (n < 0) return int.TryParse(text, System.Globalization.NumberStyles.AllowLeadingSign,
            System.Globalization.CultureInfo.InvariantCulture, out b);
        if (text[(n + 1)..].IndexOf('n') >= 0) return false;
        var coefficient = text[..n];
        if (coefficient.IsEmpty || coefficient.SequenceEqual("+")) a = 1;
        else if (coefficient.SequenceEqual("-")) a = -1;
        else if (!int.TryParse(coefficient, System.Globalization.NumberStyles.AllowLeadingSign,
            System.Globalization.CultureInfo.InvariantCulture, out a)) return false;
        var offset = text[(n + 1)..];
        if (offset.IsEmpty) return true;
        if (offset[0] is not ('+' or '-')) return false;
        return int.TryParse(offset, System.Globalization.NumberStyles.AllowLeadingSign,
            System.Globalization.CultureInfo.InvariantCulture, out b);
    }

    private static bool TryParseLanguageRanges(ReadOnlySpan<char> argument, out string value)
    {
        value = "";
        var ranges = new List<string>();
        while (!argument.IsEmpty)
        {
            int comma = FindTopLevel(argument, ",");
            var range = argument[..comma].Trim();
            if (range.Length >= 2 && range[0] is '\'' or '"' && range[^1] == range[0]) range = range[1..^1];
            if (range.IsEmpty) return false;
            foreach (char c in range)
                if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '*')) return false;
            ranges.Add(range.ToString().ToLowerInvariant());
            if (comma == argument.Length) break;
            argument = argument[(comma + 1)..];
        }
        if (ranges.Count == 0) return false;
        value = string.Join(',', ranges);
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
            case "dir": return Direction(dom, id) == test.Value;
            case "lang": return LanguageMatches(dom, id, test.Value);
            case "focus": return dom.FocusTarget == id;
            case "hover": return dom.FlatContains(id, dom.HoverTarget);
            case "active": return dom.FlatContains(id, dom.PressedTarget);
            case "focus-within": return dom.HasFocusWithin(id);
            case "link": case "any-link": return dom.Tag(id) is "a" or "area" && dom.Attribute(id, "href") != null;
            case "enabled": case "disabled": return dom.CanDisable(id) && dom.Disabled(id) == (test.Name == "disabled");
            case "checked": return dom.IsChecked(id);
            case "popover-open": return dom.PopoverOpen(id);
            case "optional": case "required":
                return dom.Tag(id) is "input" or "textarea" or "select" &&
                    (dom.Attribute(id, "required") != null) == (test.Name == "required");
            case "placeholder-shown":
                return dom.Tag(id) is "input" or "textarea" && dom.Attribute(id, "placeholder") != null && dom.FormValue(id).Length == 0;
            case "first-child": return ElementSibling(dom, id, true, ref budget) < 0;
            case "last-child": return ElementSibling(dom, id, false, ref budget) < 0;
            case "only-child": return ElementSibling(dom, id, true, ref budget) < 0 && ElementSibling(dom, id, false, ref budget) < 0;
            case "nth-child":
                int ordinal = 0;
                int parent = dom.Parent(id);
                for (int sibling = parent < 0 ? -1 : dom.FirstChild(parent); sibling >= 0; sibling = dom.NextSibling(sibling))
                {
                    Require(--budget >= 0);
                    if (!dom.IsElement(sibling) || test.Options is { } filter && !MatchesAny(dom, filter, sibling, ref budget)) continue;
                    ordinal++;
                    if (sibling == id) break;
                }
                return NthMatches(test.Value, ordinal);
            case "empty":
                for (int c = dom.FirstChild(id); c >= 0; c = dom.NextSibling(c))
                {
                    Require(--budget >= 0);
                    if (dom.IsElement(c) || dom.Tag(c) == "#text" && dom.TextContent(c).Length != 0) return false;
                }
                return true;
            default: return false;
        }
    }

    private static bool MatchesAny(DomTree dom, Group group, int id, ref int budget)
    {
        foreach (var alternative in group.Alternatives)
            if (Matches(dom, alternative, id, ref budget)) return true;
        return false;
    }

    private static bool NthMatches(string formula, int position)
    {
        int comma = formula.IndexOf(',');
        if (comma < 1 || !int.TryParse(formula.AsSpan(0, comma), out int a) ||
            !int.TryParse(formula.AsSpan(comma + 1), out int b)) return false;
        int offset = position - b;
        if (a == 0) return offset == 0;
        return offset % a == 0 && offset / a >= 0;
    }

    private static string? Direction(DomTree dom, int id)
    {
        for (int current = id; current > 0; current = dom.Parent(current))
        {
            var value = dom.Attribute(current, "dir");
            if (value == null) continue;
            value = value.Trim().ToLowerInvariant();
            if (value is "ltr" or "rtl") return value;
            if (value == "auto") return null;
        }
        return "ltr";
    }

    private static bool LanguageMatches(DomTree dom, int id, string ranges)
    {
        string? language = null;
        for (int current = id; current > 0; current = dom.Parent(current))
        {
            language = dom.Attribute(current, "lang") ?? dom.Attribute(current, "xml:lang");
            if (language != null) break;
        }
        if (string.IsNullOrWhiteSpace(language)) return false;
        var tags = language.Trim().ToLowerInvariant().Split('-');
        foreach (string range in ranges.Split(','))
        {
            if (range == "*") return true;
            var subtags = range.Split('-');
            int tagIndex = 0;
            bool matched = true;
            foreach (string subtag in subtags)
            {
                if (subtag == "*")
                {
                    if (tagIndex < tags.Length) tagIndex++;
                    continue;
                }
                if (tagIndex >= tags.Length || !tags[tagIndex].Equals(subtag, StringComparison.OrdinalIgnoreCase))
                {
                    matched = false;
                    break;
                }
                tagIndex++;
            }
            if (matched) return true;
        }
        return false;
    }
}
