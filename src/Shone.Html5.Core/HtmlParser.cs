using System.Net;
using System.Text;

namespace Shone.Html5;

internal sealed partial class DomTree
{
    private HtmlParser? _parser;

    internal static DomTree Parse(string html, bool pauseForScripts = false)
    {
        ArgumentNullException.ThrowIfNull(html);
        if (html.Length > 16 << 20) throw new InvalidOperationException("HTML input budget exceeded.");
        var tree = new DomTree();
        var parser = new HtmlParser(tree, html);
        if (parser.Read(pauseForScripts)) tree._parser = parser;
        return tree;
    }

    // Stop after the closing tag of each parser-blocking script. Keep only one cursor,
    // not a second parsed tree. The next read resumes against the script-mutated DOM.
    internal void ContinueAfterScript()
    {
        if (_parser != null && !_parser.Read(true)) _parser = null;
    }

    internal void AbandonParser() => _parser = null;
    private sealed class HtmlParser(DomTree tree, string html)
    {
        private int _parent, _pos;
        private List<string>? _scripts;
        private StringBuilder? _styles;
        private ReadOnlySpan<char> Remaining => html.AsSpan(_pos);

        internal bool Read(bool pause)
        {
            int prior = _scripts?.Count ?? 0;
            while (_pos < html.Length)
            {
                if (html[_pos] != '<' || _pos + 1 == html.Length || !IsMarkup(html[_pos + 1]))
                {
                    int start = _pos++;
                    while (_pos < html.Length && !(html[_pos] == '<' && _pos + 1 < html.Length && IsMarkup(html[_pos + 1]))) _pos++;
                    tree.Append(_parent, tree.CreateText(Decode(start, _pos)));
                }
                else if (Remaining.StartsWith("<!--"))
                {
                    int end = html.IndexOf("-->", _pos + 4, StringComparison.Ordinal);
                    _pos = end < 0 ? html.Length : end + 3;
                }
                else if (html[_pos + 1] is '!' or '?') SkipToEnd();
                else if (html[_pos + 1] == '/')
                {
                    _pos += 2;
                    var tag = ReadTag();
                    SkipToEnd();
                    Close(tag);
                }
                else ReadElement();
                if (pause && _scripts != null && _scripts.Count > prior) break;
            }
            if (prior == 0)
            {
                tree.StyleText = _styles?.ToString() ?? string.Empty;
                if (_scripts != null) tree.Scripts = _scripts.AsReadOnly();
            }
            // Subsequent styles are tracked by the live layout tree's DOM notifications.
            return _pos < html.Length;
        }

        private static bool IsMarkup(char c) => char.IsAsciiLetter(c) || c is '!' or '?' or '/';
        private static bool IsSpace(char c) => c is ' ' or '\t' or '\n' or '\r' or '\f';
        private void SkipSpace()
        {
            while (_pos < html.Length && IsSpace(html[_pos])) _pos++;
        }

        private void SkipToEnd()
        {
            int end = html.IndexOf('>', _pos);
            _pos = end < 0 ? html.Length : end + 1;
        }

        private ReadOnlySpan<char> ReadTag()
        {
            int start = _pos;
            while (_pos < html.Length && !IsSpace(html[_pos]) && html[_pos] is not ('/' or '>')) _pos++;
            return html.AsSpan(start, _pos - start);
        }

        private void Close(ReadOnlySpan<char> tag, bool implied = false)
        {
            for (int i = _parent; i > 0; i = tree.Parent(i))
            {
                string open = tree.Tag(i);
                if (tag.Equals(open, StringComparison.OrdinalIgnoreCase))
                {
                    _parent = tree.Parent(i);
                    return;
                }
                if (open == "template" || (implied && open is "ul" or "ol" or "table" or "button")) return;
            }
        }

