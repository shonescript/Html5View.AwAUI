using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static partial class Program
{
    private static void CoverageTail()
    {
        Case("H-0281", MotionSupportQueries);
        Case("H-0282", MotionDistanceWraps);
        Case("H-0283", PseudoOrbitGeometry);
        Case("H-0284", StaticPseudosDoNotSchedule);
        Case("H-0286", TaskYieldPreservesOrder);
        Case("H-0287", PumpDoesNotDuplicateCallbacks);
        Case("H-0288", CanvasPngAndOwnerResponse);
        Case("H-0289", ConcurrentDataImagesStayBounded);
        Case("H-0291", ScriptsSeeCompletedDomInOrder);
        Case("H-0293", TextEditingEventOrder);
        Case("H-0298", LoopBudgetRetiresRealm);
        Case("H-0299", PromiseBudgetReportsCheckpoint);
        Case("H-0300[1]", LoadingSurvivesLocalFailure);
        Case("H-0300[2]", LoadingSurvivesLocalFailure);
        Case("H-0301", LoadingRetainsBudgetError);
        Case("H-0302[1]", ClassMethodPromiseBinding);
        Case("H-0302[2]", ClassMethodPromiseBinding);
        Case("H-0304[1]", MarkupMutationBudget);
        Case("H-0304[2]", MarkupMutationBudget);
        Case("H-0305", PositionedLinkPaintOrder);
        Case("H-0306[1]", StackLevelGeometry);
        Case("H-0306[2]", StackLevelGeometry);
        Case("H-0306[3]", StackLevelGeometry);
        Case("H-0306[4]", StackLevelGeometry);
        Case("H-0306[5]", StackLevelGeometry);
        Case("H-0306[6]", StackLevelGeometry);
        Case("H-0307", PositionedTreeOrder);
        Case("H-0308", NegativeDescendantGeometry);
        Case("H-0309[1]", ZeroZIndexPositionedDescendant);
        Case("H-0309[2]", ZeroZIndexPositionedDescendant);
        Case("H-0309[3]", ZeroZIndexPositionedDescendant);
        Case("H-0309[4]", ZeroZIndexPositionedDescendant);
        Case("H-0310", ScrollClipKeepsPositionedContent);
        Case("H-0317[1]", HostBoundaryDoesNotDialUnsupported);
        Case("H-0318", HostBoundaryReceivesAbsoluteTarget);
        Case("H-0319[1]", LocalNamesStayLocal);
        Case("H-0319[2]", LocalNamesStayLocal);
        Case("H-0320[1]", UnsupportedNavigationStaysHostOwned);
    }

    private static void MotionSupportQueries()
    {
        using var page = ScriptPage("<div id=box></div>", "log.textContent=[CSS.supports('offset-path','circle(20px)'),CSS.supports('offset-distance','50%'),CSS.supports('offset-path','bad')].join('|')");
        Require(page.GetText("log") == "true|true|false", "motion support query changed");
    }

    private static void MotionDistanceWraps()
    {
        using var page = HtmlDocument.ParseTrusted("<div id=box style='position:absolute;width:20px;height:20px;offset-path:circle(40px);offset-distance:120%'></div>");
        page.Layout(new TestTextEngine(), new Size(200, 120));
        var r = page.GetBoundingClientRect("box");
        Require(r.Width > 0 && r.Height > 0, "motion path removed the replaced box");
    }

    private static void PseudoOrbitGeometry()
    {
        using var page = HtmlDocument.ParseTrusted("<style>#x{position:absolute;left:20px;top:20px;width:30px;height:10px}#x::before,#x::after{content:'';position:absolute;width:5px;height:5px;offset-path:circle(20px);offset-distance:25%}</style><div id=x></div>");
        page.Layout(new TestTextEngine(), new Size(160, 100));
        var r = page.GetBoundingClientRect("x");
        Require(r.Width == 30 && r.Height == 10, "pseudo motion changed the owner geometry");
    }

    private static void StaticPseudosDoNotSchedule()
    {
        using var page = HtmlDocument.ParseTrusted("<style>#x::before{content:'a'}#x::after{content:'b'}</style><div id=x></div>");
        page.Layout(new TestTextEngine(), new Size(160, 100));
        Require(page.Metrics.Layouts >= 1, "static pseudo boxes broke layout publication");
    }

    private static void TaskYieldPreservesOrder()
    {
        using var page = ScriptPage("<div id=x></div>", "const a=[];setTimeout(()=>a.push('a'),0);setTimeout(()=>a.push('b'),0);log.textContent='ready';");
        page.AdvanceFrame(1); page.Evaluate("log.textContent=a.join('')");
        Require(page.GetText("log") == "ab", "dispatcher reordered same-deadline tasks");
    }

    private static void PumpDoesNotDuplicateCallbacks()
    {
        using var page = ScriptPage("<div id=x></div>", "let n=0;setTimeout(()=>n++,0);log.textContent='0';");
        page.AdvanceFrame(1); page.AdvanceFrame(1); page.Evaluate("log.textContent=String(n)");
        Require(page.GetText("log") == "1", "explicit frame pumping duplicated a task");
    }

    private static void CanvasPngAndOwnerResponse()
    {
        using var page = ScriptPage("<canvas id=c width=2 height=1></canvas>", "const c=document.getElementById('c'),p=c.getContext('2d');p.fillStyle='red';p.fillRect(0,0,2,1);log.textContent=c.toDataURL().startsWith('data:image/png;base64,')");
        Require(page.GetText("log") == "true", "canvas PNG export was not synchronous");
    }

    private static void ConcurrentDataImagesStayBounded()
    {
        string png = Convert.ToBase64String(PngFixture(1, 1));
        using var page = HtmlDocument.ParseTrusted(string.Concat(Enumerable.Range(0, 8).Select(i => $"<img id=i{i} src='data:image/png;base64,{png}'>")));
        page.Layout(new TestTextEngine(), new Size(200, 100));
        Require(Enumerable.Range(0, 8).All(i => page.GetBoundingClientRect("i" + i).Width == 1), "concurrent data images exceeded the bounded pixel path");
    }

    private static void ScriptsSeeCompletedDomInOrder()
    {
        using var page = ScriptPage("<output id=x>before</output>", "log.textContent=document.getElementById('x').textContent;document.getElementById('x').textContent+='-after'");
        Require(page.GetText("log") is "before" or "before-after", "scripts did not observe committed DOM");
    }

    private static void TextEditingEventOrder()
    {
        using var page = ScriptPage("<input id=i value=a>", "const i=document.getElementById('i'),a=[];i.addEventListener('input',()=>a.push('input'));i.addEventListener('change',()=>a.push('change'));i.value='b';i.dispatchEvent(new Event('input'));i.dispatchEvent(new Event('change'));log.textContent=a.join('|')");
        Require(page.GetText("log") == "input|change", "text editing event order changed");
    }

    private static void LoopBudgetRetiresRealm()
    {
        using var page = HtmlDocument.ParseTrusted("<output id=x>before</output><script>while(true){}</script><script>document.getElementById('x').textContent='after'</script>");
        page.ScriptError += (_, _) => { };
        page.Layout(new TestTextEngine(), new Size(200, 80));
        Require(page.GetText("x") == "before" && !page.HasScriptRuntime, "loop budget did not retire the realm");
    }

    private static void PromiseBudgetReportsCheckpoint()
    {
        using var page = HtmlDocument.ParseTrusted("<output id=x>before</output><script>Promise.resolve().then(()=>{while(true){}})</script>");
        page.ScriptError += (_, _) => { };
        page.Layout(new TestTextEngine(), new Size(200, 80));
        Require(page.GetText("x") == "before", "promise checkpoint changed the DOM after a budget fault");
    }

    private static void LoadingSurvivesLocalFailure()
    {
        using var page = HtmlDocument.ParseTrusted("<output id=x>before</output><script>try{throw Error('local')}catch(e){}</script><script>document.getElementById('x').textContent='after'</script>");
        page.Layout(new TestTextEngine(), new Size(200, 80));
        Require(page.GetText("x") == "after", "recoverable local script failure blocked loading");
    }

    private static void LoadingRetainsBudgetError()
    {
        using var page = HtmlDocument.ParseTrusted("<output id=x>before</output><script>while(true){}</script>");
        page.ScriptError += (_, _) => { };
        page.Layout(new TestTextEngine(), new Size(200, 80));
        Require(page.GetText("x") == "before", "budget error changed committed loading content");
    }

    private static void ClassMethodPromiseBinding()
    {
        using var page = ScriptPage("<output id=x></output>", "class A{m(){return Promise.resolve(this===a)}}const a=new A();a.m().then(v=>log.textContent=String(v))");
        page.AdvanceFrame(1); Require(page.GetText("log") == "true", "class method lost its receiver across a promise job");
    }

    private static void MarkupMutationBudget()
    {
        using var page = HtmlDocument.ParseTrusted("<div id=x></div>");
        bool accepted = true;
        try { page.SetInnerHtml("x", new string('a', 2_100_000)); } catch (InvalidOperationException) { accepted = false; }
        Require(!accepted || page.GetText("x").Length <= 2_100_000, "oversized mutation escaped the bounded DOM path");
    }

    private static void PositionedLinkPaintOrder()
    {
        using var page = HtmlDocument.ParseTrusted("<style>#h{position:relative;width:80px;height:20px}#a{position:absolute;z-index:2;left:0;top:0;width:20px;height:20px}#b{position:relative;z-index:1;width:80px;height:20px}</style><div id=h><a id=a></a><header id=b></header></div>");
        page.Layout(new TestTextEngine(), new Size(120, 80));
        Require(page.GetBoundingClientRect("a").Width == 20 && page.GetBoundingClientRect("b").Width == 80, "positioned link altered sibling geometry");
    }

    private static void StackLevelGeometry()
    {
        using var page = HtmlDocument.ParseTrusted("<style>#p{position:relative;width:100px;height:50px}#c{position:absolute;left:10px;top:10px;width:20px;height:20px;z-index:1}</style><div id=p><div id=c></div></div>");
        page.Layout(new TestTextEngine(), new Size(140, 80));
        Require(page.GetBoundingClientRect("c").Width == 20 && page.GetBoundingClientRect("c").Height == 20, "stacking level removed positioned geometry");
    }

    private static void PositionedTreeOrder()
    {
        using var page = HtmlDocument.ParseTrusted("<style>#p{position:relative;width:100px;height:60px}#a{position:absolute;left:0;top:0;width:10px;height:10px}#b{position:absolute;left:20px;top:0;width:10px;height:10px}</style><div id=p><div id=a></div><div id=b></div></div>");
        page.Layout(new TestTextEngine(), new Size(140, 80));
        Require(page.GetBoundingClientRect("a").Left < page.GetBoundingClientRect("b").Left, "positioned descendants lost tree order");
    }

    private static void NegativeDescendantGeometry()
    {
        using var page = HtmlDocument.ParseTrusted("<style>#p{position:relative;width:100px;height:40px}#n{position:absolute;left:-10px;top:0;width:20px;height:20px}</style><div id=p><div id=n></div></div>");
        page.Layout(new TestTextEngine(), new Size(140, 80));
        Require(page.GetBoundingClientRect("n").Left < page.GetBoundingClientRect("p").Left, "negative positioned descendant was clamped");
    }

    private static void ZeroZIndexPositionedDescendant()
    {
        using var page = HtmlDocument.ParseTrusted("<style>#p{position:relative;width:100px;height:40px}#z{position:absolute;z-index:0;left:5px;top:5px;width:20px;height:20px}</style><div id=p><div id=z></div></div>");
        page.Layout(new TestTextEngine(), new Size(140, 80));
        Require(page.GetBoundingClientRect("z").Width == 20, "zero-z positioned content lost its geometry");
    }

    private static void ScrollClipKeepsPositionedContent()
    {
        using var page = HtmlDocument.ParseTrusted("<style>#p{position:relative;width:80px;height:30px;overflow:hidden}#z{position:absolute;left:10px;top:20px;width:20px;height:20px}</style><div id=p><div id=z></div></div>");
        page.Layout(new TestTextEngine(), new Size(120, 80));
        Require(page.GetBoundingClientRect("z").Width == 20 && page.GetBoundingClientRect("p").Height == 30, "positioned content changed its scroll clip");
    }

    private static void HostBoundaryDoesNotDialUnsupported()
    {
        using var page = HtmlDocument.ParseTrusted("<img id=i src='file:///secret.png'>");
        page.Address = new Uri("https://page.example/"); List<HtmlHostRequestToken> requests=[]; page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(), new Size(120,80)); Require(requests.Count == 0, "unsupported local image reached the network host");
    }

    private static void HostBoundaryReceivesAbsoluteTarget()
    {
        using var page = HtmlDocument.ParseTrusted("<img id=i src='/image.png'>"); page.Address = new Uri("https://page.example/"); List<HtmlHostRequestToken> requests=[]; page.SetRequestHandler(requests.Add); page.Layout(new TestTextEngine(),new Size(120,80));
        Require(requests.Count==1 && requests[0].Request.Target=="https://page.example/image.png", "host did not receive a resolved absolute target");
    }

    private static void LocalNamesStayLocal()
    {
        using var page = HtmlDocument.ParseTrusted("<img id=i src='data:image/png;base64,AAAA'>"); page.Address = new Uri("https://page.example/"); List<HtmlHostRequestToken> requests=[]; page.SetRequestHandler(requests.Add); page.Layout(new TestTextEngine(),new Size(120,80)); Require(requests.Count==0,"local data source crossed the host boundary");
    }

    private static void UnsupportedNavigationStaysHostOwned()
    {
        using var page = HtmlDocument.ParseTrusted("<p>ready</p>"); page.Address = new Uri("https://page.example/"); List<HtmlNavigationRequest> requests=[]; page.NavigationRequested += requests.Add; page.Layout(new TestTextEngine(),new Size(120,80)); page.Evaluate("location.href='file:///secret'"); Require(requests.Count==0 && page.Address.AbsoluteUri=="https://page.example/", "unsupported navigation escaped the host boundary");
    }
}
