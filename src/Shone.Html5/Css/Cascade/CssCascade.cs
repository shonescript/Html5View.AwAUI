using System.Numerics;

namespace Shone.Html5;

// A stylesheet snapshot. Ancestor filters and static parent matches are only
// reusable within a single DOM revision. State and container queries stay live.
public sealed partial class CssCascade
{
    private readonly DomTree _dom;
    private readonly RuleIndex _rules = new();
    private RuleIndex? _beforeRules, _afterRules;
    public bool HasPseudoRules => _beforeRules != null || _afterRules != null;
    private readonly HashSet<string> _ancestorAttributes = new(StringComparer.OrdinalIgnoreCase);
    private const string Whitespace = " \t\r\n\f";
    private const int MaxInlineLength = 65_536;
    private const int MaxSheetLength = DomTree.MaxStyleSheetBytes;
    private const ulong Important = 1UL << 63, Inline = 1UL << 62;
    // Reserve a bit above specificity for encapsulation. A host declaration
    // loses to outer author declarations, except when both are important.
    private const ulong Inner = 1UL << 61;
    private static ulong Priority(ulong declaration, ulong rank)
    {
        ulong important = declaration & Important;
        if ((rank & Inline) != 0) return important | Inline;
        ulong context = (rank & OuterPart) != 0 ? (important == 0 ? 3UL : 0UL) :
            (rank & Inner) != 0 ? (important == 0 ? 0UL : 3UL) : 1UL;
        return important | (context << 61) | ((rank & (OuterPart - 1)) ^ (important == 0 ? 0 : LayerMask));
    }

    private sealed record HostRule(Part[] Parts, ulong Rank, VariableBlock Block, Guard? Guard, bool Starting);
    private List<HostRule>? _hostRules;
    private readonly int _host;
    public CssCascade? HostScope { get; set; }
    public CssVariableEnvironment? HostVariables { get; set; }

    private sealed record Part(string? Tag, Test[] Tests, bool Direct, bool Adjacent, bool General);
    public bool Relational { get; private set; }
    private static readonly Group Anchor = new([], 0);
    public bool Structural { get; private set; }
    public int AdjacentDepth { get; private set; }
    private readonly record struct Test(string Name, char Op, string Value, bool Negated = false, Group? Options = null, NthFormula? Nth = null);
    private sealed record Group(Part[][] Alternatives, ulong Specificity);

    private readonly Func<int, BoxStyle> _containerStyleAt;

    public CssCascade(DomTree dom) : this(dom, static _ => default) { }

    public CssCascade(DomTree dom, Func<int, BoxStyle> containerStyleAt, string? scopedSheet = null, int host = -1)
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
        int layerOrder = 0;
        _layerRoot?.Number(ref layerOrder);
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
            if (css[open] == ';')
            {
                if (scope.IsEmpty) ReadLayerStatement(css[cursor..open].Trim());
                cursor = open + 1;
                continue;
            }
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
            if (!scope.IsEmpty) group ??= CompileGroup(scope, parent ?? ScopeParent, 0);
            if (group is { Alternatives.Length: 0 }) continue;
            if (group != null) header = RelativeSelectors(header);
            if (HasTopLevelBrace(body)) ParseRules(body, block, ref order, depth + 1, header, group);
            else Emit(header, body, block, ref order, group ?? ScopeParent);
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