        private void ReadElement()
        {
            _pos++;
            string tag = tree.Name(ReadTag());
            if (tag is "p" or "address" or "article" or "aside" or "blockquote" or "div" or "footer" or "header" or
                "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "hr" or "main" or "nav" or "ol" or "ul" or "li" or
                "pre" or "section" or "table" or "form") Close("p", implied: true);
            if (tag == "li") Close("li", implied: true);

            int id = tree.Add(tag, null);
            ReadAttributes(id);
            tree.Append(_parent, id);
            switch (tag)
            {
                case "area" or "base" or "br" or "col" or "embed" or "hr" or "img" or "input" or "link" or
                     "meta" or "param" or "source" or "track" or "wbr":
                    break;
                case "script" or "style" or "textarea" or "title" or "noscript" or "iframe" or "noembed" or "noframes" or "xmp" or "plaintext":
                    ReadRaw(id, tag);
                    break;
                default:
                    _parent = id;
                    break;
            }
        }

        private void ReadAttributes(int id)
        {
            while (_pos < html.Length)
            {
                SkipSpace();
                if (_pos == html.Length) break;
                if (html[_pos] == '>') { _pos++; break; }
                if (html[_pos] == '/') { _pos++; continue; }
                int start = _pos++;
                while (_pos < html.Length && !IsSpace(html[_pos]) && html[_pos] is not ('=' or '/' or '>')) _pos++;
                string name = tree.Name(html.AsSpan(start, _pos - start));
                SkipSpace();
                string value = string.Empty;
                if (_pos < html.Length && html[_pos] == '=')
                {
                    _pos++;
                    SkipSpace();
                    if (_pos < html.Length && html[_pos] is '\'' or '"')
                    {
                        char quote = html[_pos++];
                        start = _pos;
                        int end = html.IndexOf(quote, start);
                        _pos = end < 0 ? html.Length : end + 1;
                        value = Decode(start, end < 0 ? html.Length : end);
                    }
                    else
                    {
                        start = _pos;
                        while (_pos < html.Length && !IsSpace(html[_pos]) && html[_pos] != '>') _pos++;
                        value = Decode(start, _pos);
                    }
                }
                // The first occurrence wins, including boolean attributes.
                if (tree.Attribute(id, name) == null) tree.SetAttribute(id, name, value);
            }
        }

        private string Decode(int start, int end)
        {
            string text = html[start..end];
            return text.Contains('&') ? WebUtility.HtmlDecode(text) : text;
        }

        private void ReadRaw(int id, string tag)
        {
            int start = _pos, end = html.Length;
            bool closed = false;
            while (tag != "plaintext" && _pos < html.Length)
            {
                int mark = html.IndexOf("</", _pos, StringComparison.Ordinal);
                if (mark < 0) break;
                _pos = mark + 2;
                int after = _pos + tag.Length;
                if (after >= html.Length || (!IsSpace(html[after]) && html[after] is not ('>' or '/')) ||
                    !Remaining.StartsWith(tag, StringComparison.OrdinalIgnoreCase)) continue;
                end = mark;
                _pos = after;
                SkipToEnd();
                closed = html[_pos - 1] == '>';
                break;
            }
            if (!closed) _pos = html.Length;
            if (end == start) return;
            string text = tag is "title" or "textarea" ? Decode(start, end) : html[start..end];
            tree.Append(id, tree.CreateText(text));
            if (tag is not ("style" or "script")) return;
            for (int i = _parent; i > 0; i = tree.Parent(i))
                if (tree.Tag(i) == "template") return;
            if (tag == "style")
            {
                _styles ??= new StringBuilder();
                if (_styles.Length != 0) _styles.Append('\n');
                _styles.Append(text);
            }
            else if (closed && IsInlineClassic(id))
            {
                if (_scripts?.Count >= 1024) throw new InvalidOperationException("Inline script count exceeded.");
                (_scripts ??= []).Add(text);
            }
        }

        private bool IsInlineClassic(int id)
        {
            if (tree.Attribute(id, "src") != null || tree.Attribute(id, "nomodule") != null) return false;
            string? type = tree.Attribute(id, "type");
            if (type == null && tree.Attribute(id, "language") is { Length: > 0 } language)
                type = "text/" + language;
            return type?.Trim().ToLowerInvariant() is null or "" or "text/javascript" or "application/javascript" or
                "text/ecmascript" or "application/ecmascript" or "application/x-javascript" or "text/x-javascript";
        }
    }
}
