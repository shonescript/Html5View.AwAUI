using System.Text;

namespace Shone.Html5;

internal sealed partial class CssCascade
{
    internal static string? GetProperty(string? cssText, string name)
    {
        if (string.IsNullOrEmpty(cssText)) return null;
        Require(cssText.Length <= MaxInlineLength);
        ReadOnlySpan<char> css = WithoutComments(cssText);
        string? found = null;
        bool important = false;
        while (Next(ref css, out var key, out var value))
        {
            if (!key.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
            bool priority = StripPriority(ref value);
            if (value.IsEmpty || (important && !priority)) continue;
            found = value.ToString();
            important = priority;
        }
        return found;
    }

    internal static string SetProperty(string? cssText, string name, string? value)
    {
        cssText ??= "";
        Require(cssText.Length <= MaxInlineLength && name.Length <= MaxInlineLength && value?.Length is not > MaxInlineLength);
        var replacement = value.AsSpan().Trim();
        if (name.Length == 0 || name.AsSpan().ContainsAnyExcept("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-_") ||
            Boundary(replacement, ";{}") != replacement.Length) return cssText;

        ReadOnlySpan<char> css = WithoutComments(cssText);
        StringBuilder? builder = null;
        while (Next(ref css, out var key, out var old))
        {
            if (key.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
            builder ??= new(cssText.Length + 16);
            builder.Append(key).Append(':').Append(old).Append(';');
        }
        if (!replacement.IsEmpty)
        {
            Require((builder?.Length ?? 0) + name.Length + replacement.Length + 2 <= MaxInlineLength);
            if (builder == null) return string.Concat(name, ":", replacement, ";");
            builder.Append(name).Append(':').Append(replacement).Append(';');
        }
        Require(builder?.Length is not > MaxInlineLength);
        return builder?.ToString() ?? "";
    }

    // Skip separators inside strings, attribute selectors and function arguments.
    private static int Boundary(ReadOnlySpan<char> s, ReadOnlySpan<char> separators, bool ruleBoundary = false)
    {
        int depth = 0;
        char quote = default;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '\\') { i++; continue; }
            if (quote != 0)
            {
                if (c == quote) quote = default;
                continue;
            }
            if (depth == 0 && separators.Contains(c)) return i;
            if (c is '\'' or '"') quote = c;
            // At sheet level a malformed function must not swallow subsequent rules.
            else if (c == '{' || (!ruleBoundary && c is '(' or '[')) depth++;
            else if (depth != 0 && (c == '}' || (!ruleBoundary && c is ')' or ']'))) depth--;
        }
        return s.Length;
    }

    private static string WithoutComments(string s)
    {
        if (!s.Contains("/*", StringComparison.Ordinal)) return s;
        var result = new StringBuilder(s.Length);
        char quote = default;
        int start = 0;
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '\\') { i++; continue; }
            if (quote != 0)
            {
                if (s[i] == quote) quote = default;
            }
            else if (s[i] is '\'' or '"') quote = s[i];
            else if (s[i] == '/' && i + 1 < s.Length && s[i + 1] == '*')
            {
                result.Append(s.AsSpan(start, i - start));
                int end = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0) return result.ToString();
                start = end + 2;
                i = end + 1;
            }
        }
        return result.Append(s.AsSpan(start)).ToString();
    }

    private static bool Next(ref ReadOnlySpan<char> css, out ReadOnlySpan<char> name, out ReadOnlySpan<char> value)
    {
        while (!css.IsEmpty)
        {
            int end = Boundary(css, ";");
            var item = css[..end];
            css = end == css.Length ? default : css[(end + 1)..];
            int colon = item.IndexOf(':');
            if (colon <= 0) continue;
            name = item[..colon].Trim();
            value = item[(colon + 1)..].Trim();
            if (!name.IsEmpty && !value.IsEmpty) return true;
        }
        name = value = default;
        return false;
    }

    private static bool StripPriority(ref ReadOnlySpan<char> value)
    {
        int bang = value.LastIndexOf('!');
        if (bang < 0 || !value[(bang + 1)..].Trim().Equals("important", StringComparison.OrdinalIgnoreCase)) return false;
        value = value[..bang].TrimEnd();
        return true;
    }

    // Expand shorthands before comparing priority. Collapse repeats to a single
    // winner per longhand, then pack the occupied slots for cheap rule replay.
    private static int Compile(ReadOnlySpan<char> css, Span<Declaration> buffer)
    {
        buffer.Clear();
        Span<char> keyBuffer = stackalloc char[32];
        Span<char> valueBuffer = stackalloc char[512];
        while (Next(ref css, out var name, out var value))
        {
            ulong rank = StripPriority(ref value) ? Important : 0;
            if (value.IsEmpty || name.Length > keyBuffer.Length || value.Length > valueBuffer.Length) continue;
            int nk = name.ToLowerInvariant(keyBuffer), nv = value.ToLowerInvariant(valueBuffer);
            if (nk < 0 || nv < 0) continue;
            ParseDeclaration(keyBuffer[..nk], valueBuffer[..nv], rank, buffer);
        }
        int count = 0;
        for (int i = 0; i < buffer.Length; i++)
            if (buffer[i].Rank != 0) buffer[count++] = buffer[i];
        return count;
    }
}
