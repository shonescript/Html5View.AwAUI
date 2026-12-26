using System.Text;

namespace Shone.Html5;

internal sealed partial class CssCascade
{
    // Resolve attr() only on the winning declaration and always against the
    // originating element. Attribute values are text, never CSS to reparse.
    private readonly record struct ContentAttribute(string Prefix, string Name, string Fallback);
    private sealed class ContentValue(string suffix, ContentAttribute[]? attributes)
    {
        internal string Resolve(DomTree dom, int id)
        {
            if (attributes == null) return suffix;
            if (attributes is [{ Prefix.Length: 0 } only] && suffix.Length == 0)
            {
                var value = dom.Attribute(id, only.Name) ?? only.Fallback;
                return value.Length <= 4096 ? value : "";
            }
            var text = new StringBuilder();
            foreach (var part in attributes)
            {
                var value = dom.Attribute(id, part.Name) ?? part.Fallback;
                if (value.Length > 4096 - text.Length - part.Prefix.Length) return "";
                text.Append(part.Prefix).Append(value);
            }
            return suffix.Length > 4096 - text.Length ? "" : text.Append(suffix).ToString();
        }
    }

    private static void ReadContent(ReadOnlySpan<char> declarations, out bool present, out ContentValue? content, out bool important)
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

    private static bool TryContent(ReadOnlySpan<char> value, out ContentValue? content)
    {
        value = value.Trim();
        content = null;
        if (value.Equals("none", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("normal", StringComparison.OrdinalIgnoreCase)) return true;
        if (value.Length is < 2 or > 4098) return false;
        var builder = new StringBuilder(value.Length - 2);
        List<ContentAttribute>? attributes = null;
        while (!value.IsEmpty)
        {
            if (value.StartsWith("attr(", StringComparison.OrdinalIgnoreCase))
            {
                value = value[5..].TrimStart();
                if (!SelectorIdentifierStart(value) || Identifier(ref value) is not { } name) return false;
                value = value.TrimStart();
                if (value.StartsWith("raw-string", StringComparison.OrdinalIgnoreCase)) value = value[10..].TrimStart();
                string prefix = builder.ToString(), fallback = "";
                builder.Clear();
                if (Take(ref value, ','))
                {
                    value = value.TrimStart();
                    if (!ContentString(ref value, builder)) return false;
                    fallback = builder.ToString();
                    builder.Clear();
                    value = value.TrimStart();
                }
                if (!Take(ref value, ')') || attributes?.Count >= 64) return false;
                (attributes ??= []).Add(new(prefix, name, fallback));
            }
            else if (!ContentString(ref value, builder)) return false;
            value = value.TrimStart();
            if (Take(ref value, '/'))
            {
                // The optional spoken alternative does not contribute glyphs.
                value = value.TrimStart();
                if (!ContentString(ref value, new StringBuilder()) || !value.Trim().IsEmpty) return false;
                break;
            }
        }
        content = new(builder.ToString(), attributes?.ToArray());
        return true;
    }

    private static bool ContentString(ref ReadOnlySpan<char> value, StringBuilder builder)
    {
        if (value.Length < 2 || value[0] is not ('\'' or '"')) return false;
        char quote = value[0];
        for (int i = 1; i < value.Length; i++)
        {
            char c = value[i];
            if (c == quote)
            {
                value = value[(i + 1)..];
                return true;
            }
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
                    while (i < value.Length && i < start + 6 && char.IsAsciiHexDigit(value[i])) i++;
                    if (i == value.Length) return false;
                    int code = int.Parse(value[start..i], System.Globalization.NumberStyles.HexNumber,
                        System.Globalization.CultureInfo.InvariantCulture);
                    builder.Append(code != 0 && Rune.IsValid(code) ? char.ConvertFromUtf32(code) : "\uFFFD");
                    if (!Whitespace.Contains(value[i])) i--;
                    else if (value[i] == '\r' && i + 1 < value.Length && value[i + 1] == '\n') i++;
                    continue;
                }
                c = value[i];
            }
            if (char.IsControl(c)) return false;
            builder.Append(c);
        }
        return false;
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
