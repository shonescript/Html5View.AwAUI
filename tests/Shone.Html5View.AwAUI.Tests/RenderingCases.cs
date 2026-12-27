using AwAUI;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;

namespace Shone.Html5;

internal static partial class Program
{
    private static void RenderingCases()
    {
        Case("A-0624[1]", () => SvgBox("width='37' height='19'", 37, 19));
        Case("A-0624[2]", () => SvgBox("width='2em' viewBox='1,2,12,3'", 32, 8));
        Case("A-0624[3]", () => SvgBox("viewBox='0 0 9 9' style='height:27px'", 27, 27));
        Case("A-0624[4]", () => SvgBox("width='31' height='17' style='width:53px'", 53, 17));
        Case("A-0624[5]", () => SvgBox("width='75%' viewBox='0 0 15 5'", 120, 40));
        Case("A-0624[6]", () => SvgBox("width='48px'", 48, 150));
        Case("A-0624[7]", () => SvgBox("", 300, 150));
        Case("A-0626", ScrolledVector);
        Case("A-0628", StrokeClip);
        Case("A-0631", AnimatedPosition);
        Case("A-0633", RotateAndFreeze);
        Case("A-0634", VisibleAnimation);
        Case("A-0639", ScriptScroll);
        Case("A-0640", TwoAxisMethods);
        Case("A-0643", TwoAxisWheel);
        Case("A-0641", ChainAtBoundary);
        Case("A-0642", OverlayWheel);
        Case("A-0644", FieldMetrics);
    }

    private static void At(byte[] pixels, int x, int y, string hex)
    {
        var sample = Pixel(pixels, x, y);
        Require(sample == Color.Parse(hex), $"({x},{y}) expected {hex}, got {sample}");
    }

    private static PageSvg Cached(HtmlDocument page, string id) =>
        page.Tree.CachedVector(page.Dom.ById(id)) ?? throw new InvalidDataException("missing vector " + id);

    private static void SvgBox(string attributes, int width, int height)
    {
        using var page = Create($"<body style='margin:0'><svg id=art {attributes}><title id=tip>Summary</title><rect id=shape width='8' height='6'/></svg>");
        var box = page.GetBoundingClientRect("art");
        Require(box.Width == width && box.Height == height, $"SVG {attributes} bounds {box}");
        Require(page.Tree.HitTest(new Point(box.Left + 3, box.Top + 3)) == page.Dom.ById("art"), "hit does not belong to SVG");
        Require(page.GetBoundingClientRect("tip").IsEmpty && page.GetBoundingClientRect("shape").IsEmpty, "SVG children leaked into flow");
        page.SetAttribute("art", "style", "width:29px;height:14px");
        Require(page.GetBoundingClientRect("art").Width == 29 && page.GetBoundingClientRect("art").Height == 14, "CSS resize");
    }

    private static void ScrolledVector()
    {
        using var page = Create("""
            <body style="margin:0;color:#ab2903"><div style="height:14px">
            <svg id=art viewBox="0 0 8 8" style="display:block;margin-left:6px;padding:3px;width:48px;height:24px">
            <path d="M0 0 L8 0 L8 8 L0 8 Z" fill="currentColor"/></svg></div><div style="height:310px"></div>
            """);
        var before = Snapshot(page);
        At(before, 29, 21, "#ab2903");
        At(before, 16, 10, "#ffffff");
        var vector = Cached(page, "art");
        page.ScrollTo(12);
        var after = Snapshot(page);
        At(after, 29, 6, "#ab2903");
        At(after, 29, 21, "#ffffff");
        Require(ReferenceEquals(vector, Cached(page, "art")), "scroll rebuilt vector");
    }

    private static void StrokeClip()
    {
        using var page = Create("""
            <body style="margin:0"><main id=scope style="color:#1478ab">
            <svg width="32" height="24" stroke="currentColor" stroke-width="6" fill="none" style="display:block">
            <g transform="translate(2 12)"><path d="M0 0 L60 0"/></g></svg></main>
            """);
        var initial = Snapshot(page);
        At(initial, 14, 12, "#1478ab");
        At(initial, 40, 12, "#ffffff");
        page.SetAttribute("scope", "style", "color:#bc4622");
        page.AdvanceFrame(16);
        At(Snapshot(page), 14, 12, "#bc4622");
    }