    private static Group CompileGroup(ReadOnlySpan<char> list, Group? parent, int depth, bool strict = false, bool supports = false)
    {
        Require(depth <= 16);
        ulong maximum = 0;
        List<Part[]> options = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        while (!list.IsEmpty)
        {
            int comma = FindTopLevel(list, ",");
            var selector = list[..comma].Trim();
            if (strict && (selector.IsEmpty || comma == list.Length - 1)) return new([], 0);
            list = comma == list.Length ? default : list[(comma + 1)..];
            if (!seen.Add(selector.ToString())) continue;
            Require(seen.Count <= 1024);
            ulong rank = 0;
            var parts = ParseSelector(selector, ref rank, out _, out _, out _, parent, depth, supports);
            if (strict && parts == null) return new([], 0);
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
        parent ??= ScopeParent;
        int count = Prepare(declarations, buffer, out var variables);
        ReadContent(declarations, out bool hasContent, out var content, out bool contentImportant);
        if (count == 0 && variables == null && !hasContent) return;
        var values = buffer[..count].ToArray();
        VariableBlock? hostBlock = null;
        while (!selectors.IsEmpty)
        {
            int comma = FindTopLevel(selectors, ",");
            var selector = selectors[..comma].Trim();
            selectors = comma == selectors.Length ? default : selectors[(comma + 1)..];
            PseudoTarget target = StripPseudoTarget(ref selector, out string? argument);
            if (target == PseudoTarget.Invalid || target == PseudoTarget.None && count == 0 && variables == null) continue;
            Require(++order <= 32_768);
            if (_readingStart && target != PseudoTarget.None) continue;
            HasStartingStyle |= _readingStart;
            if (target is PseudoTarget.Part or PseudoTarget.Slotted)
            {
                hostBlock ??= new(variables?.Custom ?? [], variables?.Deferred ?? declarations.ToString());
                AddBoundaryRule(target, argument!, selector, parent, (ulong)order, hostBlock);
                continue;
            }
            if (selector.StartsWith(":host", StringComparison.OrdinalIgnoreCase))
            {
                if (_host < 0) continue;
                ulong rank = (ulong)order;
                var parts = ParseSelector(selector, ref rank, out _, out _, out _, parent);
                if (parts == null) continue;
                if (parts.Length == 1)
                {
                    if (target != PseudoTarget.None || !IsHostPart(parts[0])) continue;
                    RegisterDependencies(parts, false);
                    // Compile into the outer cascade at substitution time. Handles
                    // for fonts, gradients, grid tracks, etc. are snapshot-local.
                    hostBlock ??= new(variables?.Custom ?? [], variables?.Deferred ?? declarations.ToString());
                    (_hostRules ??= []).Add(new(parts, rank, hostBlock, _guard, _readingStart));
                    continue;
                }
            }
            Index(selector, (ulong)order, values, variables, target,
                target == PseudoTarget.None ? null : content, target != PseudoTarget.None && hasContent, contentImportant, parent, argument);
        }
    }

    private static bool HasTopLevelBrace(ReadOnlySpan<char> css) => FindTopLevel(css, "{") != css.Length;

    // Bracket/function-aware scanner shared by the bounded nesting pass. Quotes and
    // escapes protect punctuation in strings (including braces and commas).
    public static int FindTopLevel(ReadOnlySpan<char> css, ReadOnlySpan<char> separators)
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

    public bool AffectsDescendants(string attributeName) => _ancestorAttributes.Contains(attributeName);

    public BoxStyle Compute(int id, in BoxStyle inherited) => Compute(id, inherited, out _);

    private Dictionary<string, int>? _svgPaintValues;
    private List<string>? _svgPaints;
    private Dictionary<int, SvgPaint>? _htmlSvgPaint;
    public readonly record struct SvgPaint(string? Fill, string? Stroke, string? Width, string? DashArray,
        string? DashOffset, string? Cap, string? Join, string? MiterLimit, string? FillRule, string? FillOpacity, string? StrokeOpacity)
    {
        public string? Color { get; init; }
        public string? ViewportWidth { get; init; }
        public string? ViewportHeight { get; init; }
        public string? Opacity { get; init; }

        public string? Value(string name) => name switch
        {
            "color" => Color, "width" => ViewportWidth, "height" => ViewportHeight, "opacity" => Opacity,
            "stroke-miterlimit" => MiterLimit,
            "fill" => Fill, "stroke" => Stroke, "stroke-width" => Width, "stroke-dasharray" => DashArray,
            "stroke-dashoffset" => DashOffset, "stroke-linecap" => Cap, "stroke-linejoin" => Join,
            "fill-rule" => FillRule, "fill-opacity" => FillOpacity, "stroke-opacity" => StrokeOpacity,
            _ => null
        };

        public SvgPaint Inherit(in SvgPaint basis) => new(Fill ?? basis.Fill, Stroke ?? basis.Stroke, Width ?? basis.Width,
            DashArray ?? basis.DashArray, DashOffset ?? basis.DashOffset, Cap ?? basis.Cap, Join ?? basis.Join,
            MiterLimit ?? basis.MiterLimit, FillRule ?? basis.FillRule, FillOpacity ?? basis.FillOpacity, StrokeOpacity ?? basis.StrokeOpacity);
    }

    // HTML ancestors can supply inherited presentation properties to an
    // inline SVG. Keep only their explicit declarations, outside BoxStyle.
    public SvgPaint InheritedVectorPaint(int root)
    {
        SvgPaint inherited = default;
        if (_htmlSvgPaint is not { Count: > 0 }) return inherited;
        for (int n = _dom.FlatParent(root); n > 0; n = _dom.FlatParent(n))
            if (_htmlSvgPaint.TryGetValue(n, out var paint)) inherited = inherited.Inherit(paint);
        return inherited;
    }

    public string? VectorAttribute(int id, string value)
    {
        var resolved = HasVariable(value) ? Expand(value, EnvironmentAt(id)) : value;
        // The SVG reader accepts traditional paint syntax. Resolve CSS Color
        // functions here while the element's variables and color scheme are known.
        if (resolved != null && resolved.Contains('(') &&
            !resolved.StartsWith("url(", StringComparison.OrdinalIgnoreCase) &&
            TryColor(resolved.Trim().ToLowerInvariant(), out var color, colors: ColorsFor(_viewport.Dark)))
            return ColorText(color);
        return resolved;
    }
    public SvgPaint VectorPaint(int id)
    {
        Compute(id, default, out _, out var paint);
        return paint;
    }

    public BoxStyle Compute(int id, in BoxStyle inherited, out bool variablesChanged) =>
        Compute(id, inherited, out variablesChanged, out _);

    public BoxStyle StartingStyle(int id, in BoxStyle inherited) =>
        Compute(id, inherited, out _, out _, starting: true);

    private BoxStyle Compute(int id, in BoxStyle inherited, out bool variablesChanged, out SvgPaint paint, bool starting = false)
    {
        paint = default;
        variablesChanged = false;
        string tag = _dom.Tag(id);
        if (id == 0 || tag == "#document")
            return new() { Display = BoxDisplay.Block, Foreground = ColorsFor(_viewport.Dark).CanvasText };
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
        return ComputeElement(id, tag, inherited, out variablesChanged, out paint, starting);
    }

    // Keep the large declaration scratch frame off the text-node path.
    private BoxStyle ComputeElement(int id, string tag, in BoxStyle inherited, out bool variablesChanged,
        out SvgPaint paint, bool starting)
    {
        paint = default;
        variablesChanged = false;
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
                if (!starting && rule.Starting || !inner.RuleContext(rule.Guard, id, ref budget, out int root, out int proximity) ||
                    !Matches(_dom, rule.Parts, id, ref budget, host: id, scope: root)) continue;
                work.Add(rule.Block, RulePriority(rule.Rank, rule.Guard, proximity) | Inner);
            }
        if (_dom.HasShadow) ApplyBoundaryRules(id, ref work, ref budget, starting);
        if (_dom.IsElement(id)) MatchIndex(_rules, id, tag, winners, ref work, budget, starting);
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
        if (_svgPaints != null && !starting)
        {
            string? Read(Declaration value) => value.Number > 0 ? _svgPaints[(int)value.Number - 1] : null;
            for (var p = Property.SvgFill; p <= Property.SvgStrokeOpacity; p++)
            {
                if (winners[(int)p].Rank == 0) continue;
                paint = new(Read(winners[(int)Property.SvgFill]), Read(winners[(int)Property.SvgStroke]),
                    Read(winners[(int)Property.SvgStrokeWidth]), Read(winners[(int)Property.SvgDashArray]),
                    Read(winners[(int)Property.SvgDashOffset]), Read(winners[(int)Property.SvgCap]),
                    Read(winners[(int)Property.SvgJoin]), Read(winners[(int)Property.SvgMiterLimit]), Read(winners[(int)Property.SvgFillRule]),
                    Read(winners[(int)Property.SvgFillOpacity]), Read(winners[(int)Property.SvgStrokeOpacity]));
                break;
            }
            if (!_dom.IsSvg(id))
            {
                if (paint == default) variablesChanged |= _htmlSvgPaint?.Remove(id) == true;
                else if (_htmlSvgPaint == null || !_htmlSvgPaint.TryGetValue(id, out var prior) || prior != paint)
                {
                    (_htmlSvgPaint ??= [])[id] = paint;
                    variablesChanged = true;
                }
            }
        }
        _element = id;
        var hiddenAttribute = _dom.Attribute(id, "hidden");
        bool untilFound = string.Equals(hiddenAttribute, "until-found", StringComparison.OrdinalIgnoreCase);
        if (untilFound && winners[(int)Property.ContentVisibility].Rank == 0)
            ParseLayoutDeclaration("content-visibility", "hidden", 0, winners, this);
        bool hidden = hiddenAttribute != null && !untilFound || tag == "dialog" && _dom.Attribute(id, "open") == null && !_dom.PopoverOpen(id) ||
            tag == "input" && string.Equals(_dom.Attribute(id, "type"), "hidden", StringComparison.OrdinalIgnoreCase);
        var resolved = Resolve(tag, hidden, inherited, winners,
            tag is "ol" or "ul" or "li" ? _dom.Attribute(id, "type") : null,
            tag == "a" && _dom.Attribute(id, "href") != null, tag == "html" && _dom.Tag(_dom.Parent(id)) == "#document");
        if (!starting && _dom.IsSvg(id))
        {
            // Preserve inherited color inside a symbol. currentColor must be
            // resolved against each use instance, not the shared definition.
            var color = winners[(int)Property.Foreground];
            if (color.Rank != 0)
                paint = paint with { Color = color.Unit is Unit.CurrentColor or Unit.Inherit ? "inherit" : ColorText(resolved.Foreground) };
            // The root is already composited by PaintBoxLayer. Descendants
            // have no independent layout boxes, so serialize CSS opacity.
            if (winners[(int)Property.Opacity].Rank != 0 && _dom.IsSvg(_dom.Parent(id)))
                paint = paint with { Opacity = resolved.Opacity.ToString(System.Globalization.CultureInfo.InvariantCulture) };
            if (tag is "use" or "symbol")
                paint = paint with
                {
                    ViewportWidth = resolved.WidthSpecified ? Length(resolved.WidthSize) : null,
                    ViewportHeight = resolved.HeightSpecified ? Length(resolved.HeightSize) : null
                };
        }
        return resolved;

        static string? Length(BoxSize size) => size.Unit switch
        {
            SizeUnit.Pixels => size.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
            SizeUnit.Fraction when size.Offset == 0 => (size.Value * 100).ToString(System.Globalization.CultureInfo.InvariantCulture) + "%",
            _ => null
        };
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

    private static bool Matches(DomTree dom, Part[] parts, int id, ref int budget, int start = 0, int anchor = -1, int host = -1, int scope = 0)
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
                    if (!TestAttributes(dom, part.Tests, id, ref budget, anchor, scope)) continue;
                    if (index + 1 == parts.Length) return true;
                    if (parts[index + 1].Adjacent)
                    {
                        int previous = ElementSibling(dom, id, true, ref budget);
                        while (previous >= 0)
                        {
                            if (Matches(dom, parts, previous, ref budget, index + 1, anchor, host, scope)) return true;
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

    private static bool RelativeMatch(DomTree dom, Part[] parts, int anchor, ref int budget, int scope)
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
                if (dom.IsElement(node) && Matches(dom, parts, node, ref budget, anchor: anchor, scope: scope)) return true;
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

    private static bool TestAttributes(DomTree dom, Test[] tests, int id, ref int budget, int anchor, int scope)
    {
        foreach (ref readonly var test in tests.AsSpan())
        {
            if (test.Op == '@' && test.Options == null) continue;
            if (test.Options is { } group && test.Nth == null)
            {
                if (ReferenceEquals(group, Anchor))
                {
                    if (id != anchor) return false;
                    continue;
                }
                bool found = false;
                for (int current = id; current > 0; current = dom.SelectorParent(current))
                {
                    foreach (var option in group.Alternatives)
                        if (test.Op == 'H' ? RelativeMatch(dom, option, current, ref budget, scope) :
                            Matches(dom, option, current, ref budget, anchor: anchor, scope: scope)) { found = true; break; }
                    if (found || test.Name != "host-context") break;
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
                bool matched = StructuralMatch(dom, id, test, ref budget, scope);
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
        if (words.Length <= word.Length) return words.SequenceEqual(word) && !words.ContainsAny(Whitespace);
        foreach (var range in words.SplitAny(Whitespace))
            if (words[range].SequenceEqual(word)) return true;
        return false;
    }

    private void Index(ReadOnlySpan<char> selector, ulong rank, Declaration[] values, VariableBlock? variables,
        PseudoTarget target, ContentValue? content, bool hasContent, bool contentImportant, Group? parent, string? argument)
    {
        var parts = ParseSelector(selector, ref rank, out string? id, out string? cls, out string? attribute, parent);
        if (parts == null) return;
        if (target != PseudoTarget.None) rank = AddSpecificity(rank, 1UL << 16);
        RegisterDependencies(parts, false);
        var index = target switch
        {
            PseudoTarget.Before => _beforeRules ??= new(),
            PseudoTarget.After => _afterRules ??= new(),
            PseudoTarget.None => _rules,
            _ => PseudoIndex(target, argument)
        };
        index.Add(parts, rank, values, variables, content, hasContent, contentImportant, id, cls, attribute, _guard, _readingStart);
    }

    private readonly HashSet<Group> _registered = new(ReferenceEqualityComparer.Instance);

    public bool UsesControlState { get; private set; }
    public bool UsesFocus { get; private set; }
    public bool UsesPointerState { get; private set; }
    public bool UsesFocusWithin { get; private set; }
    public bool UsesHostContext { get; private set; }
    private HashSet<string>? _contextAttributes;
    private bool _complexContext;
    public bool ContextDependsOn(string? name) =>
        _complexContext || name != null && _contextAttributes?.Contains(name) == true;

    // A simple :host-context(.theme) can only change when an ancestor's
    // class changes or the host moves. Attachment already resolves moved trees.
    private void RegisterContext(Group group)
    {
        UsesHostContext = true;
        foreach (var parts in group.Alternatives)
        {
            if (parts.Length != 1) { _complexContext = true; return; }
            foreach (var test in parts[0].Tests)
            {
                if (test.Options != null || test.Op is ':' or '@' or 'S') { _complexContext = true; return; }
                (_contextAttributes ??= new(StringComparer.OrdinalIgnoreCase)).Add(test.Name);
            }
        }
    }
    public bool UsesFilteredOrdinals { get; private set; }
    public bool UsesFormAggregate { get; private set; }
    public bool UsesTarget { get; private set; }
    public bool UsesTargetWithin { get; private set; }
    public bool UsesDirection { get; private set; }
    public bool BranchDescendants { get; private set; }
    public bool RelationalSiblings { get; private set; }
    public bool RelationalDescendants { get; private set; }
    private readonly record struct SelectorTarget(Part Subject, Part[] Context, int Index);
    private List<(SelectorTarget Target, string? Attribute)>? _relationalSubjects;

    public bool RelationalSubject(int id) => RelationalSubject(id, null);

    internal bool RelationalSubject(int id, string? changedAttribute)
    {
        if (_relationalSubjects == null) return false;
        foreach (var (target, attribute) in _relationalSubjects)
        {
            if (changedAttribute != null && attribute != null &&
                !attribute.Equals(changedAttribute, StringComparison.OrdinalIgnoreCase)) continue;
            if (PossibleTarget(target, id)) return true;
        }
        return false;
    }

    private bool PossibleTarget(SelectorTarget target, int id) =>
        Possible(target.Subject, id) &&
        (ReferenceEquals(target.Subject, target.Context[target.Index]) || Possible(target.Context[target.Index], id)) &&
        PossibleAncestors(target.Context, target.Index, id);

    // A sibling's ancestors are also ancestors of the subject. Skip the
    // sibling itself (it may just have changed), and relax > to descendant.
    // In particular, .panel > svg ~ * cannot affect a body following head.
    private bool PossibleAncestors(Part[] context, int index, int node)
    {
        for (int i = index + 1; i < context.Length; i++)
        {
            if (context[i].Adjacent) continue;
            do node = _dom.SelectorParent(node);
            while (node > 0 && !Possible(context[i], node, checkAncestors: false));
            if (node <= 0) return false;
        }
        return true;
    }

    private bool Possible(Part subject, int node, bool checkAncestors = true)
    {
        for (var part = subject; ; )
        {
            if (part.Tag != null && !_dom.MatchesType(node, part.Tag)) return false;
            foreach (ref readonly var test in part.Tests.AsSpan())
            {
                if (test.Op == '?' && _dom.Attribute(node, test.Name) == null ||
                    test.Op == '=' && _dom.Attribute(node, test.Name) != test.Value ||
                    test.Op == '~' && !HasWord(_dom.Attribute(node, test.Name), test.Value))
                    return false;
            }
            if (RequiredOption(part) is not { } option) return true;
            // :is(.panel > *):has(...) can only be affected inside a panel.
            // Do not recurse into additional ancestor searches on that walk.
            if (checkAncestors && !PossibleAncestors(option, 0, node)) return false;
            part = option[0];
        }
    }

    // Direct :hover and :active rules only need the node's own style. A
    // matching ancestor may also affect descendants. Keep the conservative
    // sibling/relational path for selectors that can leave that subtree.
    internal enum PointerEffect { Local, Subtree, Following, Related }
    private List<(Part Subject, PointerEffect Effect)>? _pointerBranches;

    internal PointerEffect PointerChange(int id)
    {
        if (_pointerBranches == null) return PointerEffect.Local;
        if (_pointerBranches.Count > 256) return PointerEffect.Related;
        var effect = PointerEffect.Local;
        foreach (var (subject, required) in _pointerBranches)
        {
            if (effect >= required || !Possible(subject, id)) continue;
            effect = required;
            if (effect == PointerEffect.Related) break;
        }
        return effect;
    }

    private List<SelectorTarget>? _siblingTargets;
    public bool MayDependOnSibling(int id)
    {
        if (_siblingTargets == null || _siblingTargets.Count > 256) return true;
        foreach (var target in _siblingTargets)
            if (PossibleTarget(target, id)) return true;
        return false;
    }

    private void RegisterDependencies(Part[] parts, bool nested, Part[]? outer = null, int outerIndex = 0,
        bool related = false)
    {
        // For .article :where(h1 + *) the sibling target is still inside
        // .article. Only the rightmost compound shares the outer subject.
        SelectorTarget Target(int index) => index == 0 && outer != null
            ? new(parts[index], outer, outerIndex) : new(parts[index], parts, index);

        for (int i = 0; i < parts.Length; i++)
        {
            int first = i;
            while (first > 0 && parts[first].Adjacent) first--;
            AdjacentDepth = parts[i].General || nested && parts[i].Adjacent
                ? int.MaxValue : Math.Max(AdjacentDepth, i - first);
            if (i > 0 && parts[i].Adjacent) (_siblingTargets ??= []).Add(Target(i - 1));
            foreach (var test in parts[i].Tests)
            {
                if (test.Options is { } group)
                {
                    if (test.Nth != null) UsesFilteredOrdinals = Structural = true;
                    if (test.Name == "host-context") RegisterContext(group);
                    if (test.Op == 'H')
                    {
                        Relational = true;
                        RelationalDescendants |= nested || i > 0;
                        RelationalSiblings |= group.Alternatives.Any(static part => part.Length > 0 && part[^1].Adjacent);
                        // Only a change to data-slot can affect a simple
                        // :has([data-slot=...]) through an attribute mutation.
                        // Structural edits and complex relatives stay unrestricted.
                        string? attribute = group.Alternatives is [[{ Tests: [var condition] },
                            { Tag: null, Tests: [{ Op: '&', Options: var anchor }] }]] && ReferenceEquals(anchor, Anchor) &&
                            condition.Op is '?' or '=' or '~' or '^' or '$' or '*' or '|'
                            ? condition.Name : null;
                        (_relationalSubjects ??= []).Add((Target(i), attribute));
                    }
                    if (_registered.Add(group))
                    {
                        // The rightmost compound of :is(), :not() and :where()
                        // tests the same element. Keep the outer qualifier for
                        // e.g. body:not(:has(...)), never across a combinator,
                        // an nth filter or a shared nesting (&) reference.
                        bool same = test is { Name: "", Op: ':', Nth: null };
                        bool propagate = i == 0 && outer != null;
                        // A nesting reference can be shared by several rules
                        // with different combinators. Classify it conservatively.
                        bool outside = related || parts[i].Adjacent || !same;
                        foreach (var option in group.Alternatives)
                            RegisterDependencies(option, true, same ? propagate ? outer : parts : null, propagate ? outerIndex : i, outside);
                    }
                }
                else if (test.Op == ':')
                {
                    Structural |= test.Name != "root";
                    UsesPointerState |= test.Name is "hover" or "active";
                    if ((nested || i > 0) && test.Name is "hover" or "active")
                        (_pointerBranches ??= []).Add((parts[i], related ? PointerEffect.Related :
                            parts[i].Adjacent ? PointerEffect.Following : PointerEffect.Subtree));
                    UsesFocus |= test.Name is "focus" or "focus-visible";
                    UsesFocusWithin |= test.Name == "focus-within";
                    UsesTarget |= test.Name is "target" or "target-within";
                    UsesTargetWithin |= test.Name == "target-within";
                    UsesDirection |= test.Name == "dir";
                    BranchDescendants |= (nested || i > 0) && test.Name is "hover" or "active" or "focus-within" or "target-within";
                    UsesFormAggregate |= test.Name is "default" or "indeterminate" or "valid" or "invalid" or
                        "user-valid" or "user-invalid";
                    UsesControlState |= test.Name is "checked" or "enabled" or "disabled" or "required" or "optional" or
                        "placeholder-shown" or "link" or "any-link" or "valid" or "invalid" or "in-range" or "out-of-range" or
                        "user-valid" or "user-invalid" or "default" or "indeterminate" or "autofill" or "-webkit-autofill" or
                        "read-only" or "read-write" or "open" or "dir";
                    if (test.Name == "lang") { _ancestorAttributes.Add("lang"); _ancestorAttributes.Add("xml:lang"); }
                    if (test.Name == "dir") _ancestorAttributes.Add("dir");
                    if (test.Name is "read-only" or "read-write") _ancestorAttributes.Add("contenteditable");
                    if (test.Name is "open" or "modal") _ancestorAttributes.Add("open");
                    if (test.Name is "open" or "popover-open") _ancestorAttributes.Add("popover");
                }
                else if (nested || i > 0) _ancestorAttributes.Add(test.Name);
            }
        }
    }

    private static Part[]? ParseSelector(ReadOnlySpan<char> selector, ref ulong rank,
        out string? id, out string? cls, out string? attribute, Group? parent = null, int depth = 0, bool supports = false)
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
            if (supports && selector[0] is not ('*' or '#' or '.' or '[' or ':' or '&') && !SelectorIdentifierStart(selector)) return null;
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
                if (supports && !SelectorIdentifierStart(selector)) return null;
                if (Identifier(ref selector) is not { } name) return null;
                if (kind == ':') name = name.ToLowerInvariant();
                if (kind == ':' && name is "is" or "where" or "not" or "has" && Take(ref selector, '('))
                {
                    int end = FindTopLevel(selector, ")");
                    if (end == selector.Length) return null;
                    bool has = name == "has";
                    var argument = selector[..end].Trim();
                    if (has && (ReferenceEquals(parent, Anchor) || !ValidRelativeList(argument))) return null;
                    var group = has ? CompileGroup(RelativeSelectors(argument), Anchor, depth + 1, true, supports) :
                        CompileGroup(argument, parent, depth + 1, name == "not" || supports, supports);
                    if (group.Alternatives.Length == 0) return null;
                    if (name != "where") rank = AddSpecificity(rank, group.Specificity);
                    tests.Add(new("", has ? 'H' : ':', "", name == "not", group));
                    selector = selector[(end + 1)..];
                    continue;
                }
                rank = AddSpecificity(rank, kind == '#' ? 1UL << 48 : 1UL << 32);
                if (kind == ':')
                {
                    if (name is "host" or "host-context")
                    {
                        if (parts.Count != 0 || tests.Count != 0 || tag != null) return null;
                        Group? condition = null;
                        if (Take(ref selector, '('))
                        {
                            int end = FindTopLevel(selector, ")");
                            if (end == selector.Length) return null;
                            condition = CompileGroup(selector[..end], null, depth + 1, true, supports);
                            if (condition.Alternatives is not [{ Length: 1 }]) return null;
                            selector = selector[(end + 1)..];
                            rank = AddSpecificity(rank, condition.Specificity);
                        }
                        else if (name == "host-context") return null;
                        tests.Add(new(name, '@', "", Options: condition));
                        continue;
                    }
                    if (name == "state" && Take(ref selector, '('))
                    {
                        selector = selector.TrimStart();
                        if (!SelectorIdentifierStart(selector) || Identifier(ref selector) is not { } key ||
                            key.Length > 128 || key.ToLowerInvariant() is "initial" or "inherit" or "unset" or "revert" or "revert-layer" or "default") return null;
                        selector = selector.TrimStart();
                        if (!Take(ref selector, ')')) return null;
                        tests.Add(new(":state", 'S', key));
                        continue;
                    }
                    if (!ReadPseudo(name, ref selector, out var pseudo, parent, depth, supports)) return null;
                    if (pseudo.Options != null) rank = AddSpecificity(rank, pseudo.Options.Specificity);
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

    public sealed class CssComplexityLimitException : Exception { }

    private static void Require(bool withinLimit)
    {
        if (!withinLimit) throw new CssComplexityLimitException();
    }
}
