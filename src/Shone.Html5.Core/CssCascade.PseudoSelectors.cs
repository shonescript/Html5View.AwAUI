namespace Shone.Html5;

internal sealed partial class CssCascade
{
    internal enum PseudoTarget : byte
    {
        None, Before, After, Marker, Selection, Backdrop, Placeholder, FileButton, FirstLetter,
        Highlight, ViewTransition, TargetText, SpellingError, GrammarError, DetailsContent, Part, Slotted, Invalid
    }

    private Dictionary<(PseudoTarget Target, string? Argument), RuleIndex>? _pseudoRules;

    private RuleIndex PseudoIndex(PseudoTarget target, string? argument)
    {
        _pseudoRules ??= [];
        if (_pseudoRules.TryGetValue((target, argument), out var index)) return index;
        Require(_pseudoRules.Count < 512);
        return _pseudoRules[(target, argument)] = new();
    }

    internal bool HasPseudo(PseudoTarget target, string? argument = null) =>
        _pseudoRules?.ContainsKey((target, argument)) == true;

    private static bool SupportsSelector(ReadOnlySpan<char> selector)
    {
        if (selector.IsEmpty || FindTopLevel(selector, ",") < selector.Length) return false;
        var target = StripPseudoTarget(ref selector, out _);
        return target != PseudoTarget.Invalid && SupportsOrdinarySelector(selector);
    }

    // Split only at the top level. Quoted attribute values, escaped colons and
    // arguments of functional pseudo-classes belong to the originating selector.
    private static PseudoTarget StripPseudoTarget(ref ReadOnlySpan<char> selector, out string? argument)
    {
        argument = null;
        if (!selector.Contains(':')) return PseudoTarget.None;
        int offset = 0;
        while (offset < selector.Length)
        {
            var tail = selector[offset..];
            int colon = FindTopLevel(tail, ":");
            if (colon == tail.Length) break;
            offset += colon;
            var suffix = selector[(offset + 1)..];
            if (suffix.StartsWith(':') || suffix.Equals("before", StringComparison.OrdinalIgnoreCase) ||
                suffix.Equals("after", StringComparison.OrdinalIgnoreCase) || suffix.Equals("first-letter", StringComparison.OrdinalIgnoreCase))
            {
                var target = ParsePseudo(selector[offset..], out argument);
                selector = selector[..offset];
                if (selector.IsEmpty) selector = "*";
                else if (selector[^1] is '>' or '+' or '~' || Whitespace.Contains(selector[^1]))
                    selector = selector.ToString() + "*";
                return target;
            }
            offset++;
        }
        return PseudoTarget.None;
    }

    internal static PseudoTarget ParsePseudo(ReadOnlySpan<char> text, out string? argument)
    {
        argument = null;
        if (text.Length > 4096 || !Take(ref text, ':')) return PseudoTarget.Invalid;
        bool legacy = !Take(ref text, ':');
        string? name = Identifier(ref text)?.ToLowerInvariant();
        if (legacy && name is not ("before" or "after" or "first-letter")) return PseudoTarget.Invalid;
        if (text.IsEmpty) return name switch
        {
            "before" => PseudoTarget.Before, "after" => PseudoTarget.After,
            "marker" => PseudoTarget.Marker, "selection" => PseudoTarget.Selection,
            "backdrop" => PseudoTarget.Backdrop, "placeholder" => PseudoTarget.Placeholder,
            "file-selector-button" => PseudoTarget.FileButton, "first-letter" => PseudoTarget.FirstLetter,
            "view-transition" => PseudoTarget.ViewTransition, "target-text" => PseudoTarget.TargetText,
            "spelling-error" => PseudoTarget.SpellingError, "grammar-error" => PseudoTarget.GrammarError,
            "details-content" => PseudoTarget.DetailsContent, _ => PseudoTarget.Invalid
        };
        if (text.Length < 3 || text[0] != '(' || text[^1] != ')') return PseudoTarget.Invalid;
        text = text[1..^1].Trim();
        if (text.IsEmpty || text.Length > 1024) return PseudoTarget.Invalid;
        if (name == "slotted")
        {
            ulong rank = 0;
            try
            {
                if (FindTopLevel(text, ",") < text.Length ||
                    ParseSelector(text, ref rank, out _, out _, out _, supports: true) is not { Length: 1 })
                    return PseudoTarget.Invalid;
            }
            catch (CssComplexityLimitException) { return PseudoTarget.Invalid; }
            argument = text.ToString();
            return PseudoTarget.Slotted;
        }
        if (name is not ("part" or "highlight")) return PseudoTarget.Invalid;
        while (!text.IsEmpty)
        {
            if (!SelectorIdentifierStart(text) || Identifier(ref text) is not { } word ||
                word.ToLowerInvariant() is "initial" or "inherit" or "unset" or "default" or "revert" or "revert-layer" ||
                word.AsSpan().ContainsAny(Whitespace)) return PseudoTarget.Invalid;
            if (name == "highlight" && (word == "none" || !text.IsEmpty)) return PseudoTarget.Invalid;
            argument = argument == null ? word : argument + " " + word;
            if (!text.IsEmpty && !Whitespace.Contains(text[0])) return PseudoTarget.Invalid;
            text = text.TrimStart();
        }
        return name == "part" ? PseudoTarget.Part : PseudoTarget.Highlight;
    }

    // The target inherits from its originating element. Retain the winning
    // declaration bits so UA colors can be used when the author supplied
    // only a font, background, or other independent property.
    internal readonly record struct PseudoData(BoxStyle Style, string? Content, CssVariableEnvironment? Variables,
        bool ColorSet, bool BackgroundSet, bool ContentSet, bool Matched);

    internal PseudoData ResolvePseudo(int id, PseudoTarget target, in BoxStyle parent, string? argument = null)
    {
        Span<Declaration> winners = stackalloc Declaration[(int)Property.Count];
        winners.Clear();
        VariableWork work = default;
        string? content = null;
        bool contentSet = false;
        if (_pseudoRules != null && _pseudoRules.TryGetValue((target, argument), out var index))
            content = MatchIndex(index, id, _dom.Tag(id), winners, ref work, 1_048_576, false, out contentSet);
        var variables = work.Compute(EnvironmentAt(id));
        if (work.Deferred != null) ApplyDeferred(work.Deferred, work.Rank, variables, winners);
        if (work.Extra != null)
            foreach (var (css, rank) in work.Extra) ApplyDeferred(css, rank, variables, winners);
        _element = id;
        bool matched = work.Defines || contentSet;
        foreach (ref readonly var item in winners)
            if (item.Rank != 0) { matched = true; break; }
        var style = Resolve("span", false, parent, winners, null, false, false, variables, pseudo: true);
        return new(style, content, variables, winners[(int)Property.Foreground].Rank != 0,
            winners[(int)Property.Background].Rank != 0, contentSet, matched);
    }
}
