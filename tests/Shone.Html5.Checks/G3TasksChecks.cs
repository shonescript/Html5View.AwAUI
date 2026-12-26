using AwAUI;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;

namespace Shone.Html5;

// Self-authored Phase 1 checks. These deliberately cover both accepted and rejected paths
// before the page-task implementation is changed.
internal static class G3TasksChecks
{
    internal static void Run()
    {
        CheckEventPhasesAndCancellation();
        CheckTimerCancellation();
        CheckLifecycleAndDynamicTasks();
        CheckCommitQueuedMutation();
        CheckCheckpointsAndClock();
        CheckHostWakeAndWheel();
        CheckTaskBudget();
        Console.WriteLine("Phase 1 page tasks/events PASS");
    }

    private static void CheckEventPhasesAndCancellation()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <body><details id=d><summary id=s>open</summary><div id=outer><button id=b>go</button></div></details><script>
            const outer=document.getElementById('outer'), button=document.getElementById('b'), summary=document.getElementById('s');
            let log=[];
            outer.addEventListener('click',e=>log.push('outer-capture'),true);
            button.addEventListener('click',e=>log.push('target-capture'),true);
            button.addEventListener('click',e=>log.push('target-bubble'));
            outer.addEventListener('click',e=>{log.push('outer-bubble'); e.preventDefault();});
            button.dispatchEvent(new Event('click',{bubbles:true,cancelable:true}));
            if(log.join('|')!=='outer-capture|target-capture|target-bubble|outer-bubble')throw Error('phase order');
            const same=()=>log.push('same'); button.addEventListener('click',same); button.addEventListener('input',same);
            button.removeEventListener('click',same); button.dispatchEvent(new Event('input',{bubbles:false}));
            if(log[log.length-1]!=='same')throw Error('typed listener identity');
            const before=log.length;
            if(!button.dispatchEvent(new Event('click',{bubbles:false})))throw Error('non-cancelable dispatch');
            if(log[log.length-1]!=='target-bubble' || log.length<=before)throw Error('target bubble on non-bubbling event');
            const wheel=new Event('wheel',{cancelable:true}); wheel.deltaY=42;
            button.addEventListener('wheel', e=>{ if(e.deltaY===42)e.preventDefault(); }, {once:true});
            if(button.dispatchEvent(wheel))throw Error('supplied wheel data overwritten');
            let trace='';
            button.addEventListener('change',()=>{trace+='a';button.addEventListener('change',()=>trace+='b')},{once:true});
            button.dispatchEvent(new Event('change'));
            if(trace!=='a')throw Error('new listener joined current snapshot');
            button.dispatchEvent(new Event('change'));
            if(trace!=='ab')throw Error('new listener missing on next dispatch');
            const cancel=e=>e.preventDefault(); summary.addEventListener('click',cancel); summary.click();
            if(summary.parentElement.open)throw Error('cancelled default action');
            summary.removeEventListener('click',cancel);
            summary.click(); if(!summary.parentElement.open)throw Error('default action');
            </script></body>
            """);
        page.Layout(new TestTextEngine(), new Size(320, 180));
        page.AdvanceFrame(0);
        Require(page.GetText("s") == "open", "event fixture loaded");
    }

    private static void CheckTimerCancellation()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <body><div id=out>0</div><script>
            const out=document.getElementById('out');
            let cancelled=setTimeout(()=>out.textContent+='x',10); clearTimeout(cancelled);
            let n=0, repeat=setInterval(()=>{out.textContent=String(++n); if(n===3)clearInterval(repeat);},5);
            </script></body>
            """);
        page.Layout(new TestTextEngine(), new Size(320, 180));
        page.AdvanceFrame(0);
        page.AdvanceFrame(5); Require(page.GetText("out") == "1", "interval first tick");
        page.AdvanceFrame(10); Require(page.GetText("out") == "2", "interval second tick and cancelled timeout");
        page.AdvanceFrame(15); Require(page.GetText("out") == "3", "interval cancellation");
        page.AdvanceFrame(100); Require(page.GetText("out") == "3", "cancelled interval stays stopped");
        page.Evaluate("setTimeout(()=>{out.textContent+='t';setTimeout(()=>out.textContent+='n',0)},0)");
        page.AdvanceFrame(100);
        Require(page.GetText("out") == "3t", "nested timeout starved rendering opportunity");
        page.AdvanceFrame(101);
        Require(page.GetText("out") == "3tn", "pending nested timeout lost");
    }

    private static void CheckLifecycleAndDynamicTasks()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <body style="height:600px"><div id=out></div><div style="height:800px"></div><script>
            const out=document.getElementById('out'); let order=[];
            document.addEventListener('DOMContentLoaded',()=>order.push('dom'));
            window.addEventListener('load',()=>order.push('load'));
            window.addEventListener('scroll',e=>order.push(e.target===document&&e.currentTarget===window?'scroll':'bad-scroll'));
            setTimeout(()=>order.push('timer'),7);
            requestAnimationFrame(()=>order.push('raf'));
            </script></body>
            """);
        page.Layout(new TestTextEngine(), new Size(320, 180));
        page.ScrollTo(1);
        page.AdvanceFrame(0);
        page.Evaluate("out.textContent=order.join(',')");
        Require(page.GetText("out") == "dom,load,scroll,raf", "lifecycle/scroll/rAF checkpoint order");
        page.AdvanceFrame(7);
        page.Evaluate("out.textContent=order.join(',')");
        Require(page.GetText("out").EndsWith(",timer", StringComparison.Ordinal), "due timeout");
    }

    private static void CheckCommitQueuedMutation()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <body><div id=box>before</div><script>
            const box=document.getElementById('box');
            requestAnimationFrame(()=>{box.textContent='after'; requestAnimationFrame(()=>box.textContent='final');});
            </script></body>
            """);
        page.Layout(new TestTextEngine(), new Size(320, 180));
        page.AdvanceFrame(0);
        Require(page.GetText("box") == "after", "rAF mutation");
        Require(page.NeedsFrame, "nested rAF queued during commit is retained");
        page.AdvanceFrame(16);
        Require(page.GetText("box") == "final" && !page.NeedsFrame, "queued commit work drains");
    }

    private static void CheckCheckpointsAndClock()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <div id=out></div><script>
            const out=document.getElementById('out');
            queueMicrotask(()=>out.textContent+='q');
            Promise.resolve().then(()=>out.textContent+='p');
            if(document.readyState!=='loading') throw Error('parser readiness');
            document.addEventListener('DOMContentLoaded',e=>{
              if(e.cancelable||!e.bubbles||document.readyState!=='interactive') throw Error('interactive');
              out.textContent+='d'; queueMicrotask(()=>out.textContent+='m');
            });
            window.onload=e=>{
              if(e.cancelable||e.bubbles||e.target!==document||e.currentTarget!==window||document.readyState!=='complete') throw Error('load');
              out.textContent+='l';
            };
            requestAnimationFrame(()=>{out.textContent+='a';queueMicrotask(()=>cancelAnimationFrame(later))});
            const later=requestAnimationFrame(()=>out.textContent+='!');
            </script>
            """);
        page.Layout(new TestTextEngine(), new Size(320, 180));
        page.AdvanceFrame(0);
        Require(page.GetText("out") == "qpdmla", "microtask, Promise, lifecycle and snapshot cancellation order");
        page.AdvanceFrame(1000);
        page.Evaluate("""
            setTimeout(x=>{out.textContent+=x;queueMicrotask(()=>out.textContent+='u')},10,'t');
            setTimeout(()=>out.textContent+='b',10);
            """);
        page.AdvanceFrame(1009);
        Require(page.GetText("out") == "qpdmla" && !page.NeedsFrame, "idle advance must update logical clock without waking");
        page.AdvanceFrame(1010);
        Require(page.GetText("out") == "qpdmlatub", "equal-due timer FIFO, arguments and checkpoints");
    }

    private static void CheckHostWakeAndWheel()
    {
        var platform = new HeadlessPlatform();
        using var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Size = new Size(320, 180) });
        using var backend = new SoftwareRenderBackend();
        using var page = HtmlDocument.ParseTrusted("""
            <body style="margin:0"><div id=out style="height:800px"></div><script>
            const out=document.getElementById('out');
            const early=setTimeout(()=>out.textContent+='!',10);
            const late=setInterval(()=>{out.textContent+='i';if(out.textContent==='ii')clearTimeout(late)},30);
            out.addEventListener('wheel', e=>{if(e.deltaY>0)e.preventDefault()}, {once:true});
            window.onscroll=()=>out.textContent+='s';
            </script>
            """);
        using var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher);
        var clock = new ManualUIClock();
        host.Root.Clock = clock;
        window.Show();
        host.Mount(new Html5View { Document = page });
        platform.RunFrame();
        // A deadline within one presentation interval shares the next host frame.
        Require(page.NextTaskDue == 10 && clock.PendingCount == 0 && clock.NextDue == null,
            "short timer retains its deadline without a duplicate host wake");
        clock.Advance(TimeSpan.FromMilliseconds(5));
        page.Evaluate("clearInterval(early)");
        Require(clock.PendingCount == 1 && clock.NextDue == TimeSpan.FromMilliseconds(30), "cancel reschedules later wake");
        for (int i = 0; i < 2; i++)
        {
            clock.Advance(TimeSpan.FromMilliseconds(i == 0 ? 25 : 30));
            platform.RunFrame();
        }
        Require(page.GetText("out") == "ii" && clock.PendingCount == 0, "rearm, self-cancel and idle");
        window.WheelNotches(new Point(40, 40), 1);
        Require(page.ScrollY == 0, "wheel preventDefault");
        window.WheelNotches(new Point(40, 40), 1);
        Require(page.ScrollY > 0, "uncancelled wheel scrolls");
        page.Evaluate("setTimeout(()=>out.textContent+='t',10)");
        page.ScrollTo(23);
        platform.RunFrame();
        Require(page.GetText("out") == "iis", "changed scroll coalesces once per frame");
        clock.Advance(TimeSpan.FromMilliseconds(9));
        platform.RunFrame();
        Require(page.GetText("out") == "iis" && page.NextTaskDue == 70, "coalesced timer waits for deadline");
        clock.Advance(TimeSpan.FromMilliseconds(1));
        platform.RunFrame();
        Require(page.GetText("out") == "iist" && page.NextTaskDue == null, "coalesced timer fires once at deadline");

        // The host may already have an independent scrollbar fade timer.
        var baseline = (clock.PendingCount, clock.NextDue);
        page.Evaluate("setTimeout(()=>out.textContent='stale',100)");
        Require(clock.PendingCount == baseline.PendingCount + 1 && clock.NextDue == clock.Now + TimeSpan.FromMilliseconds(100),
            "page arms a dedicated host wake for the longer timer");
        host.Dispose();
        Require((clock.PendingCount, clock.NextDue) == baseline, "unmount releases timer registration");
        clock.Advance(TimeSpan.FromMilliseconds(100));
        Require(page.GetText("out") == "iist", "unmounted timer never runs");
    }

    private static void CheckTaskBudget()
    {
        using var page = HtmlDocument.ParseTrusted("<div id=out></div>");
        page.Layout(new TestTextEngine(), new Size(320, 180));
        page.Evaluate("""
            let ids=[], failed=false;
            const noop=()=>{};
            for(let i=0;i<4096;i++) ids.push(setTimeout(noop, 100));
            try { setTimeout(noop, 100); } catch(e) { failed=e instanceof RangeError; }
            if (!failed) throw Error('queue budget');
            for(const id of ids) clearInterval(id);
            setTimeout(()=>document.getElementById('out').textContent='ok',1);
            """);
        page.AdvanceFrame(1);
        Require(page.GetText("out") == "ok", "timer budget rejects excess and frees cancelled slots");
    }

    private static void Require(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("G3 tasks check failed: " + name);
    }
}
