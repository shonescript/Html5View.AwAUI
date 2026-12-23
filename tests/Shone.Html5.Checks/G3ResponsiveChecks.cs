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
        Console.WriteLine("G3 responsive PASS: adjacent, structural, media switches, variables, incremental/full");
    }

    private static void Check(bool ok,string reason)
    {
        if (!ok) throw new InvalidDataException("Responsive: "+reason);
    }
}
