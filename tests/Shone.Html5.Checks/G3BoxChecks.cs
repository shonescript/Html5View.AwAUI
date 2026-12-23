using AwAUI;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static class G3BoxChecks
{
    internal static void Run()
    {
        using var doc = HtmlDocument.ParseTrusted(G3BoxFixture.Html);
        doc.Layout(new TestTextEngine(), new Size(400,200));
        doc.AdvanceFrame(0);
        if(doc.GetText("out")!="PASS") throw new InvalidDataException("box model: "+doc.GetText("out"));
        using var backend = new SoftwareRenderBackend();
        using var target = backend.CreateOffscreenTarget(new PixelSize(400,200),1);
        byte[] Render()
        {
            using var dc = new DrawingContext();
            doc.Paint(dc,new Rect(0,0,400,200));
            target.Render(dc.Finish(),new RenderOptions(Color.White));
            var pixels = new byte[400*200*4];
            target.ReadPixels(new PixelRect(0,0,400,200),pixels,PixelFormat.Rgba8888);
            return pixels;
        }
        var before = Render();
        int i = 4*(50*400+26);
        if (!before.AsSpan(i,4).SequenceEqual(new byte[]{17,34,51,255})) throw new InvalidDataException("border pixel");
        var rect = doc.GetBoundingClientRect("second");
        doc.RecalculateForComparison();
        if(rect!=doc.GetBoundingClientRect("second")||!before.AsSpan().SequenceEqual(Render())) throw new InvalidDataException("box model incremental/full");
        doc.Layout(new TestTextEngine(), new Size(400,200),1.25f);
        if(Math.Abs(doc.GetBoundingClientRect("first").Width-149.6f)>.05f) throw new InvalidDataException("DPR change border snapping");
        doc.Evaluate("document.getElementById('second').style.marginTop='8px'");
        doc.AdvanceFrame(1);
        doc.Evaluate("document.getElementById('first').remove()");
        doc.AdvanceFrame(2);
        var moved = doc.GetBoundingClientRect("second");
        var updated = Render();
        doc.RecalculateForComparison();
        if (moved != doc.GetBoundingClientRect("second") || !updated.AsSpan().SequenceEqual(Render()))
            throw new InvalidDataException("stale collapsed margin after removing previous sibling: " + moved);
        Console.WriteLine("G3 box model PASS: percentages, auto margins, clamp, collapse, border pixels and incremental/full");
    }
}
