using AwAUI;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static class G3ObserversChecks
{
    internal static void Run()
    {
        var text = new TestTextEngine();
        Mutations(text);
        ParserAndNativeActivation(text);
        using var page = HtmlDocument.ParseTrusted(G3ObserversFixture.Html);
        page.Layout(text, new Size(1280, 900));
        page.AdvanceFrame(0);
        Require(page.NeedsFrame && page.GetText("out") == "pending", "intersection must queue a task");
        page.AdvanceFrame(16);
        Require(!page.NeedsFrame && page.GetText("out") == "PASS", "shared fixture: " + page.GetText("out"));
        using var renderer = new SoftwareRenderBackend();
        using var target = renderer.CreateOffscreenTarget(new PixelSize(128, 80), 1);
        byte[] Snapshot()
        {
            using var dc = new DrawingContext();
            page.Paint(dc, new Rect(0, 0, 128, 80));
            target.Render(dc.Finish(), new RenderOptions(Color.White));
            byte[] pixels = new byte[128 * 80 * 4];
            target.ReadPixels(new PixelRect(0, 0, 128, 80), pixels, PixelFormat.Rgba8888);
            return pixels;
        }
        var incremental = Snapshot();
        Require(incremental.AsSpan(0, 4).SequenceEqual(new byte[] {43,138,90,255}), "swatch paint");
        page.RecalculateForComparison();
        Require(page.GetBoundingClientRect("swatch") == new Rect(0,0,96,48) && incremental.AsSpan().SequenceEqual(Snapshot()), "incremental/full");
        LayoutFeedback(text);
        Intersections(text);
        Console.WriteLine("G3 observers PASS: records, Promise checkpoints, resize feedback, clipped thresholds, release");
    }

    private static void Mutations(TestTextEngine text)
    {
        using var page = HtmlDocument.ParseTrusted("""
            <div id=a><b id=b>old</b></div><div id=out></div><script>
            const a=document.getElementById('a'), b=a.firstChild, t=b.firstChild, out=document.getElementById('out');
            function check(value,label){if(!value)throw Error(label)}
            let s='', n=0;
            const mo=new MutationObserver(function(list,observer){
              check(observer===mo && this===mo,'receiver');s+='M';
              if(++n===1){
                check(list.length===3 && list[0].target===b && list[0].type==='attributes' && list[0].attributeName==='title' && list[0].oldValue===null && list[1].oldValue==='x','attr');
                check(list[2].target===t && list[2].type==='characterData' && list[2].oldValue==='old','text');
                b.removeAttribute('title');
              } else check(n===2 && list.length===1 && list[0].oldValue==='y','reentry');
            });
            let thrown=0;try{mo.observe(a,{})}catch(e){if(e instanceof TypeError)thrown++}
            try{mo.observe(b,{attributes:false,attributeOldValue:true})}catch(e){if(e instanceof TypeError)thrown++}
            check(thrown===2,'options');
            mo.observe(a,{subtree:true,attributeFilter:['title'],attributeOldValue:true,characterDataOldValue:true});
            mo.observe(b,{attributes:true,attributeFilter:['title']});
            b.className='not observed';
            Promise.resolve().then(()=>{s+='P'});b.setAttribute('title','x');b.setAttribute('title','y');t.data='new';
            queueMicrotask(()=>{s+='Q'});
            </script>
            """);
        page.Layout(text, new Size(200, 100));
        page.Evaluate("""
            check(s==='PMQM','checkpoint '+s);mo.disconnect();
            const records=new MutationObserver(()=>{throw Error('records not drained')});
            records.observe(a,{childList:true,subtree:true,attributes:true});
            const f=document.createDocumentFragment(), x=document.createElement('div'), y=document.createElement('i');
            f.appendChild(x);f.appendChild(y);records.observe(f,{childList:true});a.insertBefore(f,b);
            b.textContent='again';b.remove();b.id='detached';
            const r=records.takeRecords();
            check(r.length===5 && r[0].target===f && r[0].removedNodes.length===2 && r[1].addedNodes.item(1)===y && r[1].nextSibling===b,'fragment');
            check(r[2].target===b && r[2].removedNodes[0]===t && r[2].addedNodes[0]===b.firstChild && r[3].previousSibling===y,'replace');
            check(r[4].target===b && r[4].oldValue===null && records.takeRecords().length===0,'transient');
            x.id='x';records.disconnect();check(records.takeRecords().length===0,'disconnect');
            const hostChanges=new MutationObserver(rs=>{out.textContent=rs.map(r=>r.type+':'+r.target.id).join(',')});
            hostChanges.observe(a,{subtree:true,attributes:true,childList:true});
            """);
        page.SetAttribute("x", "title", "host");
        page.SetInnerHtml("a", "<div></div><div></div>");
        page.AdvanceFrame(0);
        Require(page.GetText("out") == "attributes:x,childList:a", "native DOM changes: " + page.GetText("out"));
        page.Evaluate("a.textContent='one'; a.textContent='two'");
        Require(page.GetText("out") == "childList:a,childList:a", "text fast path must preserve child replacement");
    }

    private static void ParserAndNativeActivation(TestTextEngine text)
    {
        using var page = HtmlDocument.ParseTrusted("""
            <body><div id=out></div><script>
            const log=document.getElementById('out');
            const parserObserver=new MutationObserver(records=>{
              if(records.some(r=>r.addedNodes.length&&r.addedNodes[0].id==='group'))log.textContent='parsed';
            });parserObserver.observe(document.body,{childList:true});
            </script><details id=group><summary id=label>expand</summary></details><script>
            if(log.textContent!=='parsed')throw Error('parser checkpoint');
            parserObserver.disconnect();
            const group=document.getElementById('group');
            const changed=new MutationObserver(rs=>{log.textContent+=':'+rs.map(r=>r.attributeName).join(',')});
            changed.observe(group,{attributeFilter:['open']});
            </script>
            """);
        page.Layout(text, new Size(200, 100));
        page.AdvanceFrame(0);
        var label = page.GetBoundingClientRect("label");
        page.Click(new Point(label.X + 1, label.Y + 1));
        Require(page.GetText("out") == "parsed:open", "default summary activation");
        page.Evaluate("group.open=false;group.open=false;changed.disconnect();group.open=true");
        Require(page.GetText("out") == "parsed:open", "discard queued native records");
    }

    private static void LayoutFeedback(TestTextEngine text)
    {
        using var page = HtmlDocument.ParseTrusted("""
            <div id=box style="width:60px;height:10px;padding:2px"></div><div id=out></div><script>
            const target=document.getElementById('box'), log=document.getElementById('out');
            const ro=new ResizeObserver((es,self)=>{
              const e=es[0];if(self!==ro||es.length!==1||e.contentRect.x!==2||e.borderBoxSize[0].inlineSize!==target.offsetWidth)throw Error('size box');
              log.textContent+=e.contentRect.width+',';
              if(e.contentRect.width===60)Promise.resolve().then(()=>{target.style.width='80px'});
            });ro.observe(target);ro.observe(target);
            </script>
            """);
        page.Layout(text, new Size(200,100));
        page.AdvanceFrame(0);
        Require(page.GetText("out") == "60,80," && !page.NeedsFrame, "bounded resize feedback");
        page.Evaluate("target.style.backgroundColor='red';");
        page.AdvanceFrame(16);
        Require(page.GetText("out") == "60,80,", "no change");
        page.Evaluate("ro.unobserve(target);target.style.height='40px';");
        page.AdvanceFrame(32);
        Require(page.GetText("out") == "60,80,", "unobserve");
        page.Evaluate("""
            let errors=0;
            try{ro.observe(target,{box:'unknown'})}catch(e){if(e instanceof TypeError)errors++}
            try{ro.unobserve(null)}catch(e){if(e instanceof TypeError)errors++}
            if(errors!==2)throw Error('resize options');
            let passes=0;
            const feedback=new ResizeObserver(()=>{
              if (++passes<=16) target.style.width=(target.offsetWidth+1)+'px';
              else feedback.disconnect();
              log.textContent=String(passes);
            });
            feedback.observe(target);
            """);
        var failures = new List<(string Source, Exception Error)>();
        page.ScriptError += (source, error) => failures.Add((source, error));
        page.AdvanceFrame(48);
        Require(page.GetText("out") == "16" && failures is [("ResizeObserver",
            InvalidOperationException { Message: "ResizeObserver loop completed with undelivered notifications." })],
            "feedback stops after sixteen deliveries and reports a single loop error");
        Require(page.NeedsFrame, "undelivered notification must request the next frame");
        page.AdvanceFrame(64);
        Require(page.GetText("out") == "17" && failures.Count == 1 && !page.NeedsFrame,
            "feedback resumes once and disconnect returns to idle");
    }

    private static void Intersections(TestTextEngine text)
    {
        using var page = HtmlDocument.ParseTrusted("""
            <style>body{margin:0}</style><div style="width:80px;height:100px;overflow:hidden"><div id=box style="width:100px;height:100px"></div></div><div style="height:300px"></div><div id=out></div>
            <script>
            const box=document.getElementById('box'), out=document.getElementById('out');
            const io=new IntersectionObserver(es=>{const e=es[0];out.textContent+=Math.round(e.intersectionRatio*100)+(e.isIntersecting?'+':'-')},{threshold:[1,.5]});
            io.observe(box);io.observe(box);
            </script>
            """);
        page.Layout(text, new Size(200,100));
        page.AdvanceFrame(0);page.AdvanceFrame(1);
        Require(page.GetText("out") == "80+", "initial clip");
        page.ScrollTo(20);page.AdvanceFrame(2);
        Require(!page.NeedsFrame, "unchanged threshold");
        page.ScrollTo(50);page.AdvanceFrame(3);page.AdvanceFrame(4);
        Require(page.GetText("out") == "80+40+", "crossing");
        page.ScrollTo(101);page.AdvanceFrame(5);page.AdvanceFrame(6);
        Require(page.GetText("out") == "80+40+0-", "left viewport");
        page.ScrollTo(0);page.AdvanceFrame(7);
        page.Evaluate("if(io.takeRecords().length!==1)throw Error('take');io.disconnect()");
        page.AdvanceFrame(8);
        Require(page.GetText("out") == "80+40+0-" && !page.NeedsFrame, "drain/disconnect");
        page.Evaluate("""
            let errors=0;
            try{new IntersectionObserver(()=>{},{threshold:-1})}catch(e){if(e instanceof RangeError)errors++}
            try{new IntersectionObserver(()=>{},{rootMargin:'1em'})}catch(e){if(e instanceof SyntaxError)errors++}
            if(errors!==2)throw Error('intersection options');
            const margin=new IntersectionObserver(()=>{throw Error('drained')},{rootMargin:'10% 0px',threshold:[1,.5]});
            margin.observe(box);
            """);
        page.ScrollTo(100);page.AdvanceFrame(9);
        page.Evaluate("""
            const e=margin.takeRecords()[0];
            if(!e.isIntersecting||e.rootBounds.top!==-20||e.intersectionRect.height!==20||margin.thresholds[0]!==.5)throw Error('root margin');
            margin.disconnect();io.observe(box);
            """);
        page.AdvanceFrame(10);
        Require(page.NeedsFrame, "queued before disposal");
        page.Dispose();Require(!page.NeedsFrame, "disposed queue");
    }

    private static void Require(bool value, string why)
    {
        if (!value) throw new InvalidDataException("Observers: " + why);
    }
}
