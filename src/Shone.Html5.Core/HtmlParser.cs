using System.Net;
using System.Text;

namespace Shone.Html5;

internal sealed partial class DomTree
{
    internal readonly record struct ParserScript(int Element, string? Source, bool External, bool Async, bool Defer,
        bool Module = false, int InlineModuleIndex = -1)
    {
        internal bool ParserBlocking => !Module && (!External || !Async && !Defer);
    }

    private static readonly HashSet<string> DocumentTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "html", "head", "body", "title", "style", "script", "main", "article", "section", "nav", "aside", "header", "footer",
        "div", "span", "p", "h1", "h2", "h3", "h4", "h5", "h6", "a", "img", "figure", "figcaption",
        "blockquote", "pre", "code", "em", "strong", "b", "i", "u", "s", "small", "sub", "sup", "mark",
        "br", "hr", "ul", "ol", "li", "dl", "dt", "dd", "table", "caption", "thead", "tbody", "tfoot",
        "tr", "th", "td", "details", "summary", "button", "label"
    };

    private HtmlParser? _parser;
    internal List<string>? InlineModules { get; private set; }

    internal static DomTree Parse(string html, bool pauseForScripts = false, bool document = false,
        bool trustedDocumentNodes = false)
    {
        html = NormalizeInput(html);
        if (LooksLikeDocNodes(html, trustedDocumentNodes)) html = JauntToHtml(html, trustedDocumentNodes);
        var tree = new DomTree { Scripting = pauseForScripts };
        html = NormalizeInput(html);
        if (document && html is ['\uFEFF', ..]) html = html[1..];
        var parser = new HtmlParser(tree, html, document);
        if (parser.Read(pauseForScripts)) tree._parser = parser;
        return tree;
    }

    private static string NormalizeInput(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Length > 16 << 20) throw new InvalidOperationException("HTML input budget exceeded.");
        if (input.Contains('\r')) input = input.Replace("\r\n", "\n").Replace('\r', '\n');
        return input.Contains('\0') ? input.Replace('\0', '\ufffd') : input;
    }

    internal bool Scripting { get; private set; }
    internal int CurrentScript { get; private set; } = -1;
    internal bool ParserComplete => _parser == null;
    internal void SetCurrentScript(int element) => CurrentScript = element;
    internal void WriteMarkup(string markup) => _parser?.Write(markup);
    internal void ContinueAfterScript()
    {
        CurrentScript = -1;
        if (_parser != null && !_parser.Read(true)) _parser = null;
    }

    internal void AbandonParser() => _parser = null;

    private static bool IsVoid(string tag) => tag is "area" or "base" or "br" or "col" or "embed" or "hr" or "img" or
        "input" or "link" or "meta" or "param" or "source" or "track" or "wbr";
    private static bool IsRaw(string tag) => tag is "script" or "js" or "lua" or "py" or "cs" or "lisp" or "style" or "noscript" or "iframe" or "noembed" or
        "noframes" or "xmp" or "plaintext";

    private sealed class HtmlParser(DomTree tree, string html, bool document = false, int root = 0, string context = "", bool svgContext = false)
    {
        // The parser's open-element stack is not the live DOM parent chain. A blocking
        // script can move/remove an open element before its closing token arrives.
        private readonly int _root = root;
        private int _parent = root, _pos, _depth;
        private int[] _ancestors = [];
        private int _html = -1, _head = -1, _body = -1;
        private bool _headClosed;
        private Stack<int>? _templates;
        private List<ParserScript>? _scripts;
        private StringBuilder? _styles;
        private Attr[] _attrs = [];
        private (int Start, int Length)[] _rawValues = [];
        private ReadOnlySpan<char> Remaining => html.AsSpan(_pos);
        private bool InSvg => _parent == _root ? svgContext : tree.IsSvg(_parent);
        private bool _selfClosing;
        private bool InTemplate => _templates is { Count: > 0 };
        private bool InDocument => document && !InTemplate;
        private string Current => _parent == _root ? context : tree.Tag(_parent);

        private void Push(int id)
        {
            if (_depth == MaxDepth) throw new InvalidOperationException("HTML nesting limit exceeded.");
            if (_depth == _ancestors.Length) Array.Resize(ref _ancestors, Math.Max(8, _depth * 2));
            _ancestors[_depth++] = _parent;
            _parent = id;
        }

        // A fragment starts in its context's insertion mode, but its host is not
        // an open element. No end token can pop that host or reach its siblings.
        private enum Mode : byte { Body, Template, Table, Columns, Caption, Section, Row, Cell }
        private Mode _mode = context switch
        {
            "template" => Mode.Template,
            "table" => Mode.Table,
            "colgroup" => Mode.Columns,
            "caption" => Mode.Caption,
            "thead" or "tbody" or "tfoot" => Mode.Section,
            "tr" => Mode.Row,
            _ => Mode.Body
        };
        private int _scope;
        private Stack<(Mode Mode, int Depth)>? _modes;
        private int _form = -1;
        private int _mergedText = -1;
        private StringBuilder? _mergedValue;

        private void PushMode(int id, Mode mode)
        {
            Push(id);
            (_modes ??= new()).Push((_mode, _scope));
            _mode = mode;
            _scope = _depth;
        }

        private void PopTo(int depth)
        {
            if (depth == _depth) return;
            _parent = _ancestors[_depth = depth];
            while (_scope > depth) (_mode, _scope) = _modes!.Pop();
        }

        private int OpenAt(int depth) => depth == _depth ? _parent : _ancestors[depth];
        private bool RealScope => _scope > 0 && tree.Tag(OpenAt(_scope))[0] != '#';
        private bool InTable => _mode is Mode.Table or Mode.Section or Mode.Row;

        // The stack determines which table is active. Its current DOM parent
        // determines where to insert, and can change between blocking scripts.
        private (int Parent, int Before) FosterLocation()
        {
            for (int depth = _scope; depth > 0; depth--)
            {
                int id = OpenAt(depth);
                if (tree.Tag(id) == "#document-fragment") return (id, -1);
                if (tree.Tag(id) != "table") continue;
                int parent = tree.Parent(id);
                return parent >= 0 ? (parent, id) : (_ancestors[depth - 1], -1);
            }
            return (_root, -1);
        }

        private StringBuilder? _writes;
        private int _written, _writeTurns;
        internal void Write(string markup)
        {
            if (markup.Length == 0) return;
            if (_writeTurns >= 64 || markup.Length > (1 << 20) - _written || markup.Length > (16 << 20) - html.Length - (_writes?.Length ?? 0))
                throw new InvalidOperationException("Document write budget exceeded.");
            _written += markup.Length;
            (_writes ??= new()).Append(markup);
        }

        // The same open-element stack spans successive child document writes.
        // Drop each consumed source chunk. Never resume into the main document
        // if the parent script adopted an open element between calls.
        internal void FeedInert(string markup, bool close)
        {
            if (_root == 0 || !document || !Local(_parent) || !Local(_html) || !Local(_head) || !Local(_body))
                throw new InvalidOperationException("Document stream lost its context.");
            for (int i = 0; i < _depth; i++)
                if (!Local(_ancestors[i])) throw new InvalidOperationException("Document stream lost its context.");
            int bytes = Encoding.UTF8.GetByteCount(markup);
            if (bytes > 1_048_576 - _written) throw new InvalidOperationException("Document write budget exceeded.");
            _written += bytes;
            html = NormalizeInput(markup);
            _pos = 0;
            Read(false, close);
            html = "";
            _attrs.AsSpan().Clear();

            bool Local(int node) => node < 0 || node == _root || tree.DocumentOwner(node) == _root;
        }

        internal bool Read(bool pause, bool endOfInput = true)
        {
            if (_root != 0 && (IsRaw(context) || context is "textarea" or "title"))
            {
                AddText(IsRaw(context) ? html : Decode(0, html.Length));
                return false;
            }
            // Re-enter the same tokenizer at the saved insertion point. A nested
            // classic script pauses the stream and shares the document's quota.
            if (_writes is { Length: > 0 })
            {
                html = html.Insert(_pos, NormalizeInput(_writes.ToString()));
                _writes.Clear();
                _writeTurns++;
            }
            int prior = _scripts?.Count ?? 0;
            bool paused = false;
            while (_pos < html.Length)
            {
                if (html[_pos] != '<' || _pos + 1 == html.Length || !IsMarkup(html[_pos + 1])) ReadText();
                else if (Remaining.StartsWith("<!--"))
                {
                    int start = _pos + 4;
                    int end = html.IndexOf("-->", start, StringComparison.Ordinal);
                    if (document || _root != 0) tree.AppendParsed(_parent, tree.CreateComment(html[start..(end < 0 ? html.Length : end)]));
                    _pos = end < 0 ? html.Length : end + 3;
                }
                else if (html[_pos + 1] is '!' or '?')
                {
                    if (document && _html < 0 && tree.ChildWithTag(_root, "#doctype") < 0 && Remaining.StartsWith("<!doctype", StringComparison.OrdinalIgnoreCase))
                    {
                        var declaration = Remaining[9..].TrimStart(" \t\n\r\f");
                        if (declaration.Length > 4 && declaration[..4].Equals("html", StringComparison.OrdinalIgnoreCase) &&
                            (declaration[4] == '>' || IsSpace(declaration[4])))
                            tree.AppendParsed(_root, tree.Add("#doctype", null));
                    }
                    SkipToEnd();
                }
                else if (html[_pos + 1] == '/')
                {
                    _pos += 2;
                    var tag = ReadTag();
                    SkipToEnd();
                    EndTag(tag);
                }
                else ReadElement();
                if (pause && _scripts != null && _scripts.Count > prior && _scripts[^1].ParserBlocking)
                { paused = true; break; }
            }
            FlushMergedText();
            if (!paused && endOfInput && document && _body < 0) EnsureBody();
            if (prior == 0 && _root == 0)
            {
                tree.StyleText = _styles?.ToString() ?? string.Empty;
                if (_scripts != null) tree.Scripts = _scripts.AsReadOnly();
            }
            return paused;
        }

        private void AddText(string text)
        {
            if (text.Length == 0) return;
            if (_mode == Mode.Columns)
            {
                int prefix = 0;
                while (prefix < text.Length && IsSpace(text[prefix])) prefix++;
                if (prefix < text.Length && !RealScope)
                {
                    // A virtual colgroup cannot be popped. Ignore non-space
                    // characters individually, keeping later whitespace too.
                    int count = prefix;
                    for (int i = prefix + 1; i < text.Length; i++) if (IsSpace(text[i])) count++;
                    text = string.Create(count, text, static (buffer, source) =>
                    {
                        int index = 0;
                        foreach (char c in source) if (IsSpace(c)) buffer[index++] = c;
                    });
                    prefix = count;
                }
                if (prefix != 0) tree.AppendParsed(_parent, tree.CreateText(text[..prefix]));
                if (prefix == text.Length) return;
                PopTo(_scope - 1);
                text = text[prefix..];
            }
            // One non-space character moves the entire pending table text run,
            // including decoded entities and surrounding ASCII whitespace.
            if (InTable && _depth == _scope && !text.AsSpan().Trim(Space).IsEmpty)
            {
                var (parent, before) = FosterLocation();
                int previous = before < 0 ? tree.LastChild(parent) : tree.PreviousSibling(before);
                if (tree.Tag(previous) == "#text")
                {
                    // Repeated text between rows must not repeatedly copy a growing
                    // string. Commit before returning control to a blocking script.
                    if (_mergedText != previous)
                    {
                        FlushMergedText();
                        _mergedText = previous;
                        _mergedValue = new StringBuilder(tree.At(previous).Text);
                    }
                    tree.ReserveValues(text.Length);
                    _mergedValue!.Append(text);
                }
                else tree.AppendParsed(parent, tree.CreateText(text), before);
            }
            else tree.AppendParsed(_parent, tree.CreateText(text));
        }

        private void FlushMergedText()
        {
            if (_mergedText < 0) return;
            tree.Mutations?.Character(_mergedText, tree.At(_mergedText).Text!);
            tree.At(_mergedText).Text = _mergedValue!.ToString();
            if (tree.Connected(_mergedText)) tree.Changed?.Invoke(_mergedText, DomChange.Text, null);
            _mergedText = -1;
            _mergedValue = null;
        }

        private void ReadText()
        {
            int start = _pos++;
            while (true)
            {
                int next = html.IndexOf('<', _pos);
                if (next < 0) { _pos = html.Length; break; }
                if (next + 1 < html.Length && IsMarkup(html[next + 1])) { _pos = next; break; }
                _pos = next + 1;
            }
            if (InDocument && _body < 0)
            {
                int bodyStart = start;
                while (bodyStart < _pos && IsSpace(html[bodyStart])) bodyStart++;
                if (_head >= 0 && bodyStart > start) AddText(html[start..bodyStart]);
                if (bodyStart == _pos) return;
                EnsureBody();
                start = bodyStart;
            }
            AddText(Decode(start, _pos));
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

        private int Insert(int parent, string tag, int count = 0, int before = -1)
        {
            int id = tree.Add(tag, null);
            ref var node = ref tree.At(id);
            node.Svg = tag == "svg" || InSvg;
            if (count != 0)
            {
                if (count > MaxAttributes - tree._attributeCount) throw new InvalidOperationException("DOM attribute budget exceeded.");
                int chars = 0;
                for (int i = 0; i < count; i++)
                {
                    chars += _attrs[i].Value.Length;
                    if (_attrs[i].Name == "onwheel") tree.TrackInlineWheel(id);
                }
                tree.ReserveValues(chars);
                tree._attributeCount += count;
                node.Attributes = _attrs[..count];
                if (node.Svg)
                {
                    foreach (ref var attr in node.Attributes.AsSpan())
                        if (attr.Name is "viewbox" or "preserveaspectratio")
                            attr = new(attr.Name == "viewbox" ? "viewBox" : "preserveAspectRatio", attr.Value);
                }
                else node.PendingResource = tag is "img" or "canvas" or "video";
            }
            tree.AppendParsed(parent, id, before);
            return id;
        }

        private void EnsureHead()
        {
            if (_html < 0) _html = Insert(_root, "html");
            if (_head < 0) _parent = _head = Insert(_html, "head");
        }

        private void EnsureBody(int count = 0)
        {
            EnsureHead();
            if (_body < 0) _parent = _body = Insert(_html, "body", count);
        }

        private void Merge(int id, int count)
        {
            for (int i = 0; i < count; i++)
                if (tree.Attribute(id, _attrs[i].Name) == null) tree.SetAttribute(id, _attrs[i].Name, _attrs[i].Value);
        }

        private bool DocumentTag(string tag, int count)
        {
            if (tag == "html")
            {
                if (_html < 0) _parent = _html = Insert(_root, tag, count);
                else Merge(_html, count);
                return true;
            }
            if (tag == "head")
            {
                if (_html < 0) _html = Insert(_root, "html");
                if (_head < 0) _parent = _head = Insert(_html, tag, count);
                return true;
            }
            if (tag == "body")
            {
                if (_body < 0) EnsureBody(count);
                else Merge(_body, count);
                return true;
            }
            if (_body < 0)
            {
                if (tag is "base" or "link" or "meta" or "script" or "style" or "template" or "noframes" ||
                    !_headClosed && (tag == "title" || tag == "noscript" && tree.Scripting && _root == 0))
                {
                    EnsureHead();
                    _parent = _head;
                }
                else EnsureBody();
            }
            return false;
        }

        private static bool Heading(ReadOnlySpan<char> tag) => tag.Length == 2 && tag[0] is 'h' or 'H' && tag[1] is >= '1' and <= '6';

        private void EndTag(ReadOnlySpan<char> tag)
        {
            if (InSvg)
            {
                // Unsupported HTML-looking tokens in SVG never pop a surrounding HTML scope.
                for (int level = _depth; level > 0 && tree.IsSvg(OpenAt(level)); level--)
                    if (tag.Equals(tree.Tag(OpenAt(level)), StringComparison.OrdinalIgnoreCase)) { PopTo(level - 1); break; }
                return;
            }
            if (tag.Equals("template", StringComparison.OrdinalIgnoreCase))
            {
                if (InTemplate) PopTo(_templates!.Pop());
                return;
            }
            if (_mode == Mode.Columns)
            {
                if (!RealScope || tag.Equals("col", StringComparison.OrdinalIgnoreCase)) return;
                PopTo(_scope - 1);
                if (tag.Equals("colgroup", StringComparison.OrdinalIgnoreCase)) return;
            }
            if (tag.Equals("html", StringComparison.OrdinalIgnoreCase) || tag.Equals("body", StringComparison.OrdinalIgnoreCase)) return;
            if (!InTemplate && tag.Equals("form", StringComparison.OrdinalIgnoreCase)) _form = -1;
            if (tag.Equals("head", StringComparison.OrdinalIgnoreCase))
            {
                if (InDocument && _body < 0) { EnsureHead(); _parent = _html; _headClosed = true; }
                return;
            }
            if (tag.Equals("br", StringComparison.OrdinalIgnoreCase))
            {
                if (InDocument && _body < 0) EnsureBody();
                InsertOrdinary("br", 0);
                return;
            }
            if (!Close(tag) && tag.Equals("p", StringComparison.OrdinalIgnoreCase))
            {
                if (InDocument && _body < 0) EnsureBody();
                InsertOrdinary("p", 0);
            }
        }

        private bool Close(ReadOnlySpan<char> tag, bool implied = false)
        {
            int i = _parent;
            for (int level = _depth - 1; level >= 0; i = _ancestors[level--])
            {
                string open = tree.Tag(i);
                if (open[0] == '#') break;
                if (tag.Equals(open, StringComparison.OrdinalIgnoreCase) || (Heading(tag) && Heading(open)) ||
                    implied && tag is "dt" or "dd" && open is "dt" or "dd")
                {
                    PopTo(level);
                    return true;
                }
                if (open is "html" or "body" or "head" or "table" ||
                    (open is "ol" or "ul" or "menu" && tag.Equals("li", StringComparison.OrdinalIgnoreCase)) ||
                    (open == "dl" && (tag.Equals("dt", StringComparison.OrdinalIgnoreCase) || tag.Equals("dd", StringComparison.OrdinalIgnoreCase))) ||
                    (open == "button" && (implied || tag.Equals("p", StringComparison.OrdinalIgnoreCase)))) break;
                // A matching outer row/group may end an unfinished cell, but an
                // unrelated end tag must never pop through it to a foster parent.
                if (open is "td" or "th" or "tr" or "caption" or "thead" or "tbody" or "tfoot" &&
                    (implied || !IsTableEnd(tag))) break;
            }
            return false;
        }

        private void Prepare(string tag)
        {
            if (tag is "p" or "address" or "article" or "aside" or "blockquote" or "div" or "footer" or "header" or
                "hr" or "main" or "nav" or "ol" or "ul" or "li" or "pre" or "section" or "table" or "form" or "details" or
                "summary" or "figure" or "figcaption" or "dl" or "dt" or "dd" or "menu" or "fieldset" or "hgroup" or "search" || Heading(tag))
                Close("p", implied: true);
            if (_depth > 0 && Heading(tag) && Heading(Current)) PopTo(_depth - 1);
            switch (tag)
            {
                case "li" or "dt" or "dd" or "button" or "a": Close(tag, implied: true); break;
                case "option" or "optgroup":
                    if (Current == "option" && _depth > 0) PopTo(_depth - 1);
                    if (tag == "optgroup" && Current == tag && _depth > 0) PopTo(_depth - 1);
                    break;
            }
        }

        private static bool IsTableEnd(ReadOnlySpan<char> tag) =>
            tag.Equals("table", StringComparison.OrdinalIgnoreCase) || tag.Equals("tr", StringComparison.OrdinalIgnoreCase) ||
            tag.Equals("thead", StringComparison.OrdinalIgnoreCase) || tag.Equals("tbody", StringComparison.OrdinalIgnoreCase) ||
            tag.Equals("tfoot", StringComparison.OrdinalIgnoreCase);

        private int InsertOrdinary(string tag, int count)
        {
            if (!InTable || _depth != _scope || tag is "script" or "style" or "template") return Insert(_parent, tag, count);
            if (tag == "input")
                for (int i = 0; i < count; i++)
                    if (_attrs[i].Name == "type" && _attrs[i].Value.Equals("hidden", StringComparison.OrdinalIgnoreCase))
                        return Insert(_parent, tag, count);
            var (parent, before) = FosterLocation();
            return Insert(parent, tag, count, before);
        }

        // Structural tokens clear fostered open elements, then close only those
        // scopes the token actually ends. Implied nodes own no token attributes.
        private bool TableStart(string tag, int count)
        {
            if (_mode == Mode.Template && tag is not ("base" or "link" or "meta" or "script" or "style" or "template" or "title" or "noframes"))
                _mode = tag switch
                {
                    "caption" or "colgroup" or "thead" or "tbody" or "tfoot" => Mode.Table,
                    "col" => Mode.Columns,
                    "tr" => Mode.Section,
                    "td" or "th" => Mode.Row,
                    _ => Mode.Body
                };
            if (_mode == Mode.Columns)
            {
                if (tag is "col" or "template") return false;
                if (!RealScope) return true;
                PopTo(_scope - 1);
            }
            if (tag == "table") return InTable && !Close("table");
            if (tag == "form" && InTable)
            {
                if (!InTemplate && _form < 0) _form = Insert(_parent, tag, count);
                return true;
            }
            Mode part = tag switch
            {
                "caption" => Mode.Caption,
                "colgroup" or "col" => Mode.Columns,
                "thead" or "tbody" or "tfoot" => Mode.Section,
                "tr" => Mode.Row,
                "td" or "th" => Mode.Cell,
                _ => Mode.Body
            };
            if (part == Mode.Body) return false;
            if (_mode == Mode.Body) return true;
            while (_mode is Mode.Cell or Mode.Caption || _mode == Mode.Row && part != Mode.Cell ||
                   _mode == Mode.Section && part is not (Mode.Row or Mode.Cell))
            {
                if (!RealScope) return true;
                PopTo(_scope - 1);
            }
            PopTo(_scope);
            if (_mode == Mode.Table && part is Mode.Row or Mode.Cell) PushMode(Insert(_parent, "tbody"), Mode.Section);
            if (_mode == Mode.Section && part == Mode.Cell) PushMode(Insert(_parent, "tr"), Mode.Row);
            if (tag == "col")
            {
                PushMode(Insert(_parent, "colgroup"), Mode.Columns);
                Insert(_parent, tag, count);
            }
            else PushMode(Insert(_parent, tag, count), part);
            return true;
        }

        private void ReadElement()
        {
            _pos++;
            string tag = tree.Name(ReadTag());
            int count = ReadAttributes();
            if (count < 0) return;
            if (InSvg)
            {
                int foreign = Insert(_parent, tag, count);
                if (_selfClosing) return;
                if (tag is "script" or "style") ReadRaw(foreign, tag);
                else Push(foreign);
                return;
            }
            if (InDocument)
            {
                if (DocumentTag(tag, count)) return;
            }
            else if ((_root != 0 || InTemplate) && tag is "html" or "head" or "body") return;
            if ((_mode != Mode.Body || tag[0] is 'c' or 't') && TableStart(tag, count)) return;
            Prepare(tag);
            if (tag == "template" && document && _root == 0 && !tree.IsShadowHost(_parent) && tree.CanHostShadow(_parent) &&
                (!InTemplate || tree.ShadowScope(_parent) >= 0))
            {
                for (int a = 0; a < count; a++)
                {
                    if (_attrs[a].Name != "shadowrootmode") continue;
                    string mode = _attrs[a].Value.ToLowerInvariant();
                    if (mode is not ("open" or "closed")) break;
                    var options = mode == "closed" ? ShadowOptions.Closed : ShadowOptions.None;
                    for (int i = 0; i < count; i++)
                        options |= _attrs[i].Name switch
                        {
                            "shadowrootdelegatesfocus" => ShadowOptions.DelegatesFocus,
                            "shadowrootclonable" => ShadowOptions.Clonable,
                            "shadowrootserializable" => ShadowOptions.Serializable,
                            _ => ShadowOptions.None
                        };
                    int shadow = tree.AttachShadow(_parent, options);
                    tree.DeclaredRoots.Add((shadow, _parent, mode));
                    (_templates ??= new()).Push(_depth);
                    PushMode(shadow, Mode.Template);
                    return;
                }
            }
            int id = InsertOrdinary(tag, count);
            if (IsVoid(tag) || tag == "svg" && _selfClosing) return;
            if (tag == "table") { PushMode(id, Mode.Table); return; }
            if (tag == "form" && !InTemplate) _form = id;
            if (tag == "template")
            {
                _templates ??= new();
                if (_templates.Count >= MaxDepth) throw new InvalidOperationException("Template depth exceeded.");
                _templates.Push(_depth);
                PushMode(tree.TemplateContent(id), Mode.Template);
                return;
            }
            if (tag is "pre" or "listing" or "textarea" && _pos < html.Length && html[_pos] == '\n') ++_pos;
            if (IsRaw(tag) && (tag != "noscript" || tree.Scripting && _root == 0) || tag is "title" or "textarea") ReadRaw(id, tag);
            else Push(id);
        }

        // Reuse scratch storage. A parsed element owns exactly one right-sized attribute array.
        private int ReadAttributes()
        {
            _selfClosing = false;
            int count = 0;
            while (_pos < html.Length)
            {
                SkipSpace();
                if (_pos == html.Length) break;
                if (html[_pos] == '>') { _pos++; return count; }
                if (html[_pos] == '/') { _pos++; _selfClosing = _pos < html.Length && html[_pos] == '>'; continue; }
                int start = _pos++;
                while (_pos < html.Length && !IsSpace(html[_pos]) && html[_pos] is not ('=' or '/' or '>')) _pos++;
                string name = tree.Name(html.AsSpan(start, _pos - start));
                SkipSpace();
                int valueStart = _pos, length = 0;
                if (_pos < html.Length && html[_pos] == '=')
                {
                    _pos++;
                    SkipSpace();
                    if (_pos < html.Length && html[_pos] is '\'' or '"')
                    {
                        char quote = html[_pos++];
                        start = _pos;
                        int end = html.IndexOf(quote, start);
                        if (end < 0) { _pos = html.Length; return -1; }
                        _pos = end + 1;
                        valueStart = start;
                        length = end - start;
                    }
                    else
                    {
                        start = _pos;
                        while (_pos < html.Length && !IsSpace(html[_pos]) && html[_pos] != '>') _pos++;
                        valueStart = start;
                        length = _pos - start;
                    }
                }
                int index = 0;
                while (index < count && !ReferenceEquals(_attrs[index].Name, name)) index++;
                if (index < count) continue;
                if (count == MaxAttributesPerElement) throw new InvalidOperationException("DOM attribute budget exceeded.");
                if (count == _attrs.Length)
                {
                    Array.Resize(ref _attrs, Math.Max(4, count * 2));
                    Array.Resize(ref _rawValues, _attrs.Length);
                }
                // Repeated cards often share class/style/metadata verbatim. Compare the
                // source, not a decoded string (e.g. '&amp;amp;' and '&amp;' differ).
                var prior = _rawValues[count];
                bool reuse = name != "id" && length is > 0 and <= 1024 && prior.Length == length &&
                    html.AsSpan(prior.Start, length).SequenceEqual(html.AsSpan(valueStart, length));
                string value = reuse ? _attrs[count].Value : Decode(valueStart, valueStart + length, attribute: true);
                _rawValues[count] = (valueStart, length);
                _attrs[count++] = new(name, value);
            }
            return -1;
        }

        private static ReadOnlySpan<int> C1Replacements =>
        [0x20ac, 0x81, 0x201a, 0x192, 0x201e, 0x2026, 0x2020, 0x2021,
         0x2c6, 0x2030, 0x160, 0x2039, 0x152, 0x8d, 0x17d, 0x8f,
         0x90, 0x2018, 0x2019, 0x201c, 0x201d, 0x2022, 0x2013, 0x2014,
         0x2dc, 0x2122, 0x161, 0x203a, 0x153, 0x9d, 0x17e, 0x178];

        private string Decode(int start, int end, bool attribute = false)
        {
            var text = html.AsSpan(start, end - start);
            return text.Contains('&') ? DecodeReferences(text, attribute) : text.ToString();
        }

        private static string DecodeReferences(ReadOnlySpan<char> text, bool attribute)
        {
            // A character reference never expands past its encoded source length.
            Span<char> output = text.Length <= 512 ? stackalloc char[text.Length] : new char[text.Length];
            int cursor = 0, written = 0;
            while (cursor < text.Length)
            {
                int amp = text[cursor..].IndexOf('&');
                if (amp < 0)
                {
                    text[cursor..].CopyTo(output[written..]);
                    written += text.Length - cursor;
                    break;
                }
                amp += cursor;
                text[cursor..amp].CopyTo(output[written..]);
                written += amp - cursor;
                int next = amp + 1;
                if (next == text.Length) { output[written++] = '&'; break; }
                if (text[next] == '#')
                {
                    if (!DecodeNumeric(text, amp, out int consumed, out int scalar))
                    {
                        output[written++] = '&'; cursor = next; continue;
                    }
                    written += new Rune(scalar).EncodeToUtf16(output[written..]);
                    cursor = amp + consumed;
                    continue;
                }
                int nameEnd = next;
                while (nameEnd < text.Length && nameEnd - next < 32 && char.IsAsciiLetterOrDigit(text[nameEnd])) nameEnd++;
                bool semicolon = nameEnd < text.Length && text[nameEnd] == ';';
                int afterName = nameEnd + (semicolon ? 1 : 0);
                var name = text[next..nameEnd];
                string? replacement = name switch
                {
                    "colon" when semicolon => ":",
                    "apos" when semicolon => "'",
                    "amp" when semicolon => "&",
                    "lt" when semicolon => "<",
                    "gt" when semicolon => ">",
                    "quot" when semicolon => "\"",
                    "nbsp" when semicolon => "\u00a0",
                    "copy" when semicolon => "\u00a9",
                    "reg" when semicolon => "\u00ae",
                    "not" when semicolon => "\u00ac",
                    _ => null
                };
                if (replacement == null && semicolon)
                {
                    string raw = text[amp..afterName].ToString();
                    string decoded = WebUtility.HtmlDecode(raw);
                    if (decoded != raw) replacement = decoded;
                }
                bool legacy = false;
                if (replacement == null)
                {
                    // The legacy subset below has no names longer than four characters.
                    for (int length = Math.Min(4, name.Length); length >= 2; length--)
                    {
                        replacement = name[..length] switch
                        {
                            "amp" => "&",
                            "lt" => "<",
                            "gt" => ">",
                            "quot" => "\"",
                            "nbsp" => "\u00a0",
                            "copy" => "\u00a9",
                            "reg" => "\u00ae",
                            "not" => "\u00ac",
                            _ => null
                        };
                        if (replacement == null) continue;
                        afterName = next + length;
                        legacy = true;
                        break;
                    }
                }
                if (replacement == null || attribute && legacy && afterName < text.Length &&
                    (char.IsAsciiLetterOrDigit(text[afterName]) || text[afterName] == '='))
                {
                    output[written++] = '&'; cursor = next; continue;
                }
                replacement.AsSpan().CopyTo(output[written..]);
                written += replacement.Length;
                cursor = afterName;
            }
            return new string(output[..written]);
        }

        private static bool DecodeNumeric(ReadOnlySpan<char> text, int amp, out int consumed, out int scalar)
        {
            int i = amp + 2, radix = 10;
            if (i < text.Length && text[i] is 'x' or 'X') { radix = 16; i++; }
            int first = i, value = 0;
            for (; i < text.Length; i++)
            {
                int digit = text[i] is >= '0' and <= '9' ? text[i] - '0' :
                    radix == 16 && text[i] is >= 'a' and <= 'f' ? text[i] - 'a' + 10 :
                    radix == 16 && text[i] is >= 'A' and <= 'F' ? text[i] - 'A' + 10 : -1;
                if (digit < 0 || digit >= radix) break;
                value = value > 0x110000 / radix ? 0x110001 : value * radix + digit;
            }
            if (i == first) { consumed = scalar = 0; return false; }
            if (i < text.Length && text[i] == ';') i++;
            scalar = value is 0 or > 0x10ffff or >= 0xd800 and <= 0xdfff ? 0xfffd : value;
            if (value is >= 0x80 and <= 0x9f) scalar = C1Replacements[value - 0x80];
            consumed = i - amp;
            return true;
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
            string text = end == start ? "" : tag is "title" or "textarea" ? Decode(start, end) : html[start..end];
            if (text.Length != 0) tree.AppendParsed(id, tree.CreateText(text));
            if (_root != 0 || InTemplate || tree.IsSvg(id) || !tree.Connected(id)) return;
            if (tag == "style" && tree.StyleSheetsChanged == null)
            {
                _styles ??= new StringBuilder();
                if (_styles.Length != 0) _styles.Append('\n');
                tree.AppendSheet(_styles, id, text);
            }
            else if (tag == "script" && closed && tree.Attribute(id, "src") == null &&
                string.Equals(tree.Attribute(id, "type")?.Trim(), "importmap", StringComparison.OrdinalIgnoreCase))
            {
                // Import maps are inert JSON metadata. Keep only bounded inline maps
                // and install them before module scripts are evaluated.
                int mapBytes = Encoding.UTF8.GetByteCount(text);
                int usedBytes = tree.InlineImportMaps?.Sum(static item => Encoding.UTF8.GetByteCount(item)) ?? 0;
                if ((tree.InlineImportMaps?.Count ?? 0) < 16 && text.Length <= 262_144 && mapBytes <= 524_288 - usedBytes)
                    (tree.InlineImportMaps ??= []).Add(text);
            }
            else if (tag == "script" && closed && tree.Attribute(id, "src") == null &&
                string.Equals(tree.Attribute(id, "type")?.Trim(), "speculationrules", StringComparison.OrdinalIgnoreCase))
            {
                // This is inert JSON. Defer interpretation until the trusted host has set
                // its base address and resource policy, including after a parser pause.
                if (tree.Scripting && text.Length <= 131072 && (tree.SpeculationRules?.Count ?? 0) < 16)
                    (tree.SpeculationRules ??= []).Add(id);
            }
            else if (tag == "script" && closed && tree.Attribute(id, "src") != null &&
                string.Equals(tree.Attribute(id, "type")?.Trim(), "module", StringComparison.OrdinalIgnoreCase))
            {
                if (_scripts?.Count >= 1024) throw new InvalidOperationException("Script count exceeded.");
                bool async = tree.Attribute(id, "async") != null;
                (_scripts ??= []).Add(new(id, null, true, async, !async, Module: true));
            }
            else if (tag == "script" && closed && tree.Attribute(id,"src") == null &&
                string.Equals(tree.Attribute(id,"type")?.Trim(), "module", StringComparison.OrdinalIgnoreCase))
            {
                if (tree.InlineModules?.Count >= 256) throw new InvalidOperationException("Inline module count exceeded.");
                var modules = tree.InlineModules ??= [];
                int moduleIndex = modules.Count;
                modules.Add(text);
                if (_scripts?.Count >= 1024) throw new InvalidOperationException("Inline module script count exceeded.");
                (_scripts ??= []).Add(new(id, text, false, false, true, Module: true, InlineModuleIndex: moduleIndex));
            }
            else if (tag is "script" or "js" && closed && tree.IsClassicScript(id))
            {
                if (_scripts?.Count >= 1024) throw new InvalidOperationException("Inline script count exceeded.");
                bool external = tree.Attribute(id, "src") != null;
                bool async = external && tree.Attribute(id, "async") != null;
                bool defer = external && !async && tree.Attribute(id, "defer") != null;
                (_scripts ??= []).Add(new(id, external ? null : text, external, async, defer));
            }
        }

    }

    internal bool IsClassicScript(int id)
    {
        if (Attribute(id, "nomodule") != null) return false;
        string? type = Attribute(id, "type");
        if (type == null && Attribute(id, "language") is { Length: > 0 } language)
            type = "text/" + language;
        // Data blocks stay in the DOM for the page's own loader. Running an
        // unknown script type here would bypass its dependency ordering.
        return string.IsNullOrWhiteSpace(type) || JavaScriptMime(type.Trim());
    }

    internal static bool JavaScriptMime(string type) =>
        type.ToLowerInvariant() is "text/javascript" or "application/javascript" or
            "text/ecmascript" or "application/ecmascript" or "application/x-javascript" or "text/x-javascript" or
            "application/x-ecmascript" or "text/x-ecmascript" or "text/jscript" or "text/livescript" or
            "text/javascript1.0" or "text/javascript1.1" or "text/javascript1.2" or "text/javascript1.3" or
            "text/javascript1.4" or "text/javascript1.5";
}
