using System.Text;

namespace Shone.Html5;

internal static class DomChecks
{
    internal static void Run()
    {
        ParseMarkup();
        RawContent();
        ReparentAndIndex();
        Mutations();
        CanvasReset();
        LimitsAndScale();
    }

    private static void ParseMarkup()
    {
        var empty = DomTree.Parse("<!-- no nodes -->");
        Require(empty.Count == 1 && empty.Tag(0) == "#document" && empty.Connected(0) && empty.Parent(0) == -1 &&
            empty.FirstChild(0) == -1 && empty.Query(".") == -1 && empty.ById("") == -1 && !empty.Connected(-1), "document");

        var tree = DomTree.Parse("<!doctype html><DIV ID=Hero id=ignored CLASS='one\ttwo\nthree' data-X=\"&quot;>&amp;\" hidden>" +
            "A &lt; B<!--skip--><b>&#65;&#x1f600;&nbsp;</b><br><img src=a/b><input disabled>2 < 3</DIV>");
        int div = tree.Query(" DIV "), first = tree.FirstChild(div), b = tree.NextSibling(first);
        Require(div == tree.FirstChild(0) && tree.Tag(div) == "div" && tree.Tag(first) == "#text" && tree.Tag(b) == "b" &&
            tree.Parent(first) == div && tree.PreviousSibling(b) == first && tree.PreviousSibling(first) == -1, "links");
        Require(tree.ById("Hero") == div && tree.Query("#Hero") == div && tree.ById("hero") == -1 && tree.ById("ignored") == -1 &&
            tree.Query(".two") == div && tree.Query(".tw") == -1 && tree.Query(".Two") == -1 && tree.Query("div b") == -1, "selectors");
        Require(tree.Attribute(div, "data-X") == "\">&" && tree.Attribute(div, "hidden") == "" && tree.Attribute(div, "missing") == null &&
            tree.Attribute(tree.Query("img"), "SRC") == "a/b", "attributes");
        Require(tree.TextContent(div) == "A < BA😀\u00a02 < 3" && tree.FirstChild(tree.Query("input")) == -1 &&
            tree.Parent(tree.Query("img")) == div && tree.Parent(tree.Query("input")) == div, "entities and void elements");

        var broken = DomTree.Parse("<p><b>x<div id=d>y</oops></div><ul><li>1<li>2</ul><!-- unclosed");
        Require(broken.Parent(broken.ById("d")) == 0 && broken.TextContent(broken.Query("p")) == "x" &&
            broken.Tag(broken.NextSibling(broken.Query("li"))) == "li" && broken.TextContent(0) == "xy12", "recovery");
    }

    private static void RawContent()
    {
        const string source = "if (i < 2 && s != '&amp;') s = '</scriptx>';";
        var tree = DomTree.Parse("<style>a{content:'<&amp;'}</style><STYLE>b{}</STYLE>" +
            $"<script>{source}</ScRiPt ><script SRC=''>ignored</script><script src=other>ignored</script>" +
            "<script type=module>module</script><script type='application/json'>{}</script>" +
            "<textarea>&lt;<script>inert</script></textarea><template><script>inert</script></template>" +
            "<script TYPE=' Text/JavaScript '>last</script><script>unfinished");
        Require(tree.StyleText == "a{content:'<&amp;'}\nb{}" && tree.TextContent(tree.Query("script")) == source &&
            tree.TextContent(tree.Query("textarea")) == "<<script>inert</script>", "raw content");
        var scripts = tree.Scripts.ToArray();
        Require(scripts is [
                { Source: source, External: false, Module: false },
                { Source: null, External: true, Module: false },
                { Source: null, External: true, Module: false },
                { Source: "module", External: false, Module: true, Async: false, Defer: true, InlineModuleIndex: 0 },
                { Source: "last", External: false, Module: false }] &&
            scripts[0].Element == tree.Query("script") && tree.Attribute(scripts[1].Element, "src") == "" &&
            tree.Attribute(scripts[2].Element, "src") == "other" && tree.Attribute(scripts[3].Element, "type") == "module" &&
            tree.InlineModules is ["module"], "closed classic and module scripts retain parser order and source");
        tree.SetText(tree.Query("script"), "changed");
        tree.SetText(scripts[3].Element, "changed module");
        Require(tree.Scripts.SequenceEqual(scripts) && tree.InlineModules is ["module"],
            "no implicit script scheduling");
    }

