using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static class TableParsingChecks
{
    internal static void Run()
    {
        Structure();
        FosterParenting();
        Fragments();
        ScriptBoundaries();
        Limits();
        Console.WriteLine("G4 table parsing PASS: scope recovery, foster order, fragments, blocking scripts and budgets");
    }

    private static void Require(bool result, string message)
    {
        if (!result) throw new InvalidOperationException("G4 table parser: " + message);
    }

    private static void Markup(DomTree dom, int parent, string expected)
    {
        string actual = dom.InnerHtml(parent);
        Require(actual == expected, $"expected {expected}, got {actual}");
    }

    private static void Structure()
    {
        var dom = DomTree.Parse("<table><caption>Q1<col id=x><COL><thead><th>H<th>K<tbody><td>A<tr><td>B" +
            "</th></thead>C<tfoot><td>Total</TABLE><tr id=ignored><td>after</tr>", document: true);
        Markup(dom, dom.Body, "<table><caption>Q1</caption><colgroup><col id=\"x\"><col></colgroup>" +
            "<thead><tr><th>H</th><th>K</th></tr></thead><tbody><tr><td>A</td></tr><tr><td>BC</td></tr></tbody>" +
            "<tfoot><tr><td>Total</td></tr></tfoot></table>after");
        Require(dom.ById("ignored") < 0, "stray table part escaped body rules");

        dom = DomTree.Parse("<table><td>outer<table><tr><td>inner</tbody></table>tail<th>end</tr><table><td>second", document: true);
        Markup(dom, dom.Body, "<table><tbody><tr><td>outer<table><tbody><tr><td>inner</td></tr></tbody></table>tail</td>" +
            "<th>end</th></tr></tbody></table><table><tbody><tr><td>second</td></tr></tbody></table>");
    }

    private static void FosterParenting()
    {
        var dom = DomTree.Parse("<main>lead<table id=d> &amp; <tr>next<td>cell</tr><div id=d><i>a</i></div>" +
            "<input type=HIDDEN><input><!--keep-->\n<tr><td>b</table>tail</main>", document: true);
        int main = dom.Query("main"), table = dom.Query("table"), div = dom.Query("div");
        Markup(dom, main, "lead &amp; next<div id=\"d\"><i>a</i></div><input><table id=\"d\"><tbody><tr><td>cell</td></tr>" +
            "<input type=\"HIDDEN\"><!--keep-->\n<tr><td>b</td></tr></tbody></table>tail");
        Require(dom.ById("d") == div && dom.PreviousSibling(div) == dom.FirstChild(main) &&
            dom.NextSibling(dom.PreviousSibling(table)) == table, "coalesced text, foster links and duplicate ID order");
        double version = dom.ChildVersion(main);
        dom.InsertBefore(main, table, div);
        Require(dom.ById("d") == table && dom.ChildVersion(main) > version && dom.PreviousSibling(div) == table, "move before sibling");
        int fragment = dom.CreateFragment(), first = dom.CreateElement("aside"), last = dom.CreateElement("em");
        dom.SetAttribute(first, "id", "d");
        dom.Append(fragment, first);
        dom.Append(fragment, last);
        dom.InsertBefore(main, fragment, table);
        Require(dom.FirstChild(fragment) < 0 && dom.NextSibling(first) == last && dom.NextSibling(last) == table &&
            dom.ById("d") == first, "fragment insertion order");
        try { dom.InsertBefore(main, first, dom.Query("td")); throw new InvalidOperationException("accepted unrelated reference"); }
        catch (ArgumentException) { }
        Require(dom.NextSibling(first) == last, "rejected move must not detach");
    }

    private static void Fragments()
    {
        var dom = DomTree.Parse("<table id=t></table><div id=box></div><template id=tpl></template>", document: true);
        int table = dom.ById("t"), box = dom.ById("box");
        dom.SetInnerHtml(table, "</table>loose<col><td>A<th>B<tr><td>C");
        Markup(dom, table, "loose<colgroup><col></colgroup><tbody><tr><td>A</td><th>B</th></tr><tr><td>C</td></tr></tbody>");
        int columns = dom.Query("colgroup"), section = dom.Query("tbody"), old = dom.Query("tr");
        dom.SetInnerHtml(columns, " \tignored more");
        Markup(dom, columns, " \t ");
        dom.SetInnerHtml(columns, "<col span=2><div></div><col>");
        Markup(dom, columns, "<col span=\"2\"><col>");
        dom.SetInnerHtml(section, "</tbody><td>1<tr><th>2");
        Markup(dom, section, "<tr><td>1</td></tr><tr><th>2</th></tr>");
        int row = dom.Query("tr");
        dom.SetInnerHtml(row, "<tr><td>A<table><td>B</table>C</td><th>D");
        Markup(dom, row, "<td>A<table><tbody><tr><td>B</td></tr></tbody></table>C</td><th>D</th>");
        Require(!dom.Connected(old) && dom.Parent(section) == table && dom.NextSibling(table) == box, "fragment escaped host");
        dom.SetInnerHtml(box, "<tr><td>literal</td></tr><table><b>before</b><td>nested");
        Markup(dom, box, "literal<b>before</b><table><tbody><tr><td>nested</td></tr></tbody></table>");
        int template = dom.ById("tpl");
        dom.SetInnerHtml(template, "<tr><td id=hidden>one<td>two");
        Markup(dom, template, "<tr><td id=\"hidden\">one</td><td>two</td></tr>");
        Require(dom.ById("hidden") < 0, "template ID leaked");
    }

    private static void ScriptBoundaries()
    {
        var dom = DomTree.Parse("<main><aside></aside><table>one<script>pause</script>two<p id=x>text<tr><td id=later>ok</table></main>",
            pauseForScripts: true, document: true);
        int table = dom.Query("table"), target = dom.Query("aside");
        Require(dom.ById("later") < 0 && dom.Parent(dom.Query("script")) == table, "premature script prefix");
        dom.Append(target, table);
        int suffix = dom.CreateElement("span");
        dom.SetAttribute(suffix, "id", "x");
        dom.Append(target, suffix);
        dom.ContinueAfterScript();
        Require(dom.Tag(dom.ById("x")) == "p" && dom.PreviousSibling(table) == dom.ById("x") &&
            dom.NextSibling(table) == suffix && dom.TextContent(dom.FirstChild(target)) == "two" && dom.ById("later") > 0,
            "foster location after blocking script moved table");

        dom = DomTree.Parse("<main><table><script>pause</script>outside<tr><td><script>detached</script></table></main>", true, true);
        dom.Remove(dom.Query("table"));
        dom.ContinueAfterScript();
        Require(dom.TextContent(dom.Query("main")) == "outside" && dom.Scripts.Count == 1 &&
            dom.Scripts[0] is { Source: "pause", External: false }, "detached table fallback");

        const string html = """
            <div id=out>idle</div><table id=t><template><tr><td><script>throw 1</script></template>
            <script type=module>throw 2</script><script src=unused>throw 3</script><script>
            if (document.getElementById('future')) throw Error('prefix');
            document.getElementById('t').innerHTML='<td><script>throw 4<\/script>';
            </script><tr><td id=future>ready</table><script>
            document.getElementById('out').textContent=document.getElementById('future').textContent;
            </script>
            """;
        using var inert = HtmlDocument.ParseUntrusted(html);
        inert.Layout(new TestTextEngine(), new Size(320, 160));
        Require(inert.GetText("out") == "idle", "untrusted page executed script");
        using var trusted = HtmlDocument.ParseTrusted(html);
        trusted.Layout(new TestTextEngine(), new Size(320, 160));
        Require(trusted.GetText("out") == "ready", "trusted script order or fragment isolation");
    }

    private static void Limits()
    {
        var dom = DomTree.Parse("<table><td id=old>safe</table>", document: true);
        int table = dom.Query("table"), count = dom.Count;
        int resources = 0;
        dom.ResourceConnected += _ => resources++;
        bool rejected = false;
        try { dom.SetInnerHtml(table, "<img src=x>" + string.Concat(Enumerable.Repeat("<td><table>", 80))); }
        catch (InvalidOperationException) { rejected = true; }
        Require(rejected && dom.Count == count && dom.ById("old") >= 0 && resources == 0, "failed fragment committed resources or nodes");
        dom.SetInnerHtml(table, "<td id=new>ok");
        Require(dom.ById("old") < 0 && dom.ById("new") >= 0, "fragment retry");
        const int rows = 4096;
        dom = DomTree.Parse("<table>" + string.Concat(Enumerable.Repeat("<tr>x<td>y", rows)) + "</table>", document: true);
        Require(dom.TextContent(dom.FirstChild(dom.Body)) == new string('x', rows) && dom.Count == 7 + rows * 3,
            "foster runs must coalesce without one extra slot per row");
    }
}
