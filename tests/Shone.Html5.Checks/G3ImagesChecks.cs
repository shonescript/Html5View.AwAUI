using AwAUI;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static class G3ImagesChecks
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidDataException("Images: " + reason);
    }

    private static byte[] Snapshot(HtmlDocument page)
    {
        using var renderer = new SoftwareRenderBackend();
        using var target = renderer.CreateOffscreenTarget(new PixelSize(144, 96), 1);
        using var dc = new DrawingContext();
        page.Paint(dc, new Rect(0, 0, 144, 96));
        target.Render(dc.Finish(), new RenderOptions(Color.White));
        var pixels = new byte[144 * 96 * 4];
        target.ReadPixels(new PixelRect(0, 0, 144, 96), pixels, PixelFormat.Rgba8888);
        return pixels;
    }

    private static Color Pixel(byte[] pixels, int x, int y)
    {
        int i = (y * 144 + x) * 4;
        return Color.FromRgb(pixels[i], pixels[i + 1], pixels[i + 2]);
    }

    internal static void Run()
    {
        using var page = HtmlDocument.ParseTrusted(G3ImagesFixture.Html);
        page.Layout(new TestTextEngine(), new Size(1280, 900));
        Check(page.GetText("out") == "pending", "load must be queued");
        page.AdvanceFrame(0);
        Check(page.GetText("out") == "PASS", page.GetText("out"));
        var pixels = Snapshot(page);
        G3ImagesFixture.CheckPixels((x, y) => Pixel(pixels, x, y));
        page.SetAttribute("dot", "fill", "#22bbcc");
        page.SetAttribute("icon", "width", "60");
        Check(page.GetBoundingClientRect("icon") == new Rect(0, 20, 60, 40), "synchronous SVG resize");
        var after = Snapshot(page);
        Check(Pixel(after, 12, 40) == Color.Parse("#22bbcc"), "changed SVG pixels");
        page.RecalculateForComparison();
        Check(after.AsSpan().SequenceEqual(Snapshot(page)), "incremental/full SVG");
        UnsafeSources();
        Host();
        EventVersions();
        Versions();
        Console.WriteLine("G3 images PASS: PNG, srcset, events, cancellation, budgets, alt, static SVG, incremental/full");
    }

    private static void UnsafeSources()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <style>body{margin:0}img,svg{display:block}#out{display:none}</style><div id=out></div>
            <svg id=s width="40" height="20"><script>throw Error('SVG script ran')</script>
            <image href="asset:forbidden"/><foreignObject><img src="asset:forbidden"><script>throw Error('nested script')</script></foreignObject>
            <use href="https://invalid/"/><rect width="40" height="20" fill="url(https://invalid/)"/></svg>
            <img id=alt alt="fallback" src="file:///no"><img src="https://invalid/"><img src="data:image/png;base64,!">
            <script>document.addEventListener('error',e=>document.getElementById('out').textContent+='E',true);</script>
            """);
        page.SetImageLoader(_ => throw new InvalidOperationException("host should not be called"));
        page.Layout(new TestTextEngine(), new Size(300, 200));
        page.AdvanceFrame(1);
        Check(page.GetText("out") == "EEE", "default denied sources and invalid base64");
        Check(page.GetBoundingClientRect("alt").Width > 0, "fallback dimensions");
        var fallback = Snapshot(page);
        page.SetAttribute("alt", "alt", "");
        Check(page.GetBoundingClientRect("alt").Width == 0, "fallback removal");
        Check(!Snapshot(page).AsSpan().SequenceEqual(fallback), "fallback painted");
        Check(page.GetBoundingClientRect("s") == new Rect(0, 0, 40, 20), "blocked SVG geometry");
        Check(Pixel(Snapshot(page), 5, 5) == Color.White, "blocked SVG paint");
        page.SetInnerHtml("s", "<rect id='r' width='40' height='20' fill='#ff0000'/>");
        page.Evaluate("if(document.getElementById('r').cloneNode().namespaceURI!=='http://www.w3.org/2000/svg')throw Error('fragment namespace')");
        page.AdvanceFrame(2);
        Check(Pixel(Snapshot(page), 5, 5) == Color.Parse("#ff0000"), "fragment paint");
        page.Evaluate("""
            const s=document.getElementById('s'),r=s.firstChild; s.remove(); r.setAttribute('fill','#00ff00');
            document.body.insertBefore(s,document.getElementById('alt'));
            if(s.getAttribute('viewbox')!==null || r instanceof HTMLElement)throw Error('namespace');
            """);
        page.AdvanceFrame(3);
        Check(Pixel(Snapshot(page), 5, 5) == Color.Parse("#00ff00"), "detached SVG edits");
        page.SetInnerHtml("s", "<path d='M0 0 " + string.Concat(Enumerable.Repeat("L1 1 ", 8200)) + "H40V20H0Z'/>");
        page.AdvanceFrame(3);
        Check(Pixel(Snapshot(page), 5, 5) == Color.White, "reject over-budget path");
    }

    private static void Host()
    {
        var requests = new List<HtmlImageRequest>();
        var text = new TestTextEngine();
        using var page = HtmlDocument.ParseTrusted("""
            <img id=a src="asset:base" srcset="asset:two 2x"><div id=out></div><script>
            const a=document.getElementById('a'),o=document.getElementById('out');
            a.onload=()=>o.textContent+='L';a.onerror=()=>o.textContent+='E';
            document.addEventListener('DOMContentLoaded',()=>o.textContent+='D');onload=()=>o.textContent+='W';</script>
            """);
        page.SetImageLoader(requests.Add);
        page.Layout(text, new Size(320, 200));
        page.AdvanceFrame(0);
        Check(requests.Single().Source == "asset:base" && page.GetText("out") == "D" && !page.NeedsFrame, "pending host; no polling");
        page.Layout(text, new Size(320, 200), 2);
        page.AdvanceFrame(1);
        var png = G3ImagesFixture.Png(40, 24, "#112233");
        Check(requests.Count == 2 && requests[1].Source == "asset:two" && requests[0].Cancellation.IsCancellationRequested, "DPR cancellation");
        Check(!page.CompleteImage(requests[0], png) && page.CompleteImage(requests[1], png) && !page.CompleteImage(requests[1], png), "stale and duplicate requests");
        Check(page.GetBoundingClientRect("a").Width == 20, "density correction");
        page.Evaluate("if(!a.complete||a.currentSrc!=='asset:two'||a.naturalHeight!==12)throw Error('IDL')");
        page.AdvanceFrame(2);
        Check(page.GetText("out") == "DLW", "window load waits for images");
        page.Evaluate("a.sizes='(min-width: 500px) 40px, 10vw';a.srcset='asset:small 64w, asset:large 80w';");
        page.AdvanceFrame(3);
        Check(requests[^1].Source == "asset:small", "sizes vw");
        page.Layout(text, new Size(500, 200), 2);
        page.AdvanceFrame(4);
        Check(requests[^1].Source == "asset:large" && page.CompleteImage(requests[^1], null), "sizes media");
        page.AdvanceFrame(5);
        Check(page.GetText("out") == "DLWE", "host failure");
        page.Evaluate("a.srcset='';a.src='asset:later'");
        page.AdvanceFrame(6);
        var removed = requests[^1];
        page.Evaluate("a.remove()");
        Check(removed.Cancellation.IsCancellationRequested && !page.CompleteImage(removed, png), "detached request");
        page.Evaluate("document.body.appendChild(a)");
        page.AdvanceFrame(7);
        Check(requests[^1] != removed, "reconnected image");
        page.Attach(() => { });
        var pending = requests[^1];
        page.Detach();
        Check(pending.Cancellation.IsCancellationRequested && !page.CompleteImage(pending, png), "unmount cancels host");
        page.Attach(() => { });
        page.AdvanceFrame(8);
        Check(requests[^1] != pending, "fresh request on remount");
        page.Dispose();
        Check(requests[^1].Cancellation.IsCancellationRequested && !page.CompleteImage(requests[^1], png), "disposed request");
    }

    private static void EventVersions()
    {
        var png = G3ImagesFixture.Png(12, 6, "#1177bb");
        string data = "data:image/png;base64," + Convert.ToBase64String(png);
        using var page = HtmlDocument.ParseTrusted($$"""
            <style>body{margin:0}img{display:block}</style><img id=a src="asset:denied"><img id=b srcset="{{data}} 1x, asset:denied 2x"><div id=out></div>
            <script>const a=document.getElementById('a'),b=document.getElementById('b'),out=document.getElementById('out');
            document.addEventListener('DOMContentLoaded',()=>out.textContent+='D');
            window.onload=()=>out.textContent+='W';
            a.onerror=()=>{out.textContent+='A';b.srcset='';b.src='asset:missing'};
            b.onerror=()=>out.textContent+='B';b.onload=()=>out.textContent+='stale';</script>
            """);
        page.Layout(new TestTextEngine(), new Size(200, 100));
        Check(page.GetBoundingClientRect("b").Width == 12, "data comma in srcset");
        page.AdvanceFrame(0);
        Check(page.GetText("out") == "ADBW" && page.NeedsFrame, "source change cancels stale load and delivers new error before window load");
        page.AdvanceFrame(1);
        Check(page.GetText("out") == "ADBW" && !page.NeedsFrame, "new error delivered once");
        var invalid = (byte[])png.Clone();
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(invalid.AsSpan(16), 4097);
        page.SetAttribute("b", "src", "data:image/png;base64," + Convert.ToBase64String(invalid));
        page.AdvanceFrame(2);
        Check(page.GetText("out") == "ADBWB" && page.ImageVersions == 0, "invalid PNG header");
        var tooWide = G3ImagesFixture.Png(8193, 1, "#1177bb");
        page.SetAttribute("b", "src", "data:image/png;base64," + Convert.ToBase64String(tooWide));
        page.AdvanceFrame(3);
        Check(page.GetText("out") == "ADBWBB" && page.ImageVersions == 0, "dimension budget");
    }

    private static void Versions()
    {
        string Data(string color) => "data:image/png;base64," + Convert.ToBase64String(G3ImagesFixture.Png(8, 8, color));
        string red = Data("#ff0000"), blue = Data("#0000ff");
        using var page = HtmlDocument.ParseTrusted($$"""
            <style>body{margin:0}img{display:none}canvas{display:block}</style><img id=i src="{{red}}"><canvas id=c width=20 height=20></canvas>
            <script>const i=document.getElementById('i'),ctx=document.getElementById('c').getContext('2d');
            ctx.drawImage(i,0,0,20,20);i.src='{{blue}}';</script>
            """);
        page.Layout(new TestTextEngine(), new Size(200, 100));
        for (int k = 0; k < 300; k++) page.SetAttribute("i", "src", k % 2 == 0 ? red : blue);
        page.AdvanceFrame(1);
        Check(Pixel(Snapshot(page), 10, 10) == Color.Parse("#ff0000") && page.ImageVersions == 2, "borrowed version pinned while unrelated versions retire");
        using var dc = new DrawingContext();
        page.Paint(dc, new Rect(0, 0, 144, 96));
        var committed = dc.Finish();
        page.Evaluate("ctx.clearRect(0,0,20,20)");
        page.AdvanceFrame(2);
        Check(page.ImageVersions == 1, "full clear retires old source");
        using var renderer = new SoftwareRenderBackend();
        using var target = renderer.CreateOffscreenTarget(new PixelSize(144, 96), 1);
        target.Render(committed, new RenderOptions(Color.White));
        byte[] frame = new byte[144 * 96 * 4];
        target.ReadPixels(new PixelRect(0, 0, 144, 96), frame, PixelFormat.Rgba8888);
        Check(Pixel(frame, 10, 10) == Color.Parse("#ff0000"), "in-flight list remains immutable");

        using var gallery = HtmlDocument.Parse("<style>body{margin:0}img{display:block}</style><img id=single>");
        gallery.Layout(new TestTextEngine(), new Size(144, 96));
        var lists = new List<DisplayList>();
        for (int k = 0; k < 1024; k++)
        {
            gallery.SetAttribute("single", "src", k % 2 == 0 ? red : blue);
            gallery.AdvanceFrame(k);
            using var recording = new DrawingContext();
            gallery.Paint(recording, new Rect(0, 0, 144, 96));
            lists.Add(recording.Finish());
        }
        Check(gallery.GetBoundingClientRect("single").Width == 8, "last available image version remains usable");
        gallery.SetAttribute("single", "src", red);
        Check(gallery.GetBoundingClientRect("single").Width == 0, "bound versions retained by in-flight lists");
        GC.KeepAlive(lists);
    }
}
