using System.Text;

namespace Shone.Html5;

internal sealed partial class CssCascade
{
    // Resolve only actual url() tokens in the stylesheet snapshot. The CSSOM
    // retains the original declaration, including its spelling and relative URL.
    internal static string ResolveSheetUrls(string input, Uri address)
    {
        if (!input.Contains("url(", StringComparison.OrdinalIgnoreCase) &&
            !input.Contains("image-set(",StringComparison.OrdinalIgnoreCase)) return input;
        string source = WithoutComments(input);
        StringBuilder? result = null;
        int offset = 0, depth = 0, set = -1;
        char quote = default;
        for (int i = 0; i < source.Length; i++)
        {
            char c = source[i];
            if (c == '\\') { i++; continue; }
            if (quote != default) { if (c == quote) quote = default; continue; }
            if (c=='(')
            {
                depth++;
                if(i>=9 && source.AsSpan(i-9,9).Equals("image-set",StringComparison.OrdinalIgnoreCase))set=depth;
                continue;
            }
            if (c==')'){if(set==depth)set=-1;depth=Math.Max(0,depth-1);continue;}
            if (c is '\'' or '"')
            {
                if(set==depth)
                {
                    int n=source.AsSpan(i+1).IndexOf(c);
                    if(n is >0 and <=4096 && source[i+1]!='#' && !source.AsSpan(i+1,n).ContainsAny("\\\r\n\f") &&
                        Uri.TryCreate(address,source.Substring(i+1,n),out var resolved) && resolved.Scheme is "http" or "https" &&
                        resolved.UserInfo.Length==0 && resolved.AbsoluteUri.Length<=4096)
                    {
                        result??=new(source.Length);
                        result.Append(source.AsSpan(offset,i-offset)).Append("url(\"").Append(resolved.AbsoluteUri).Append("\")");
                        Require(result.Length <= MaxSheetLength);
                        i+=n+1;offset=i+1;continue;
                    }
                }
                quote = c; continue;
            }
            if (c is not ('u' or 'U') || (i > 0 && (char.IsLetterOrDigit(source[i - 1]) || source[i - 1] is '_' or '-')) ||
                !source.AsSpan(i).StartsWith("url(", StringComparison.OrdinalIgnoreCase)) continue;
            var rest = source.AsSpan(i + 4);
            int close = FindTopLevel(rest, ")");
            if (close == rest.Length) break;
            var raw = rest[..close].Trim();
            if (raw.Length > 1 && raw[0] is '"' or '\'' && raw[^1] == raw[0])
            {
                if (raw[1..^1].Contains(raw[0])) { i+=close+4;continue; }
                raw = raw[1..^1];
            }
            else if(raw.ContainsAny(Whitespace) || raw.ContainsAny("'\"()")) { i+=close+4;continue; }
            if (raw.Length is > 0 and <= 4096 && raw[0] != '#' && !raw.ContainsAny("\\\r\n\f") &&
                Uri.TryCreate(address, raw.ToString(), out Uri? uri) && uri.Scheme is "http" or "https" &&
                uri.UserInfo.Length == 0 && uri.AbsoluteUri.Length <= 4096)
            {
                result ??= new(source.Length);
                result.Append(source.AsSpan(offset, i - offset)).Append("url(\"").Append(uri.AbsoluteUri).Append("\")");
                Require(result.Length <= MaxSheetLength);
                offset = i + close + 5;
            }
            i += close + 4;
        }
        if (result == null) return source;
        Require(result.Length + source.Length - offset <= MaxSheetLength);
        return result.Append(source.AsSpan(offset)).ToString();
    }
}