    private static void AnimatedPosition()
    {
        using var page = Create("""
            <body style="margin:0"><svg style="display:block" width="100" height="25">
            <rect id=track width="12" height="12" x="76" fill="#ff0000">
              <animate attributeName="opacity" from="0" to="1" dur="800ms" fill="freeze"/>
              <animate attributeName="x" from="2" to="50" dur=".8s" fill="freeze"/>
            </rect></svg><svg id=still width="16" height="16"><circle r="5" cx="8" cy="8"/></svg>
            """);
        var first = Snapshot(page);
        var other = Cached(page, "still");
        long layouts = page.Metrics.Layouts;
        At(first, 8, 6, "#ffffff");
        At(first, 82, 6, "#ffffff");
        Require(page.NeedsFrame, "animation did not start");
        page.AdvanceFrame(400);
        var middle = Snapshot(page);
        At(middle, 8, 6, "#ffffff");
        int p = (6 * Width + 32) * 4;
        Require(middle[p] == 255 && middle[p+1] is >= 126 and <= 129 && middle[p+1] == middle[p+2], "midpoint alpha");
        Require(ReferenceEquals(other, Cached(page, "still")), "static sibling rebuilt");
        page.AdvanceFrame(800);
        var last = Snapshot(page);
        At(last, 32, 6, "#ffffff");
        At(last, 56, 6, "#ff0000");
        Require(!page.NeedsFrame && page.Metrics.Layouts == layouts && ReferenceEquals(other, Cached(page, "still")), "animation reflow or scheduling");
        Require(page.Dom.Attribute(page.Dom.ById("track"), "x") == "76", "base attribute overwritten");
    }

    private static void RotateAndFreeze()
    {
        using var page = Create("""
            <body style="margin:0"><svg id=rot style="display:block" width="60" height="60">
            <rect x="44" y="26" width="8" height="8" fill="#fc5400">
            <animateTransform attributeName="transform" type="rotate" from="0 30 30" to="180 30 30" dur="600ms" fill="freeze"/>
            </rect></svg><div style="height:200px"></div>
            """);
        At(Snapshot(page), 48, 30, "#fc5400");
        page.AdvanceFrame(300);
        At(Snapshot(page), 30, 48, "#fc5400");
        page.AdvanceFrame(600);
        At(Snapshot(page), 12, 30, "#fc5400");
        Require(!page.NeedsFrame, "freeze kept clock active");
        var final = Cached(page, "rot");
        page.ScrollTo(5);
        page.AdvanceFrame(900);
        At(Snapshot(page), 12, 25, "#fc5400");
        Require(ReferenceEquals(final, Cached(page, "rot")), "frozen vector rebuilt");
    }

    private static void VisibleAnimation()
    {
        using var page = Create("""
            <body style="margin:0"><svg width="24" height="24" style="display:block">
            <rect width="20" height="20" fill="#135798">
              <animate attributeName="href" from="0" to="2" dur="4s"/>
              <animate attributeName="x" from="0" to="9" dur="1s" begin="click"/>
              <animate attributeName="opacity" from="NaN" to="0" dur="1s"/>
              <animate attributeName="y" from="2" to="3" dur=".01s" begin="-3e200s" repeatCount="indefinite"/>
              <animateTransform type="scale" from="1" to="2" dur="0s"/>
            </rect><defs><circle r="4"><animate attributeName="r" from="4" to="9" dur="2s"/></circle></defs></svg>
            <div style="height:210px"></div><svg width="90" height="30" style="display:block">
            <rect width="12" height="12" fill="#135798"><animate attributeName="x" from="0" to="60" dur="2s" repeatCount="indefinite"/></rect>
            </svg><div style="height:170px"></div>
            """);
        At(Snapshot(page), 10, 10, "#135798");
        // Deliver first-paint timing before checking for a continuing SVG clock.
        page.AdvanceFrame(1);
        Require(!page.NeedsFrame, "offscreen or unsupported animation scheduled");
        page.ScrollTo(210);
        page.AdvanceFrame(1000);
        At(Snapshot(page), 36, 30, "#135798");
        Require(page.NeedsFrame, "visible clock stopped");
        page.ScrollTo(0);
        page.AdvanceFrame(1100);
        Require(!page.NeedsFrame, "clock remained active outside viewport");
    }

