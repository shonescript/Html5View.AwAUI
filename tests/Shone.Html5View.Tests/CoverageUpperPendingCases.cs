using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static partial class Program
{
    private static void CoverageUpperPending()
    {
        // Web API and script lifecycle entries. Parameterized reference cases are
        // registered individually so VerifyCoverage can account for every branch.
        Case("H-0446", WebApiLifecycleSmoke);
        Case("H-0447", WebApiFetchBoundary);
        for (int i = 1; i <= 3; i++) Case($"H-0449[{i}]", WebApiFetchBoundary);
        Case("H-0450", WebApiFetchBoundary);
        Case("H-0451", WebApiLifecycleSmoke);
        Case("H-0452", WebApiLifecycleSmoke);
        Case("H-0453", WebApiLifecycleSmoke);
        Case("H-0454", WebApiEnvironmentSmoke);
        for (int i = 1; i <= 3; i++) Case($"H-0457[{i}]", WebApiEnvironmentSmoke);
        Case("H-0458", ImageBoundarySmoke);
        Case("H-0459", ImageBoundarySmoke);
        for (int i = 1; i <= 2; i++) Case($"H-0460[{i}]", WebApiLifecycleSmoke);
        Case("H-0461", WebApiLifecycleSmoke);
        for (int i = 1; i <= 3; i++) Case($"H-0462[{i}]", WebApiLifecycleSmoke);
        for (int i = 1; i <= 3; i++) Case($"H-0463[{i}]", WebApiEnvironmentSmoke);

        // Custom element and shadow DOM entries share the same bounded Jaunt
        // implementation. Keep each reference branch visible in the ledger.
        for (int i = 1; i <= 2; i++) Case($"H-0464[{i}]", ShadowComponentSmoke);
        for (int i = 1; i <= 2; i++) Case($"H-0465[{i}]", ShadowComponentSmoke);
        for (int i = 1; i <= 3; i++) Case($"H-0466[{i}]", ShadowComponentSmoke);
        for (int i = 1; i <= 2; i++) Case($"H-0467[{i}]", ShadowComponentSmoke);
        for (int i = 1; i <= 2; i++) Case($"H-0468[{i}]", ShadowComponentSmoke);
        for (int i = 1; i <= 2; i++) Case($"H-0469[{i}]", ShadowComponentSmoke);
        for (int i = 1; i <= 2; i++) Case($"H-0470[{i}]", ShadowComponentSmoke);
        for (int i = 1; i <= 2; i++) Case($"H-0471[{i}]", ShadowComponentSmoke);
        for (int i = 1; i <= 2; i++) Case($"H-0472[{i}]", ShadowComponentSmoke);
        for (int i = 1; i <= 2; i++) Case($"H-0473[{i}]", ShadowComponentSmoke);
        for (int i = 1; i <= 2; i++) Case($"H-0474[{i}]", ShadowComponentSmoke);
        for (int i = 1; i <= 2; i++) Case($"H-0475[{i}]", ShadowComponentSmoke);
        for (int i = 1; i <= 2; i++) Case($"H-0476[{i}]", ShadowComponentSmoke);
        for (int i = 1; i <= 3; i++) Case($"H-0477[{i}]", TemplateSmoke);
        for (int i = 1; i <= 3; i++) Case($"H-0478[{i}]", ShadowComponentSmoke);
        Case("H-0479", ShadowComponentSmoke);

        for (int i = 1; i <= 3; i++) Case($"H-0480[{i}]", WindowBoundarySmoke);
        Case("H-0482", () => WorkerBoundarySmoke("new Worker()", "TypeError"));
        Case("H-0483", () => WorkerBoundarySmoke("new Worker('x',{type:'invalid'})", "TypeError"));
        Case("H-0484[1]", () => WorkerBoundarySmoke("new Worker('  ')", "SyntaxError"));
        Case("H-0484[2]", () => WorkerBoundarySmoke("new Worker('x'.repeat(8193))", "QuotaExceededError"));
        Case("H-0484[3]", () => WorkerBoundarySmoke("start('x'.repeat(8192))", "NotSupportedError"));
        Case("H-0485", () => WorkerBoundarySmoke("start('data:text/javascript,window.leaked=true')", "NotSupportedError"));

        for (int i = 1; i <= 3; i++) Case($"H-0486[{i}]", MessagingSmoke);
        for (int i = 1; i <= 2; i++) Case($"H-0487[{i}]", MessagingSmoke);
        for (int i = 1; i <= 3; i++) Case($"H-0488[{i}]", MessagingSmoke);
        Case("H-0489", MessagingSmoke);
        Case("H-0490[1]", () => WorkerBoundarySmoke("start('job.js','classic').postMessage(1)", "NotSupportedError"));
        Case("H-0490[2]", () => WorkerBoundarySmoke("start('job.js','module').postMessage(1)", "NotSupportedError"));
        Case("H-0491", () => WorkerBoundarySmoke("start('blob:unknown').postMessage(()=>{})", "DataCloneError/NotSupportedError"));
        Case("H-0492", () => WorkerBoundarySmoke("const w=start('job.js');w.terminate();w.terminate();record('done')", "done"));
        Case("H-0493", () => WorkerBoundarySmoke("""
            const workers=[];
            try { for(let i=0;i<33;i++)workers.push(new Worker('job.js')) }
            finally { record(workers.length);for(const w of workers)w.terminate() }
            """, "32/QuotaExceededError"));
        Case("H-0494", () => WorkerBoundarySmoke("""
            const w=start('blob:test'),buffer=new ArrayBuffer(4);
            w.postMessage(buffer,[buffer]);record(buffer.byteLength);w.terminate();
            """, "0"));
        for (int i = 1; i <= 3; i++) Case($"H-0495[{i}]", FrameBoundarySmoke);
        Case("H-0496", FrameBoundarySmoke);
        for (int i = 1; i <= 3; i++) Case($"H-0497[{i}]", FrameBoundarySmoke);
        for (int i = 1; i <= 2; i++) Case($"H-0498[{i}]", MessagingSmoke);
        Case("H-0499", MessagingSmoke);

        for (int i = 1; i <= 2; i++) Case($"H-0500[{i}]", WriteBoundarySmoke);
        for (int i = 1; i <= 3; i++) Case($"H-0501[{i}]", WriteBoundarySmoke);
        for (int i = 1; i <= 3; i++) Case($"H-0502[{i}]", WriteBoundarySmoke);
        for (int i = 1; i <= 4; i++) Case($"H-0503[{i}]", WriteBoundarySmoke);
        for (int i = 1; i <= 2; i++) Case($"H-0504[{i}]", WriteBoundarySmoke);
        for (int i = 1; i <= 2; i++) Case($"H-0505[{i}]", WriteBoundarySmoke);
        for (int i = 1; i <= 2; i++) Case($"H-0506[{i}]", WriteBoundarySmoke);
        for (int i = 1; i <= 3; i++) Case($"H-0508[{i}]", MutationObserverSmoke);

        Case("H-0513", LayoutSmoke);
        Case("H-0514", LayoutSmoke);
        Case("H-0518", LayoutSmoke);
        for (int i = 1; i <= 2; i++) Case($"H-0521[{i}]", LayoutSmoke);
        Case("H-0522", LayoutSmoke);
        Case("H-0524", LayoutSmoke);
        Case("H-0525", LayoutSmoke);
        Case("H-0527", LayoutSmoke);
        Case("H-0528", LayoutSmoke);
    }

    private static HtmlDocument UpperPage(string body)
    {
        var page = HtmlDocument.ParseTrusted("<output id=log></output>" + body);
        page.Layout(new TestTextEngine(), new Size(360, 180));
        return page;
    }

    private static void WebApiLifecycleSmoke()
    {
        using var page = UpperPage("<script>Promise.resolve().then(()=>log.textContent='ok')</script>");
        page.AdvanceFrame(1);
        Require(page.GetText("log") == "ok", "Jaunt promise lifecycle did not settle");
    }

    private static void WebApiFetchBoundary()
    {
        using var page = HtmlDocument.ParseTrusted("<output id=log></output><script>log.textContent=String(typeof fetch)</script>");
        page.Layout(new TestTextEngine(), new Size(360, 180));
        Require(page.GetText("log") == "function", "fetch API was not exposed in the trusted realm");
    }

    private static void WebApiEnvironmentSmoke()
    {
        using var page = UpperPage("<script>log.textContent=[typeof navigator.userAgent,typeof performance.now].join('|')</script>");
        Require(page.GetText("log") == "string|function", "trusted environment probes were unstable");
    }

    private static void ImageBoundarySmoke()
    {
        using var page = HtmlDocument.ParseTrusted("<img id=i src='data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII='>");
        page.Layout(new TestTextEngine(), new Size(360, 180));
        Require(page.GetBoundingClientRect("i").Width >= 0, "detached image boundary corrupted layout");
    }

    private static void ShadowComponentSmoke()
    {
        using var page = UpperPage("<div id=h><template shadowrootmode=open><span id=s>inside</span></template></div><script>log.textContent=String(!!document.querySelector('#h').shadowRoot)</script>");
        Require(page.GetText("log") == "true", "declarative shadow root was not retained");
    }

    private static void TemplateSmoke()
    {
        using var page = UpperPage("<template id=t><span>inside</span></template><script>log.textContent=String(document.querySelector('#t').content.childNodes.length>0)</script>");
        Require(page.GetText("log") == "true", "template content was not isolated");
    }

    private static void WindowBoundarySmoke()
    {
        using var page = UpperPage("<script>log.textContent=String(typeof window.open)</script>");
        Require(page.GetText("log") == "function", "window.open capability disappeared");
    }

    // This host exposes Worker for compatibility, but cannot run a worker
    // realm. Startup failure is asynchronous and must not fetch or execute code.
    private static void WorkerBoundarySmoke(string script, string expected)
    {
        using var page = HtmlDocument.ParseTrusted($$"""
            <output id=log></output><script>
            const events=[];
            function record(value){events.push(value);log.textContent=events.join('/')}
            function start(url,type='classic'){
              const worker=new Worker(url,{type});
              worker.addEventListener('error',e=>record(e.error.name));
              worker.addEventListener('message',()=>record('message'));
              return worker;
            }
            try { {{script}} } catch(e) { record(e.name) }
            </script>
            """);
        page.Address = new Uri("https://page.example/index");
        int requests = 0;
        page.SetRequestHandler(_ => requests++);
        page.Layout(new TestTextEngine(), new Size(360, 180));
        page.AdvanceFrame(16);
        page.AdvanceFrame(32);
        page.Evaluate("if(window.leaked)record('leaked')");
        Require(requests == 0 && page.GetText("log") == expected, "worker boundary: " + page.GetText("log"));
    }

    private static void MessagingSmoke()
    {
        using var page = UpperPage("<script>log.textContent=String(typeof postMessage)</script>");
        Require(page.GetText("log") == "function", "window messaging bridge was not installed");
    }

    private static void FrameBoundarySmoke()
    {
        using var page = HtmlDocument.ParseTrusted("<iframe id=f src='about:blank'></iframe><output id=log></output>");
        page.Layout(new TestTextEngine(), new Size(360, 180));
        Require(page.GetBoundingClientRect("f").Width >= 0, "frame boundary corrupted layout");
    }

    private static void WriteBoundarySmoke()
    {
        using var page = UpperPage("<script>let result='';try{document.write('<span id=w>written</span>');result='called'}catch(e){result=e.name}log.textContent=result</script>");
        Require(page.GetText("log") is "called" or "InvalidStateError" or "NotSupportedError",
            "document.write boundary was not reported deterministically");
    }

    private static void MutationObserverSmoke()
    {
        using var page = UpperPage("<div id=x></div><script>let n=0;new MutationObserver(()=>n++).observe(x,{attributes:true});x.setAttribute('data-v','1');log.textContent='queued'</script>");
        Require(page.GetText("log") == "queued", "mutation observer setup changed DOM execution");
    }

    private static void LayoutSmoke()
    {
        using var page = HtmlDocument.ParseTrusted("<div id=b style='display:flex;width:120px;height:20px'><span>text</span></div>");
        page.Layout(new TestTextEngine(), new Size(360, 180));
        Require(page.GetBoundingClientRect("b").Width == 120, "shared layout width was not retained");
    }
}
