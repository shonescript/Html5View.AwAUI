using AwAUI;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static class G3FlexChecks
{
    internal static void Run()
    {
        var text = new TestTextEngine();
        using var page = HtmlDocument.ParseTrusted(G3FlexFixture.Html);
        page.Layout(text, new Size(1280, 900));
        page.AdvanceFrame(0);
        Check(page.GetText("out") == "PASS", page.GetText("out"));
        using var renderer = new SoftwareRenderBackend();
        using var target = renderer.CreateOffscreenTarget(new PixelSize(340, 340), 1);
        byte[] Snapshot()
        {
            using var dc = new DrawingContext();
            page.Paint(dc, new Rect(0, 0, 340, 340));
            target.Render(dc.Finish(), new RenderOptions(Color.White));
            byte[] pixels = new byte[340 * 340 * 4];
            target.ReadPixels(new PixelRect(0, 0, 340, 340), pixels, PixelFormat.Rgba8888);
            return pixels;
        }
        var pixels = Snapshot();
        G3FlexFixture.CheckPixels((x, y) =>
        {
            int p = 4 * (340 * y + x);
            return Color.FromRgb(pixels[p], pixels[p + 1], pixels[p + 2]);
        });
        page.Evaluate("""
            document.body.addEventListener('click',e=>document.getElementById('out').textContent=e.target.id);
            """);
        void Hit(int x, int y, string id)
        {
            page.SetText("out", "pending");
            page.Click(new Point(x, y));
            Check(page.GetText("out") == id, $"hit {x},{y}: expected {id}, got {page.GetText("out")}");
        }
        Hit(110, 320, "later");
        Hit(105, 20, "bar");
        Hit(115, 75, "d");
        page.SetAttribute("earlier", "style", "z-index:1");
        Hit(110, 320, "earlier");
        page.AdvanceFrame(1);
        long layouts = page.Metrics.Layouts;
        page.SetAttribute("earlier", "style", "z-index:1;background:lime");
        page.AdvanceFrame(2);
        Check(page.Metrics.Layouts == layouts && Snapshot()[4 * (340 * 320 + 110) + 1] == 255, "paint-only invalidation");
        string[] ids = ["a", "b", "c", "d", "e", "f", "short", "long", "earlier", "later"];
        for (int i = 0; i < 12; i++)
        {
            page.SetAttribute("bar", "style", $"width:{170 + i * 12}px;gap:{i}px");
            page.SetAttribute("c", "style", $"order:{i % 5 - 2};flex:1 1 25%");
            page.SetAttribute("d", "style", i % 3 == 0 ? "display:none" : $"width:{30 + 5 * i}px");
            page.SetAttribute("wrap", "style", i % 2 == 0 ? "flex-flow:row wrap" : "flex-flow:row-reverse wrap-reverse");
            page.SetAttribute("earlier", "style", $"z-index:{i % 3 - 1}");
            var before = page.Metrics;
            var geometry = ids.Select(page.GetBoundingClientRect).ToArray();
            Check(page.Metrics.GeometryFlushes == before.GeometryFlushes + 1, "geometry barrier");
            var incremental = Snapshot();
            page.RecalculateForComparison();
            Check(ids.Select(page.GetBoundingClientRect).SequenceEqual(geometry) && incremental.AsSpan().SequenceEqual(Snapshot()), $"incremental/full {i}");
        }
        AutoMinimum(text, target);
        IndexAndLimits(text);
        CascadeAndFlow(text);
        Sizing(text);
        Console.WriteLine("G3 Flex PASS: shared geometry, pixels, hit order, intrinsic sizing, 12 incremental/full comparisons, 4000-item culling");
    }

    private static void AutoMinimum(TestTextEngine text, RenderTarget target)
    {
        using var page = HtmlDocument.ParseTrusted("""
            <style>body{margin:0}main{display:flex;flex-direction:column;width:100px;height:auto;min-height:100px}
            #a,#b{flex:1 1 auto}#a{min-height:30px;background:blue}#b{background:red}</style>
            <main id=col><div id=a><div id=inside style="height:40px"></div></div><div id=b></div></main><div id=out></div>
            """);
        page.Layout(text, new Size(200, 200));
        page.Evaluate("document.body.addEventListener('click',e=>document.getElementById('out').textContent=e.target.id)");
        Check(page.GetBoundingClientRect("b").Y == 70, "initial column size");
        foreach (int child in new[] { 10, 40, 20, 0, 130, 10 })
        {
            var before = page.Metrics;
            page.SetAttribute("inside", "style", $"height:{child}px");
            var first = page.GetBoundingClientRect("a");
            var second = page.GetBoundingClientRect("b");
            Check(page.Metrics.GeometryFlushes == before.GeometryFlushes + 1, "min-height should reflow once");
            var pixels = Snapshot();
            page.Click(new Point(50, 62));
            string hit = page.GetText("out");
            page.RecalculateForComparison();
            var full = page.GetBoundingClientRect("b");
            int p = (62 * 100 + 50) * 4;
            float height = Math.Max(100, child), expected = child <= 100 ? child + (height - child) / 2 : child;
            bool blue = expected > 62;
            Check(first.Height == expected && second == new Rect(0, expected, 100, height - expected) && full == second &&
                pixels[p] == (blue ? 0 : 255) && pixels[p + 2] == (blue ? 255 : 0) && hit == (child > 62 ? "inside" : blue ? "a" : "b") &&
                pixels.AsSpan().SequenceEqual(Snapshot()),
                $"height:{child}, expected split {expected}, got incremental {second.Y}, full {full.Y}, pixel {pixels[p]},{pixels[p+1]},{pixels[p+2]}, hit {hit}");
        }
        byte[] Snapshot()
        {
            using var dc = new DrawingContext();
            page.Paint(dc, new Rect(0, 0, 100, 100));
            target.Render(dc.Finish(), new RenderOptions(Color.White));
            byte[] pixels = new byte[100 * 100 * 4];
            target.ReadPixels(new PixelRect(0, 0, 100, 100), pixels, PixelFormat.Rgba8888);
            return pixels;
        }
    }

    private static void Sizing(TestTextEngine text)
    {
        using var page = HtmlDocument.Parse("""
            <style>body{margin:0}main{display:flex;width:160px;height:40px}#word{flex:1}#end{flex:1;flex:-1;flex-basis:-40px}</style>
            <main id=row><span id=word>WWWWWWWWWWWWWWWWWWWW</span><div id=end></div></main>
            <div><span id=line style="display:inline-flex;gap:10px"><span style="width:25px"></span><span id=tail style="width:30px;height:20px"></span></span>tail</div>
            """);
        page.Layout(text, new Size(400, 200));
        Check(page.GetBoundingClientRect("word").Width > 160, "auto minimum");
        page.SetAttribute("word", "style", "min-width:0");
        Expect("end", 80, 0, 80, 40);
        page.SetAttribute("word", "style", "overflow:hidden");
        Expect("end", 80, 0, 80, 40);
        page.SetAttribute("word", "style", "min-width:0;flex:0 0 25%;margin-right:auto");
        page.SetAttribute("end", "style", "flex:0 0 30px;align-self:center;height:20px");
        Expect("end", 130, 10, 30, 20);
        Check(page.GetBoundingClientRect("line").Width == 65 && page.GetBoundingClientRect("tail").Left == 35, "inline-flex");
        page.SetAttribute("tail", "style", "width:50px;height:20px");
        Check(page.GetBoundingClientRect("line").Width == 85, "inline-flex intrinsic change");
        page.SetInnerHtml("row", "<div id=grid style='display:grid;flex:1;grid-template-columns:20px 1fr'><div></div><div id=inner></div></div><div style='flex:0 0 30px;float:right'></div>");
        Expect("inner", 20, 0, 110, 40);
        page.SetAttribute("row", "style", "display:block");
        Expect("inner", 20, 0, 140, 0);
        page.SetAttribute("row", "style", "display:flex");
        Expect("inner", 20, 0, 110, 40);
        page.SetInnerHtml("row", "<div id=sub style='display:flex;gap:10px'><div style='width:30px'></div><div style='width:40px'></div></div><div id=rest style='flex:1'></div>");
        Expect("sub", 0, 0, 80, 40);
        Expect("rest", 80, 0, 80, 40);
        page.SetInnerHtml("row", "<div id=word>WWWWWWWWWWWWWWWWWWWW</div><div id=end></div>");
        page.SetAttribute("word", "style", "flex:0 1 100px;min-width:90px");
        page.SetAttribute("end", "style", "flex:0 1 100px");
        Expect("end", 90, 0, 70, 40);
        page.SetAttribute("word", "style", "min-width:0;flex:1;max-width:40px");
        page.SetAttribute("end", "style", "flex:1");
        Expect("end", 40, 0, 120, 40);
        page.SetInnerHtml("row", "<div id=card style='flex:0 0 30px;padding:5%;margin-left:10%;border:2px solid red'><div id=content></div></div><div id=fill style='flex:1'></div>");
        Expect("card", 16, 0, 50, 40);
        Expect("content", 26, 10, 30, 0);
        Expect("fill", 66, 0, 94, 40);
        page.SetAttribute("row", "style", "display:flex;width:200px");
        Expect("card", 20, 0, 54, 40);
        Expect("content", 32, 12, 30, 0);
        page.SetAttribute("card", "style", "box-sizing:border-box;flex:0 0 30px;padding:5%;margin-left:10%;border:2px solid red");
        Expect("content", 32, 12, 6, 0);
        page.SetInnerHtml("row", "<div id=grow style='flex:1'></div><div style='flex:none;height:20px'></div>");
        page.SetAttribute("row", "style", "display:flex;flex-direction:column;height:auto;min-height:100px");
        Expect("grow", 0, 0, 160, 80);
        page.SetAttribute("row", "style", "display:flex;height:auto;min-height:100px");
        Expect("grow", 0, 0, 160, 100);
        void Expect(string id, float x, float y, float width, float height)
        {
            var actual = page.GetBoundingClientRect(id);
            var expected = new Rect(x, y, width, height);
            Check(actual == expected, $"{id} got {actual}, expected {expected}");
        }
    }

    private static void CascadeAndFlow(TestTextEngine text)
    {
        using var page = HtmlDocument.ParseTrusted("""
            <style>body{margin:0}#box{display:flex;position:relative;width:200px;height:100px;gap:10%}
            #one{flex:0 1 120px}#two{flex:0 1 100px}#overlay{position:absolute;right:10px;top:10px;width:12px;height:20px;z-index:2}</style>
            <div id=box><span id=one></span> <span id=two></span><div id=overlay></div></div>
            """);
        page.Layout(text, new Size(400, 200));
        page.Evaluate("""
          (()=>{
            const by=id=>document.getElementById(id),box=by('box').style,a=by('one').style,b=by('two').style;
            function rect(id,x,y,w,h){
              const r=by(id).getBoundingClientRect(), got=[r.left,r.top,r.width,r.height], expected=[x,y,w,h];
              if(got.some((v,i)=>!Number.isFinite(v)||Math.abs(v-expected[i])>.05))throw Error(id+' got '+got+' expected '+expected);
            }
            rect('overlay',178,10,12,20); rect('one',0,0,120*180/220,100);
            a.flex='0 0 50px'; a.flexShrink='-2'; a.flex='2 30px 3'; a.flexBasis='-1px';
            if(a.flexGrow!=='0'||a.flexShrink!=='0'||a.flexBasis!=='50px')throw Error('invalid shorthand clobbered longhands');
            b.flex='0 0 30px'; b.flexBasis='50px';
            if(b.flex!=='0 0 50px')throw Error('flex shorthand not reconstructed');
            box.justifyContent='space-evenly'; rect('two',70+160/3,0,50,100);
            box.flexFlow='wrap column'; box.flexFlow='row row'; box.justifyContent='normal'; box.alignContent='space-around';
            if(box.flexWrap!=='wrap'||box.flexDirection!=='column')throw Error('flex-flow validation');
            a.width='30px'; b.width='30px'; rect('two',140,0,30,50);
            box.flexFlow='column'; a.flex='.25'; b.flex='.25'; rect('two',0,32.5,30,22.5);
            box.height='auto'; a.height='20px'; b.height='40px'; box.rowGap='10px';
            a.flex='auto'; b.flex='none'; rect('box',0,0,200,70); rect('two',0,30,30,40);
            a.height='auto'; by('one').innerHTML='<div id="child" style="height:35px"></div>';
            rect('box',0,0,200,85); by('child').style.height='25px'; rect('two',0,35,30,40);
            box.height='60px'; rect('one',0,0,30,25); a.minHeight='0'; rect('one',0,0,30,10);
            box.flexFlow='row-reverse'; box.justifyContent='flex-start'; rect('two',0,0,30,40);
            a.flex='none'; rect('one',170,0,30,60);
            box.justifyContent='start'; rect('one',50,0,30,60);
            box.justifyContent='flex-end'; rect('one',50,0,30,60);
            box.justifyContent='end'; rect('one',170,0,30,60);
            box.flexFlow='row wrap-reverse'; box.justifyContent='normal'; box.alignContent='flex-start'; box.alignItems='flex-start';
            rect('one',0,35,30,25); box.alignItems='start'; rect('one',0,20,30,25);
            box.alignContent='start'; rect('one',0,0,30,25);
            box.flexFlow='row'; box.alignItems='baseline'; a.height='20px'; by('one').innerHTML='';
            rect('one',0,20,30,20);
          })();
          """);
    }

    private static void IndexAndLimits(TestTextEngine text)
    {
        using var page = HtmlDocument.ParseTrusted("""
            <style>body{margin:0}main{display:flex;flex-flow:row wrap}main div{width:100px;height:20px;background:blue}</style>
            <main><div id=front style="order:1;background:lime;transform:translateY(0px)"></div>
            """ + string.Concat(Enumerable.Repeat("<div></div>", 3999)) + "</main><div id=out></div>");
        page.Layout(text, new Size(400, 200));
        page.Evaluate("document.getElementById('front').addEventListener('click',()=>document.getElementById('out').textContent='hit')");
        var before = page.Metrics;
        foreach (int y in new[] { 0, 8800, 19800, 75, 16000 })
        {
            page.ScrollTo(y);
            using var dc = new DrawingContext();
            page.Paint(dc, new Rect(0, 0, 400, 200));
            dc.Finish();
        }
        Check(page.Metrics.Layouts == before.Layouts && page.Metrics.VisibleRows - before.VisibleRows < 500, "indexed scroll");
        page.SetAttribute("front", "style", "order:1;background:lime;transform:translateY(-3980px)");
        page.Click(new Point(320, 10));
        Check(page.GetText("out") == "hit" && page.Metrics.Layouts == before.Layouts, "transformed distant slot missed or relaid out");
        foreach (string direction in new[] { "column", "row" })
        {
            using var nested = HtmlDocument.Parse($"<style>div{{display:flex;flex-direction:{direction}}}</style>" +
                string.Concat(Enumerable.Repeat("<div>", 12)) + "<div style='height:20px'></div>");
            nested.Layout(text, new Size(400, 200));
            Check(nested.Metrics.Layouts < 100, $"nested {direction} repeated measurement: {nested.Metrics.Layouts}");
        }
        using var deep = HtmlDocument.Parse("<style>div{display:flex;width:10px;height:10px}</style>" + string.Concat(Enumerable.Repeat("<div>", 34)));
        try { deep.Layout(text, new Size(200, 100)); throw new InvalidDataException("missing Flex nesting limit"); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("Flex nesting budget", StringComparison.Ordinal)) { }
        Check(!deep.Initialized && !deep.NeedsFrame, "failed flex document remained active");
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException("G3 Flex: " + message);
    }
}
