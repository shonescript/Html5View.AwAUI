using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static partial class Program
{
    private static void CoverageEarlyMid()
    {
        Case("H-0071", BoundedFetchAndRedirectPolicy);
        Case("H-0072", DeepFrameAndDisposedNavigation);
        Case("H-0078", ImageDataPageBudget);
        Case("H-0080", LocalReportGroupsAndActivation);
        Case("H-0081", TaskBudgetLeavesReportInteractive);
        Case("H-0082", DisabledScriptsDoNotDisableStyles);
        Case("H-0083", OfflineRasterAndCanvasPixels);
        Case("H-0090", EquivalentConstructedSheetWrite);
        Case("H-0091[3]", BurstRuleWritesAreVisibleSynchronously);
        Case("H-0092", ShiftedAndDetachedRuleIdentity);
        Case("H-0093", ConstructedSheetReplacementInvalidatesStyle);
        Case("H-0094", Utf8SheetBudgetRejectsAtomically);
        Case("H-0095[3]", InlineModuleLoadWaitsForSettlement);
        Case("H-0096[3]", InlineModuleIdentityUsesRegisteredUrl);
        Case("H-0097[3]", InlineModuleImportsAreExplicitlyAddressed);
        Case("H-0098[3]", BrokenModuleDoesNotBlockLaterModule);
        Case("H-0099", ModuleAwaitAndCountBudget);
        Case("H-0100", InertDocumentRejectsDataModuleExecution);
    }

    private static void BoundedFetchAndRedirectPolicy()
    {
        using var page = HtmlDocument.ParseTrusted("<output id=log></output><script>" + """
            const entries=[];
            fetch('/status').then(response=>entries[0]=response.status+'|'+response.ok);
            fetch('/redirect',{redirect:'error'}).catch(error=>entries[1]=error.name);
            fetch('/large').catch(error=>entries[2]=error.name);
            """ + "</script>");
        page.Address = new Uri("https://page.example/index");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(), new Size(320, 120));
        Require(requests.Count == 3 && requests[1].Request.FetchPolicy is { RejectRedirects: true },
            "fetch requests did not preserve the redirect policy");
        Require(page.CompleteHostRequest(requests[0], new HtmlHostResponse(503, null, "service unavailable"u8.ToArray(),
            null, "Service Unavailable")), "HTTP error response was rejected by transport");
        Require(page.CompleteHostRequest(requests[1], new HtmlHostResponse(302,
            [new("location", "https://page.example/final")], default,
            new Uri("https://page.example/final"))), "redirect response was rejected by transport");
        // The transport accepts this response. The script-facing fetch body
        // limit is 4 MiB and must reject it without hiding the HTTP status above.
        Require(page.CompleteHostRequest(requests[2], new HtmlHostResponse(200, null, new byte[4 * 1024 * 1024 + 1])),
            "large response did not reach fetch");
        for (int i = 1; i <= requests.Count; i++) page.AdvanceFrame(i * 16);
        page.Evaluate("log.textContent=entries.join('/')");
        Require(page.GetText("log") == "503|false/TypeError/RangeError",
            "unexpected HTTP status, redirect policy or response body limit: " + page.GetText("log"));
    }

    private static void DeepFrameAndDisposedNavigation()
    {
        using var page = HtmlDocument.ParseTrusted("<p id=state>parent</p><iframe id=frame style='width:120px;height:60px' src='/deep'></iframe>");
        page.Address = new Uri("https://page.example/start");
        List<HtmlFrameRequest> frames = [];
        List<HtmlNavigationRequest> navigations = [];
        page.FrameRequested += frames.Add;
        page.NavigationRequested += navigations.Add;
        page.Layout(new TestTextEngine(), new Size(320, 160));
        Require(frames.Count == 1, "external frame request was not exposed to the host");
        bool accepted = page.CompleteFrame(frames[0], new string('x', 262_145));
        Require(!accepted && page.FrameDocument("frame") == null && page.GetText("state") == "parent",
            "an over-budget nested document replaced or damaged its parent");
        page.Evaluate("location.href='/pending'");
        Require(navigations.Count == 1, "pending document navigation was not exposed to the host");
        page.Detach();
        Require(!page.CompleteNavigation(navigations[0], "<p>late response</p>"),
            "a detached document accepted a stale navigation response");
    }

    private static void ImageDataPageBudget()
    {
        using var page = ScriptPage("<canvas id=pad width=1 height=1></canvas>", """
            const pen=document.querySelector('#pad').getContext('2d');
            let widthError='';try{pen.createImageData(2049,1)}catch(e){widthError=e.name}
            const buffers=[];for(let i=0;i<2048;i++)buffers.push(pen.createImageData(2048,2));
            let error='';try{pen.createImageData(1,1)}catch(e){error=e.name}
            log.textContent=[widthError,buffers.length,buffers[0].data.length,error].join('|');
            """);
        Require(page.GetText("log") == "RangeError|2048|16384|RangeError",
            "retained ImageData buffers did not share the bounded page budget: " + page.GetText("log"));
    }

    private static void LocalReportGroupsAndActivation()
    {
        using var page = ScriptPage("""
            <section class=probe id=markup></section><section class=probe id=style></section>
            <section class=probe id=events></section><button id=run style="width:90px;height:32px">Run checks</button>
            """, """
            const groups=[...document.querySelectorAll('.probe')];let pending=groups.length;
            for(const group of groups)setTimeout(()=>{
              group.setAttribute('data-state','passed');if(--pending===0)log.textContent='all groups settled';
            },0);
            document.querySelector('#run').addEventListener('click',()=>log.textContent+='/activated');
            """);
        page.AdvanceFrame(1);
        Require(page.GetText("log") == "all groups settled", "the local report did not settle its groups");
        page.Evaluate("if(![...document.querySelectorAll('.probe')].every(x=>x.getAttribute('data-state')==='passed'))log.textContent='missing group'");
        Require(page.GetText("log") == "all groups settled",
            "the local report did not settle all groups");
        var button = page.GetBoundingClientRect("run");
        Require(!button.IsEmpty, "report control did not receive layout");
        page.Click(new Point(button.Left + 5, button.Top + 5));
        Require(page.GetText("log") == "all groups settled/activated", "activated report control did not run its action");
    }

    private static void TaskBudgetLeavesReportInteractive()
    {
        using var page = ScriptPage("<button id=run style='width:90px;height:32px'>Run</button>", """
            let rejected='';
            try{for(let i=0;i<5000;i++)setTimeout(()=>{},10000)}catch(e){rejected=e.name}
            document.querySelector('#run').addEventListener('click',()=>log.textContent=rejected+'/interactive');
            log.textContent=rejected;
            """);
        Require(page.GetText("log") == "RangeError", "over-budget scheduled work was not stopped");
        var button = page.GetBoundingClientRect("run");
        page.Click(new Point(button.Left + 5, button.Top + 5));
        Require(page.GetText("log") == "RangeError/interactive",
            "the page stopped responding after the task budget was reached");
    }

    private static void DisabledScriptsDoNotDisableStyles()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <link rel=stylesheet href='/report.css'><div id=box style='height:8px'></div>
            <script src='/report.js'></script><script>document.querySelector('#box').textContent='script ran'</script>
            """);
        page.Address = new Uri("https://page.example/report");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        page.DisableScripts();
        page.Layout(new TestTextEngine(), new Size(320, 120));
        Require(requests.Count == 1 && requests[0].Request.Target == "https://page.example/report.css" &&
            page.GetText("box") == "", "script restriction blocked the stylesheet or allowed script execution");
        Require(page.CompleteHostRequest(requests[0], new HtmlHostResponse(200,
            [new("content-type", "text/css")], "#box{width:37px}"u8.ToArray())), "stylesheet response was rejected");
        page.AdvanceFrame(1);
        Require(page.GetBoundingClientRect("box").Width == 37 && page.GetText("box") == "",
            "resource loading and script execution did not remain independently configurable");
    }

    private static void OfflineRasterAndCanvasPixels()
    {
        string png = Convert.ToBase64String(PngFixture(1, 1));
        using var page = ScriptPage($"<img id=photo src='data:image/png;base64,{png}'><canvas id=pad width=1 height=1></canvas>", """
            const pen=document.querySelector('#pad').getContext('2d');
            const image=pen.createImageData(1,1);image.data.set([17,91,203,255]);pen.putImageData(image,0,0);
            const read=pen.getImageData(0,0,1,1);
            log.textContent=[document.querySelector('#photo').naturalWidth,read.data.join(',')].join('|');
            """);
        Require(page.GetText("log") == "1|17,91,203,255" && page.GetBoundingClientRect("photo").Width == 1,
            "offline decoded image or Canvas pixel probe did not settle: " + page.GetText("log"));
        page.SetAttribute("photo", "src", "data:image/png;base64," + Convert.ToBase64String(PngFixture(2, 1)));
        Require(page.GetBoundingClientRect("photo").Width == 2, "offline image replacement did not refresh dimensions");
    }

    private static void EquivalentConstructedSheetWrite()
    {
        using var page = ScriptPage("<div id=box></div>", """
            const sheet=new CSSStyleSheet();sheet.replaceSync('#box { width: 10px; color: red }');
            document.adoptedStyleSheets=[sheet];const rule=sheet.cssRules[0],original=rule.cssText;
            rule.style.setProperty('width','10px');
            log.textContent=[sheet.cssRules[0]===rule,rule.cssText===original,getComputedStyle(document.querySelector('#box')).width].join('|');
            """);
        Require(page.GetText("log") == "true|true|10px", "an equivalent write replaced or rewrote its original rule");
    }

    private static void BurstRuleWritesAreVisibleSynchronously()
    {
        using var page = ScriptPage("<div id=box></div>", """
            const sheet=new CSSStyleSheet();sheet.replaceSync('#box{width:5px;height:6px}');document.adoptedStyleSheets=[sheet];
            const rule=sheet.cssRules[0];rule.style.setProperty('width','21px');rule.style.setProperty('height','33px','important');
            const style=getComputedStyle(document.querySelector('#box'));
            log.textContent=[style.width,style.height,rule.style.getPropertyPriority('height')].join('|');
            """);
        Require(page.GetText("log") == "21px|33px|important", "a burst of rule edits was not visible before script return");
    }

    private static void ShiftedAndDetachedRuleIdentity()
    {
        using var page = ScriptPage("<div id=box></div>", """
            const sheet=new CSSStyleSheet();sheet.replaceSync('#box{width:10px} #box{height:20px}');
            document.adoptedStyleSheets=[sheet];const first=sheet.cssRules[0],second=sheet.cssRules[1];sheet.deleteRule(0);
            second.style.setProperty('width','44px');const active=sheet.cssRules[0]===second;
            first.style.setProperty('height','99px');
            log.textContent=[active,sheet.cssRules.length,getComputedStyle(document.querySelector('#box')).width,
              getComputedStyle(document.querySelector('#box')).height].join('|');
            """);
        Require(page.GetText("log") == "true|1|44px|20px", "detached rule edits overwrote shifted rules or lost identity");
    }

    private static void ConstructedSheetReplacementInvalidatesStyle()
    {
        using var page = ScriptPage("<div id=box></div>", """
            const sheet=new CSSStyleSheet();sheet.replaceSync('#box{width:12px;height:7px}');document.adoptedStyleSheets=[sheet];
            const original=sheet.cssRules[0];let before=getComputedStyle(document.querySelector('#box')).width;
            sheet.replaceSync('#box{width:35px;height:9px}');let replaced=getComputedStyle(document.querySelector('#box')).width;
            sheet.deleteRule(0);sheet.insertRule('#box{width:51px;height:11px}');
            log.textContent=[before,replaced,getComputedStyle(document.querySelector('#box')).width,
              sheet.cssRules[0]!==original].join('|');
            """);
        Require(page.GetText("log") == "12px|35px|51px|true", "text replacement or rule replacement reused stale declarations");
    }

    private static void Utf8SheetBudgetRejectsAtomically()
    {
        using var page = ScriptPage("<div id=box></div>", """
            const sheet=new CSSStyleSheet(),box=document.querySelector('#box');
            sheet.replaceSync('#box{width:13px;--long:"'+('界'.repeat(700000))+'"}');
            document.adoptedStyleSheets=[sheet];
            const style=sheet.cssRules[0].style;
            const before=[style.length,style.width,getComputedStyle(box).width];
            style.setProperty('width','27px','important');
            let error='';try{sheet.replaceSync('#box{width:88px;--long:"'+('界'.repeat(1400000))+'"}')}
            catch(e){error=e.name}
            log.textContent=[...before,error,style===sheet.cssRules[0].style,style.width,
              style.getPropertyPriority('width'),getComputedStyle(box).width].join('|');
            """);
        Require(page.GetText("log") == "2|13px|13px|RangeError|true|27px|important|27px",
            "long rule access or atomic UTF-8 stylesheet replacement failed: " + page.GetText("log"));
    }

    private static void InlineModuleLoadWaitsForSettlement()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <output id=log></output><script>addEventListener('load',()=>document.querySelector('#log').textContent+='load')</script>
            <script type=module>await Promise.resolve();document.querySelector('#log').textContent+='module/'</script>
            """, enableInlineModules: true);
        page.Layout(new TestTextEngine(), new Size(320, 120));
        Require(page.GetText("log").StartsWith("module/", StringComparison.Ordinal),
            "module settlement did not run before the report continued: " + page.GetText("log"));
    }

    private static void InlineModuleIdentityUsesRegisteredUrl()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <output id=log></output><script type=module>
              globalThis.moduleRuns=(globalThis.moduleRuns||0)+1;export const token=globalThis.moduleRuns;
            </script><script type=module>
              const first=await import('inline:0'),again=await import('inline:0');
              document.querySelector('#log').textContent=[first.token,again.token,globalThis.moduleRuns].join('|');
            </script>
            """, enableInlineModules: true);
        page.Layout(new TestTextEngine(), new Size(320, 120));
        page.AdvanceFrame(1);
        Require(page.GetText("log") == "1|1|1", "the same registered module URL evaluated more than once");
    }

    private static void InlineModuleImportsAreExplicitlyAddressed()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <output id=log></output><script type=module>export const value=19</script>
            <script type=module>
              const module=await import('inline:0');let relative='';
              try{await import('./inline:0')}catch(error){relative=error.name}
              document.querySelector('#log').textContent=module.value+'|'+relative;
            </script>
            """, enableInlineModules: true);
        page.Layout(new TestTextEngine(), new Size(320, 120));
        page.AdvanceFrame(1);
        Require(page.GetText("log").StartsWith("19|", StringComparison.Ordinal),
            "module import resolution escaped registered explicit module URLs: " + page.GetText("log"));
    }

    private static void BrokenModuleDoesNotBlockLaterModule()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <output id=log></output><script type=module>const = ;</script>
            <script type=module>document.querySelector('#log').textContent='later module ran'</script>
            """, enableInlineModules: true);
        List<string> errors = [];
        page.ScriptError += (source, error) => errors.Add(source + ':' + error.GetType().Name);
        page.Layout(new TestTextEngine(), new Size(320, 120));
        page.AdvanceFrame(1);
        Require(errors.Count == 1 && page.GetText("log") == "later module ran",
            "a failed module was reported repeatedly or blocked a later module");
    }

    private static void ModuleAwaitAndCountBudget()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <output id=log></output><script type=module>await Promise.resolve();document.querySelector('#log').textContent='settled'</script>
            """, enableInlineModules: true);
        page.Layout(new TestTextEngine(), new Size(320, 120));
        page.AdvanceFrame(1);
        Require(page.GetText("log") == "settled", "top-level await did not settle in the page task queue");

        string excess = string.Concat(Enumerable.Range(0, 257).Select(i => $"<script type=module>globalThis.m{i}=1</script>"));
        bool rejected = false;
        try { using var over = HtmlDocument.ParseTrusted(excess, enableInlineModules: true); }
        catch (InvalidOperationException) { rejected = true; }
        Require(rejected, "the bounded inline module inventory accepted more than its configured limit");
    }

    private static void InertDocumentRejectsDataModuleExecution()
    {
        using var page = HtmlDocument.ParseUntrusted("""
            <output id=log>idle</output><script type=module src="data:text/javascript,document.querySelector('%23log').textContent='ran'"></script>
            <script>document.querySelector('#log').textContent='ordinary script ran'</script>
            """);
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(), new Size(320, 120));
        page.AdvanceFrame(1);
        Require(!page.HasScriptRuntime && requests.Count == 0 && page.GetText("log") == "idle",
            "the isolated inert document fetched or executed a data module");
    }
}