    private static void ScriptScroll()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <body style="margin:0"><div id=port style="height:100px;overflow:auto">
            <div id=sheet style="height:260px"></div></div><output id=value></output>
            <script>
            const area = document.getElementById('port');
            area.addEventListener('click', () => {
                if (!area.scrollTop) area.scrollTop = 32;
                document.getElementById('value').textContent = String(area.scrollTop);
            })
            </script>
            """);
        page.Layout(new TestTextEngine(), new Size(Width, Height));
        page.AdvanceFrame(0);
        int id = page.Dom.ById("port");
        Require(page.Tree.ScrollMetric(id, 2) - page.Tree.ScrollMetric(id, 1) == 160, "scroll extent");
        page.Click(new Point(12, 30));
        Require(page.GetText("value") == "32", "script offset");
        page.Wheel(new Point(Width - 2, 85), 54);
        page.AdvanceFrame(16);
        Require(page.GetBoundingClientRect("sheet").Y == -86, "wheel offset");
        page.Click(new Point(12, 30));
        Require(page.GetText("value") == "86", "script did not see wheel");
    }

    private static void TwoAxisMethods()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <body style="margin:0"><section id=port style="width:92px;height:56px;overflow:hidden">
              <div id=wide style="width:205px;height:156px;background:#ee5000">
                <div style="height:38px;width:42px;background:#1267cd"></div>
              </div>
            </section><output id=state></output>
            <script>
            const port=document.querySelector('section');
            port.onclick=()=>{
              port.scroll(8,17);port.scrollTo({left:41});port.scrollBy({top:8});port.scrollBy(-11,0);
              document.querySelector('output').textContent=[port.scrollLeft,port.scrollTop,scrollX,scrollY].join();
            };
            </script>
            """);
        page.Layout(new TestTextEngine(),new Size(Width,Height));
        page.Click(new Point(5,5));
        page.AdvanceFrame(10);
        Require(page.GetText("state")=="30,25,0,0",page.GetText("state"));
        Require(page.GetBoundingClientRect("wide")==new Rect(-30,-25,205,156),"element viewport");
        byte[] pixels=Snapshot(page);
        At(pixels,8,5,"#1267cd"); At(pixels,20,5,"#ee5000"); At(pixels,96,5,"#ffffff");
        page.Evaluate("port.scrollLeft=999;port.scrollTop=999");
        Require(page.GetBoundingClientRect("wide")==new Rect(-113,-100,205,156),"nested limit");
        page.SetAttribute("wide","style","width:80px;height:45px");
        Require(page.GetBoundingClientRect("wide")==new Rect(0,0,80,45),"reclamp");
    }

    private static void TwoAxisWheel()
    {
        var platform=new HeadlessPlatform();
        using var window=(HeadlessWindow)platform.CreateWindow(new WindowOptions{Size=new Size(320,200)});
        using var backend=new SoftwareRenderBackend();
        using var page=HtmlDocument.Parse("""
            <body style="margin:0"><main style="width:230px;height:148px;overflow:auto">
              <section id=inner style="width:145px;height:80px;overflow:auto">
                <div id=grid style="width:315px;height:180px"></div>
              </section><footer style="height:270px"></footer>
            </main>
            """);
        using var host=new UIHost(window,backend,new TestTextEngine(),platform.Dispatcher);
        window.Show();
        host.Mount(new Html5View {Document=page});
        platform.RunFrame();
        var cursor=new Point(24,23);
        window.Events!.OnPointer(RawPointerEvent.CreateWheel(cursor,0,-30,WheelDeltaMode.Line,
            false,default,default,default,KeyModifiers.Shift,default));
        window.Events!.OnPointer(RawPointerEvent.CreateWheel(cursor,0,-200,WheelDeltaMode.Page,
            false,default,default,default,default,default));
        void Check(int inner,int content)
        {
            var grid=page.GetBoundingClientRect("grid");
            Require(grid.X==-30&&grid.Y==content&&page.GetBoundingClientRect("inner").Y==inner&&page.ScrollY==0,
                $"nested scroll {grid}, expected (-30,{content})");
        }
        Check(0,-70);
        window.TrackpadScroll(cursor,115,0,ScrollPhase.None);
        Check(0,-100);
        window.TrackpadScroll(cursor,15,0,ScrollPhase.None);
        Check(-15,-115);
        window.TrackpadScroll(cursor,-10,0,ScrollPhase.None);
        Check(-15,-105);
    }

    private static void ChainAtBoundary()
    {
        var platform = new HeadlessPlatform();
        using var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Size = new Size(360, 220) });
        using var backend = new SoftwareRenderBackend();
        using var page = HtmlDocument.Parse("""
            <body style="margin:0"><div style="height:130px"></div><div style="width:90px;height:50px;overflow:auto">
            <div id=sheet style="height:130px"></div></div><div style="height:300px"></div>
            """);
        using var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher);
        window.Show();
        host.Mount(new Div
        {
            Style = "width:160px;height:100px;transform:translate(126px,32px)",
            Children = { new global::Shone.Html5View { Document = page } }
        });
        platform.RunFrame();
        page.ScrollTo(110);
        platform.RunFrame();
        void Check(float local, float outer) => Require(page.ScrollY == outer && page.GetBoundingClientRect("sheet").Y == local, $"chain at {outer}/{local}");
        Check(20, 110);
        void Wheel(float pixels) => window.TrackpadScroll(new Point(149, 66), pixels, 0, ScrollPhase.None);
        window.TrackpadScroll(new Point(23, 34), 10, 0, ScrollPhase.None);
        Check(20, 110);
        Wheel(16);
        Wheel(14);
        Check(-10, 110);
        Wheel(100);
        Check(-60, 110);
        Wheel(8);
        Check(-68, 118);
        Wheel(-18);
        Check(-50, 118);
    }

    private static void OverlayWheel()
    {
        using var page = Create("""
            <body style="margin:0"><div style="width:110px;height:84px;overflow:auto">
            <div id=clip style="height:180px;overflow:hidden"><div id=sheet style="height:350px"></div></div></div>
            <div style="position:fixed;inset:0 auto auto 0;width:44px;height:44px;background:#000"></div>
            """);
        page.Wheel(new Point(10, 12), 24);
        page.Wheel(new Point(145, 12), 24);
        Require(page.GetBoundingClientRect("sheet").Y == 0, "scrolled beneath overlay or outside port");
        page.Wheel(new Point(70, 12), 24);
        Require(page.GetBoundingClientRect("clip").Y == -24 && page.GetBoundingClientRect("sheet").Y == -24, "hidden overflow intercepted wheel");
    }

    private static void FieldMetrics()
    {
        var text = new TestTextEngine();
        text.Collection.Register(new BoxFontFace("FieldMono", advance: 500));
        using var page = HtmlDocument.Parse("""
            <style>input,textarea{display:block;font-family:FieldMono;font-size:16px;line-height:23px}</style>
            <input id=a size=4 value="longer than four"><input id=b size=10><input id=c size=0><input id=d>
            <input id=e size=3 style="width:61px"><textarea id=f rows=4 cols=12></textarea><textarea id=g rows=1 cols=7></textarea>
            """);
        page.Layout(text, new Size(Width, Height));
        page.AdvanceFrame(0);
        Rect Box(string id) => page.GetBoundingClientRect(id);
        // Each column is 8px. The border box also includes 4px per side
        // on a text input and 3px above and below a textarea.
        Require(Box("b").Width - Box("a").Width == 48 && Box("c").Width == Box("d").Width && Box("e").Width == 69, "input sizes");
        Require(Box("f").Height == 98 && Box("g").Height == 29 && Box("f").Width - Box("g").Width == 40, "textarea sizes");
        page.SetAttribute("f", "rows", "3");
        page.SetAttribute("a", "size", "10");
        Require(Box("f").Height == 75 && Box("a").Width == Box("b").Width, "field metric invalidation");
        page.SetAttribute("a", "style", "font-family:monospace");
        Require(Box("a").Width - Box("b").Width == 80, "column widths did not follow the full-em font");
    }
}