    private static void ReparentAndIndex()
    {
        var tree = DomTree.Parse("<div id=a><b id=x class=q>first</b></div><div id=b><i id=x class=q>second</i></div>");
        int a = tree.ById("a"), b = tree.ById("b"), x = tree.Query("b"), y = tree.Query("i");
        Require(tree.ById("x") == x && tree.Query(".q") == x, "initial duplicate order");
        tree.Append(0, a);
        Require(tree.ById("x") == y && tree.Query(".q") == y && tree.NextSibling(b) == a && tree.PreviousSibling(a) == b, "reorder");
        tree.Remove(b);
        Require(!tree.Connected(y) && tree.Parent(y) == b && tree.Parent(b) == -1 && tree.NextSibling(b) == -1 &&
            tree.PreviousSibling(a) == -1 && tree.ById("x") == x && tree.ById("b") == -1 && tree.Query("i") == -1, "detach subtree");
        tree.SetAttribute(y, "ID", "z");
        Require(tree.ById("z") == -1, "disconnected writes");
        tree.Append(a, b);
        Require(tree.ById("z") == y && tree.ById("b") == b && tree.Connected(y) && tree.TextContent(a) == "firstsecond", "reattach");
        tree.SetAttribute(a, "ID", "x");
        Require(tree.ById("x") == a && tree.ById("a") == -1, "ancestor before descendant");
        tree.SetAttribute(a, "id", null);
        Require(tree.ById("x") == x && tree.Attribute(a, "id") == null, "remove ID");
        Reject(() => tree.Append(y, a));
        Reject(() => tree.Append(a, a));
        Require(tree.Parent(a) == 0 && tree.Parent(y) == b && tree.TextContent(a) == "firstsecond", "cycle rejected atomically");
    }

    private static void Mutations()
    {
        var tree = DomTree.Parse("<p>one</p><div><b id=old></b>two</div>");
        int p = tree.Query("p"), text = tree.FirstChild(p), div = tree.Query("div"), old = tree.ById("old");
        List<(int Node, DomChange Change, string? Name)> changes = [];
        List<int> attached = [];
        tree.Changed += (id, change, name) => changes.Add((id, change, name));
        tree.Attached += attached.Add;
        tree.SetText(p, "two");
        tree.SetText(text, "two");
        tree.SetAttribute(p, "ClAsS", "active");
        tree.SetAttribute(p, "CLASS", "active");
        tree.SetAttribute(p, "missing", null);
        Require(tree.FirstChild(p) == text && tree.TextContent(p) == "two" && tree.Query(".active") == p &&
            changes.SequenceEqual([(text, DomChange.Text, null), (p, DomChange.Attribute, "class")]), "in-place writes and no-ops");
        changes.Clear();
        int count = tree.Count;
        tree.SetText(div, "new");
        Require(tree.FirstChild(div) == count && tree.Count == count + 1 && !tree.Connected(old) && tree.ById("old") == -1 &&
            attached.SequenceEqual([count]) && changes.SequenceEqual([(div, DomChange.Children, null)]), "replace children");
        changes.Clear();
        attached.Clear();
        tree.Append(div, text);
        tree.Append(div, text);
        Require(tree.FirstChild(p) == -1 && tree.TextContent(div) == "newtwo" && attached.SequenceEqual([text]) &&
            changes.SequenceEqual([(p, DomChange.Children, null), (div, DomChange.Children, null)]), "move notifications");
        changes.Clear();
        tree.SetText(div, "");
        tree.SetText(div, "");
        tree.Remove(text);
        Require(!tree.Connected(text) && tree.FirstChild(div) == -1 && changes.SequenceEqual([(div, DomChange.Children, null)]), "empty text");
        int span = tree.CreateElement("SPAN"), literal = tree.CreateText("&lt;");
        tree.Append(span, literal);
        tree.Append(p, span);
        Require(span > count && literal > span && tree.Tag(span) == "span" && tree.TextContent(p) == "&lt;" && tree.Connected(literal), "new handles");
    }

    private static void CanvasReset()
    {
        var tree = DomTree.Parse("<canvas width=10 height=20></canvas><img width=10>");
        int canvas = tree.Query("canvas");
        List<(int Node, DomChange Change, string? Name)> changes = [];
        tree.Changed += (id, change, name) => changes.Add((id, change, name));
        tree.SetAttribute(canvas, "WIDTH", "10");
        tree.SetAttribute(canvas, "height", "20");
        tree.SetAttribute(tree.Query("img"), "width", "10");
        Require(changes.SequenceEqual([(canvas, DomChange.Attribute, "width"), (canvas, DomChange.Attribute, "height")]), "canvas resets");
    }

    private static void LimitsAndScale()
    {
        Reject(() => DomTree.Parse(string.Concat(Enumerable.Repeat("<div>", 300))));
        Reject(() => DomTree.Parse("<i " + string.Join(' ', Enumerable.Range(0, 150).Select(i => "a" + i)) + ">"));
        var input = new StringBuilder();
        for (int i = 0; i < 25_000; i++) input.Append("<p id=n").Append(i).Append(">.</p>");
        var tree = DomTree.Parse(input.ToString());
        Require(tree.Count == 50_001 && tree.ById("n24999") == 49_999 && tree.TextContent(0).Length == 25_000, "50k nodes");
        for (int i = 0; i < 1_000; i++) tree.SetText(tree.ById("n" + i), "changed");
        Require(tree.Count == 50_001 && tree.TextContent(0).Length == 31_000, "stable slots under repeated writes");
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("DOM check: expected a rejected operation.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"DOM check: {message}");
    }
}
