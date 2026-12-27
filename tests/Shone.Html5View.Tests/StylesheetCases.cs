using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static partial class Program
{
    private static void StylesheetCases()
    {
        Case("H-0084", NestingConstrained);
        Case("H-0085", ParentListsAndSpecificity);
        Case("H-0086", NestedConditionsAndOrder);
        Case("H-0087", NearestNamedContainer);
        Case("H-0088", ContainerResizeInvalidation);
        Case("H-0089", NestingExpansionBounded);
        Case("H-0315", RelativeFeed);
        Case("H-0316", FunctionalReflow);
    }

    private static void NestingConstrained()
    {
        using var page = HtmlDocument.Parse("""
            <style>
              .scope .grid { display:grid; grid-template-columns:1fr 1fr; gap:8px;
                h2,h3 { font-size:24px }
                .stage { display:flex; container-type:inline-size; width:600px }
                .track { display:flex; gap:var(--gap,10px); width:max-content;
                  > span { display:grid; width:var(--size,max(50px, 9cqw)); aspect-ratio:1 }
                }
                @supports (display:grid) { @layer widgets {
                  @media (min-width:700px) { @container (max-width:620px) { .track { --gap:7px } } }
                } }
              }
            </style>
            <div class=scope><div id=grid class=grid><h2 id=title>Title</h2><div id=lane class=stage>
              <div id=track class=track><span id=mark><svg id=icon width=24 height=24></svg></span></div>
            <h3 id=sub>More</h3></div></div></div>
            <div class=grid><div id=outside class=track><span id=outsideMark></span></div></div>
            """);
        page.Layout(new TestTextEngine(), new Size(800, 400));
        var mark = page.GetBoundingClientRect("mark");
        // 9cqw fixes the width. The sibling heading makes the flex line taller
        // than a square, and normal cross-axis alignment stretches the item.
        var track = page.GetBoundingClientRect("track");
        Require(mark.Width == 54 && mark.Height == track.Height && mark.Height > mark.Width,
            $"nested child {mark} did not stretch to {track}");
        page.SetAttribute("mark", "style", "align-self:flex-start");
        Require(page.GetBoundingClientRect("mark") is { Width:54, Height:54 }, "unstretched child lost its aspect ratio");
        BoxStyle Current(string key) => page.Tree.ContainerStyleAt(page.Dom.ById(key));
        Require(Current("title").FontSize == 24 && Current("sub").FontSize == 24, "heading list");
        Require(Current("grid").Display == BoxDisplay.Grid && Current("lane").Display == BoxDisplay.Flex &&
            Current("track").Display == BoxDisplay.Flex && Current("mark").Display == BoxDisplay.Grid &&
            Current("outside").Display == BoxDisplay.Block, "nested layout modes");
        Require(Current("track").Grid?.ColumnGap.Value == 7, $"conditional gap {Current("track").Grid?.ColumnGap}");
        var icon = page.GetBoundingClientRect("icon");
        Require(icon.Width == 24 && icon.Height == 24, $"nested svg size {icon}");
        Require(page.GetBoundingClientRect("outsideMark").Width == 0, "nested rule leaked past its parent selector");
        Require(page.GetBoundingClientRect("track").Width >= 50, "nested flex track lost content width");
        page.Layout(new TestTextEngine(), new Size(650, 400));
        Require(Current("track").Grid?.ColumnGap.Value == 10, "narrow viewport retained conditional gap");
        page.SetAttribute("mark", "style", "width:64px;height:64px");
        Require(page.GetBoundingClientRect("mark").Width == 64, "inline style did not override nested declaration");
    }

    private static void ParentListsAndSpecificity()
    {
        using var page = HtmlDocument.Parse("""
            <style>
              .a,.b,#missing { & + & { height:12px } > .inner, > .other { width:22px }
                + .b { padding:4px } .outer &.b { margin:9px } ~ .tail { height:17px } &:is(.a,.b) { display:flex }
              }
              .a { :is(&) > .inner { padding:2px } }
              .b { :is(&) > .other { padding:6px } }
              .outer .a + .b { height:99px }
            </style>
            <div class=outer><div id=a class=a><i id=x class=inner></i></div>
              <div id=b class=b><i id=y class=other></i></div><div id=tail class=tail></div>
            </div><div><i id=outside class=inner></i></div>
            """);
        page.Layout(new TestTextEngine(), new Size(400, 220));
        Require(page.GetBoundingClientRect("b").Height == 20, "parent selector specificity/source order");
        Require(Style(page, "b") is { Height:12, PaddingLeft:4, MarginLeft:9, Display:BoxDisplay.Flex }, "relative parent and :is");
        Require(Style(page, "x") is { Width:22, PaddingTop:2 } && Style(page, "y") is { Width:22, PaddingTop:6 },
            "parent selector list did not match direct children");
        Require(page.GetBoundingClientRect("tail").Height == 17, "general sibling nesting failed");
        Require(page.GetBoundingClientRect("outside").Width == 0, "nested direct-child rule matched an unrelated tree");
        page.SetAttribute("b", "class", "other");
        Require(page.GetBoundingClientRect("b").Height != 20 && Style(page, "b").Height == null, "class mutation retained a stale nested selector match");
    }

    private static void NestedConditionsAndOrder()
    {
        using var page = HtmlDocument.Parse("""
            <style>@media(min-width:300px){.item{width:5px;height:1px;&{width:10px;height:2px}width:15px;
              @supports selector(&){@layer local{@media(max-width:700px){height:3px;margin-left:7px}}}
              @bad{height:97px} @starting-style{width:93px}
              &::before{content:"{x;y}"}
              [title="C&D,E"]{display:flex}
              .m\&n{height:31px}
              @supports(display:unknown){width:66px}}}</style><div id=x class=item><span id=in title="C&D,E" class="m&n"></span></div>
            <span id=out title="C&D,E" class="m&n"></span>
            """);
        page.Layout(new TestTextEngine(), new Size(600, 200));
        // The layer contributes the margin, but the unlayered height wins.
        Require(page.GetBoundingClientRect("x") is { Width:15, Height:2 } &&
            page.Tree.ContainerStyleAt(page.Dom.ById("x")).MarginLeft == 7, "nested layer precedence and source order");
        var css = new CssCascade(page.Dom);
        css.UpdateMedia(new(600, 200, 1));
        Require(css.PseudoContent(page.Dom.ById("x"), true) == "{x;y}", "punctuation inside generated content");
        Require(Style(page, "in") is { Display:BoxDisplay.Flex, Height:31 } &&
            Style(page, "out") is { Display:BoxDisplay.Inline, Height:null }, "quoted and escaped ampersands");
        Require(Style(page, "x", 250).Width == null, "outer media condition lost");
        page.Layout(new TestTextEngine(), new Size(800, 200));
        Require(page.GetBoundingClientRect("x") is { Width:15, Height:2 } &&
            page.Tree.ContainerStyleAt(page.Dom.ById("x")).MarginLeft == 0, "media resize retained the nested layer");
    }

    private static void NearestNamedContainer()
    {
        using var page = HtmlDocument.Parse("""
            <style>.outer{container:Board/inline-size;width:540px;box-sizing:border-box;padding:20px}
              .inner{container-name:card;container-type:inline-size;width:240px}
              @container Board (min-width:500px) and (max-inline-size:500px){
                .inner{@container (240px >= width){#target{width:25cqi;height:17px}}}}
              @container (min-width:241px){span{height:90px!important}}
              @container board (min-width:1px){span{height:91px!important}}
              @container Board (max-width:499px){span{height:92px!important}}
              @container card (inline-size > 200px){.inner{width:120px}}
            </style><div class=outer><div id=inner class=inner><span style="display:block" id=target></span></div></div>
            <span id=outside></span>
            """);
        page.Layout(new TestTextEngine(), new Size(1000, 400));
        var target = page.GetBoundingClientRect("target");
        Require(target.Width == 60 && target.Height == 17, $"nearest named container query {target}");
        Require(page.GetBoundingClientRect("outside").Width == 0, "container query escaped eligible container");
        page.SetAttribute("inner", "style", "width:180px");
        var changed = page.GetBoundingClientRect("target");
        Require(changed.Width == 45, $"container query failed after width update {changed}");
    }

    private static void ContainerResizeInvalidation()
    {
        using var page = HtmlDocument.Parse("""
            <style>body{margin:0}.parent{width:50%}.box{container-type:inline-size;padding:10px}
              .child{height:10px;width:50cqw}@container(max-width:300px){.child{height:20px;display:grid}}
            </style><div class=parent><div class=box><div id=child class=child></div></div></div>
            """);
        page.Layout(new TestTextEngine(), new Size(600, 300));
        var first = page.GetBoundingClientRect("child");
        Require(page.Tree.ContainerStyleAt(page.Dom.ById("child")).Display == BoxDisplay.Grid, "query display");
        Require(first.Width == 140 && first.Height == 20, $"first content query size {first}");
        page.Layout(new TestTextEngine(), new Size(1000, 300));
        var second = page.GetBoundingClientRect("child");
        Require(page.Tree.ContainerStyleAt(page.Dom.ById("child")).Display == BoxDisplay.Block, "stale grid style");
        Require(second.Width == 240 && second.Height == 10, $"resized content query size {second}");
        page.SetAttribute("child", "style", "height:7px");
        Require(page.GetBoundingClientRect("child").Height == 7, "inline dynamic declaration did not win after resize");
    }

    private static void NestingExpansionBounded()
    {
        string repeated = string.Concat(Enumerable.Repeat("&&,&&,&&{", 28)) + "width:26px" + new string('}', 28);
        string excessive = string.Concat(Enumerable.Repeat("&{", 80)) + "width:99px" + new string('}', 80);
        using var page = HtmlDocument.Parse($"<style>.a,.b{{{repeated}{excessive}height:42px}}.a{{padding:3px}}</style><div id=x class=a></div>");
        page.Layout(new TestTextEngine(), new Size(900, 200));
        var before = page.GetBoundingClientRect("x");
        Require(before.Width == 32 && before.Height == 48 && Style(page, "x").PaddingTop == 3, $"bounded nesting parse {before}");
        page.SetAttribute("x", "class", "b");
        var after = page.GetBoundingClientRect("x");
        Require(after.Width == 26 && after.Height == 42, $"bounded nesting mutation {after}");
    }

    private static void RelativeFeed()
    {
        using var page = Layout("""
            <style>.feed{height:26px;position:relative;top:7px}
            .feed:has(> section > article .tag.hot, > section > article .tag.new){margin-block-start:20px}</style>
            <div class=feed id=miss><main><section><article><b class="tag hot"></b></article></section></main></div>
            <div class=feed id=hit><section><article><span><b id=label class="tag new"></b></span></article></section></div>
            """);
        Require(page.GetBoundingClientRect("miss").Top == 7 && page.GetBoundingClientRect("hit").Top == 53, "relative scope");
        page.SetAttribute("label", "class", "tag");
        Require(page.GetBoundingClientRect("hit").Top == 33, "ancestor :has remained true");
        page.SetAttribute("label", "class", "hot tag");
        Require(page.GetBoundingClientRect("hit").Top == 53, "first alternative did not match");
    }

    private static void FunctionalReflow()
    {
        using var page = Layout("""
            <style>.card{width:64px}.card:is(.open,.active):where(.open):not(.locked):has(> .row, + .selected){width:110px}</style>
            <div id=panel class="card open"><div id=row class=row>news</div></div><div id=peer></div>
            """);
        float Width() => page.GetBoundingClientRect("panel").Width;
        Require(Width() == 110 && page.Metrics.Paragraphs > 0, "initial functional match");
        long count = page.Metrics.Paragraphs;
        page.SetAttribute("row", "class", "");
        Require(Width() == 64, "stale child match");
        page.SetAttribute("peer", "class", "selected");
        Require(Width() == 110 && page.Metrics.Paragraphs == count, $"sibling dependency or reshaping {Width()}/{page.Metrics.Paragraphs}");
        page.SetAttribute("panel", "class", "card open locked");
        page.SetAttribute("panel", "style", "font-size:24px");
        Require(Width() == 64 && page.Metrics.Paragraphs > count, "negation or font invalidation");
    }
}
