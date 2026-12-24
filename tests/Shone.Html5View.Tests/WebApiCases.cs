using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static partial class Program
{
    private static void WebApiCases()
    {
        Case("H-0367", LiveFrameClock);
        Case("H-0368", ContinueFrame);
        Case("H-0433", FrameThenTimer);
        Case("H-0436", BrowserConstructors);
        Case("H-0437", DeclarationOrder);
        Case("H-0444", ReplaceSequence);
        Case("H-0445", LiveTraversal);
    }

    private static HtmlDocument ScriptPage(string markup, string code)
    {
        var page = HtmlDocument.ParseTrusted("<output id=log></output>" + markup + "<script>const log=document.querySelector('output');" + code + "</script>");
        try { page.Layout(new TestTextEngine(), new Size(320, 150)); return page; }
        catch { page.Dispose(); throw; }
    }

    private static void LiveFrameClock()
    {
        using var page = ScriptPage("", """
            function sample(time){
              const start=performance.now();
              let sum=0;for(let i=0;i<2000;i++)sum+=i;
              log.textContent=[time,document.timeline.currentTime,performance.now()>start,sum].join(',');
            }
            requestAnimationFrame(sample);
            """);
        page.AdvanceFrame(21);
        Require(page.GetText("log") == "21,21,true,1999000", "frame or performance clock");
        page.Evaluate("requestAnimationFrame(sample)");
        page.AdvanceFrame(55);
        Require(page.GetText("log") == "55,55,true,1999000", "next sample");
    }

    private static void ContinueFrame()
    {
        using var page = ScriptPage("", """
            requestAnimationFrame(()=>{throw Error('bad tick')});
            requestAnimationFrame(time=>log.textContent=String(time));
            """);
        List<string> errors = [];
        page.ScriptError += (source, error) => errors.Add(source + error.Message);
        page.AdvanceFrame(23);
        page.AdvanceFrame(41);
        Require(page.GetText("log") == "23" && errors.Count == 1 && errors[0].StartsWith("requestAnimationFrame") &&
            errors[0].Contains("bad tick"), "failed callback aborted frame or replayed");
    }

    private static void FrameThenTimer()
    {
        using var page = ScriptPage("", """
            requestAnimationFrame(t=>{
              log.textContent='frame'+t;
              setTimeout(()=>log.textContent+=':timer',0);
            });
            """);
        page.AdvanceFrame(32);
        Require(page.GetText("log") == "frame32", "timer fired within frame");
        page.AdvanceFrame(33);
        page.AdvanceFrame(48);
        Require(page.GetText("log") == "frame32:timer", "timer missed or repeated");
    }

    private static void BrowserConstructors()
    {
        using var page = ScriptPage("", """
            const e=new DOMException('bad','SyntaxError');
            const c=new AbortController(), first=c.signal;
            if(!(e instanceof Error)||e.name!=='SyntaxError'||e.message!=='bad'||first.aborted)throw Error('DOMException/controller');
            c.abort(e);
            const second=AbortSignal.any([AbortSignal.abort(new DOMException('stop','AbortError')),first]);
            if(!first.aborted||first.reason!==e||!second.aborted||second.reason.name!=='AbortError')throw Error('abort combinator');
            try { AbortSignal.timeout(-1); throw Error('accepted timeout'); }
            catch(x) { if(x.name!=='RangeError')throw x; }
            log.textContent=[e.name,first.reason===e,second.reason.name].join('|');
            """);
        Require(page.GetText("log") == "SyntaxError|true|AbortError", "browser constructors or abort combinators unavailable");
    }

    private static void DeclarationOrder()
    {
        using var page = ScriptPage("<div id=box style='color:lime;margin:1px;color:red !important'></div>", """
            const s=document.querySelector('div').style;
            if(s.length!==2 || s.item(0)!=='color'||s.item(1)!=='margin'||s.item(2)!=='' ||
              s.getPropertyValue('COLOR')!=='red'||s.getPropertyPriority('color')!=='important')throw Error('initial');
            s.setProperty('padding',' 6px  ','important');
            s.margin='3px';
            if(s.item(2)!=='padding'||s.length!==3||s.getPropertyPriority('padding')!=='important')throw Error('edit');
            log.textContent=s.removeProperty('color')+'|'+s.getPropertyPriority('color')+'|'+s.cssText;
            """);
        const string final = "margin: 3px; padding: 6px !important;";
        Require(page.GetText("log") == "red||" + final && page.Dom.Attribute(page.Dom.ById("box"), "style") == final, "declarations out of sync");
        page.Evaluate("s.setProperty('margin','5px','bad')");
        Require(page.Dom.Attribute(page.Dom.ById("box"), "style") == final, "invalid priority changed inline style");
    }

    private static void ReplaceSequence()
    {
        using var page = ScriptPage("<section id=box><b id=old></b><i id=keep></i><u id=end></u></section><em id=move>Y</em>", """
            const host=document.querySelector('section'), a=host.firstChild, b=a.nextSibling, m=document.querySelector('em');
            const f=document.createDocumentFragment();
            f.appendChild(document.createTextNode('X'));
            a.replaceWith('<q>',b,f,m,a,m);
            if(a.parentElement!==host||f.firstChild||host.lastElementChild.previousSibling!==m)throw Error('move');
            try { a.replaceWith(m,host); } catch(e){log.textContent=e.name;}
            if(m.parentNode!==host) throw Error('partial move');
            a.replaceWith(); a.replaceWith('ignored');
            """);
        Require(page.GetText("log") == "HierarchyRequestError" && page.GetText("box") == "<q>XY" &&
            page.Dom.ById("old") < 0 && page.Dom.Query("q") < 0 && page.Dom.QueryWithin(0, "i + em + u") == page.Dom.ById("end"),
            $"literal insertion or duplicate node order {page.GetText("log")}/{page.Dom.InnerHtml(page.Dom.ById("box"))}/{page.Dom.QueryWithin(0, "i + em + u")}/end={page.Dom.ById("end")}/move={page.Dom.ById("move")}");
    }

    private static void LiveTraversal()
    {
        using var page = ScriptPage("<div id=host><input id=box type=checkbox></div>", """
            const root=document.querySelector('div'), x=root.firstElementChild, all=root.children, old=document.querySelectorAll('input');
            x.dataset.lineId='17'; x.classList.add('active'); x.style.backgroundColor='red';x.value='v';
            root.append(document.createElement('input'));
            if(old.length!==1||all.length!==2||old[0]!==x||x.closest('div')!==root||x.value!=='v'||x.dataset.lineId!=='17')throw Error('live');
            const note=e=>log.textContent+=e.eventPhase;
            for(const n of [window,root]){n.addEventListener('click',note,true);n.addEventListener('click',note);}
            x.addEventListener('click', e=>{note(e);e.preventDefault()},{once:true});
            const fire=()=>x.dispatchEvent(new Event('click',{bubbles:true,cancelable:true}));
            if(fire()||!fire())throw Error('cancelation');
            """);
        int id = page.Dom.ById("box");
        Require(page.GetText("log") == "112331133" && page.Dom.Attribute(id, "data-line-id") == "17" &&
            page.Dom.Attribute(id, "class") == "active" && page.Dom.Attribute(id, "style") == "background-color: red;", "reflections or phases");
    }
}
