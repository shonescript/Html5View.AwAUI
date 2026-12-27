using System.Text;

namespace Shone.Html5;

public sealed partial class CssCascade
{
    private sealed class Condition(MediaQuery query)
    {
        public readonly MediaQuery Query = query;
        public bool Active;
    }
    private List<Condition>? _conditions;
    private sealed record Guard(Guard? Outer, Condition? Media, ContainerQuery? Container, Layer? Layer = null, ScopeLimit? Scope = null)
    {
        public readonly Layer? CurrentLayer = Layer ?? Outer?.CurrentLayer;
        public readonly ScopeLimit? CurrentScope = Scope ?? Outer?.CurrentScope;
    }
    private Guard? _guard;
    private bool _readingStart;
    public bool HasStartingStyle { get; private set; }
    private int _element;
    private List<string>? _containerNames;
    public bool UsesContainers { get; private set; }
    public Func<int, ScrollState>? GetScrollState { get; init; }

    private bool ConditionsMatch(Guard? guard, int id)
    {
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
                if (scope.IsEmpty && !_readingStart && !value.IsEmpty) ParseKeyframes(header, body);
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
            case "@layer":
                if (ReadLayer(value) is not { } layer) return;
                _guard = new(previous, null, null, layer);
                break;
            case "@scope":
                if (ReadScope(value, parent) is not { } limit) return;
                _guard = new(previous, null, null, Scope: limit);
                break;
            default: return;
        }
        ParseRules(body, block, ref order, depth + 1, scope, parent);
        _guard = previous;
    }

    public static bool SupportedCondition(string expression)
    {
        if (expression.Length is 0 or > 4096) return false;
        return Supports(WithoutComments(expression).AsSpan().Trim(), false);
    }

    public static bool SupportedProperty(string property, string value)
    {
        if (property.Length is 0 or > 256 || value.Length is 0 or > 4096 ||
            property.AsSpan().ContainsAny(":;{}()/*")) return false;
        try { return SupportsDeclaration(property + ":" + WithoutComments(value)) == true; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or CssComplexityLimitException) { return false; }
    }

    private static bool Supports(ReadOnlySpan<char> expression, bool nested)
    {
        try { return SupportCondition(expression.Trim(), nested, 0) == true; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or CssComplexityLimitException) { return false; }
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
            if (selector) matches = SupportsSelector(test);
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
    public bool UpdateMedia(MediaViewport viewport)
    {
        bool changed = viewport.Colors != _viewport.Colors || viewport.ForcedColors != _viewport.ForcedColors ||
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

    private static bool ReadPseudo(string name, ref ReadOnlySpan<char> selector, out Test test,
        Group? parent, int depth, bool supports)
    {
        test = default;
        string value = "";
        if (name is "nth-child" or "nth-last-child" or "nth-of-type" or "nth-last-of-type" or "lang" or "dir")
        {
            if (!Take(ref selector, '(')) return false;
            int end = FindTopLevel(selector, ")");
            if (end < 1 || end == selector.Length || end > 4096) return false;
            var argument = selector[..end].Trim();
            selector = selector[(end + 1)..];
            if (name == "dir")
            {
                value = argument.ToString().ToLowerInvariant();
                if (value is not ("ltr" or "rtl")) return false;
            }
            else if (name == "lang")
            {
                if (!TryParseLanguageRanges(argument, out value)) return false;
            }
            else
            {
                int of = NthOfIndex(argument);
                var formula = of < 0 ? argument : argument[..of].TrimEnd();
                if (!TryParseAnB(formula, out int a, out int b)) return false;
                Group? options = null;
                if (of >= 0)
                {
                    if (name is "nth-of-type" or "nth-last-of-type") return false;
                    options = CompileGroup(argument[(of + 2)..].Trim(), parent, depth + 1, true, supports);
                    if (options.Alternatives.Length == 0) return false;
                }
                test = new(name, ':', "", Options: options, Nth: new(a, b, options));
                return true;
            }
        }
        else if (name is not ("root" or "scope" or "first-child" or "last-child" or "only-child" or
            "first-of-type" or "last-of-type" or "only-of-type" or "empty" or "hover" or "active" or
            "focus" or "focus-visible" or "focus-within" or "enabled" or "disabled" or "checked" or
            "required" or "optional" or "placeholder-shown" or "link" or "any-link" or "visited" or
            "popover-open" or "modal" or "fullscreen" or "picture-in-picture" or "target" or "target-within" or
            "valid" or "invalid" or "user-valid" or "user-invalid" or "autofill" or "-webkit-autofill" or
            "read-only" or "read-write" or "default" or "indeterminate" or "in-range" or "out-of-range" or
            "defined" or "open")) return false;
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

    private sealed class NthFormula(int a, int b, Group? filter)
    {
        // Reuse a single cursor for an ordered run of siblings. Dynamic filters
        // are never reused across calls because focus and input do not change attributes.
        public readonly bool Static = filter == null || filter.Alternatives.All(static parts =>
            parts.All(static part => part.Tests.All(static t => t.Options == null && t.Op is not (':' or '@' or 'S'))));
        public double Revision;
        public int Parent = -1, Last = -1, Position;

        public bool Accepts(int position)
        {
            long delta = (long)position - b;
            return a == 0 ? delta == 0 : delta % a == 0 && delta / a >= 0;
        }
    }

    private static bool TryParseAnB(ReadOnlySpan<char> formula, out int a, out int b)
    {
        a = b = 0;
        if (formula.Equals("odd", StringComparison.OrdinalIgnoreCase)) { a = 2; b = 1; return true; }
        if (formula.Equals("even", StringComparison.OrdinalIgnoreCase)) { a = 2; return true; }
        int n = formula.IndexOfAny('n', 'N');
        if (n < 0) return Integer(formula, out b);
        var coefficient = formula[..n];
        if (coefficient.IsEmpty || coefficient is "+") a = 1;
        else if (coefficient is "-") a = -1;
        else if (!Integer(coefficient, out a)) return false;
        var offset = formula[(n + 1)..].TrimStart();
        if (offset.IsEmpty) return true;
        if (offset[0] is not ('+' or '-')) return false;
        var digits = offset[1..].TrimStart();
        if (digits.IsEmpty || !char.IsAsciiDigit(digits[0])) return false;
        if (!long.TryParse(digits, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture,
            out long magnitude)) return false;
        long signed = offset[0] == '-' ? -magnitude : magnitude;
        if (signed is < int.MinValue or > int.MaxValue) return false;
        b = (int)signed;
        return true;

        static bool Integer(ReadOnlySpan<char> input, out int result) => int.TryParse(input,
            System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out result);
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
            if (range.IsEmpty || comma == argument.Length - 1) return false;
            foreach (var section in range.Split('-'))
            {
                var part = range[section];
                if (part is "*") continue;
                if (part.Length is < 1 or > 8) return false;
                foreach (char c in part) if (!char.IsAsciiLetterOrDigit(c)) return false;
            }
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

    private static bool StructuralMatch(DomTree dom, int id, in Test test, ref int budget, int scope)
    {
        switch (test.Name)
        {
            case "root": return dom.Tag(dom.Parent(id)) == "#document";
            case "scope": return dom.IsElement(scope) ? id == scope : dom.Tag(dom.Parent(id)) == "#document";
            case "dir": return Direction(dom, id, ref budget) == test.Value;
            case "lang": return LanguageMatches(dom, id, test.Value);
            case "focus": return dom.FocusTarget == id;
            case "focus-visible": return dom.FocusTarget == id && (dom.KeyboardFocus || dom.IsTextEntry(id));
            case "hover": return dom.FlatContains(id, dom.HoverTarget);
            case "active": return dom.FlatContains(id, dom.PressedTarget);
            case "focus-within": return dom.HasFocusWithin(id);
            case "target": return dom.TargetElement == id;
            case "target-within": return dom.FlatContains(id, dom.TargetElement);
            case "link": case "any-link": return dom.Tag(id) is "a" or "area" && dom.Attribute(id, "href") != null;
            case "visited": return false; // History is not exposed through selector queries.
            case "enabled": case "disabled": return dom.CanDisable(id) && dom.Disabled(id) == (test.Name == "disabled");
            case "checked": return dom.IsChecked(id) && !dom.IsIndeterminateCheckbox(id);
            case "popover-open": return dom.PopoverOpen(id);
            case "open": return dom.Tag(id) is "details" or "dialog" && dom.Attribute(id, "open") != null || dom.PopoverOpen(id);
            case "modal": return dom.Modal(id) || id == dom.FullscreenElement;
            case "fullscreen": return id == dom.FullscreenElement;
            case "picture-in-picture": return id == dom.PictureInPictureElement;
            case "defined": return dom.Defined(id);
            case "optional": case "required":
                return dom.AcceptsRequired(id) && (dom.Attribute(id, "required") != null) == (test.Name == "required");
            case "placeholder-shown":
                return dom.AcceptsPlaceholder(id) && dom.Attribute(id, "placeholder") != null && dom.FormValue(id).Length == 0;
            case "autofill": case "-webkit-autofill": return dom.Autofilled(id);
            case "read-only": case "read-write": return dom.ReadWrite(id) == (test.Name == "read-write");
            case "default": return dom.DefaultControl(id, ref budget);
            case "indeterminate": return dom.IndeterminateControl(id, ref budget);
            case "valid": case "invalid": case "user-valid": case "user-invalid":
                return dom.MatchesValidity(id, test.Name, ref budget);
            case "in-range": case "out-of-range":
                return dom.RangeState(id) is bool inRange && inRange == (test.Name == "in-range");
            case "first-child": return ElementSibling(dom, id, true, ref budget) < 0;
            case "last-child": return ElementSibling(dom, id, false, ref budget) < 0;
            case "only-child": return ElementSibling(dom, id, true, ref budget) < 0 && ElementSibling(dom, id, false, ref budget) < 0;
            case "first-of-type": return !HasTypeSibling(dom, id, true, ref budget);
            case "last-of-type": return !HasTypeSibling(dom, id, false, ref budget);
            case "only-of-type": return !HasTypeSibling(dom, id, true, ref budget) && !HasTypeSibling(dom, id, false, ref budget);
            case "nth-child" when test.Options == null: return test.Nth!.Accepts(dom.ElementOrdinal(id, ref budget));
            case "nth-child": case "nth-last-child": case "nth-of-type": case "nth-last-of-type":
                return MatchNth(dom, id, test, scope, ref budget);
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

    private static bool SameType(DomTree dom, int a, int b) =>
        dom.Tag(a) == dom.Tag(b) && dom.NamespaceOf(a) == dom.NamespaceOf(b);

    private static bool HasTypeSibling(DomTree dom, int id, bool previous, ref int budget)
    {
        for (int i = ElementSibling(dom, id, previous, ref budget); i >= 0; i = ElementSibling(dom, i, previous, ref budget))
            if (SameType(dom, i, id)) return true;
        return false;
    }

    private static bool MatchNth(DomTree dom, int id, in Test test, int scope, ref int budget)
    {
        var group = test.Options;
        if (group != null && !MatchesAny(dom, group, id, scope, ref budget)) return false;
        bool previous = test.Name is "nth-child" or "nth-of-type";
        bool byType = test.Name is "nth-of-type" or "nth-last-of-type";
        var formula = test.Nth!;
        int parent = dom.Parent(id);
        if (formula.Static && parent >= 0 && formula.Parent == parent && formula.Revision == dom.QueryRevision &&
            (!byType || SameType(dom, formula.Last, id)))
        {
            if (id == formula.Last) return formula.Accepts(formula.Position);
            for (int i = ElementSibling(dom, id, true, ref budget); i >= 0; i = ElementSibling(dom, i, true, ref budget))
            {
                if (i == formula.Last)
                {
                    formula.Last = id;
                    formula.Position += previous ? 1 : -1;
                    return formula.Accepts(formula.Position);
                }
                if ((!byType || SameType(dom, i, id)) && (group == null || MatchesAny(dom, group, i, scope, ref budget))) break;
            }
        }
        int ordinal = 1;
        for (int i = ElementSibling(dom, id, previous, ref budget); i >= 0; i = ElementSibling(dom, i, previous, ref budget))
        {
            if (byType && !SameType(dom, i, id) || group != null && !MatchesAny(dom, group, i, scope, ref budget)) continue;
            ordinal++;
        }
        if (formula.Static && budget > 0)
        {
            formula.Parent = parent;
            formula.Revision = dom.QueryRevision;
            formula.Last = id;
            formula.Position = ordinal;
        }
        return formula.Accepts(ordinal);
    }

    private static bool MatchesAny(DomTree dom, Group group, int id, int scope, ref int budget)
    {
        foreach (var alternative in group.Alternatives)
            if (Matches(dom, alternative, id, ref budget, scope: scope)) return true;
        return false;
    }

    private static string Direction(DomTree dom, int id, ref int budget)
    {
        for (int current = id; current > 0; current = dom.SelectorParent(current))
        {
            Require(--budget >= 0);
            string? dir = dom.Attribute(current, "dir");
            if (string.Equals(dir, "ltr", StringComparison.OrdinalIgnoreCase)) return "ltr";
            if (string.Equals(dir, "rtl", StringComparison.OrdinalIgnoreCase)) return "rtl";
            string tag = dom.Tag(current);
            if (tag != "bdi" && !string.Equals(dir, "auto", StringComparison.OrdinalIgnoreCase))
            {
                if (tag == "input" && dom.InputType(current) == "tel") return "ltr";
                continue;
            }
            if (tag is "input" or "textarea") return FirstDirection(dom.FormValue(current), ref budget) ?? "ltr";
            if (ScanDirection(dom, current, ref budget) is { } result) return result;
        }
        return "ltr";
    }

    private static string? ScanDirection(DomTree dom, int id, ref int budget)
    {
        for (int child = dom.FirstChild(id); child >= 0; child = dom.NextSibling(child))
        {
            Require(--budget >= 0);
            string tag = dom.Tag(child);
            if (tag is "bdi" or "script" or "style" or "textarea") continue;
            if (tag == "#text")
            {
                if (FirstDirection(dom.TextContent(child), ref budget) is { } direction) return direction;
                continue;
            }
            if (dom.Attribute(child, "dir")?.ToLowerInvariant() is "ltr" or "rtl" or "auto") continue;
            if (ScanDirection(dom, child, ref budget) is { } nested) return nested;
        }
        return null;
    }

    private static string? FirstDirection(string text, ref int budget)
    {
        foreach (Rune rune in text.EnumerateRunes())
        {
            Require(--budget >= 0);
            if (rune.Value is 0x200f or 0x061c) return "rtl";
            if (rune.Value == 0x200e) return "ltr";
            if (!Rune.IsLetter(rune)) continue;
            return rune.Value is >= 0x0590 and <= 0x08ff or >= 0xfb1d and <= 0xfdff or
                >= 0xfe70 and <= 0xfeff or >= 0x10800 and <= 0x10fff or >= 0x1e800 and <= 0x1eeff ? "rtl" : "ltr";
        }
        return null;
    }

    private static bool LanguageMatches(DomTree dom, int id, string ranges)
    {
        string? language = null;
        for (int current = id; current > 0; current = dom.SelectorParent(current))
        {
            language = dom.Attribute(current, "xml:lang") ?? dom.Attribute(current, "lang");
            if (language != null) break;
        }
        var tags = language.AsSpan().Trim();
        if (tags.IsEmpty) return false;
        foreach (var range in ranges.AsSpan().Split(','))
            if (LanguageRangeMatches(tags, ranges.AsSpan(range))) return true;
        return false;
    }

    // RFC 4647 extended filtering allows intermediate subtags (e.g. zh-Hans-CN
    // for zh-CN), but a singleton such as a private-use marker ends the search.
    private static bool LanguageRangeMatches(ReadOnlySpan<char> tags, ReadOnlySpan<char> range)
    {
        var tag = tags.Split('-');
        bool first = true;
        foreach (var part in range.Split('-'))
        {
            var word = range[part];
            if (first)
            {
                first = false;
                if (!tag.MoveNext() || word is not "*" && !tags[tag.Current].Equals(word, StringComparison.OrdinalIgnoreCase))
                    return false;
                continue;
            }
            if (word is "*") continue;
            while (true)
            {
                if (!tag.MoveNext()) return false;
                var subtag = tags[tag.Current];
                if (subtag.Equals(word, StringComparison.OrdinalIgnoreCase)) break;
                if (subtag.Length <= 1) return false;
            }
        }
        return !first;
    }
}
