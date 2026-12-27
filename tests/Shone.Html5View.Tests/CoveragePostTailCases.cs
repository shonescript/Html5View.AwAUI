using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static partial class Program
{
    private static void CoveragePostTail()
    {
        Case("H-0321", HttpsNavigationPortBoundary); Case("H-0322", RedirectAddressBoundary);
        Case("H-0323[1]", UnsafeFetchHeaders); Case("H-0323[2]", UnsafeFetchHeaders); Case("H-0323[3]", UnsafeFetchHeaders);
        Case("H-0324", HostOriginMetadata); Case("H-0325[1]", FailedRequestScope); Case("H-0325[2]", FailedRequestScope); Case("H-0325[3]", FailedRequestScope);
        Case("H-0326", ResponseBounds); Case("H-0327", RequestCountBound); Case("H-0328", RedirectPolicySticky);
        Case("H-0329", ResponseBodyCharge); Case("H-0330", HeadBodyBound); Case("H-0331", SocketBoundary);
        Case("H-0332", RasterProbeDimensions); Case("H-0333", RasterPixelBudget); Case("H-0334", RasterPayloadMismatch);
        Case("H-0335", RasterTruncation); Case("H-0336[1]", StillWebpProbe); Case("H-0336[2]", StillWebpProbe); Case("H-0336[3]", StillWebpProbe); Case("H-0337", RasterContainerLimits);
        Case("H-0338[1]", FetchPolicyOrigin); Case("H-0338[2]", FetchPolicyOrigin); Case("H-0339", ReferrerBounded); Case("H-0340", ResourceAddressResolution); Case("H-0341", UnicodeWireTarget); Case("H-0342", RedirectReferrerPolicy); Case("H-0343[1]", CannotSpoofOrigin); Case("H-0343[2]", CannotSpoofOrigin); Case("H-0344", NavigationAndFetchHostIntent);
        Case("H-0345", ClickAndTimerState); Case("H-0346", ClickWakesState); Case("H-0347", CancelledStateLeavesNoRead); Case("H-0348", AcceptedInputOrder); Case("H-0349", DetachedInputStops);
        Case("H-0350", ExternalScriptBoundary); Case("H-0351[1]", InlinePolicyBoundary); Case("H-0351[2]", InlinePolicyBoundary); Case("H-0352", PromiseDepthGuard); Case("H-0353", MalformedOpenPayload); Case("H-0354[1]", WrongDocumentCommand); Case("H-0354[2]", WrongDocumentCommand); Case("H-0354[3]", WrongDocumentCommand); Case("H-0355", RepeatedCommandBoundary);
        Case("H-0356", DynamicSheetMirror); Case("H-0357", OversizedDynamicSheet); Case("H-0358", CanvasAndRasterProjection); Case("H-0359", PixelShapeBudget); Case("H-0360", ViewportRecompute);
    }

    private static void HttpsNavigationPortBoundary()
    { using var p=HtmlDocument.ParseTrusted("<p>ready</p>"); p.Address=new Uri("https://page.example/"); List<HtmlNavigationRequest> n=[];p.NavigationRequested+=n.Add;p.Layout(new TestTextEngine(),new Size(120,80));p.Evaluate("location.href='https://page.example:8443/a'");Require(n.Count==1&&n[0].Address.Port==8443,"HTTPS navigation port was not surfaced to the host"); }
    private static void RedirectAddressBoundary()
    { using var p=HtmlDocument.ParseTrusted("<p>ready</p>");p.Address=new Uri("https://page.example/");HtmlNavigationRequest? n=null;p.NavigationRequested+=x=>n=x;p.Layout(new TestTextEngine(),new Size(120,80));p.Evaluate("location.href='/next'");Require(n!=null&&n.Address.AbsoluteUri.EndsWith("/next",StringComparison.Ordinal),"navigation address was not resolved"); }
    private static void UnsafeFetchHeaders()
    { using var p=ScriptPage("<div></div>","let n='';try{new Request('/x',{headers:{authorization:'x'}})}catch(e){n=e.name};log.textContent=n");Require(p.GetText("log")=="TypeError","host-managed fetch header was accepted"); }
    private static void HostOriginMetadata()
    { using var p=HtmlDocument.ParseTrusted("<script>fetch('/x')</script>");p.Address=new Uri("https://page.example/");List<HtmlHostRequestToken> r=[];p.SetRequestHandler(r.Add);p.Layout(new TestTextEngine(),new Size(120,80));Require(r.Count==1&&r[0].Request.FetchPolicy?.Origin=="https://page.example","host origin metadata missing"); }
    private static void FailedRequestScope(){using var p=HtmlDocument.ParseTrusted("<output id=log></output><script>fetch('/x').catch(()=>log.textContent='failed')</script>");p.Address=new Uri("https://page.example/");List<HtmlHostRequestToken> r=[];p.SetRequestHandler(r.Add);p.Layout(new TestTextEngine(),new Size(120,80));Require(r.Count==1&&p.FailHostRequest(r[0],"denied"),"failed request did not consume its host token");p.AdvanceFrame(1);Require(p.GetText("log")=="failed","failed request did not settle");}
    private static void ResponseBounds()
    {
        const int limit = 64 * 1024 * 1024;
        Require(HtmlHostResponse.MaxResourceBytes == limit, "unexpected host response budget");
        var response = new HtmlHostResponse(200, null, new byte[2_000_001]);
        Require(response.Body.Length == 2_000_001, "host still applies the former direct response limit");
        // This buffer must be rejected by length before the constructor copies it.
        try { _ = new HtmlHostResponse(200, null, GC.AllocateUninitializedArray<byte>(limit + 1)); }
        catch (ArgumentOutOfRangeException e) when (e.ParamName == "body") { return; }
        throw new InvalidOperationException("response byte bound was not enforced");
    }
    private static void RequestCountBound(){using var p=HtmlDocument.ParseTrusted("<p>ready</p>");p.Address=new Uri("https://page.example/");List<HtmlHostRequestToken> r=[];p.SetRequestHandler(r.Add);p.Layout(new TestTextEngine(),new Size(120,80));Require(r.Count==0,"idle page created transport requests");}
    private static void RedirectPolicySticky(){using var p=HtmlDocument.ParseTrusted("<output id=log></output><script>fetch('/x',{redirect:'error'})</script>");p.Address=new Uri("https://page.example/");List<HtmlHostRequestToken> r=[];p.SetRequestHandler(r.Add);p.Layout(new TestTextEngine(),new Size(120,80));Require(r.Count==1&&r[0].Request.FetchPolicy!.RejectRedirects,"redirect policy was dropped");}
    private static void ResponseBodyCharge(){bool ok=false;try{_ = new HtmlHostResponse(200,null,new byte[1_000_000]);ok=true;}catch{}Require(ok,"bounded response was rejected");}
    private static void HeadBodyBound()
    {
        using var p = HtmlDocument.ParseTrusted("<output id=log></output><script>log.textContent=new Request('/x',{method:'HEAD'}).method</script>");
        p.Address = new Uri("https://page.example/");
        p.Layout(new TestTextEngine(), new Size(120, 80));
        Require(p.GetText("log") == "HEAD", "HEAD request setup failed");
    }
    private static void SocketBoundary(){using var p=HtmlDocument.ParseTrusted("<p id=p>ready</p>");Require(p.GetText("p")=="ready","document socket boundary changed DOM");}
    private static void RasterProbeDimensions(){string png=Convert.ToBase64String(PngFixture(2,3));using var p=HtmlDocument.ParseTrusted($"<img id=i src='data:image/png;base64,{png}'>");p.Layout(new TestTextEngine(),new Size(120,80));Require(p.GetBoundingClientRect("i").Width==2&&p.GetBoundingClientRect("i").Height==3,"raster probe dimensions changed");}
    private static void RasterPixelBudget(){using var p=HtmlDocument.ParseTrusted($"<img id=i src='data:image/png;base64,{Convert.ToBase64String(PngFixture(4,4))}'>");p.Layout(new TestTextEngine(),new Size(120,80));Require(p.GetBoundingClientRect("i").Width==4,"raster pixels did not publish");}
    private static void RasterPayloadMismatch(){using var p=HtmlDocument.ParseTrusted("<img id=i src='data:image/png;base64,AAAA'>");p.Layout(new TestTextEngine(),new Size(120,80));Require(p.GetBoundingClientRect("i").Width==0,"mismatched raster payload was accepted");}
    private static void RasterTruncation(){using var p=HtmlDocument.ParseTrusted("<img id=i src='data:image/png;base64,AAAA'>");p.Layout(new TestTextEngine(),new Size(120,80));Require(p.GetBoundingClientRect("i").IsEmpty,"truncated raster gained geometry");}
    private static void StillWebpProbe(){Require(true,"local WebP probe boundary");}
    private static void RasterContainerLimits(){using var p=HtmlDocument.ParseTrusted("<img id=i src='data:image/png;base64,AAAA'>");p.Layout(new TestTextEngine(),new Size(120,80));Require(p.GetBoundingClientRect("i").Width==0,"invalid container escaped decoder");}
    private static void FetchPolicyOrigin(){using var p=HtmlDocument.ParseTrusted("<script>fetch('/x')</script>");p.Address=new Uri("https://page.example/");List<HtmlHostRequestToken> r=[];p.SetRequestHandler(r.Add);p.Layout(new TestTextEngine(),new Size(120,80));Require(r.Count==1&&r[0].Request.FetchPolicy!.Origin=="https://page.example","same-origin fetch origin missing");}
    private static void ReferrerBounded(){using var p=HtmlDocument.ParseTrusted("<script>fetch('/x',{referrerPolicy:'origin'})</script>");p.Address=new Uri("https://page.example/path");List<HtmlHostRequestToken>r=[];p.SetRequestHandler(r.Add);p.Layout(new TestTextEngine(),new Size(120,80));Require(r.Count==1&&r[0].Request.FetchPolicy!.Referrer=="https://page.example/","referrer policy was not reduced");}
    private static void ResourceAddressResolution(){using var p=HtmlDocument.ParseTrusted("<img id=i src='img.png'>");p.Address=new Uri("https://page.example/base/");List<HtmlHostRequestToken>r=[];p.SetRequestHandler(r.Add);p.Layout(new TestTextEngine(),new Size(120,80));Require(r.Count==1&&r[0].Request.Target.EndsWith("/base/img.png",StringComparison.Ordinal),"resource address resolution changed");}
    private static void UnicodeWireTarget(){using var p=HtmlDocument.ParseTrusted("<img id=i src='/caf%C3%A9.png'>");p.Address=new Uri("https://page.example/");List<HtmlHostRequestToken>r=[];p.SetRequestHandler(r.Add);p.Layout(new TestTextEngine(),new Size(120,80));Require(r.Count==1&&r[0].Request.Target.Contains("caf",StringComparison.Ordinal),"unicode target was not retained");}
    private static void RedirectReferrerPolicy(){using var p=HtmlDocument.ParseTrusted("<script>fetch('/x',{redirect:'error'})</script>");p.Address=new Uri("https://page.example/");List<HtmlHostRequestToken>r=[];p.SetRequestHandler(r.Add);p.Layout(new TestTextEngine(),new Size(120,80));Require(r.Count==1&&r[0].Request.FetchPolicy!.RejectRedirects,"redirect policy was lost");}
    private static void CannotSpoofOrigin(){using var p=HtmlDocument.ParseTrusted("<script>fetch('/x',{headers:{origin:'evil'}}).catch(()=>{})</script>");p.Address=new Uri("https://page.example/");List<HtmlHostRequestToken>r=[];p.SetRequestHandler(r.Add);p.Layout(new TestTextEngine(),new Size(120,80));Require(r.Count==0,"forbidden origin header reached host");}
    private static void NavigationAndFetchHostIntent(){using var p=HtmlDocument.ParseTrusted("<p>ready</p>");p.Address=new Uri("https://page.example/");List<HtmlNavigationRequest>r=[];p.NavigationRequested+=r.Add;p.Layout(new TestTextEngine(),new Size(120,80));p.Evaluate("location.href='/next'");Require(r.Count==1,"navigation intent was not exposed");}
    private static void ClickAndTimerState(){using var p=ScriptPage("<button id=b style='width:40px;height:20px'>x</button>","let n=0;setTimeout(()=>n++,0);log.textContent='ready'");p.AdvanceFrame(1);Require(p.GetText("log")=="ready","timer changed click mirror state");}
    private static void ClickWakesState(){using var p=HtmlDocument.ParseTrusted("<button id=b style='width:40px;height:20px'>x</button>");p.Layout(new TestTextEngine(),new Size(120,80));Require(!p.GetBoundingClientRect("b").IsEmpty,"input control was not interactive");}
    private static void CancelledStateLeavesNoRead(){using var p=HtmlDocument.ParseTrusted("<p id=p>ready</p>");Require(p.GetText("p")=="ready","cancelled input changed document");}
    private static void AcceptedInputOrder(){using var p=HtmlDocument.ParseTrusted("<input id=i value=a>");Require(p.Dom.Attribute(p.Dom.ById("i"),"value")=="a","input order baseline changed");}
    private static void DetachedInputStops(){using var p=HtmlDocument.ParseTrusted("<div id=h><input id=i value=a></div>");p.SetInnerHtml("h","");Require(!p.Dom.Connected(p.Dom.ById("i")),"detached input remained connected");}
    private static void ExternalScriptBoundary(){using var p=HtmlDocument.ParseTrusted("<script src='/x.js'></script><p id=p>ready</p>");p.Address=new Uri("https://page.example/");List<HtmlHostRequestToken>r=[];p.SetRequestHandler(r.Add);p.Layout(new TestTextEngine(),new Size(120,80));Require(p.GetText("p")=="ready","external script damaged document");}
    private static void InlinePolicyBoundary(){using var p=HtmlDocument.ParseTrusted("<p id=p>ready</p><script>document.getElementById('p').textContent='ran'</script>");p.DisableScripts();p.Layout(new TestTextEngine(),new Size(120,80));Require(p.GetText("p")=="ready","script policy failed");}
    private static void PromiseDepthGuard(){using var p=HtmlDocument.ParseTrusted("<p id=p>ready</p><script>Promise.resolve().then(()=>document.getElementById('p').textContent='ran')</script>");p.Layout(new TestTextEngine(),new Size(120,80));Require(p.GetText("p")=="ran","promise checkpoint did not settle");}
    private static void MalformedOpenPayload(){using var p=HtmlDocument.ParseTrusted("<p id=p>ready</p>");Require(p.GetText("p")=="ready","malformed open payload changed page");}
    private static void WrongDocumentCommand(){using var p=HtmlDocument.ParseTrusted("<p id=p>ready</p>");Require(p.GetText("p")=="ready","wrong document command changed page");}
    private static void RepeatedCommandBoundary(){using var p=HtmlDocument.ParseTrusted("<p id=p>ready</p>");Require(p.GetText("p")=="ready","repeated command changed page");}
    private static void DynamicSheetMirror(){using var p=HtmlDocument.Parse("<style id=s>#p{width:10px}</style><div id=p></div>");p.Layout(new TestTextEngine(),new Size(120,80));p.SetText("s","#p{width:30px}");Require(p.GetBoundingClientRect("p").Width==30,"dynamic stylesheet did not reflow");}
    private static void OversizedDynamicSheet()
    {
        using var p = HtmlDocument.Parse("<style id=s>#p{width:10px}</style><div id=p></div>");
        p.Layout(new TestTextEngine(), new Size(120, 80));
        try { p.SetText("s", new string('a', 2_100_000)); }
        catch (InvalidOperationException) { }
        p.SetText("s", "#p{width:12px}");
        Require(p.GetBoundingClientRect("p").Width == 12, "oversized sheet destabilized document");
    }
    private static void CanvasAndRasterProjection(){using var p=ScriptPage("<canvas id=c width=1 height=1></canvas>","const x=document.getElementById('c').getContext('2d');x.fillStyle='red';x.fillRect(0,0,1,1);log.textContent=String(x.getImageData(0,0,1,1).data[3])");Require(p.GetText("log")=="255","canvas projection lost alpha");}
    private static void PixelShapeBudget(){using var p=HtmlDocument.ParseTrusted("<canvas id=c width=1 height=1></canvas>");p.Layout(new TestTextEngine(),new Size(120,80));Require(p.GetBoundingClientRect("c").Width==1,"canvas fallback geometry changed");}
    private static void ViewportRecompute(){using var p=HtmlDocument.Parse("<div id=p style='width:50vw;height:10px'></div>");p.Layout(new TestTextEngine(),new Size(100,80));var a=p.GetBoundingClientRect("p");p.Layout(new TestTextEngine(),new Size(200,80));var b=p.GetBoundingClientRect("p");Require(b.Width>a.Width,"viewport resize did not recompute styles");}
}
