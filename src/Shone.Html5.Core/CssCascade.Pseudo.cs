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

    internal BoxStyle PseudoStyle(int id, bool before, in BoxStyle parent, out string? content,
        out CssVariableEnvironment? variables)
    {
        Span<Declaration> winners = stackalloc Declaration[(int)Property.Count];
        winners.Clear();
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
        return PseudoContent(id, before, default, ref work);
    }

    private string? PseudoContent(int id, bool before, Span<Declaration> values, ref VariableWork work)
    {
        var index = before ? _beforeRules : _afterRules;
        if (index == null || values.IsEmpty && !index.HasContent || !_dom.IsElement(id)) return null;
        return MatchIndex(index, id, _dom.Tag(id), values, ref work, 1_048_576, starting: false);
    }
}
