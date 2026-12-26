using AwAUI;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static class G3CanvasChecks
{
    internal static void Run()
    {
        using var page = HtmlDocument.ParseTrusted(G3CanvasFixture.Html);
        page.Layout(new TestTextEngine(), new Size(1280,900));
        page.AdvanceFrame(0);
        if (page.GetText("out") != "PASS") throw new InvalidDataException(page.GetText("out"));
        using var renderer = new SoftwareRenderBackend();
        using var target = renderer.CreateOffscreenTarget(new PixelSize(320,100),1);
        byte[] Snapshot()
        {
            using var dc = new DrawingContext();
            page.Paint(dc, new Rect(0,0,320,100));
            target.Render(dc.Finish(), new RenderOptions(Color.White));
            byte[] data = new byte[320*100*4];
            target.ReadPixels(new PixelRect(0,0,320,100), data, PixelFormat.Rgba8888);
            return data;
        }
        static Color Pixel(byte[] data, int x, int y)
        {
            int i = (320*y+x)*4;
            return Color.FromRgba(data[i], data[i+1], data[i+2], data[i+3]);
        }
        byte[] first = Snapshot();
        G3CanvasFixture.CheckPixels((x,y) => Pixel(first,x,y));
        page.RecalculateForComparison();
        Check(first.AsSpan().SequenceEqual(Snapshot()), "incremental/full");
        page.Evaluate("""
            let caught=0;
            try {pen.arc(0,0,-1,0,1)}catch(e){if(e.name==='IndexSizeError')caught++}
            try {pen.createImageData(0,0)}catch(e){if(e.name==='IndexSizeError')caught++}
            try {pen.drawImage({},0,0)}catch(e){if(e instanceof TypeError)caught++}
            try {pen.getImageData(0,0,1,1)}catch(e){if(e.name==='NotSupportedError')caught++}
            try {pen.createImageData(8193,1)}catch(e){if(e instanceof RangeError)caught++}
            if(caught!==5)throw Error('validation '+caught);
            pen.save(); pen.translate(110,40); pen.beginPath(); pen.rect(0,0,10,20); pen.clip();
            pen.fillStyle='red'; pen.fillRect(0,0,30,10);
            """);
        page.AdvanceFrame(1);
        page.Evaluate("""
            pen.fillRect(0,10,30,10); pen.restore(); pen.fillStyle='blue'; pen.fill();
            pen.setLineDash([1,2,3]); const dash=pen.getLineDash(); dash[0]=99;
            requireCanvas(dash.length===6 && pen.getLineDash()[0]===1,'dash copy');
            board.style.width='320px';
            """);
        page.AdvanceFrame(2);
        Check(page.GetBoundingClientRect("board") == new Rect(0,0,320,200), "CSS width preserves intrinsic bitmap ratio");
        page.Evaluate("board.style.height='100px';");
        page.AdvanceFrame(2.5);
        Check(page.GetBoundingClientRect("board") == new Rect(0,0,320,100), "independent CSS height");
        byte[] second = Snapshot();
        Check(Pixel(second,230,55)==Color.Parse("#0000ff") && Pixel(second,250,55)==Color.White &&
            Pixel(second,20,10)==Color.Parse("#ff0000"), "path, clip across frames and CSS size");
        page.Evaluate("""
            board.width=board.width;
            requireCanvas(pen.getLineDash().length===0 && pen.fillStyle==='#000000' && pen.getTransform().e===0,'bitmap resize');
            pen.fillRect(0,0,10,10); pen.clearRect(3,0,1,10);
            """);
        page.AdvanceFrame(3);
        page.Evaluate("""
            const bytes=pen.getImageData(-1,0,5,1).data;
            requireCanvas(bytes[3]===0 && bytes[7]===255 && bytes[19]===0,'committed read');
            pen.save(); pen.beginPath(); pen.rect(0,0,1,1); pen.clip(); pen.translate(90,20);
            const raw=new Uint8ClampedArray([255,0,0,255,0,0,255,255]);
            const patch=new ImageData(raw,2);
            requireCanvas(patch.data===raw && patch.height===1,'typed array form');
            pen.putImageData(patch,5,5,1,0,1,1); pen.restore();
            """);
        page.AdvanceFrame(4);
        byte[] last = Snapshot();
        Check(Pixel(last,13,5)==Color.Parse("#0000ff") && Pixel(last,11,5)==Color.Black && Pixel(last,100,10)==Color.White,
            "putImageData dirty region, bypass clip/CTM and resize");
        page.Evaluate("""
            const source=document.createElement('canvas'), draw=source.getContext('2d');
            draw.translate(2,0); draw.fillStyle='red'; draw.fillRect(0,0,2,4);
            draw.fillStyle='lime'; draw.fillRect(2,0,2,4); draw.resetTransform();
            draw.drawImage(source,2,0,4,4,3,0,4,4);
            const copy=document.createElement('canvas'), ink=copy.getContext('2d');
            ink.drawImage(source,0,0); source.width=source.width;
            const frozen=ink.getImageData(4,1,2,1).data;
            requireCanvas(frozen[0]===255 && frozen[1]===0 && frozen[4]===0 && frozen[5]===255,'overlap read');
            ink.font='18px serif'; ink.font='bogus'; ink.lineJoin='round'; ink.lineJoin='invalid';
            requireCanvas(ink.font==='18px serif' && ink.lineJoin==='round','invalid state');
            ink.reset(); ink.beginPath(); ink.arc(0,0,1,1e20,-1e20);
            ink.setTransform({a:2,b:0,c:0,d:2,e:4,f:5});
            requireCanvas(ink.getTransform().a===2 && ink.getTransform().f===5,'matrix form');
            ink.setTransform(); requireCanvas(ink.getTransform().a===1,'reset matrix');
            ink.setTransform(0,0,0,0,0,0); ink.fillRect(0,0,10,10); ink.resetTransform();
            requireCanvas(ink.getImageData(0,0,1,1).data[3]===0,'singular');
            """);
        Console.WriteLine("G3 Canvas PASS: state, paths, text metrics, gradients, copies, bounded pixel I/O and CSS scaling");
    }

    private static void Check(bool ok, string why)
    {
        if (!ok) throw new InvalidDataException("Canvas: " + why);
    }
}
