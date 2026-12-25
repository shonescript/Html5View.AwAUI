namespace Shone.Html5;

internal static class JsToHtmlChecks
{
    internal static void Run()
    {
        const string sample = """
            html {
                head {
                    style.'p { color: navy; }',
                    script.'document.title = "示例";',
                },
                body {
                    h1.'标题',
                    p.'A < B & C',
                },
            }
            """;
        foreach (bool trustedNodes in new[] { false, true })
        {
            var page = DomTree.Parse(sample, document: true, trustedDocumentNodes: trustedNodes);
            Equal("p { color: navy; }", page.StyleText);
            Equal("document.title = \"示例\";", page.Scripts.Single().Source);
            Equal("<h1>标题</h1><p>A &lt; B &amp; C</p>", page.InnerHtml(page.Body));
        }

        var nodes = DomTree.Parse("""
            main { id'root', class:'panel',
                details { open:true, hidden:false, summary.'更多', p { value:'前', strong.'后' } },
                button.save { id:'btn', title:'"<&', tabindex:-1, value:'保存' },
                img { alt:'示例', width:42, value:'ignored' }, br {}, hr {},
            }
            """);
        int button = nodes.ById("btn");
        Equal("<main id=\"root\" class=\"panel\"><details open=\"\"><summary>更多</summary><p>前<strong>后</strong></p></details>" +
              "<button name=\"save\" id=\"btn\" title=\"&quot;&lt;&amp;\" tabindex=\"-1\">保存</button>" +
              "<img alt=\"示例\" width=\"42\"><br><hr></main>", nodes.InnerHtml(0));
        nodes.SetText(button, "已保存");
        nodes.SetAttribute(button, "id", "done");
        Equal("已保存", nodes.TextContent(nodes.ById("done")));

        var array = DomTree.Parse("""
            [{type:'P', attrs:{id:'a', 'data-note':'<html>'}, children:[0,false,null,{type:'b',value:'&lt;'}]},
             {"type":"span","attributes":{"id":"b"},"value":"<script>not code</script>"}]
            """);
        Equal("0false<b>&amp;lt;</b>", array.InnerHtml(array.ById("a")));
        Equal("<html>", array.Attribute(array.ById("a"), "data-note"));
        Equal("<script>not code</script>", array.TextContent(array.ById("b")));
        Equal("<p>一</p><p>二</p>", DomTree.Parse("p'一'; p { '二' }").InnerHtml(0));
        Equal("<div><b>内容</b></div>", DomTree.Parse("({type:'div', value:{type:'b', value:'内容'}})").InnerHtml(0));

        const string expression = "p { id:'result', value: 6 * 7 }";
        Equal(expression, DomTree.Parse(expression).TextContent(0));
        using var computed = HtmlDocument.ParseTrusted("main { h1.'计算', " + expression + " }");
        Equal("42", computed.GetText("result"));
        Equal(expression, DomTree.Parse(expression, pauseForScripts: true).TextContent(0));
        using var trusted = HtmlDocument.ParseTrusted("const n = 3; ({ type:'p', id:'out', value:n + 1 });");
        Equal("4", trusted.GetText("out"));
        const string cycle = "const node = {type:'div'}; node.children = [node]; node";
        Equal(cycle, DomTree.Parse(cycle, trustedDocumentNodes: true).TextContent(0));

        var invalid = DomTree.Parse("div { 'x onclick':1, onClick:'bad', value:'\"><img id=bad>' }");
        Equal("<div>\"&gt;&lt;img id=bad&gt;</div>", invalid.InnerHtml(0));
        var raw = DomTree.Parse("style.'a>b { color:red } </STYLE><p id=bad>'");
        Equal("a>b { color:red } <\\/style><p id=bad>", raw.StyleText);
        foreach (string input in new[] { "p { value: '<script>oops</script>'", "{type:'div><script>',value:'x'}", "p { value: run() }" })
            Equal(input, DomTree.Parse(input).TextContent(0));

        Equal("<p>原文</p>", DomTree.Parse("<p>原文</p>").InnerHtml(0));
        Equal("<html lang=\"zh\"><body>原文</body></html>", DomTree.Parse("<HTML lang=zh><body>原文</body></HTML>").InnerHtml(0));
        Equal("普通文本 &amp; 2 &lt; 3", DomTree.Parse("普通文本 & 2 < 3").InnerHtml(0));
        Equal("", DomTree.Parse("").InnerHtml(0));
        Console.WriteLine("JsToHtml document node checks PASS");
    }

    private static void Equal(string expected, string? actual)
    {
        if (expected != actual) throw new InvalidOperationException($"JsToHtml: expected [{expected}], got [{actual}].");
    }
}
