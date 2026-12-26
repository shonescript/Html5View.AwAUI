using System.Text;

namespace Shone.Html5;

internal sealed partial class CssCascade
{
    private static void ReadContent(ReadOnlySpan<char> declarations, out bool present, out string? content, out bool important)
    {
        present = false;
        content = null;
        important = false;
        ulong rank = 0;
        while (Next(ref declarations, out var name, out var value))
        {
            if (!name.Equals("content", StringComparison.OrdinalIgnoreCase)) continue;
            bool priority = StripPriority(ref value);
            if (!TryContent(value, out var parsed)) continue;
            ulong next = priority ? Important : 0;
            if (present && next < rank) continue;
            present = true;
            content = parsed;
            important = priority;
            rank = next;
        }
    }

    private static bool TryContent(ReadOnlySpan<char> value, out string? content)
    {
        value = value.Trim();
        content = null;
        if (value.Equals("none", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("normal", StringComparison.OrdinalIgnoreCase)) return true;
        if (value.Length < 2 || value.Length > 4098 || value[0] is not ('\'' or '"') || value[^1] != value[0]) return false;
        char quote = value[0];
        var builder = new StringBuilder(value.Length - 2);
        for (int i = 1; i < value.Length - 1; i++)
        {
            char c = value[i];
            if (c == '\\')
            {
                if (++i >= value.Length - 1) return false;
                if (value[i] is '\n' or '\r' or '\f')
                {
                    if (value[i] == '\r' && value[i + 1] == '\n') i++;
                    continue;
                }
                if (char.IsAsciiHexDigit(value[i]))
                {
                    int start = i;
                    while (i < start + 6 && char.IsAsciiHexDigit(value[i])) i++;
                    int code = int.Parse(value[start..i], System.Globalization.NumberStyles.HexNumber,
                        System.Globalization.CultureInfo.InvariantCulture);
                    builder.Append(code != 0 && Rune.IsValid(code) ? char.ConvertFromUtf32(code) : "\uFFFD");
                    if (!Whitespace.Contains(value[i])) i--;
                    else if (value[i] == '\r' && value[i + 1] == '\n') i++;
                    continue;
                }
                c = value[i];
            }
            else if (c == quote) return false;
            if (char.IsControl(c)) return false;
            builder.Append(c);
        }
        content = builder.ToString();
        return true;
    }

    internal BoxStyle PseudoStyle(int id, bool before, BoxStyle parent, out string? content,
        out CssVariableEnvironment? variables)
    {
        var winners = new Declaration[(int)Property.Count];
        VariableWork work = default;
        content = PseudoContent(id, before, winners, ref work);
        variables = work.Compute(EnvironmentAt(id));
        if (work.Deferred != null) ApplyDeferred(work.Deferred, work.Rank, variables, winners);
        if (work.Extra != null)
            foreach (var (css, rank) in work.Extra) ApplyDeferred(css, rank, variables, winners);
        _element = id;
        return Resolve("span", false, parent, winners, null, false, false, variables, pseudo: true);
    }

    internal string? PseudoContent(int id, bool before)
    {
        VariableWork work = default;
        return PseudoContent(id, before, null, ref work);
    }

    private string? PseudoContent(int id, bool before, Declaration[]? values, ref VariableWork work)
    {
        VariableWork matched = default;
        if (!HasPseudoRules || !_dom.IsElement(id)) return null;
        var target = before ? PseudoTarget.Before : PseudoTarget.After;
        string? winner = null;
        ulong winningRank = 0;
        bool found = false;
        int budget = 1_048_576;
        Consider(_pseudoUniversal);
        if (_pseudoTags.TryGetValue(_dom.Tag(id), out var rules)) Consider(rules);
        if (_dom.Attribute(id, "id") is { } key && _pseudoIds.TryGetValue(key, out rules)) Consider(rules);
        if (_dom.Attribute(id, "class") is { } names)
        {
            var lookup = _pseudoClasses.GetAlternateLookup<ReadOnlySpan<char>>();
            var classes = names.AsSpan();
            foreach (var range in classes.SplitAny(Whitespace))
                if (lookup.TryGetValue(classes[range], out rules)) Consider(rules);
        }
        foreach (var (name, bucket) in _pseudoAttributes)
            if (_dom.Attribute(id, name) != null) Consider(bucket);
        work = matched;
        return found ? winner : null;

        void Consider(List<Rule> candidates)
        {
            foreach (var rule in candidates)
            {
                if (rule.Target != target || values == null && !rule.HasContent || !ConditionsMatch(rule.Rank, id) ||
                    !Matches(_dom, rule.Parts, id, ref budget, host: _host)) continue;
                if (values != null)
                {
                    Apply(rule.Values, rule.Rank, values);
                    if (rule.Variables != null) matched.Add(rule.Variables, rule.Rank);
                }
                if (!rule.HasContent) continue;
                ulong rank = rule.ContentImportant ? Important | rule.Rank : rule.Rank;
                if (found && rank < winningRank) continue;
                found = true;
                winningRank = rank;
                winner = rule.Content;
            }
        }
    }
}
