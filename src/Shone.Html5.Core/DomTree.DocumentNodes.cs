using System.Net;
using System.Text;
using Acornima;
using Jaunt;

namespace Shone.Html5;

internal sealed partial class DomTree
{
    private static bool LooksLikeDocNodes(string input, bool trusted)
    {
        var text = input.AsSpan().TrimStart();
        if (text.IsEmpty || text[0] == '<') return false;
        if (text[0] is '{' or '[' or '(' || trusted &&
            (text.StartsWith("const ") || text.StartsWith("let ") || text.StartsWith("var ")))
            return text.Contains('{') && text.Contains("type", StringComparison.Ordinal);

        int end = 0;
        while (end < text.Length && char.IsAsciiLetterOrDigit(text[end])) end++;
        if (!DocumentTags.GetAlternateLookup<ReadOnlySpan<char>>().Contains(text[..end])) return false;
        var rest = text[end..].TrimStart();
        if (rest.StartsWith(".")) return rest[1..].ContainsAny('{', '\'', '"');
        return !rest.IsEmpty && rest[0] is '{' or '\'' or '"';
    }

    /// <summary>将 Jaunt 文档节点或节点数组转换为 HTML。只有可信文档允许表达式求值。</summary>
    private static string JauntToHtml(string jaunt, bool trusted)
    {
        if (jaunt.Length > DocumentNodes.Options.CompileOptions.MaxSourceLength)
            throw new InvalidOperationException("Document node input budget exceeded.");
        using var engine = new JsEngine(DocumentNodes.Options);
        using var root = engine.BeginExecution();
        try
        {
            JsValue nodes = trusted ? root.Evaluate(ExpandTextNodes(jaunt)) : root.FromObject(jaunt, DocumentNodes.Instance);
            string html = root.ToObject(nodes, DocumentNodes.Instance);
            root.Complete();
            return NormalizeInput(html);
        }
        catch (Exception ex) when (ex is JsConversionException or JsCompileException or JsException or ParseErrorException)
        {
            // Never reinterpret markup inside an invalid node literal as live HTML.
            return NormalizeInput(WebUtility.HtmlEncode(jaunt));
        }
    }

    // The pinned Jaunt.X reader expects a body after a dotted name. Expand h1.'text'
    // without changing quoted names (button.'save as' {...}), comments or string contents.
    private static string ExpandTextNodes(string source)
    {
        if (!source.Contains('.')) return source;
        var lexer = new Tokenizer(source);
        StringBuilder? result = null;
        int start = 0;
        Token previous = default, current = default;
        while (true)
        {
            var next = lexer.GetToken();
            if (previous.Kind == TokenKind.Punctuator && previous.StringValue == "." &&
                current.Kind == TokenKind.StringLiteral && next.Kind != TokenKind.StringLiteral && next.StringValue != "{")
            {
                result ??= new StringBuilder();
                result.Append(source, start, previous.Start - start).Append("{value:").Append(current.GetRawValue(source)).Append('}');
                start = current.End;
            }
            if (next.Kind == TokenKind.EOF) break;
            previous = current;
            current = next;
        }
        return result?.Append(source, start, source.Length - start).ToString() ?? source;
    }

    private sealed class DocumentNodes : JsTypeInfo<string>
    {
        internal static readonly DocumentNodes Instance = new();
        internal static readonly JsEngineOptions Options = new()
        {
            Profile = JsProfile.Hardened,
            CompileOptions = new JsCompileOptions
            {
                MaxSourceLength = 1024 * 1024, MaxNestingDepth = MaxDepth, MaxNodes = 128 * 1024,
                Timeout = TimeSpan.FromSeconds(2)
            },
            Limits = new JsLimits
            {
                Timeout = TimeSpan.FromSeconds(2), MaxInstructions = 2_000_000, MaxStackDepth = 128,
                MaxPendingJobs = 256, MaxTrackedBytes = 64 << 20, MaxStringLength = 1 << 20, MaxOutputBytes = 16 << 20
            }
        };

        // Jaunt's Evaluate also runs expressions in DOCNODE properties. For inert pages use
        // its data-only channel and Acornima tokens, never an evaluator or a JS callback.
        public override JsValue Write(JsConversionContext context, string source)
        {
            try { return new LiteralReader(context, new Tokenizer(source)).Read(); }
            catch (ParseErrorException error) { throw context.Fail(error.Message); }
        }

        private sealed class LiteralReader(JsConversionContext context, Tokenizer lexer)
        {
            private Token _token = lexer.GetToken();
            private Token Next()
            {
                var token = _token;
                _token = lexer.GetToken();
                return token;
            }

            private bool Take(string punctuation)
            {
                if (_token.Kind != TokenKind.Punctuator || _token.StringValue != punctuation) return false;
                Next();
                return true;
            }

            private string Name() => _token.Kind is TokenKind.Identifier or TokenKind.Keyword or TokenKind.StringLiteral
                ? Next().StringValue! : throw context.Fail("Expected a document node name.");

            internal JsValue Read()
            {
                var roots = context.CreateArray();
                while (_token.Kind != TokenKind.EOF)
                {
                    context.Append(roots, Value(0));
                    Take(";");
                }
                return roots;
            }

