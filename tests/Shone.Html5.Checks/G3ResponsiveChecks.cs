using AwAUI;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static class G3ResponsiveChecks
{
    internal static void Run()
    {
        var text = new TestTextEngine();
        using var page = HtmlDocument.ParseTrusted(G3ResponsiveFixture.Html);
        page.Layout(text, new Size(1280,900));
        page.AdvanceFrame(0);
        Check(page.GetText("out") == "PASS", page.GetText("out"));
        using var renderer = new SoftwareRenderBackend();
        using var target = renderer.CreateOffscreenTarget(new PixelSize(160,100),1);
        byte[] Snapshot()
        {
            using var dc = new DrawingContext();
            page.Paint(dc, new Rect(0,0,160,100));
            target.Render(dc.Finish(), new RenderOptions(Color.White));
            byte[] pixels = new byte[160*100*4];
            target.ReadPixels(new PixelRect(0,0,160,100), pixels, PixelFormat.Rgba8888);
            return pixels;
        }
        foreach(int width in new[]{899,900,1200,560,1280})
        {
            page.Layout(text, new Size(width,700));
            var expected = new Rect(0,0,width>=900 ? 96 : 20,48);
            Check(page.GetBoundingClientRect("swatch")==expected,"breakpoint geometry");
            var incremental = Snapshot();
            Check(incremental[0]==(width>=900 ? 43 : 255),"breakpoint paint");
            page.RecalculateForComparison();
            Check(page.GetBoundingClientRect("swatch")==expected && incremental.AsSpan().SequenceEqual(Snapshot()),"incremental/full");
        }
        page.Evaluate("""
          const list=document.getElementById('list'), last=list.lastChild;
          let n=document.createElement('div'); list.appendChild(n);
          if(last.offsetHeight!==0||n.offsetHeight!==21) throw Error('last-child append');
          n.remove(); if(last.offsetHeight!==21) throw Error('last-child remove');
          if(!last.matches(':nth-child(even)') || last.matches(':first-child') || list.matches(':empty'))throw Error('structural');
          list.insertBefore(n,last); if(last.offsetWidth!==10)throw Error('insertion between adjacent siblings');
          n.remove(); if(last.offsetWidth!==72)throw Error('adjacent restore');
          """);
        using var siblings = HtmlDocument.Parse("<style>.on + div + div{width:37px}</style><div id=lead></div><!--a--><div></div><div id=tail></div>" +
            string.Concat(Enumerable.Repeat("<div></div>", 4000)));
        siblings.Layout(text, new Size(300, 100));
        long styles = siblings.Metrics.Styles;
        siblings.SetAttribute("lead", "class", "on");
        Check(siblings.GetBoundingClientRect("tail").Width == 37, "adjacent chain");
        Check(siblings.Metrics.Styles - styles <= 3, $"local class change visited {siblings.Metrics.Styles - styles} styles");
        PointerSelectors(text);
        Console.WriteLine("G3 responsive PASS: adjacent, structural, media switches, variables, incremental/full");
    }

    private static void PointerSelectors(TestTextEngine text)
    {
        using var page = HtmlDocument.Parse("""
            <style>
              .item,.badge,.other {display:block;width:10px;height:10px}
              :is(:where(.group):hover .item) {width:21px}
              .item { &:active {height:22px} }
              :is(.absent,.item):not(.muted) {margin-left:3px}
              :is(.absent > *) {height:99px}
              :is(.absent > *):has([data-label]) .other {height:50px}
              .article :not(.skip) { &:where(h1 + *,h2 + *) {height:41px} }
              :is(:where(.layout):has([data-slot=designer]) .badge) {height:35px}
              [data-area]:has(.trigger:hover) .badge {width:31px}
              :is(.row > .lead:hover ~ .other) {height:32px}
            </style>
            <body class=layout>
            <div id=group class=group><div id=item class=item></div></div>
            <div data-area><div id=trigger class=trigger></div><div id=badge class=badge></div></div>
            <div class=row><div id=lead class=lead></div><div id=tail class=other></div></div>
            <div id=host></div>
            """ + string.Concat(Enumerable.Repeat("<div class=other></div>", 500)));
        page.Dom.AttachShadow(page.Dom.ById("host"));
        page.Layout(text, new Size(300, 100));
        int item = page.Dom.ById("item"), trigger = page.Dom.ById("trigger");
        Rect Box(string id) => page.GetBoundingClientRect(id);
        Check(Box("item").Width == 10 && Box("item").Height == 10, "unmatched functional ancestor");
        long styles = page.Metrics.Styles;
        page.Dom.Append(page.Dom.Query("head"), page.Dom.CreateElement("link"));
        Check(Box("item").Width == 10 && page.Metrics.Styles - styles < 16, "head update invalidated body");
        styles = page.Metrics.Styles;
        page.Tree.SetPointerTargets(item, item);
        Check(Box("item").Width == 21 && Box("item").Height == 22, "nested hover and active");
        Check(page.Metrics.Styles - styles < 16, "pointer entry restyled unrelated elements");
        page.Tree.SetPointerTargets(trigger, -1);
        Check(Box("item").Width == 10 && Box("item").Height == 10 &&
            Box("badge").Width == 31 && Box("tail").Height == 10, "hover matched :has");
        page.Tree.SetPointerTargets(-1, -1);
        Check(Box("badge").Width == 10, "hover left :has");
        styles = page.Metrics.Styles;
        page.Tree.SetPointerTargets(page.Dom.ById("lead"), -1);
        Check(Box("badge").Width == 10 && Box("tail").Height == 32, "hover moved to sibling rule");
        page.Tree.SetPointerTargets(-1, -1);
        Check(Box("tail").Height == 10, "hover left document");
        page.SetAttribute("lead", "data-active", "true");
        Check(Box("badge").Height == 10 && page.Metrics.Styles - styles < 32, "unrelated :has invalidated body");
        page.SetAttribute("lead", "data-slot", "designer");
        Check(Box("badge").Height == 35, "matching :has attribute added");
        page.SetAttribute("lead", "data-slot", "other");
        Check(Box("badge").Height == 10, "matching :has attribute removed");
        float left = Box("item").X;
        page.SetAttribute("item", "class", "item muted");
        Check(Box("item").X == left - 3, "negated and alternative classes");
        page.SetAttribute("group", "class", "absent");
        Check(Box("item").Height == 99, "required ancestor added");
        var changed = Box("item");
        page.RecalculateForComparison();
        Check(Box("item") == changed, "incremental functional selector differs from full recalc");
    }

    private static void Check(bool ok,string reason)
    {
        if (!ok) throw new InvalidDataException("Responsive: "+reason);
    }
}
