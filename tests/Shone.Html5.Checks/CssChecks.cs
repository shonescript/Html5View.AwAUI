using AwAUI;

namespace Shone.Html5;

internal static class CssChecks
{
    internal static void Run()
    {
        Defaults();
        BrokenRuleRecovery();
        SelectorsAndCascade();
        NegatedStructuralSelectors();
        ValuesAndInlineUpdates();
        InlineApi();
        Limits();
        Console.WriteLine("CSS G2 checks PASS: defaults, selectors, cascade, inline mutation, limits.");
    }

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("CSS: " + message);
    }

    private static void Defaults()
    {
        var dom = DomTree.Parse("""
            <style id="sheet">* { color:#123; } body { font: bold 20px/1.5 sans-serif; background: gold; opacity:.5; }</style>
            <body id="body"><canvas id="c"></canvas><img id="i"><span id="s">text</span><div id="h" hidden></div></body>
            """);
        var css = new CssCascade(dom);
        var root = css.Compute(0, default);
        var body = css.Compute(dom.ById("body"), root);
        Require(root.Display == BoxDisplay.Block && root.Foreground == Color.Black && root.Opacity == 1, "document defaults");
        Require(body.Display == BoxDisplay.Block && body.MarginTop == 8 && body.MarginLeft == 8, "body margins");
        Require(css.Compute(dom.ById("sheet"), root).Display == BoxDisplay.None &&
            css.Compute(dom.ById("h"), body).Display == BoxDisplay.None, "non-rendering elements");
        Require(css.Compute(dom.ById("c"), body).Display == BoxDisplay.InlineBlock &&
            css.Compute(dom.ById("i"), body).Display == BoxDisplay.InlineBlock, "replaced elements");
        int span = dom.ById("s");
        var child = css.Compute(span, body);
        var text = css.Compute(dom.FirstChild(span), child);
        Require(child.Display == BoxDisplay.Inline && text.Display == BoxDisplay.Inline && text.FontSize == 20 &&
            text.LineHeight == 30 && text.Bold && text.Foreground == Color.Parse("#123"), "text inheritance");
        Require(child.Background == Color.Transparent && child.MarginLeft == 0 && child.Opacity == 1, "box values do not inherit");
        dom.SetAttribute(dom.ById("body"), "style", "margin:0; font-weight: normal; color:red");
        var updated = css.Compute(dom.ById("body"), root);
        Require(updated.MarginRight == 0 && !updated.Bold && updated.Foreground == Color.Parse("#f00"), "body overrides");
        Require(css.Compute(span, updated).Foreground == Color.Parse("#123"), "specified color beats inheritance");
    }

    private static void BrokenRuleRecovery()
    {
        var dom = DomTree.Parse("""
            <style>.bad{color:rgb( } .group{[data-on]{content:'}';width:17px}} .safe{height:12px}</style>
            <div class=group><div id=probe class=safe data-on></div></div>
            """);
        var css = new CssCascade(dom);
        int id = dom.ById("probe");
        Require(css.Compute(id, new()) is { Width: 17, Height: 12 }, "unclosed function swallowed subsequent rules");
        dom.SetAttribute(id, "data-on", null);
        Require(css.Compute(id, new()) is { Width: null, Height: 12 }, "recovered nesting leaked after mutation");
    }

    private static void SelectorsAndCascade()
    {
        var dom = DomTree.Parse("""
            <style>
              @media (max-width: 1px) { #target { display:none } }
              .broken { color: rgb( } /* recover at the next rule */
              .row { color: green; padding: 1px; background: blue; }
              #target { color: navy; padding-left: 7px; }
              .row.again { color: red; padding: 2px; }
              #root.enabled[data-active] > .group .row.again[data-k='x,y'] { margin: 3px 4px; }
              #root > .row { margin-right: 99px; }
              [data-k^=x] { width:25%; } [data-k$='y'] { height:33px; }
              [data-k='X,y'], .ROW, .missing > .again { display: none; }
              [data-k] { background: red } .again { background: gold }
              SECTION .again { padding-bottom: 13px !important; }
              .row:hover, .row > { display:none; }
            </style>
            <section id="root" class="enabled" data-active><div class="group"><div class="group">
            <span id="target" class="again row" data-k="x,y" style="padding-bottom:1px;">text</span></div></div></section>
            """);
        var css = new CssCascade(dom);
        int target = dom.ById("target"), ancestor = dom.ById("root");
        BoxStyle Read() => css.Compute(target, new());
        var s = Read();
        Require(css.AffectsDescendants("id") && css.AffectsDescendants("CLASS") && css.AffectsDescendants("DATA-active") &&
            !css.AffectsDescendants("data-k") && !css.AffectsDescendants("style"), "ancestor dependencies exclude rightmost tests");
        Require(s.Display == BoxDisplay.Inline && s.Foreground == Color.Parse("#000080") && s.Background == Color.Parse("#ffd700"),
            "specificity and order across buckets; unsupported selectors must not widen");
        Require(s.MarginRight == 4 && s.MarginBottom == 3 && s.PaddingLeft == 7 && s.PaddingTop == 2 && s.PaddingBottom == 13,
            "mixed descendant/child backtracking, longhand and importance");
        Require(s.WidthFraction == .25f && s.Width == null && s.Height == 33, "attribute-only bucket");
        dom.SetAttribute(ancestor, "data-active", null);
        Require(Read().MarginRight == 0, "ancestor attribute removal");
        dom.SetAttribute(ancestor, "data-active", "");
        dom.SetAttribute(target, "class", "rowboat again");
        Require(Read().MarginRight == 0, "class token boundary");
        dom.SetAttribute(target, "class", "row\tagain");
        Require(Read().MarginRight == 4, "class mutation");
        dom.SetAttribute(target, "style", "padding:9px !IMPORTANT; padding-left:1px");
        Require(Read().PaddingBottom == 9 && Read().PaddingLeft == 9, "important inline shorthand");
        dom.SetAttribute(target, "style", null);
        Require(Read() == s, "inline removal restores stylesheet");
        dom.SetAttribute(target, "id", "renamed");
        Require(Read().Foreground == Color.Parse("#f00") && Read().PaddingLeft == 2, "leave old id bucket");
    }

    private static void NegatedStructuralSelectors()
    {
        var dom = DomTree.Parse("""
            <style>
              .items > :not(:first-child) { width:21px; }
              .items > :not(:nth-child(2)) { height:9px; }
              .items > :not(:empty) { margin-left:4px; }
              .items > :not(.ignored) { padding-top:99px; }
              .items > :not(:first-child, :last-child) { padding-bottom:99px; }
              .items > :not(:nth-child(2n + 1)) { padding-right:77px; }
            </style>
            <div class=items><i id=first></i><i id=second>text</i><i id=third>text</i></div>
            """);
        var css = new CssCascade(dom);
        BoxStyle Read(string id) => css.Compute(dom.ById(id), new());
        Require(Read("first").Width == null && Read("first").Height == 9 && Read("first").MarginLeft == 0,
            "negated structural selector excludes first-child and empty element");
        Require(Read("second").Width == 21 && Read("second").Height == null && Read("second").MarginLeft == 4,
            "negated nth-child selector and non-empty matching");
        Require(Read("third").Width == 21 && Read("third").Height == 9 && Read("third").MarginLeft == 4 &&
            Read("third").PaddingTop == 99 && Read("third").PaddingBottom == 0 && Read("third").PaddingRight == 0,
            "negated nth-child nonmatch and unsupported complex arguments do not widen matching");
        dom.SetText(dom.FirstChild(dom.ById("second")), "");
        Require(Read("second").MarginLeft == 0, "negated empty selector reevaluates after text mutation");
    }

    private static void ValuesAndInlineUpdates()
    {
        var dom = DomTree.Parse("""
            <style>/* ignore { } */ #box { width:75%; height:50%; box-sizing:border-box; padding:1px 2px 3px 4px;
              margin: -1px 0 5px; position:fixed; top: -2px; left:5px; overflow:hidden; font-size:125%;
              line-height: 120%; font-weight:700; opacity:120%; color: rgba(255,0,32,.5); background-color:currentColor;
              width:-2px; padding: -1px; height:bad; other-property:ignored; opacity:NaN; }
            </style><div id="box"></div>
            """);
        var css = new CssCascade(dom);
        int id = dom.ById("box");
        BoxStyle Read() => css.Compute(id, new());
        var original = Read();
        Require(original.Fixed && original.Left == 5 && original.Top == -2 && original.Clip && original.BorderBox, "fixed and clip");
        Require(original.WidthFraction == .75f && original.HeightFraction == .5f && original.MarginTop == -1 &&
            original.MarginRight == 0 && original.MarginBottom == 5 && original.MarginLeft == 0 && original.PaddingLeft == 4,
            "dimensions, invalid overrides and shorthand");
        Require(original.FontSize == 20 && Math.Abs(original.LineHeight - 24) < .001f && original.Bold && original.Opacity == 1 &&
            original.Foreground == new Color(1, 0, 32 / 255f, .5f) && original.Background == original.Foreground, "font and color");
        dom.SetAttribute(id, "style", "transform: translateX(5px) translateY(-1.5px) translate(3px, 4px); opacity:.25");
        Require(Read() == (original with { TranslateX = 8, TranslateY = 2.5f, Opacity = .25f, HasTransform = true }), "transform only");
        dom.SetAttribute(id, "style", "width: 80px; height:auto; transform: rotate(30deg); opacity:-1");
        var rotated = Read();
        Require(rotated.WidthSize == new BoxSize(80, SizeUnit.Pixels) && rotated.HeightSize == default &&
            rotated.Opacity == 0 && rotated.HasTransform && Math.Abs(rotated.Transform.Rotation - MathF.PI / 6) < .0001f,
            "width change and rotate transform");
        dom.SetAttribute(id, "style", "width:0;height:0%");
        Require(Read() is { Width: 0, WidthFraction: null, Height: null, HeightFraction: 0 }, "zero units must not become auto");
        dom.SetAttribute(id, "style", null);
        Require(Read() == original, "clear animation");
    }

    private static void InlineApi()
    {
        const string text = "width: 12px ! important; width: 1px; --note:'a;b:/*c*/'; background:url(data:x;y);";
        Require(CssCascade.GetProperty(text, "WIDTH") == "12px", "CSSOM priority");
        string css = CssCascade.SetProperty(text, "width", "25%");
        Require(CssCascade.GetProperty(css, "width") == "25%" && CssCascade.GetProperty(css, "--note") == "'a;b:/*c*/'" &&
            CssCascade.GetProperty(css, "background") == "url(data:x;y)", "preserve other declarations");
        Require(CssCascade.GetProperty(CssCascade.SetProperty(css, "WIDTH", null), "width") == null, "remove duplicates");
        Require(CssCascade.SetProperty(css, "color", "red;display:none") == css, "one property per call");
    }

    private static void Limits()
    {
        string atLimit = "width:1px".PadRight(65_536);
        Require(CssCascade.GetProperty(atLimit, "width") == "1px", "inline CSS at the length limit");
        try { _ = CssCascade.SetProperty(null, "width", new string('0', 65_537)); }
        catch (CssCascade.CssComplexityLimitException) { return; }
        throw new InvalidOperationException("CSS inline length budget not enforced");
    }
}
