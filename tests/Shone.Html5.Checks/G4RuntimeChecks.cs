using AwAUI;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static class G4RuntimeChecks
{
    internal static void Run()
    {
        TableParsingChecks.Run();
        GridStyleChecks.Run();
        GridPlacementChecks.Run();
        Forms();
        Effects();
        GradientPixels();
        Spans();
        ScrollMargin();
        Values();
        using var page = HtmlDocument.ParseTrusted("<p id=result></p><script>globalThis.out=document.getElementById('result')</script>");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(), new Size(320, 200));
        page.Evaluate("""
            globalThis.url='https://example.org/';
            const c=new AbortController();
            out.addEventListener('click',()=>out.textContent+='late',{signal:c.signal});
            c.signal.addEventListener('abort',()=>out.textContent+='!');
            fetch(url,{signal:c.signal}).catch(e=>out.textContent+=e.name);
            c.abort();c.abort('late');
            out.click();
            fetch(url,{signal:AbortSignal.abort('early')}).catch(e=>out.textContent+=e);
            """);
        var response = new HtmlHostResponse(200,null,"ok"u8.ToArray());
        if (requests.Count != 1 || !requests[0].Cancellation.IsCancellationRequested ||
            page.CompleteHostRequest(requests[0], response) || page.GetText("result") != "!AbortErrorearly")
            throw new InvalidOperationException("Fetch cancellation: " + page.GetText("result"));
        page.Evaluate("""
            out.textContent='';
            globalThis.x=new XMLHttpRequest();
            for(const t of ['abort','load','error','loadend'])x.addEventListener(t,()=>out.textContent+=t);
            x.open('GET',url);x.send();x.abort();x.abort();
            x.open('GET',url);x.send();
            """);
        if (!requests[1].Cancellation.IsCancellationRequested || !page.CompleteHostRequest(requests[2],response))
            throw new InvalidOperationException("XHR token lifecycle");
        page.AdvanceFrame(16);
        if (page.GetText("result") != "abortloadendloadloadend")
            throw new InvalidOperationException("XHR events: " + page.GetText("result"));
        page.Evaluate("""
            out.textContent='';
            x.open('GET',url);x.send();x.open('GET',url);x.send();
            """);
        if(!requests[3].Cancellation.IsCancellationRequested || !page.CancelHostRequest(requests[4]))
            throw new InvalidOperationException("Reopening XHR");
        page.AdvanceFrame(32);
        if(page.GetText("result")!="abortloadend")throw new InvalidOperationException("Host cancellation");
        page.Evaluate("out.textContent='';fetch(url,{signal:AbortSignal.timeout(10)}).catch(e=>out.textContent=e.name)");
        page.AdvanceFrame(60);
        if(!requests[5].Cancellation.IsCancellationRequested || page.GetText("result")!="TimeoutError")
            throw new InvalidOperationException("Timeout cancellation "+page.GetText("result"));
        page.Evaluate("out.textContent='';x.open('GET',url);x.timeout=5;x.ontimeout=()=>out.textContent+='timeout';x.send()");
        page.AdvanceFrame(80);
        if(!requests[6].Cancellation.IsCancellationRequested||page.GetText("result")!="timeoutloadend")
            throw new InvalidOperationException("XHR timeout "+page.GetText("result"));
        Console.WriteLine("G4 runtime checks passed.");
    }

    private static void Values()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <form id=f><input id=a value=abc><textarea id=b>old</textarea>
              <input id=c type=checkbox required><input id=r type=radio name=g required>
              <input id=s type=radio name=g checked>
              <select id=choices multiple name=choice><option selected>A</option><option>B</option><option selected disabled>C</option></select>
            </form><input id=external name=ext form=f value=initial><script>
            const [f,a,b,c,r,s]=['f','a','b','c','r','s'].map(id=>document.getElementById(id));
            if(f.checkValidity()||!r.validity.valid)throw Error('initial validity');
            const choices=document.getElementById('choices');
            const ext=document.getElementById('external');
            ext.value='changed';
            if(ext.form!==f||new FormData(f).get('ext')!=='changed')throw Error('external owner');
            choices.options[1].selected=true;
            if(new FormData(f).getAll('choice').join(',')!=='A,B')throw Error('successful options');
            choices.value='B';
            if(choices.selectedIndex!==1)throw Error('select value');
            c.click();r.checked=true;
            a.value='changed';a.defaultValue='new';b.value='other';b.defaultValue='reset';
            if(!f.checkValidity()||s.checked||a.value!=='changed'||b.value!=='other')throw Error('dirty controls');
            f.onreset=()=>false;f.reset();
            if(!c.checked)throw Error('reset cancellation');
            f.onreset=null;f.reset();
            if(choices.value!=='A')throw Error('select reset');
            if(ext.value!=='initial')throw Error('external reset');
            if(c.checked||r.checked||!s.checked||a.value!=='new'||b.value!=='reset')throw Error('reset defaults');
            </script>
            """);
        page.Layout(new TestTextEngine(),new Size(320,200));
    }

    private static void Spans()
    {
        var axis = new GridAxis();
        foreach (var (spec, size) in new[] { ("1fr 2fr", 30f), ("1fr 1fr", 45f), ("2fr 1fr", 60f) })
        {
            axis.Expand(GridTemplate.Parse(spec), null, default, 16, GridAlign.Start);
            axis.Initialize(2,0,null,[],false);
            axis.Contribute(0,2,0,90,true);
            axis.Resolve();
            if (axis.Size(0,1)!=size || axis.Size(0,2)!=90) throw new InvalidOperationException("Fractional tracks "+spec);
        }
        using var page = HtmlDocument.Parse("""
            <style>table{border-spacing:0}td{padding:0;height:10px}</style>
            <table><col id=col style="width:30px"><col>
            <tr><td colspan=2 style="width:120px"></td></tr>
            <tr><td id=left></td><td id=right></td></tr></table>
            """);
        page.Layout(new TestTextEngine(),new Size(320,200));
        foreach (int w in new[]{30,50,20})
        {
            page.SetAttribute("col","style",$"width:{w}px");
            if (page.GetBoundingClientRect("left").Width!=w || page.GetBoundingClientRect("right").Width!=120-w)
                throw new InvalidOperationException("Table column "+page.GetBoundingClientRect("left").Width);
        }
    }

    private static void ScrollMargin()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <div style="height:20px;overflow:hidden"><div id=t style="height:10px;transform:translateY(25px)"></div></div>
            <p id=result></p><script>
            const t=document.getElementById('t'),r=document.getElementById('result');
            for(const margin of ['0px','10px']){
              const obs=new IntersectionObserver(entries=>r.textContent+=entries[0].isIntersecting?'Y':'N',{scrollMargin:margin});
              obs.observe(t);
            }
            </script>
            """);
        page.Layout(new TestTextEngine(),new Size(320,200));
        page.AdvanceFrame(0);
        page.AdvanceFrame(16);
        page.SetAttribute("t","style","height:10px");
        page.AdvanceFrame(32);
        page.AdvanceFrame(48);
        if (page.GetText("result")!="NYY") throw new InvalidOperationException("Scroll margin "+page.GetText("result"));
    }

    private static void GradientPixels()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <style>body{margin:0}#g{width:100px;height:40px;background:linear-gradient(to right, red, blue)}</style>
            <div id=g></div><script>globalThis.g=document.getElementById('g')</script>
            """);
        page.Layout(new TestTextEngine(),new Size(100,40));
        using var renderer = new SoftwareRenderBackend();
        using var target = renderer.CreateOffscreenTarget(new PixelSize(100,40),1);
        byte[] Pixels() => GridLayoutChecks.Snapshot(page,target,100,40);
        var bytes = Pixels();
        const int left = 4*(20*100+1), right = 4*(20*100+98);
        if (bytes[left]<240 || bytes[left+2]>15 || bytes[right]>15 || bytes[right+2]<240)
            throw new InvalidOperationException("Gradient endpoints");
        page.Evaluate("g.style.backgroundImage='radial-gradient(circle,white,black)'");
        page.AdvanceFrame(1);
        bytes = Pixels();
        if (bytes[4*(20*100+50)]<240 || bytes[0]>15) throw new InvalidOperationException("Radial gradient");
        page.RecalculateForComparison();
        if (!bytes.SequenceEqual(Pixels())) throw new InvalidOperationException("Gradient incremental mismatch");
        page.Evaluate("g.style.backgroundImage='conic-gradient(from 0deg,red 0deg,red 180deg,blue 180deg,blue 360deg)'");
        page.AdvanceFrame(1.25);
        bytes = Pixels();
        if (bytes[left+2]<240 || bytes[right]<240) throw new InvalidOperationException("Conic gradient");
        page.Evaluate("g.style.backgroundImage='repeating-linear-gradient(to right,red 0%,blue 25%)'");
        page.AdvanceFrame(1.5);
        bytes = Pixels();
        if (Math.Abs(bytes[left]-bytes[left+100])>2 || bytes[left]<225 || bytes[right+2]<225)
            throw new InvalidOperationException("Repeating gradient");
        page.Evaluate("g.style.background='lime'");
        page.AdvanceFrame(2);
        bytes = Pixels();
        for (int i=0;i<bytes.Length;i+=4)
            if (bytes[i]!=0 || bytes[i+1]!=255 || bytes[i+2]!=0 || bytes[i+3]!=255)
                throw new InvalidOperationException("Gradient shorthand reset");
    }

    private static void Effects()
    {
        var dom = DomTree.Parse("""
            <style>
            #a{background:linear-gradient(to right,red 0%,green,blue 100%)}
            #b{background-image:radial-gradient(circle,#fff,#000)}
            #c{background:linear-gradient(red)}
            </style><div id=a></div><div id=b></div><div id=c></div>
            """);
        var css = new CssCascade(dom);
        var a = css.Compute(dom.ById("a"), default).Image;
        var b = css.Compute(dom.ById("b"), default).Image;
        var bounds = new Rect(0,0,120,40);
        if (a?.BrushFor(bounds) is not AwAUI.Graphics.LinearGradientBrush linear ||
            !ReferenceEquals(linear,a.BrushFor(bounds)) || b?.BrushFor(bounds) is not AwAUI.Graphics.RadialGradientBrush ||
            css.Compute(dom.ById("c"),default).Image != null) throw new InvalidOperationException("Gradient parsing");
        using var page = HtmlDocument.ParseTrusted("""
            <style>@keyframes move {
                from {transform:translateX(0px)} 50% {transform:translateX(40px)} to {transform:translateX(10px)}
            } #x {width:20px;height:20px;animation:move 1s linear forwards}</style>
            <div id=x></div><script>globalThis.x=document.getElementById('x')</script>
            """);
        page.Layout(new TestTextEngine(),new Size(320,200));
        float start = page.GetBoundingClientRect("x").Left;
        void At(double time, float dx)
        {
            page.AdvanceFrame(time);
            float actual = page.GetBoundingClientRect("x").Left-start;
            if (Math.Abs(actual-dx)>.01f) throw new InvalidOperationException($"Animation at {time}: {actual}");
        }
        At(250,20);
        At(500,40);
        At(1000,10);
        if (page.NeedsFrame) throw new InvalidOperationException("Completed animation requests frames");
        page.Evaluate("x.setAttribute('style','animation:none')");
        At(1010,0);
        page.Evaluate("x.style.animation='move 1s linear 100ms 2 alternate both'");
        At(1020,0);
        At(1370,20);
        At(2120,10);
        At(2870,20);
        At(3120,0);
        page.Evaluate("x.style.animation='missing 1s infinite'");
        At(3130,0);
        At(3140,0);
        if (page.NeedsFrame) throw new InvalidOperationException("Missing keyframes requested a frame");
        var animation = new CssAnimation("fade",[new(0,0,null,null),new(1,1,null,null)],1000,1,
            1,0,CssDirection.Normal,CssTiming.EaseInOut);
        if (Math.Abs(animation.Sample(default,250,out _).Opacity-.12916f)>.001f)
            throw new InvalidOperationException("Ease-in-out");
        float total = 0;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<10000;i++) total += animation.Sample(default,i%1000,out _).Opacity;
        long allocated = GC.GetAllocatedBytesForCurrentThread()-before;
        Console.WriteLine($"10,000 isolated keyframe samples allocated {allocated} bytes, checksum {total:F2}");
    }

    private static void Forms()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <form id=f method=post action="https://example.org/save">
              <input id=a name=q required><textarea name=b>ok</textarea>
              <button id=s name=go value=yes>Save</button>
            </form><p id=result></p><script>
            const f=document.getElementById('f'),a=document.getElementById('a');
            a.addEventListener('invalid',()=>document.getElementById('result').textContent+='!');
            f.requestSubmit();
            a.value='a b&';a.setCustomValidity('blocked');f.requestSubmit();
            a.setCustomValidity('');f.addEventListener('submit',e=>e.preventDefault(),{once:true});
            f.requestSubmit();document.getElementById('s').click();
            location.assign('file:///abc');location.replace('https://example.org/next');
            </script>
            """);
        List<HtmlNavigationRequest> requests = [];
        page.NavigationRequested += requests.Add;
        page.Layout(new TestTextEngine(), new Size(320,200));
        if (page.GetText("result")!="!!" || requests.Count != 2 ||
            requests[0] is not { Method:"POST", Address.AbsolutePath:"/save", Body:"q=a+b%26&b=ok&go=yes", Replace:false } ||
            requests[1] is not { Method:"GET", Address.AbsolutePath:"/next", Replace:true })
            throw new InvalidOperationException("Form validation/navigation " + page.GetText("result")+string.Join(",",requests));
        if (page.CompleteNavigation(requests[0],"stale") ||
            !page.CompleteNavigation(requests[1],"<p id=x>safe</p><script>document.getElementById('x').textContent='bad'</script>") ||
            page.CompleteNavigation(requests[1],"duplicate")) throw new InvalidOperationException("Stale navigation");
        using var next = page.TakeNavigation() ?? throw new InvalidOperationException("Missing navigation");
        next.Layout(new TestTextEngine(),new Size(320,200));
        if (next.GetText("x")!="safe" || page.TakeNavigation()!=null) throw new InvalidOperationException("Inert navigation");
    }
}