            private JsValue Value(int depth)
            {
                if (depth > MaxDepth) throw context.Fail("Document node nesting limit exceeded.");
                if (Take("("))
                {
                    var value = Value(depth + 1);
                    if (!Take(")")) throw context.Fail("Expected ')'.");
                    return value;
                }
                if (Take("["))
                {
                    var array = context.CreateArray();
                    while (!Take("]"))
                    {
                        context.Append(array, Value(depth + 1));
                        if (Take("]")) break;
                        if (!Take(",")) throw context.Fail("Expected ',' or ']'.");
                    }
                    return array;
                }
                if (_token.Kind == TokenKind.StringLiteral) return context.String(Next().StringValue);
                if (_token.Kind == TokenKind.BooleanLiteral) return Next().BooleanValue!.Value;
                if (_token.Kind == TokenKind.NullLiteral) { Next(); return JsValue.Null; }
                bool negative = Take("-");
                if (negative || Take("+") || _token.Kind == TokenKind.NumericLiteral)
                {
                    if (_token.Kind != TokenKind.NumericLiteral) throw context.Fail("Expected a number.");
                    double number = Next().NumericValue!.Value;
                    return negative ? -number : number;
                }
                if (Take("{")) return Body(context.CreateObject(), depth, false);
                return Node(Name(), depth);
            }

            private JsValue Node(string tag, int depth)
            {
                if (depth > MaxDepth) throw context.Fail("Document node nesting limit exceeded.");
                var node = context.CreateObject();
                context.SetProperty(node, "type", context.String(tag));
                if (Take("."))
                {
                    bool quoted = _token.Kind == TokenKind.StringLiteral;
                    var name = Name();
                    if (quoted && _token.Kind != TokenKind.StringLiteral && _token.StringValue != "{")
                    {
                        context.SetProperty(node, "value", context.String(name));
                        return node;
                    }
                    context.SetProperty(node, "name", context.String(name));
                }
                if (Take("{")) return Body(node, depth, true);
                if (_token.Kind != TokenKind.StringLiteral) throw context.Fail("Expected a document node body.");
                context.SetProperty(node, "value", context.String(Next().StringValue));
                return node;
            }

            private JsValue Body(JsValue node, int depth, bool declaration)
            {
                JsValue children = default;
                while (!Take("}"))
                {
                    if (declaration && _token.Kind is TokenKind.NumericLiteral or TokenKind.BooleanLiteral or TokenKind.NullLiteral or TokenKind.Punctuator)
                        context.SetProperty(node, "value", Value(depth + 1));
                    else
                    {
                        bool quoted = _token.Kind == TokenKind.StringLiteral;
                        string key = Name();
                        if (Take(":") || declaration && _token.Kind == TokenKind.StringLiteral)
                            context.SetProperty(node, key, Value(depth + 1));
                        else if (declaration && quoted && _token.StringValue is "," or "}")
                            context.SetProperty(node, "value", context.String(key));
                        else if (declaration)
                        {
                            if (children.IsUndefined) children = context.CreateArray();
                            context.Append(children, Node(key, depth + 1));
                        }
                        else throw context.Fail("Expected a property value.");
                    }
                    if (Take("}")) break;
                    if (!Take(",") && !Take(";")) throw context.Fail("Expected a document node separator.");
                }
                if (!children.IsUndefined) context.SetProperty(node, "children", children);
                return node;
            }
        }

        public override string Read(JsConversionContext context, JsValue value)
        {
            var html = new StringBuilder();
            WriteNode(value, 0);
            return html.ToString();

            void WriteNode(JsValue node, int depth)
            {
                if (depth > MaxDepth) throw context.Fail("Document node nesting limit exceeded.");
                if (node.IsNullOrUndefined) return;
                if (node.IsArray)
                {
                    foreach (var item in context.GetArrayItems(node)) WriteNode(item, depth + 1);
                    return;
                }
                if (!node.IsObject)
                {
                    Append(WebUtility.HtmlEncode(node.ToString()));
                    return;
                }
                if (!context.TryGetProperty(node, "type", out var type) || !type.IsString ||
                    !DocumentTags.TryGetValue(type.AsString(), out string? tag))
                    throw context.Fail("Unknown document node type.");

                html.Append('<').Append(tag);
                foreach (var (key, field) in context.GetEntries(node))
                {
                    if (key is "type" or "value" or "children") continue;
                    if (key is "attrs" or "attributes" && field.IsObject)
                    {
                        foreach (var (name, attribute) in context.GetEntries(field)) Attribute(name, attribute);
                    }
                    else Attribute(key, field);
                }
                html.Append('>');
                if (IsVoid(tag)) return;
                context.TryGetProperty(node, "value", out var content);
                if (IsRaw(tag))
                {
                    if (!content.IsNullOrUndefined && !content.IsObject)
                        Append(content.ToString().Replace("</" + tag, "<\\/" + tag, StringComparison.OrdinalIgnoreCase));
                }
                else
                {
                    WriteNode(content, depth + 1);
                    if (context.TryGetProperty(node, "children", out var children)) WriteNode(children, depth + 1);
                }
                html.Append("</").Append(tag).Append('>');
            }

            void Attribute(string name, JsValue field)
            {
                if (field.IsNullOrUndefined || field.IsObject || field.IsBoolean && !field.AsBoolean()) return;
                if (name.Length == 0 || name.StartsWith("on", StringComparison.OrdinalIgnoreCase) ||
                    name.AsSpan().ContainsAnyExcept("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-_:.")) return;
                html.Append(' ');
                Append(name);
                if (field.IsBoolean) return;
                html.Append("=\"");
                Append(WebUtility.HtmlEncode(field.ToString()));
                html.Append('"');
            }

            void Append(string text)
            {
                if (text.Length > (16 << 20) - html.Length) throw context.Fail("HTML output budget exceeded.");
                html.Append(text);
            }
        }
    }
}
