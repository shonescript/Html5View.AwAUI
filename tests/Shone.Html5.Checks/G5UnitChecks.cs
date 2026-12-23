using AwAUI;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static class G5UnitChecks
{
    private static void Check(bool ok,string message)
    {
        if(!ok)throw new InvalidOperationException(message);
    }

    private static void Layout(HtmlDocument page) => page.Layout(new TestTextEngine(),new Size(120,80));
    private static byte[] Pixels(HtmlDocument page)
    {
        using var renderer=new SoftwareRenderBackend();
        using var target=renderer.CreateOffscreenTarget(new PixelSize(120,80),1);
        return GridLayoutChecks.Snapshot(page,target,120,80);
    }
    private static int At(int x,int y)=>4*(120*y+x);

    internal static void Run()
    {
        foreach(var (name,check) in new (string,Action)[]{
            (nameof(Shadow),Shadow),(nameof(Frames),Frames),(nameof(Sockets),Sockets),
            (nameof(Animations),Animations),(nameof(Svg),Svg),(nameof(Filters),Filters),(nameof(Media),Media)})
        {
            check();
            Console.WriteLine(name+" passed");
        }
    }

    private static void Shadow()
    {
        using var page=HtmlDocument.ParseTrusted("""
            <style>.inner{width:90px}</style><div id=h><span id=light slot=a>light</span></div><div id=c></div>
            <script>
            const h=document.getElementById('h'),light=document.getElementById('light');
            const root=h.attachShadow({mode:'open'});
            root.innerHTML='<style>.inner{width:43px;height:10px}</style><div class="inner" id="z"></div><slot name="a"></slot>';
            const z=root.getElementById('z'),slot=root.querySelector('slot');
            if(!z||!z.isConnected||document.getElementById('z')||h.shadowRoot!==root||root.host!==h)throw Error('root');
            if(z.getRootNode({composed:true})!==document||z.getBoundingClientRect().width!==43)throw Error('scope '+z.getBoundingClientRect().width);
            if(light.assignedSlot!==slot||slot.assignedElements()[0]!==light)throw Error('slot');
            let hits=0;h.addEventListener('ping',e=>{if(e.target===h)hits++});
            z.dispatchEvent(new Event('ping',{bubbles:true}));
            z.dispatchEvent(new Event('ping',{bubbles:true,composed:true}));
            if(hits!==1)throw Error('event '+hits);
            const c=document.getElementById('c'),closed=c.attachShadow({mode:'closed'});
            if(c.shadowRoot!==null||closed.host!==c)throw Error('closed');
            closed.innerHTML='<div></div>';
            let hidden=false;c.addEventListener('secret',e=>hidden=e.target===c&&!e.composedPath().includes(closed));
            closed.firstChild.dispatchEvent(new Event('secret',{bubbles:true,composed:true}));
            if(!hidden)throw Error('closed path');
            let rejected=false;try{h.attachShadow({mode:'open'})}catch(e){rejected=true}
            if(!rejected)throw Error('duplicate');
            </script>
            """);
        Layout(page);
        page.Evaluate("""
            let slotChanges=0;
            slot.addEventListener('slotchange',()=>slotChanges++);
            light.slot='b';
            if(light.assignedSlot||slot.assignedNodes().length)throw Error('reassign');
            """);
        page.Evaluate("""
            if(slotChanges!==1)throw Error('slotchange '+slotChanges);
            slot.name='b';
            if(light.assignedSlot!==slot)throw Error('rename');
            z.style.width='51px';
            if(z.getBoundingClientRect().width!==51)throw Error('shadow geometry');
            """);
    }

    private static void Frames()
    {
        using var page=HtmlDocument.Parse("""
            <style>body{margin:0}</style>
            <iframe id=f width=50 height=30 srcdoc="<style>body{background:red}</style><div id=x>safe</div><script>throw Error()</script>"></iframe>
            <iframe id=b src="file:///bad"></iframe>
            """);
        List<HtmlFrameRequest> requests=[];
        page.FrameRequested+=requests.Add;
        Layout(page);
        Check(page.FrameDocument("f")?.GetText("x")=="safe"&&requests.Count==0,"Frame isolation");
        var pixels=Pixels(page);
        Check(pixels[At(2,2)+1]==0&&pixels[At(55,2)+1]==255,"Frame clip");
        page.SetAttribute("f","srcdoc",null);
        page.SetAttribute("f","src","https://example.org/one");
        page.AdvanceFrame(1);
        page.SetAttribute("f","src","https://example.org/two");
        page.AdvanceFrame(2);
        Check(requests.Count==2&&!page.CompleteFrame(requests[0],"stale")&&page.CompleteFrame(requests[1],"<b id=y>new</b>"),"Frame generations");
        page.AdvanceFrame(3);
        Check(page.FrameDocument("f")?.GetText("y")=="new","Frame replacement");
        using var events=HtmlDocument.ParseTrusted("""
            <iframe id=i srcdoc="a"></iframe><script>
            const i=document.getElementById('i');let loads=0,errors=0;
            i.onload=()=>loads++;i.onerror=()=>errors++;
            </script>
            """);
        Layout(events);
        events.AdvanceFrame(1);
        events.Evaluate("if(loads!==1)throw Error('child load');i.removeAttribute('srcdoc');i.src='https://blocked.invalid/'");
        events.AdvanceFrame(2);
        events.AdvanceFrame(3);
        events.Evaluate("if(errors!==1||loads!==1)throw Error('child deny')");
        string nested="<b>leaf</b>";
        for(int i=0;i<6;i++)
            nested="<iframe id=f srcdoc=\""+System.Net.WebUtility.HtmlEncode(nested)+"\"></iframe>";
        using var frames=HtmlDocument.Parse(nested);
        Layout(frames);
        int depth=0;
        for(var current=frames.FrameDocument("f");current!=null;current=current.FrameDocument("f"))depth++;
        Check(depth==4,"Nested frame budget");
    }

    private sealed class Transport : IHtmlSocketTransport
    {
        public string? Sent;
        public int Code;
        public bool Disposed;
        public void Send(string text)=>Sent=text;
        public void Close(int code,string reason)=>Code=code;
        public void Dispose()=>Disposed=true;
    }

    private static void Sockets()
    {
        using var denied=HtmlDocument.ParseTrusted("""
            <script>let rejected=false;try{new WebSocket('wss://example.org/')}catch(e){rejected=e.name==='SecurityError'}
            if(!rejected)throw Error('implicit network');</script>
            """);
        Layout(denied);
        using var page=HtmlDocument.ParseTrusted("""
            <p id=o></p><script>const o=document.getElementById('o'),ws=new WebSocket('wss://example.org/');
            ws.onopen=()=>{o.textContent+='open';ws.send('hello');if(ws.bufferedAmount!==5)throw Error('buffer')};
            ws.onmessage=e=>{if(ws.bufferedAmount!==0)throw Error('drain');o.textContent+=e.data;ws.close()};
            ws.onclose=e=>o.textContent+=String(e.code);
            </script>
            """);
        HtmlSocketSession? session=null;
        var transport=new Transport();
        page.SetSocketHandler(s=>{session=s;return transport;});
        Layout(page);
        Check(session!=null&&!session.Message("early")&&session.Open()&&!session.Open(),"Socket handshake");
        page.AdvanceFrame(1);
        Check(transport.Sent=="hello"&&!session!.Message(new string('x',65537))&&session.Message("data"),"Socket send");
        page.AdvanceFrame(2);
        Check(transport.Code==1000&&session!.Closed(),"Socket close");
        page.AdvanceFrame(3);
        Check(page.GetText("o")=="opendata1000"&&transport.Disposed&&!session!.Message("late"),"Socket lifecycle");
        var failure=new Transport();
        HtmlSocketSession? handshake=null;
        using var rejected=HtmlDocument.ParseTrusted("""
            <p id=result></p><script>const sock=new WebSocket('wss://example.org/');
            sock.onclose=e=>document.getElementById('result').textContent=String(e.code);
            </script>
            """);
        rejected.SetSocketHandler(s=>{handshake=s;return failure;});
        Layout(rejected);
        Check(handshake!.Fail()&&!handshake.Open(),"Rejected handshake");
        rejected.AdvanceFrame(1);
        Check(failure.Disposed&&rejected.GetText("result")=="1006","Socket abnormal close");
        using var detached=HtmlDocument.ParseTrusted("<script>new WebSocket('wss://example.org/')</script>");
        var live=new Transport();
        detached.SetSocketHandler(s=>{handshake=s;return live;});
        Layout(detached);
        detached.Detach();
        Check(live.Disposed&&!handshake.Open(),"Detached socket");
    }

    private static void Animations()
    {
        using var page=HtmlDocument.ParseTrusted("""
            <style>body{margin:0}</style><div id=x style="width:10px;height:10px"></div><script>
            const x=document.getElementById('x');
            const a=x.animate([{transform:'translateX(0px)'},{transform:'translateX(60px)'}],{duration:600,fill:'forwards'});
            </script>
            """);
        Layout(page);
        page.AdvanceFrame(200);
        Check(page.GetBoundingClientRect("x").Left==20,"Web animation sample");
        page.Evaluate("a.pause();a.currentTime=400");
        page.AdvanceFrame(250);
        Check(page.GetBoundingClientRect("x").Left==40,"Paused seek");
        page.Evaluate("a.reverse()");
        page.AdvanceFrame(350);
        Check(page.GetBoundingClientRect("x").Left==30,"Reverse");
        page.Evaluate("a.finish();if(a.playState!=='finished')throw Error('finish');a.cancel()");
        page.AdvanceFrame(500);
        Check(page.GetBoundingClientRect("x").Left==0&&!page.NeedsFrame,"Animation cancellation");
        page.Evaluate("""
            let bad=false;try{x.animate([{opacity:0},{opacity:1}],-1)}catch(e){bad=true}
            if(!bad||document.getAnimations().length)throw Error('animation validation');
            const fx=x.animate({transform:['translateX(0px)','translateX(100px)']},{duration:1000,easing:'ease-in-out'});
            fx.pause();fx.currentTime=250;
            """);
        Check(Math.Abs(page.GetBoundingClientRect("x").Left-12.916f)<.01,"Animation curve");
    }

    private static void Svg()
    {
        using var page=HtmlDocument.Parse("""
            <style>body{margin:0}</style><svg width="100" height="40"><rect width="10" height="10" fill="red">
            <animate id="anim" attributeName="x" from="0" to="60" dur="1s" fill="freeze"/>
            </rect></svg>
            """);
        Layout(page);
        page.AdvanceFrame(500);
        var pixels=Pixels(page);
        Check(pixels[At(32,2)+1]==0&&pixels[At(2,2)+1]==255,"Animated SVG");
        page.AdvanceFrame(1000);
        Check(Pixels(page)[At(62,2)+1]==0&&!page.NeedsFrame,"SVG freeze");
        page.SetAttribute("anim","href","https://example.org/x");
        page.AdvanceFrame(1100);
        Check(Pixels(page)[At(2,2)+1]==0&&!page.NeedsFrame,"SVG external reference");
        using var transformed=HtmlDocument.ParseTrusted("""
            <style>body{margin:0}</style><svg width="100" height="40"><rect width="10" height="10" fill="red">
            <animateTransform id="t" attributeName="transform" type="translate" from="0 0" to="60 0" dur="1s" repeatCount="indefinite"/>
            </rect></svg><script>const t=document.getElementById('t')</script>
            """);
        Layout(transformed);
        transformed.AdvanceFrame(1500);
        Check(Pixels(transformed)[At(32,2)+1]==0&&transformed.NeedsFrame,"Repeated SVG transform");
        transformed.Evaluate("t.parentNode.removeChild(t)");
        transformed.AdvanceFrame(1600);
        Check(Pixels(transformed)[At(2,2)+1]==0&&!transformed.NeedsFrame,"SVG removal");
    }

    private static void Filters()
    {
        using var page=HtmlDocument.Parse("""
            <style>body{margin:0}#x{width:100px;height:30px;background:red}</style>
            <div id=x style="filter:invert(100%);mask-image:linear-gradient(to right,black,transparent)"></div>
            """);
        Layout(page);
        var pixels=Pixels(page);
        Check(pixels[At(1,10)]<10&&pixels[At(1,10)+1]>245&&pixels[At(98,10)]>240,"Filtered mask");
        page.SetAttribute("x","style","filter:url(https://example.org/blocked)");
        page.AdvanceFrame(1);
        pixels=Pixels(page);
        Check(pixels[At(1,10)]==255&&pixels[At(1,10)+1]==0,"External filter denied");
        page.SetAttribute("x","style","filter:brightness(0) invert(1)");
        page.AdvanceFrame(2);
        Check(Pixels(page)[At(5,5)+1]==255,"Filter order");
        page.SetAttribute("x","style","filter:blur(3px)");
        page.AdvanceFrame(3);
        pixels=Pixels(page);
        Check(pixels[At(101,12)+1] is >0 and <255,"Blur outside border");
        page.RecalculateForComparison();
        Check(pixels.SequenceEqual(Pixels(page)),"Filter incremental pixels");
    }

    private sealed class Player : IHtmlMediaPlayer
    {
        public bool Active,Disposed;
        public double Position;
        public void Play()=>Active=true;
        public void Pause()=>Active=false;
        public void Seek(double seconds)=>Position=seconds;
        public void Dispose()=>Disposed=true;
    }

    private static void Media()
    {
        using var image=new Bitmap(new PixelSize(2,2));
        image.Clear(Color.FromRgb(0,0,255));
        using var page=HtmlDocument.ParseTrusted("""
            <style>body{margin:0}</style><video width=60 height=40 id=v src=one></video><audio id=a src=no></audio>
            <p id=o></p><script>
            const v=document.getElementById('v'),a=document.getElementById('a'),o=document.getElementById('o');
            v.play().then(()=>o.textContent+='play');a.play().catch(e=>o.textContent+='deny');
            </script>
            """);
        List<(HtmlMediaSession Session,Player Player)> players=[];
        page.SetMediaHandler(s=>{
            if(s.Source=="no")return null;
            var player=new Player();players.Add((s,player));return player;
        });
        Layout(page);
        var (session,first)=players.Single();
        Check(first.Active&&session.Metadata(20)&&session.Playing()&&session.Position(2,image),"Media start");
        page.AdvanceFrame(1);
        Check(page.GetText("o")=="denyplay"&&Pixels(page)[At(2,2)]==0,"Frame presentation");
        page.Evaluate("v.currentTime=12;v.pause()");
        Check(first.Position==12&&!first.Active,"Seek and pause");
        page.Evaluate("v.src='two';a.src='music';a.play()");
        Check(first.Disposed&&!session.Ended()&&players.Count==3&&!players[2].Session.IsVideo,"Source change");
        players[2].Session.Playing();players[2].Session.Ended();
        page.AdvanceFrame(2);
        page.Evaluate("if(!a.ended||!a.paused)throw Error('ended')");
        page.Evaluate("v.setAttribute('src','third')");
        Check(players[1].Player.Disposed&&!players[1].Session.Position(2,image),"Stale frame after attribute change");
        page.Dispose();
        Check(players.All(x=>x.Player.Disposed)&&!players[2].Session.Position(1),"Media release");
    }
}
