using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static partial class Program
{
    private static void RuntimeCases()
    {
        Case("H-0220", Builtins);
        Case("H-0221", SharedJsTag);
        Case("H-0237", PrivateMicrotask);
        Case("H-0238", MicrotaskError);
        Case("H-0239[1]", () => FaultBudget(true));
        Case("H-0239[2]", () => FaultBudget(false));
        Case("H-0245", SuppressedLanguages);
        Case("H-0292", InlineMime);
        Case("H-0297", ContinueAfterErrors);
        Case("H-0222[1]", () => NumberFormat("new Intl.NumberFormat()", "window.Intl===Intl && fmt instanceof Intl.NumberFormat", "true"));
        Case("H-0222[2]", () => NumberFormat("Intl.NumberFormat(['de-DE'],{minimumFractionDigits:2,useGrouping:false})", "fmt.format(6721.3)", "6721,30"));
        Case("H-0222[3]", () => NumberFormat("new Intl.NumberFormat('en-US',{currency:'USD',style:'currency'})", "fmt.format(5102.9)", "$5,102.90"));
        Case("H-0222[4]", () => NumberFormat("Intl.NumberFormat('en-US')", "fmt.format('9007199254740997')", "9,007,199,254,740,997"));
        Case("H-0222[5]", () => NumberFormat("Intl.NumberFormat('en-US')", "fmt.formatToParts(4567.8).map(p=>p.type+'='+p.value).join('|')", "integer=4|group=,|integer=567|decimal=.|fraction=8"));
        Case("H-0223[1]", () => BadFormat("style:'currency'", "TypeError"));
        Case("H-0223[2]", () => BadFormat("maximumFractionDigits:1,minimumFractionDigits:4", "RangeError"));
    }

    private static void ScriptResult(string script, string expected)
    {
        using var page = HtmlDocument.ParseTrusted("<output id=answer>waiting</output><script>const out=document.querySelector('output');" + script + "</script>");
        page.Layout(new TestTextEngine(), new Size(280, 120));
        Require(page.GetText("answer") == expected, $"wanted {expected}, got {page.GetText("answer")}");
        page.Evaluate("out.textContent='next '+Intl.NumberFormat('en-US').format(2048)");
        Require(page.GetText("answer") == "next 2,048", "realm unusable after initial script");
    }

    private static void NumberFormat(string factory, string probe, string expected) =>
        ScriptResult($"const fmt={factory};out.textContent=String({probe})", expected);

    private static void BadFormat(string options, string expected) =>
        ScriptResult($"try {{ new Intl.NumberFormat('de-DE',{{{options}}}); }} catch (e) {{ out.textContent=e.name; }}", expected);

    private static void Builtins() => ScriptResult("""
        function verify(ok, feature) { if(!ok) throw Error(feature); }
        const proto={mode:9}, record=Object.create(proto);
        Object.defineProperty(record,'active',{enumerable:true,value:42});
        verify(Object.keys(record).join()==='active' && Object.getPrototypeOf(record)===proto &&
          Object.getOwnPropertyDescriptor(record,'active').value===42,'properties');
        verify(Object.isSealed(Object.seal({})) && Object.isFrozen(Object.freeze(record)) &&
          !Object.isExtensible(Object.preventExtensions(proto)),'integrity');
        const digits=[4,8,4], step=(x,y)=>x*10+y;
        verify(Array.isArray(digits) && digits.indexOf(8)===1 && digits.lastIndexOf(4)===2 &&
          digits.map(x=>x+1).filter(x=>x<8).join('/')==='5/5' && digits.reduce(step)===484 &&
          [2,4,6].reduceRight(step)===642,'array');
        verify('  apple '.trim().toUpperCase()==='APPLE' && 'pear'.indexOf('ar')===2,'strings');
        function pay(n) { return this.price*n; }
        verify(pay.bind({price:9},3)()===27 && Reflect.apply(pay,{price:4},[2])===8,'binding');
        verify(Number.isFinite(Date.now()) && Number.isInteger(17) && Number.isNaN(0/0) && Number.MAX_VALUE>1e301,'numeric');
        verify(/r(e)?/i.exec('R')[0]==='R' && /[0-9]+/.test('zone27'),'regexp');
        verify(JSON.parse(JSON.stringify({digits})).digits[1]===8,'json');
        verify(new Map([[record,12]]).get(record)===12 && new Set(digits).size===2 &&
          new WeakMap().set(record,proto).get(record)===proto,'collections');
        const view=new DataView(new ArrayBuffer(3));
        verify(view.getUint8(2)===0 && new Uint8Array([256,5]).join()==='0,5','buffers');
        verify(typeof Symbol.iterator==='symbol' && Promise.resolve(false) instanceof Promise,'promise');
        const locales=navigator.languages;
        verify(locales.length>0 && Object.isFrozen(locales) && !Object.isExtensible(locales) &&
          Object.getOwnPropertyDescriptor(locales,'0').writable===false,'host descriptors');
        out.textContent='verified';
        """, "verified");

    private static void SharedJsTag()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <title id=t>start</title>
            <js>const method = typeof WebAssembly.Module; document.title = method;</js>
            <script>document.title += '/' + (method === 'function' && Object.hasOwn({q:3},'q') && [8].includes(8))</script>
            <js src="https://invalid.example/tag">document.title='remote'</js>
            """);
        page.Layout(new TestTextEngine(), new Size(250, 100));
        Require(page.GetText("t") == "function/true", "JS tag or shared realm");
        page.Evaluate("document.title=method.toUpperCase()");
        Require(page.GetText("t") == "FUNCTION", "shared binding lost");
    }

    private static void PrivateMicrotask() => ScriptResult("""
        const steps = [];
        Promise.resolve(1).then(()=>steps.push('p'));
        Promise.resolve = () => { throw Error('public resolve'); };
        Object.defineProperty(Promise, Symbol.species, {get(){ throw Error('public species'); }});
        queueMicrotask(function() {
          'use strict';
          steps.push(this === undefined ? 'q' : 'wrong');
          queueMicrotask(()=>{ steps.push('n'); out.textContent=steps.join(''); });
        });
        steps.push('s');
        """, "spqn");

    private static void MicrotaskError()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <p id=state>initial</p><script>
            queueMicrotask(()=>{throw new Error('job interrupted')});
            queueMicrotask(()=>document.querySelector('p').textContent='continued');
            </script>
            """);
        List<(string, Exception)> errors = [];
        page.ScriptError += (source, error) => errors.Add((source, error));
        page.Layout(new TestTextEngine(), new Size(220, 80));
        Require(errors is [("queueMicrotask", Jaunt.JsException ex)] && ex.Message.Contains("job interrupted") &&
            page.GetText("state") == "continued", $"microtask diagnostics {string.Join(",",errors)}");
        page.Evaluate("queueMicrotask(()=>document.querySelector('p').textContent+='!')");
        Require(page.GetText("state") == "continued!" && errors.Count == 1, "job queue failed to recover");
    }

    private static void FaultBudget(bool stack)
    {
        string source = stack ? "function dive(n){return 1+dive(n+1)} dive(1)" : "for(let x=1;x>0;x++){}";
        using var page = HtmlDocument.ParseTrusted($"""
            <title id=t>old</title><div id=keep>before</div>
            <script>document.title="kept"; {source}</script>
            <script>document.title='second'</script><div id=tail>after</div>
            """);
        List<Exception> errors = [];
        page.ScriptError += (_, error) => errors.Add(error);
        page.Layout(new TestTextEngine(), new Size(250, 120));
        page.AdvanceFrame(0);
        Require(errors is [Jaunt.JsLimitExceededException problem] &&
            problem.Kind == (stack ? Jaunt.JsLimitKind.StackDepth : Jaunt.JsLimitKind.Instructions),
            $"budget {string.Join(",", errors)}");
        Require(!page.HasScriptRuntime && page.GetText("t") == "kept" && page.GetText("keep") == "before" &&
            page.GetText("tail") == "after", "faulted page lost markup");
        page.SetText("keep", "host");
        Require(!page.GetBoundingClientRect("keep").IsEmpty && errors.Count == 1, "secondary fault or unusable host");
    }

    private static void SuppressedLanguages()
    {
        using var page = HtmlDocument.ParseUntrusted("""
            <title id=t>untouched</title><js>document.title='js'</js><lua>document.title='lua'</lua>
            <py>document.title='py'</py><cs>document.title='cs'</cs><lisp>document.title='lisp'</lisp>
            <script type="text/rms">document.title='rms'</script><script>document.title='classic'</script>
            """);
        page.Layout(new TestTextEngine(), new Size(160, 80));
        page.AdvanceFrame(0);
        Require(page.GetText("t") == "untouched" && !page.HasScriptRuntime, "untrusted language tag ran");
        page.SetText("t", "host");
        Require(page.GetText("t") == "host", "host lost title access");
    }

    private static void InlineMime()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <title id=t>before</title><script type="Text/RMS">document.title += '-live';</script>
            <script type="application/json">document.title='invalid'</script>
            <script type="text/unknown">document.title='unknown'</script>
            """);
        page.Layout(new TestTextEngine(), new Size(150, 90));
        Require(page.GetText("t") == "before-live", "MIME filtering");
        page.Evaluate("document.title+='!'");
        Require(page.GetText("t") == "before-live!", "realm unavailable");
    }

    private static void ContinueAfterErrors()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <button id=go style="width:100px;height:32px">before</button>
            <script>let broken = ;</script><script>throw new Error('startup failure')</script>
            <script>
            const button=document.querySelector('button');
            button.addEventListener('click',()=>{button.textContent='started';throw Error('input failure')});
            button.addEventListener('click',()=>button.textContent+=' done');
            </script>
            """);
        List<(string, Exception)> errors = [];
        page.ScriptError += (source, error) => errors.Add((source,error));
        page.Layout(new TestTextEngine(), new Size(200, 70));
        page.Click(new Point(14, 14));
        Require(page.GetText("go") == "started done" &&
            errors is [("script[1]", Jaunt.JsCompileException),("script[2]", var startup),("click",var input)] &&
            startup.Message.Contains("startup failure") && input.Message.Contains("input failure"), $"error recovery {string.Join(",", errors)}");
    }
}
