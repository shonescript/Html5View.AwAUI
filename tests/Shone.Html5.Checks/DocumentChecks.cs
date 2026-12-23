using AwAUI;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static class DocumentChecks
{
    internal static void Run()
    {
        Recovery();
        Fragments();
        Dynamic();
        ListsAndDisclosure();
        Console.WriteLine("G3 document PASS: recovery, script boundaries, fragment isolation and transfer, list markers, disclosure and pixels");
    }

    private static void Require(bool pass, string message)
    {
        if (!pass) throw new InvalidOperationException("G3 document: " + message);
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("Expected rejection");
    }

    private static void Recovery()
    {
        var empty = DomTree.Parse("", document: true);
        Require(empty.Count == 4 && empty.Head > 0 && empty.NextSibling(empty.Head) == empty.Body && empty.Doctype < 0, "empty document");
        var dom = DomTree.Parse("<!--top--><!doctype html><html lang=en><title>&amp; title</title>" +
            "<body class=a><body id=b class=ignored><html lang=ignored dir=rtl><h2>A<h3>B</h5>" +
            "<ul><li id=x>1<ul><li>nested</ul><li id=y>2</ul>" +
            "<pre id=p>\r\nA\rB</pre><textarea id=t>\n&lt;b&gt;</textarea><div id=bad title='unfinished", document: true);
        Require(dom.Tag(dom.FirstChild(0)) == "#comment" && dom.NextSibling(dom.Doctype) == dom.DocumentElement &&
            dom.TextContent(dom.Head) == "& title" && dom.ById("b") == dom.Body && dom.Attribute(dom.Body, "class") == "a" &&
            dom.Attribute(dom.DocumentElement, "lang") == "en" && dom.Attribute(dom.DocumentElement, "dir") == "rtl", "implied and duplicate roots");
        Require(dom.NextSibling(dom.Query("h2")) == dom.Query("h3") && dom.NextSibling(dom.ById("x")) == dom.ById("y") &&
            dom.TextContent(dom.ById("x")) == "1nested" && dom.TextContent(dom.ById("p")) == "A\nB" &&
            dom.TextContent(dom.ById("t")) == "<b>" && dom.ById("bad") < 0, "scope, heading, line endings, EOF in attribute");
        var scope = DomTree.Parse("<button id=one><span>A<button id=two>B</button><ul><li id=x><ul></LI><li id=y>");
        Require(scope.Parent(scope.ById("two")) == scope.Parent(scope.ById("one")) &&
            scope.Parent(scope.Parent(scope.ById("y"))) == scope.ById("x"), "button and mixed-case list scope");
        var errors = DomTree.Parse("<div id=a><span id=b>A</missing>B</span></div><p>&copy &apos;&colon;&#0;&#x80;&amp</p>" +
            "<p>&notARealEntity; &xyzQ;</p><div data-x=\"&ampx\">&ampx</div>");
        Require(errors.TextContent(errors.ById("b")) == "AB" && errors.Parent(errors.ById("b")) == errors.ById("a") &&
            errors.TextContent(errors.Query("p")) == "© ':\ufffd€&" &&
            errors.TextContent(errors.NextSibling(errors.Query("p"))) == "¬ARealEntity; &xyzQ;" &&
            errors.Attribute(errors.LastChild(0), "data-x") == "&ampx", "unmatched end tags and valid/unknown character references");
        using var page = HtmlDocument.ParseTrusted("""
            <script>
            if (document.body || !document.head || document.getElementById('end')) throw Error('premature body');
            document.title = '  prefix   title  ';
            const prefixWidth = document.documentElement.offsetWidth;
            </script><main><section id=remove><script>
            const old = document.getElementById('remove'); old.remove();
            </script><div id=gone></div></section><article id=end>before</article><script>
            const end = document.getElementById('end');
            if (prefixWidth !== 200 || document.title !== 'prefix title' || end.parentNode.localName !== 'main' ||
              document.getElementById('gone') || !old.querySelector('#gone')) throw Error('open-element stack');
            end.textContent = 'done';
            </script>
            """);
        page.Layout(new TestTextEngine(), new Size(200, 100));
        Require(page.GetText("end") == "done", "resume after open element was removed");
    }

    private static void Fragments()
    {
        var dom = DomTree.Parse("<template id=t><style>#x{height:99px}</style><template id=n><script>throw 1</script></template>" +
            "<p id=x>template</p></template><div id=mount><span id=x>live</span></div><table id=table></table>", document: true);
        int t = dom.ById("t"), content = dom.TemplateContent(t), mount = dom.ById("mount"), x = dom.ById("x");
        Require(dom.Scripts.Count == 0 && dom.StyleText == "" && dom.ById("n") < 0 && dom.TextContent(t) == "" &&
            dom.TextContent(x) == "live" && dom.ScopedId(content, "x") > 0 && dom.TextContent(content).EndsWith("template"), "template isolation");
        Reject(() => dom.Append(content, t));
        Reject(() => dom.Append(dom.ScopedId(content, "x"), content));
        Require(dom.Connected(t) && dom.ById("x") == x, "host-inclusive cycle rejection");
        int before = dom.Count;
        Reject(() => dom.SetInnerHtml(mount, string.Concat(Enumerable.Repeat("<div>", 257))));
        Require(dom.Count == before && dom.ById("x") == x && dom.Parent(x) == mount, "failed parse leaked nodes or removed original children");
        int table = dom.ById("table");
        dom.SetInnerHtml(table, "<tr><td>A<th>B<tr><td>C");
        Require(dom.InnerHtml(table) == "<tbody><tr><td>A</td><th>B</th></tr><tr><td>C</td></tr></tbody>", "table fragment context");
        int changes = 0;
        dom.Changed += (id, kind, _) => { if (id == mount && kind == DomChange.Children) ++changes; };
        dom.SetInnerHtml(mount, "<b title='&quot;&amp;'>X&lt;Y</b><!--ignored--><br><i id=x>Z</i>");
        Require(changes == 1 && dom.ById("x") != x && !dom.Connected(x) && dom.TextContent(mount) == "X<YZ" &&
            dom.InnerHtml(mount) == "<b title=\"&quot;&amp;\">X&lt;Y</b><!--ignored--><br><i id=\"x\">Z</i>", "single publish and serialization");
        using var doc = HtmlDocument.Parse("<style id=s>#box{width:10px}</style><div id=box></div><textarea id=text></textarea>");
        doc.SetInnerHtml("s", "#box{width:30px}");
        doc.SetInnerHtml("text", "<b>&amp;</b>");
        doc.Layout(new TestTextEngine(), new Size(160, 100));
        Require(doc.GetBoundingClientRect("box").Width == 30 && doc.GetText("text") == "<b>&</b>", "pre-layout stylesheet and RCDATA");
        doc.SetInnerHtml("box", "<script>throw 1</script><style>#box{width:42px}</style>");
        Require(doc.GetBoundingClientRect("box").Width == 42, "new sheet attached");
        doc.SetInnerHtml("box", "X");
        Require(doc.GetBoundingClientRect("box").Width == 30, "removed sheet");
        int baseline = doc.NodeCount;
        for (int i = 0; i < 1000; ++i) doc.SetInnerHtml("box", (i & 1) == 0 ? "a" : "b");
        Require(doc.NodeCount == baseline && doc.GetInnerHtml("box") == "b", "plain text fast path churn");
    }

    private static void Dynamic()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <!doctype html><style>body{margin:0}canvas{display:block}</style><body><div id=mount></div>
            <template id=t><div id=alias data-x='A'><strong>name</strong></div></template>
            """);
        page.Layout(new TestTextEngine(), new Size(160, 100));
        page.AdvanceFrame(0);
        var stable = page.Metrics;
        page.Evaluate("""
            const mount = document.getElementById('mount'), t = document.getElementById('t');
            const f = t.content.cloneNode(true), copy = f.getElementById('alias'), nodes = f.childNodes;
            if (document.doctype.nodeType !== 10 || document.nodeType !== Node.DOCUMENT_NODE ||
                document.doctype.name !== 'html' || document.ownerDocument !== null || document.textContent !== null ||
                f.nodeType !== 11 || nodes !== f.childNodes || nodes.length !== 1 || nodes.item(0) !== copy ||
                copy.getRootNode() !== f || copy.ownerDocument !== document || f.isConnected) throw Error('document objects');
            copy.setAttribute('data-x','B'); copy.firstChild.textContent='changed';
            if (!f.querySelector('[data-x=B] > strong') || t.content.firstChild.textContent !== 'name' ||
                t.content.firstChild.getAttribute('data-x') !== 'A') throw Error('clone alias');
            """);
        Require(!page.NeedsFrame && page.Metrics == stable, "detached updates requested a frame");
        page.Evaluate("""
            mount.appendChild(f);
            if (nodes.length || !copy.isConnected || copy.getRootNode() !== document || !mount.contains(copy) ||
              !copy.matches('div[data-x=B]') || mount.querySelector('strong').closest('#alias') !== copy) throw Error('transfer');
            mount.innerHTML='';
            const canvas = document.createElement('canvas'); canvas.width=10; canvas.height=10;
            const ctx = canvas.getContext('2d'); ctx.fillStyle='#ff0000'; ctx.fillRect(0,0,10,10);
            mount.appendChild(canvas);
            """);
        page.AdvanceFrame(1);
        var pixels = Snapshot(page);
        Require(pixels[(5 * 160 + 5) * 4 + 1] == 0 && pixels[(5 * 160 + 5) * 4] == 255, "detached canvas reset on attachment");
    }

    private static void ListsAndDisclosure()
    {
        Require(LayoutTree.MarkerLabel(MarkerType.LowerAlpha, 27) == "aa." && LayoutTree.MarkerLabel(MarkerType.UpperRoman, 1994) == "MCMXCIV." &&
            LayoutTree.MarkerLabel(MarkerType.LowerRoman, 0) == "0." && LayoutTree.MarkerLabel(MarkerType.UpperRoman, 4000) == "4000.", "numbering systems");
        using var page = HtmlDocument.Parse("""
            <style>body,ol{margin:0;font:10px/16px sans-serif}</style><body><ol id=list reversed><li id=a>A<li id=b>B</ol>
            <details id=d><summary id=s>More</summary><div style='height:14px'>Info</div></details><div id=end>End</div>
            """);
        page.Layout(new TestTextEngine(), new Size(160, 100));
        page.AdvanceFrame(0);
        byte[] first = Snapshot(page);
        page.SetAttribute("list", "start", "101");
        page.AdvanceFrame(1);
        byte[] numbered = Snapshot(page);
        Require(page.GetBoundingClientRect("a").Left == 40 && !first.AsSpan().SequenceEqual(numbered), "outside marker and dynamic start");
        page.SetAttribute("b", "value", "1");
        page.AdvanceFrame(2);
        var overridePixels = Snapshot(page);
        Require(!numbered.AsSpan().SequenceEqual(overridePixels), "item override");
        page.RecalculateForComparison();
        Require(overridePixels.AsSpan().SequenceEqual(Snapshot(page)), "incremental marker pixels");
        page.SetAttribute("list", "style", "list-style-type:none");
        page.AdvanceFrame(3);
        Require(!overridePixels.AsSpan().SequenceEqual(Snapshot(page)), "suppress markers");
        float y = page.GetBoundingClientRect("end").Top;
        var hit = new Point(8, page.GetBoundingClientRect("s").Top + 5);
        page.Click(hit);
        Require(page.GetBoundingClientRect("end").Top == y + 14, "inert page summary activation");
        page.Click(hit);
        Require(page.GetBoundingClientRect("end").Top == y, "summary collapse");
    }

    private static byte[] Snapshot(HtmlDocument page)
    {
        using var backend = new SoftwareRenderBackend();
        using var target = backend.CreateOffscreenTarget(new PixelSize(160, 100), 1);
        using var dc = new DrawingContext();
        page.Paint(dc, new Rect(0, 0, 160, 100));
        target.Render(dc.Finish(), new RenderOptions(Color.White));
        var pixels = new byte[160 * 100 * 4];
        target.ReadPixels(new PixelRect(0, 0, 160, 100), pixels, PixelFormat.Rgba8888);
        return pixels;
    }
}
