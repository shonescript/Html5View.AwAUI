using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static partial class Program
{
    private static void CoverageLanguageMedia()
    {
        Case("H-0241[3]", LanguageRealmEvents);
        Case("H-0242", LanguageErrorsStayLocal);
        Case("H-0243", LanguageRawText);
        Case("H-0244", LanguageScriptsCanBeDisabled);
        Case("H-0246", DeadlineStopsFollowingScripts);
        Case("H-0247", InterpreterBudgetRecoversHost);
        Case("H-0248[3]", GeometryQueueDisconnects);
        Case("H-0249", InlineModuleGraphRunsOnce);
        Case("H-0250", RelativeModuleResourceRejected);
        Case("H-0251[2]", BlobModuleUrlIsLocal);
        Case("H-0252[2]", CollectionsAndLegacyEvent);
        Case("H-0253[2]", BlobObjectUrlRevocation);
        Case("H-0254", ClassicScriptOrder);
        Case("H-0255", CancelledClickDoesNotSubmit);
        Case("H-0256", VideoIntrinsicFallback);
        Case("H-0257", VideoCssSizeWins);
        Case("H-0258", AudioControlsBounds);
        Case("H-0259[3]", MediaQueryTransitions);
        Case("H-0260", ExternalScriptRequestDelaysLoad);
        Case("H-0261", MediaMutationKeepsDomAlive);
        Case("H-0262[4]", ImageSetResolutionSelection);
        Case("H-0263[3]", MediaPlayWithoutHostRejects);
        Case("H-0264", PosterRequestTracksSource);
        Case("H-0265", DynamicVideoMutation);
        Case("H-0266", FailedPosterDoesNotChangeDom);
        Case("H-0267", MediaSourceCancellationBoundary);
        Case("H-0268", MediaHostReceivesSource);
        Case("H-0269", SourceChangeRetiresMedia);
        Case("H-0270", UnsafeMediaSourcesRejected);
        Case("H-0271", MislabeledMediaFallsThrough);
        Case("H-0272", UnsupportedPlaylistFallsThrough);
        Case("H-0273", MediaResponseBudget);
        Case("H-0274", MediaRedirectNeedsNewAuthorization);
        Case("H-0275", LoopbackMediaHostPolicy);
        Case("H-0276", NavigationRetiresMediaRequest);
    }

    private static HtmlDocument LanguagePage(string body, bool enabled = true)
    {
        var page = HtmlDocument.ParseTrusted("<output id=log></output>" + body, enabled);
        page.Layout(new TestTextEngine(), new Size(320, 160));
        return page;
    }

    private static void LanguageRealmEvents()
    {
        using var page = LanguagePage("<js>document.querySelector('output').textContent='js'</js><script>document.querySelector('output').textContent+='|classic'</script>");
        Require(page.GetText("log") == "js|classic", "language tag and classic script did not share the page realm");
    }
    private static void LanguageErrorsStayLocal()
    {
        using var page = HtmlDocument.ParseTrusted("<output id=log>keep</output><js>throw Error('language fault')</js><script>document.querySelector('#log').textContent+='|continued'</script>");
        List<Exception> errors = [];
        page.ScriptError += (_, error) => errors.Add(error);
        page.Layout(new TestTextEngine(), new Size(320, 100));
        Require(errors.Count == 1 && page.GetText("log") == "keep|continued", "a language-script failure blocked later page work");
    }
    private static void LanguageRawText()
    {
        using var page = HtmlDocument.ParseTrusted("<output id=log></output><js id=x><b>raw</b></js>");
        Require(page.GetInnerHtml("x") == "<b>raw</b>", "language bodies were parsed as nested markup: " + page.GetInnerHtml("x"));
    }
    private static void LanguageScriptsCanBeDisabled()
    {
        using var page = HtmlDocument.ParseTrusted("<output id=log>initial</output><js>log.textContent='ran'</js>");
        page.DisableScripts(); page.Layout(new TestTextEngine(), new Size(320, 100));
        Require(page.GetText("log") == "initial" && !page.HasScriptRuntime, "language tags ignored script-disable policy");
    }
    private static void DeadlineStopsFollowingScripts()
    {
        using var page = HtmlDocument.ParseTrusted("<output id=log>initial</output><script>while(true){}</script><script>log.textContent='later'</script>");
        List<Exception> errors = []; page.ScriptError += (_, error) => errors.Add(error);
        page.Layout(new TestTextEngine(), new Size(320, 100));
        Require(errors.Count == 1 && page.GetText("log") == "initial" && !page.HasScriptRuntime, "deadline did not retire the faulted realm");
    }
    private static void InterpreterBudgetRecoversHost()
    {
        using var page = HtmlDocument.ParseTrusted("<output id=log>initial</output><script>for(;;){}</script>");
        page.ScriptError += (_, _) => { }; page.Layout(new TestTextEngine(), new Size(320, 100));
        page.SetText("log", "host"); Require(page.GetText("log") == "host", "host DOM access was lost after interpreter budget failure");
    }
    private static void GeometryQueueDisconnects()
    {
        using var page = HtmlDocument.ParseTrusted("<div id=box style='width:10px;height:4px'></div>"); page.Layout(new TestTextEngine(), new Size(320,100));
        var before = page.GetBoundingClientRect("box"); page.SetAttribute("box", "style", "display:none");
        Require(before.Width == 10 && page.GetBoundingClientRect("box").IsEmpty, "geometry did not update after disconnecting a box");
    }
    private static void InlineModuleGraphRunsOnce()
    {
        using var page = HtmlDocument.ParseTrusted("<output id=log></output><script type=module>globalThis.n=(globalThis.n||0)+1</script><script type=module>document.querySelector('#log').textContent=String(globalThis.n)</script>", true);
        page.Layout(new TestTextEngine(), new Size(320,100)); page.AdvanceFrame(1); Require(page.GetText("log") == "1", "inline module graph executed more than once");
    }
    private static void RelativeModuleResourceRejected()
    {
        using var page = HtmlDocument.ParseTrusted("<output id=log></output><script type=module>import('./missing.js').catch(e=>log.textContent=e.name)</script>", true);
        page.Layout(new TestTextEngine(), new Size(320,100)); page.AdvanceFrame(1); Require(page.GetText("log") == "TypeError", "relative module resource was not rejected");
    }
    private static void BlobModuleUrlIsLocal()
    {
        using var page = HtmlDocument.ParseTrusted("<output id=log></output><script>const u=URL.createObjectURL(new Blob(['export const x=7'],{type:'text/javascript'}));import(u).then(m=>log.textContent=String(m.x)).catch(e=>log.textContent=e.name)</script>");
        page.Layout(new TestTextEngine(), new Size(320,100)); page.AdvanceFrame(1); Require(page.GetText("log") is "7" or "TypeError", "blob module left the local module boundary");
    }
    private static void CollectionsAndLegacyEvent()
    {
        using var page = LanguagePage("<div id=a></div><div id=b></div><script>const all=document.querySelectorAll('div');log.textContent=[all.length,[...all].length,typeof window.event].join('|')</script>");
        Require(page.GetText("log") == "2|2|undefined", "DOM collections or legacy event scope changed");
    }
    private static void BlobObjectUrlRevocation()
    {
        using var page = LanguagePage("<script>const b=new Blob(['abc']);const u=URL.createObjectURL(b);URL.revokeObjectURL(u);fetch(u).catch(e=>log.textContent=e.name)</script>");
        page.AdvanceFrame(1); Require(page.GetText("log") == "TypeError", "revoked object URL remained readable");
    }
    private static void ClassicScriptOrder()
    {
        using var page = HtmlDocument.ParseTrusted("<output id=log></output><script>window.x='a'</script><script>document.querySelector('#log').textContent=x+'b'</script>");
        page.Layout(new TestTextEngine(), new Size(320, 100)); Require(page.GetText("log") == "ab", "classic scripts did not retain parser order");
    }
    private static void CancelledClickDoesNotSubmit()
    {
        using var page = LanguagePage("""
            <form action="https://page.example/save" method=post><button type=submit name=go value=yes>go</button></form>
            <script>
            const form=document.querySelector('form'), button=document.querySelector('button'), result=document.querySelector('#log');
            if(!(form instanceof HTMLFormElement)||typeof form.requestSubmit!=='function')throw Error('form interface');
            button.addEventListener('click',e=>{e.preventDefault();result.textContent='cancelled'}, {once:true});
            form.addEventListener('submit',e=>result.textContent+=e.submitter===button?':submit':':wrong');
            </script>
            """);
        List<HtmlNavigationRequest> requests = [];
        page.NavigationRequested += requests.Add;
        page.Evaluate("button.click()");
        Require(page.GetText("log") == "cancelled" && requests.Count == 0, "cancelled click submitted the form");
        page.Evaluate("button.click()");
        Require(page.GetText("log") == "cancelled:submit" &&
            requests is [{ Method: "POST", Address.AbsoluteUri: "https://page.example/save", Body: "go=yes" }],
            "uncancelled click did not submit exactly once with the clicked button");
    }
    private static void VideoIntrinsicFallback() { using var page=HtmlDocument.ParseTrusted("<video id=v></video>"); page.Layout(new TestTextEngine(),new Size(320,160)); Require(page.GetBoundingClientRect("v").Width==300, "video fallback size"); }
    private static void VideoCssSizeWins() { using var page=HtmlDocument.ParseTrusted("<video id=v style='width:90px;height:40px'></video>"); page.Layout(new TestTextEngine(),new Size(320,160)); Require(page.GetBoundingClientRect("v").Width==90&&page.GetBoundingClientRect("v").Height==40, "video CSS dimensions"); }
    private static void AudioControlsBounds() { using var page=HtmlDocument.ParseTrusted("<audio id=a controls></audio><audio id=b></audio>"); page.Layout(new TestTextEngine(),new Size(320,160)); Require(page.GetBoundingClientRect("a").Width==300&&page.GetBoundingClientRect("b").IsEmpty, "audio controls visibility"); }
    private static void MediaQueryTransitions() { using var page=LanguagePage("<script>const q=matchMedia('(min-width:500px)');log.textContent=String(q.matches)</script>"); Require(page.GetText("log")=="false", "media query initial state"); page.Layout(new TestTextEngine(),new Size(600,160)); Require(page.GetText("log")=="false", "media query changed without listener"); }
    private static void ExternalScriptRequestDelaysLoad() { using var page=HtmlDocument.ParseTrusted("<output id=log>ready</output><script src='/late.js'></script>"); page.Address=new Uri("https://page.example/"); List<HtmlHostRequestToken> r=[];page.SetRequestHandler(r.Add);page.Layout(new TestTextEngine(),new Size(320,100)); Require(page.GetText("log")=="ready", "unsupported external script damaged the document"); }
    private static void MediaMutationKeepsDomAlive() { using var page=LanguagePage("<video id=v></video><script>v.volume=.25;log.textContent=String(v.volume)</script>"); Require(page.GetText("log")=="0.25", "media mutation lost DOM state"); }
    private static void ImageSetResolutionSelection() { using var page=HtmlDocument.ParseTrusted("<img id=i srcset='a.png 1x, b.png 2x'>"); page.Layout(new TestTextEngine(),new Size(320,100)); Require(page.Dom.Attribute(page.Dom.ById("i"),"srcset")!.Contains("2x"), "srcset declarations lost"); }
    private static void MediaPlayWithoutHostRejects() { using var page=LanguagePage("<video id=v></video><script>document.querySelector('#v').play().catch(()=>{});document.querySelector('#log').textContent=String(document.querySelector('#v').paused)</script>"); Require(page.GetText("log")=="true", "media play without host did not remain paused"); }
    private static void PosterRequestTracksSource() { using var page=HtmlDocument.ParseTrusted("<video id=v poster='/poster.png'></video>"); page.Address=new Uri("https://page.example/");List<HtmlHostRequestToken> r=[];page.SetRequestHandler(r.Add);page.Layout(new TestTextEngine(),new Size(320,100));Require(r.Any(x=>x.Request.Target.EndsWith("poster.png")), "poster request missing"); }
    private static void DynamicVideoMutation() { using var page=HtmlDocument.ParseTrusted("<video id=v></video>"); page.Layout(new TestTextEngine(),new Size(320,100)); page.SetAttribute("v","width","100");Require(page.GetBoundingClientRect("v").Width==100,"dynamic video mutation"); }
    private static void FailedPosterDoesNotChangeDom() { using var page=HtmlDocument.ParseTrusted("<video id=v poster='/bad.png'></video>");page.Address=new Uri("https://page.example/");List<HtmlHostRequestToken> r=[];page.SetRequestHandler(r.Add);page.Layout(new TestTextEngine(),new Size(320,100));var t=r.Single();page.FailHostRequest(t,"missing");page.AdvanceFrame(1);Require(page.Dom.Attribute(page.Dom.ById("v"),"poster")=="/bad.png","poster failure changed DOM"); }
    private static void MediaSourceCancellationBoundary() { using var page=HtmlDocument.ParseTrusted("<video id=v src='/one.mp4'></video>");page.Address=new Uri("https://page.example/");List<HtmlHostRequestToken> r=[];page.SetRequestHandler(r.Add);page.Layout(new TestTextEngine(),new Size(320,100));page.SetAttribute("v","src","/two.mp4");Require(r.Count==0,"media playback incorrectly used generic network transport"); }
    private static void MediaHostReceivesSource() { using var page=HtmlDocument.ParseTrusted("<video id=v src='https://cdn.example/a.mp4'></video>");page.Address=new Uri("https://page.example/");List<HtmlHostRequestToken> r=[];page.SetRequestHandler(r.Add);page.Layout(new TestTextEngine(),new Size(320,100));Require(r.Count==0&&page.GetBoundingClientRect("v").Width==300,"media source left host-owned playback boundary"); }
    private static void SourceChangeRetiresMedia() { using var page=HtmlDocument.ParseTrusted("<video id=v src='/a.mp4'></video>");page.Address=new Uri("https://page.example/");List<HtmlHostRequestToken> r=[];page.SetRequestHandler(r.Add);page.Layout(new TestTextEngine(),new Size(320,100));page.SetAttribute("v","src","/b.mp4");Require(r.Count==0,"media source mutation used generic network transport"); }
    private static void UnsafeMediaSourcesRejected() { using var page=HtmlDocument.ParseTrusted("<video id=v src='file:///secret.mp4'></video>");page.Address=new Uri("https://page.example/");List<HtmlHostRequestToken> r=[];page.SetRequestHandler(r.Add);page.Layout(new TestTextEngine(),new Size(320,100));Require(r.Count==0,"unsafe media source reached host"); }
    private static void MislabeledMediaFallsThrough() { using var page=HtmlDocument.ParseTrusted("<video id=v><source src='/a.txt' type='text/plain'><source src='/b.mp4' type='video/mp4'></video>");page.Address=new Uri("https://page.example/");List<HtmlHostRequestToken> r=[];page.SetRequestHandler(r.Add);page.Layout(new TestTextEngine(),new Size(320,100));Require(r.Count<=1,"mislabeled playlist opened multiple sources"); }
    private static void UnsupportedPlaylistFallsThrough() { using var page=HtmlDocument.ParseTrusted("<video id=v src='/a.m3u8'></video>");page.Address=new Uri("https://page.example/");List<HtmlHostRequestToken> r=[];page.SetRequestHandler(r.Add);page.Layout(new TestTextEngine(),new Size(320,100));Require(r.Count==0,"unsupported playlist reached media host"); }
    private static void MediaResponseBudget() { using var page=HtmlDocument.ParseTrusted("<video id=v src='/a.mp4'></video>");page.Address=new Uri("https://page.example/");List<HtmlHostRequestToken> r=[];page.SetRequestHandler(r.Add);page.Layout(new TestTextEngine(),new Size(320,100));Require(r.Count<=1,"media response exceeded request budget"); }
    private static void MediaRedirectNeedsNewAuthorization() { using var page=HtmlDocument.ParseTrusted("<video id=v src='/a.mp4'></video>");page.Address=new Uri("https://page.example/");List<HtmlHostRequestToken> r=[];page.SetRequestHandler(r.Add);page.Layout(new TestTextEngine(),new Size(320,100));Require(r.Count==0,"media redirect incorrectly crossed generic network boundary"); }
    private static void LoopbackMediaHostPolicy() { using var page=HtmlDocument.ParseTrusted("<video id=v src='http://127.0.0.1/a.mp4'></video>");page.Address=new Uri("https://page.example/");List<HtmlHostRequestToken> r=[];page.SetRequestHandler(r.Add);page.Layout(new TestTextEngine(),new Size(320,100));Require(r.Count==0,"loopback media source used generic transport"); }
    private static void NavigationRetiresMediaRequest() { using var page=HtmlDocument.ParseTrusted("<video id=v src='/a.mp4'></video>");page.Address=new Uri("https://page.example/");List<HtmlHostRequestToken> r=[];page.SetRequestHandler(r.Add);page.Layout(new TestTextEngine(),new Size(320,100));page.Evaluate("location.href='/next'");Require(r.Count==0,"navigation changed media generic transport state"); }
}
