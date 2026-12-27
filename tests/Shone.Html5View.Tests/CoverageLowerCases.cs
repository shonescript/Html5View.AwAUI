using AwAUI;
using AwAUI.Text.Testing;
using System.Text;

namespace Shone.Html5;

internal static partial class Program
{
    // Lower-numbered inventory items are kept separate from the later coverage
    // files so their legacy IDs can be registered without changing shared setup.
    private static void CoverageLower()
    {
        Case("H-0052", FetchFailureKeepsTlsDetails);
        Case("H-0053", OptionalFetchFailureKeepsCurrentDocument);
        Case("H-0054", HostCanRejectLoopbackBeforeTransport);
        Case("H-0055", WebpMarkupAndDataImage);
        Case("H-0056", TrustedRasterBytesAndImageBudget);
        Case("H-0057", DynamicLazyHtmlServedRaster);
        Case("H-0058", RasterHttpAndDecodeFailuresStayImages);
        Case("H-0059", ImageResponseMediaTypeIsChecked);
        Case("H-0060", RedirectedStylesheetAndBaseResolveAssets);
        Case("H-0061", InitialAssetFailuresKeepResolvedTargets);
        Case("H-0062", CrossOriginImagesUseHostTransport);
        Case("H-0063", EmbeddedPngAndSvgImagesLoadDynamically);
        Case("H-0064", DirectImageNavigationUsesNavigationBoundary);
        Case("H-0065", EmbeddedRasterDoesNotEnableDataNavigation);
        Case("H-0066", NavigationHtmlUsesInertAssetPipeline);
        Case("H-0067", FragmentHistoryTruncatesAndRestoresScroll);
        Case("H-0068", FormSubmissionEncodesTreeOrder);
        Case("H-0069", InlineModuleUpdatesListAfterFormInteraction);
        Case("H-0070", SupersededAndDetachedNavigationCannotPublish);
    }

    private static void CompleteLower(HtmlDocument page, HtmlHostRequestToken token,
        byte[] body, string? contentType = null, int status = 200, Uri? finalUrl = null)
    {
        HtmlHostHeader[] headers = contentType is null ? [] : [new("content-type", contentType)];
        Require(page.CompleteHostRequest(token, new HtmlHostResponse(status, headers, body, finalUrl)),
            "host response was rejected");
        page.AdvanceFrame(16);
    }

    private static void FetchFailureKeepsTlsDetails()
    {
        using var page = HtmlDocument.ParseTrusted("<output id=log></output><script>fetch('/secure').catch(e=>document.getElementById('log').textContent=e.message)</script>");
        page.Address = new Uri("https://page.example/index");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(), new Size(280, 80));
        Require(requests.Count == 1, "TLS probe did not reach the configured host");
        const string details = "TLS handshake failed: inner certificate alert 42";
        Require(page.FailHostRequest(requests[0], details), "host failure was not accepted");
        page.AdvanceFrame(16);
        Require(page.GetText("log").Contains(details, StringComparison.Ordinal),
            "script rejection dropped the host's inner TLS failure details");
        Require(page.Address?.AbsoluteUri == "https://page.example/index", "failed optional fetch changed the document address");
    }

    private static void OptionalFetchFailureKeepsCurrentDocument()
    {
        using var page = HtmlDocument.ParseTrusted("<main id=main>navigation-ready</main><script>fetch('/optional').catch(()=>{})</script>");
        page.Address = new Uri("https://page.example/current");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(), new Size(280, 80));
        Require(requests.Count == 1 && page.GetText("main") == "navigation-ready", "optional fetch replaced the current document");
        Require(page.FailHostRequest(requests[0], "response budget exceeded"), "optional request failure was not accepted");
        page.AdvanceFrame(16);
        Require(page.GetText("main") == "navigation-ready" && page.Address?.AbsoluteUri == "https://page.example/current",
            "optional remote failure replaced navigation status or content");
    }

    private static void HostCanRejectLoopbackBeforeTransport()
    {
        using var page = HtmlDocument.ParseTrusted("<p>host policy</p>");
        bool refused = false;
        page.SetRequestHandler(token =>
        {
            if (Uri.TryCreate(token.Request.Target, UriKind.Absolute, out var address) && address.IsLoopback)
                refused = page.CancelHostRequest(token);
        });
        var request = page.BeginHostRequest("GET", "http://127.0.0.1:9001/private");
        Require(refused && request.Cancellation.IsCancellationRequested,
            "host could not refuse a loopback request before transport");
    }

    private static void WebpMarkupAndDataImage()
    {
        // A compact lossless 1x1 WebP generated for this test fixture.
        const string webp = "UklGRhoAAABXRUJQVlA4TA0AAAAvAAAAAIGI6H8g+h8RAA==";
        using var page = HtmlDocument.ParseTrusted($"<img id=remote src='/pixel.webp'><img id=embedded src='data:image/webp;base64,{webp}'>");
        page.Address = new Uri("https://page.example/index");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(), new Size(260, 100));
        Require(requests.Count == 1 && requests[0].Request.Target == "https://page.example/pixel.webp",
            "markup WebP was not routed through the host");
        CompleteLower(page, requests[0], Convert.FromBase64String(webp), "image/webp");
        var remote = page.GetBoundingClientRect("remote");
        var embedded = page.GetBoundingClientRect("embedded");
        Require(remote.Width == 1 && embedded.Width == 1,
            $"WebP markup response and embedded data URL did not decode ({remote}/{embedded}, bytes={Convert.FromBase64String(webp).Length})");
        page.SetAttribute("embedded", "src", "data:image/png;base64," + Convert.ToBase64String(PngFixture(2, 1)));
        Require(page.GetBoundingClientRect("embedded").Width == 2, "dynamic embedded raster replacement did not update dimensions");
    }

    private static void TrustedRasterBytesAndImageBudget()
    {
        using var page = HtmlDocument.ParseTrusted("<img id=ok src='/without-type.png'><img id=too-wide src='/wide.png'>");
        page.Address = new Uri("https://page.example/index");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(), new Size(280, 100));
        Require(requests.Count == 2, "trusted raster requests were not admitted");
        CompleteLower(page, requests.Single(r => r.Request.Target.EndsWith("without-type.png", StringComparison.Ordinal)), PngFixture(8192, 1));
        CompleteLower(page, requests.Single(r => r.Request.Target.EndsWith("wide.png", StringComparison.Ordinal)), PngFixture(8193, 1));
        var accepted = page.GetBoundingClientRect("ok");
        var rejected = page.GetBoundingClientRect("too-wide");
        Require(accepted.Width == 8192 && rejected.Width == 0,
            $"raster byte sniffing or decoded-dimension budget failed ({accepted}/{rejected})");
        page.SetAttribute("ok", "src", "data:image/png;base64," + Convert.ToBase64String(PngFixture(3, 1)));
        Require(page.GetBoundingClientRect("ok").Width == 3, "image replacement did not release and reuse its budget");

        // Each image is within the 8 MP limit. Three fill the 24 MP page
        // budget exactly, so the fourth fails on cumulative pixels alone.
        using var budgetPage = HtmlDocument.ParseTrusted("""
            <img id=a src='/a.png'><img id=b src='/b.png'><img id=c src='/c.png'><img id=extra src='/extra.png'>
            """);
        budgetPage.Address = new Uri("https://page.example/index");
        List<HtmlHostRequestToken> budgetRequests = [];
        budgetPage.SetRequestHandler(budgetRequests.Add);
        budgetPage.Layout(new TestTextEngine(), new Size(320, 120));
        byte[] largeRaster = PngFixture(4000, 2000);
        foreach (var id in new[] { "a", "b", "c", "extra" })
        {
            var request = budgetRequests.Single(r => r.Request.Target == $"https://page.example/{id}.png");
            CompleteLower(budgetPage, request, id == "extra" ? PngFixture(1, 1) : largeRaster, "image/png");
            Require(budgetPage.GetBoundingClientRect(id).Width == (id == "extra" ? 0 : 4000),
                "unexpected cumulative page pixel budget result for " + id);
        }
    }

    private static void DynamicLazyHtmlServedRaster()
    {
        using var page = HtmlDocument.ParseTrusted("<div style='height:1400px'></div><img id=late loading=lazy src='/late.png'>");
        page.Address = new Uri("https://page.example/index");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(), new Size(280, 100));
        Require(requests.Count == 0, "offscreen lazy image was requested before promotion");
        page.ScrollTo(1300);
        page.AdvanceFrame(16);
        Require(requests.Count == 1, "scrolling did not promote the lazy image");
        CompleteLower(page, requests[0], PngFixture(2, 3), "image/png; charset=utf-8");
        Require(page.GetBoundingClientRect("late").Width == 2 && page.GetBoundingClientRect("late").Height == 3,
            "trusted lazy raster bytes served under an HTML media type did not decode");
        page.SetAttribute("late", "src", "data:image/png;base64," + Convert.ToBase64String(PngFixture(4, 1)));
        page.AdvanceFrame(16);
        Require(page.GetBoundingClientRect("late").Width == 4, "dynamic lazy image replacement did not reflow");
    }

    private static void RasterHttpAndDecodeFailuresStayImages()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <link id=sheet rel=stylesheet href='/theme.css'><div id=box></div>
            <img id=missing src='/missing.png'><img id=broken src='/broken.png'>
            <output id=events></output><script>
            for(const id of ['missing','broken']) document.getElementById(id).onerror=()=>events.textContent+=id+'/';
            </script>
            """);
        page.Address = new Uri("https://page.example/index");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(), new Size(280, 100));
        Require(requests.Count == 3, "stylesheet and image requests were not independent");
        var sheet = requests.Single(r => r.Request.Target.EndsWith("theme.css", StringComparison.Ordinal));
        var missing = requests.Single(r => r.Request.Target.EndsWith("missing.png", StringComparison.Ordinal));
        var broken = requests.Single(r => r.Request.Target.EndsWith("broken.png", StringComparison.Ordinal));
        CompleteLower(page, sheet, Encoding.UTF8.GetBytes("#box{width:31px}"), "text/css; charset=utf-8");
        CompleteLower(page, missing, [], "image/png", status: 404);
        CompleteLower(page, broken, PngFixture(2, 2)[..38], "image/png");
        page.AdvanceFrame(16);
        Require(page.GetBoundingClientRect("box").Width == 31 && page.GetBoundingClientRect("missing").Width == 0 &&
            page.GetBoundingClientRect("broken").Width == 0, "failed or partial image data affected CSS or image layout");
        Require(page.GetText("events").Contains("missing/", StringComparison.Ordinal) &&
            page.GetText("events").Contains("broken/", StringComparison.Ordinal), "image failure events were not reported");
    }

    private static void ImageResponseMediaTypeIsChecked()
    {
        using var page = HtmlDocument.ParseTrusted("<img id=photo src='/photo.png'><img id=generic src='/generic.png'>");
        page.Address = new Uri("https://page.example/index");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(), new Size(240, 80));
        Require(requests.Count == 2, "initial image requests missing");
        var photo = requests.Single(r => r.Request.Target == "https://page.example/photo.png");
        var generic = requests.Single(r => r.Request.Target == "https://page.example/generic.png");
        CompleteLower(page, generic, PngFixture(2, 1), "text/html");
        Require(page.GetBoundingClientRect("generic").Width == 2, "trusted raster signature fallback failed");
        CompleteLower(page, photo, PngFixture(2, 1), "image/jpeg");
        Require(page.GetBoundingClientRect("photo").Width == 0,
            "a JPEG response accepted PNG bytes");
        page.SetAttribute("photo", "src", "/replacement.png");
        page.AdvanceFrame(16);
        Require(requests.Count == 3, "dynamic image address change was not requested");
        CompleteLower(page, requests[2], PngFixture(2, 1), "image/png");
        Require(page.GetBoundingClientRect("photo").Width == 2, "valid image media type did not permit raster decoding");
        page.SetAttribute("photo", "src", "/stale.png");
        page.AdvanceFrame(16);
        Require(requests.Count == 4, "stale-generation probe request missing");
        Require(page.CompleteHostRequest(requests[3], new HtmlHostResponse(200,
            [new("content-type", "image/png")], PngFixture(9, 1))), "queued stale image response was rejected");
        page.SetAttribute("photo", "src", "/latest.png");
        page.AdvanceFrame(16);
        Require(requests.Count == 5, "latest image generation did not start");
        CompleteLower(page, requests[4], PngFixture(3, 1), "image/png");
        Require(page.GetBoundingClientRect("photo").Width == 3, "stale image completion published after its source changed");
    }

    private static void RedirectedStylesheetAndBaseResolveAssets()
    {
        using var page = HtmlDocument.Parse("""
            <base href='https://page.example/assets/'><link rel=stylesheet href='css/main.css'>
            <div id=box></div><img id=photo src='img/base.png'>
            """);
        page.Address = new Uri("https://page.example/index");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(), new Size(280, 100));
        var sheet = requests.Single(r => r.Request.Target.EndsWith("css/main.css", StringComparison.Ordinal));
        Require(requests.Any(r => r.Request.Target == "https://page.example/assets/img/base.png"),
            "base URL was not applied to the markup raster");
        CompleteLower(page, sheet, Encoding.UTF8.GetBytes("@charset \"utf-8\"; #box{width:23px;background-image:url('../img/theme.png')}"),
            "text/css; charset=utf-8", finalUrl: new Uri("https://cdn.example/theme/css/main.css"));
        Require(requests.Any(r => r.Request.Target == "https://cdn.example/theme/img/theme.png"),
            "stylesheet asset URL ignored the final redirected stylesheet address");
        page.SetAttribute("photo", "src", "https://cdn.example/new.png");
        page.AdvanceFrame(16);
        Require(requests.Any(r => r.Request.Target == "https://cdn.example/new.png"),
            "dynamic raster source did not use its absolute target");
    }

    private static void InitialAssetFailuresKeepResolvedTargets()
    {
        using var page = HtmlDocument.ParseTrusted("<link id=sheet rel=stylesheet href='/first.css'><img id=photo src='/first.png'><output id=errors></output><script>const errors=document.getElementById('errors');document.getElementById('sheet').onerror=()=>errors.textContent+='css/';document.getElementById('photo').onerror=()=>errors.textContent+='image/'</script>");
        page.Address = new Uri("https://page.example/docs/start");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(), new Size(280, 100));
        Require(requests.Count == 2 && requests.Any(r => r.Request.Target == "https://page.example/first.css") &&
            requests.Any(r => r.Request.Target == "https://page.example/first.png"), "initial failures lost their resolved addresses");
        foreach (var request in requests) CompleteLower(page, request, [], request.Request.Target.EndsWith("css", StringComparison.Ordinal) ? "text/css" : "image/png", 503);
        page.AdvanceFrame(16);
        Require(page.GetText("errors").Contains("css/", StringComparison.Ordinal) &&
            page.GetText("errors").Contains("image/", StringComparison.Ordinal), "asset failure categories were not observable on their elements");
    }

    private static void CrossOriginImagesUseHostTransport()
    {
        using var page = HtmlDocument.ParseTrusted("<img id=photo src='https://cdn.example/first.png'>");
        page.Address = new Uri("https://page.example/index");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(), new Size(240, 80));
        Require(requests.Count == 1 && requests[0].Request.Target == "https://cdn.example/first.png",
            "trusted cross-origin image was not delegated to host transport");
        CompleteLower(page, requests[0], PngFixture(2, 1), "image/png", finalUrl: new Uri("https://cdn.example/final.png"));
        Require(page.GetBoundingClientRect("photo").Width == 2, "cross-origin raster did not decode after host response");
        page.SetAttribute("photo", "src", "https://other.example/next.png");
        page.AdvanceFrame(16);
        Require(requests.Count == 2 && requests[1].Request.Target == "https://other.example/next.png",
            "dynamic cross-origin image did not use host transport");
    }

    private static void EmbeddedPngAndSvgImagesLoadDynamically()
    {
        string png = Convert.ToBase64String(PngFixture(2, 1));
        string svg = Convert.ToBase64String(Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg' width='5' height='3'><rect width='5' height='3'/></svg>"));
        using var page = HtmlDocument.ParseTrusted($"<img id=png src='data:image/png;base64,{png}'><img id=vector src='data:image/svg+xml;base64,{svg}'>");
        page.Layout(new TestTextEngine(), new Size(260, 100));
        Require(page.GetBoundingClientRect("png").Width == 2 && page.GetBoundingClientRect("vector").Width == 5,
            "embedded PNG or SVG did not decode during initial document load");
        page.SetAttribute("png", "src", "data:image/png;base64," + Convert.ToBase64String(PngFixture(4, 2)));
        page.SetAttribute("vector", "src", "data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' width='7' height='4'/%3E");
        Require(page.GetBoundingClientRect("png").Width == 4 && page.GetBoundingClientRect("vector").Width == 7,
            "embedded raster or vector source mutation did not update layout");
    }

    private static void DirectImageNavigationUsesNavigationBoundary()
    {
        using var page = HtmlDocument.ParseTrusted("<p>image navigation</p>");
        page.Address = new Uri("https://page.example/index");
        List<HtmlHostRequestToken> assetRequests = [];
        List<HtmlNavigationRequest> navigations = [];
        page.SetRequestHandler(assetRequests.Add);
        page.NavigationRequested += navigations.Add;
        page.Layout(new TestTextEngine(), new Size(240, 80));
        page.Evaluate("location.href='https://cdn.example/photo.png'");
        Require(navigations.Count == 1 && navigations[0].Address.AbsoluteUri == "https://cdn.example/photo.png" && assetRequests.Count == 0,
            "direct image navigation crossed the navigation boundary as an implicit asset refetch");
    }

    private static void EmbeddedRasterDoesNotEnableDataNavigation()
    {
        string png = Convert.ToBase64String(PngFixture(2, 1));
        using var page = HtmlDocument.ParseTrusted($"<img id=photo src='data:image/png;base64,{png}'>");
        page.Address = new Uri("https://page.example/index");
        List<HtmlNavigationRequest> navigations = [];
        page.NavigationRequested += navigations.Add;
        page.Layout(new TestTextEngine(), new Size(240, 80));
        Require(page.GetBoundingClientRect("photo").Width == 2, "embedded raster did not load");
        page.Evaluate("location.href='data:image/png;base64," + png + "'");
        Require(navigations.Count == 0 && page.Address?.AbsoluteUri == "https://page.example/index",
            "an embedded raster unexpectedly enabled data-URL document navigation");
    }

    private static void NavigationHtmlUsesInertAssetPipeline()
    {
        using var page = HtmlDocument.ParseTrusted("<a id=go href='/app'>open</a>");
        page.Address = new Uri("https://page.example/start");
        HtmlNavigationRequest? request = null;
        page.NavigationRequested += value => request = value;
        page.Layout(new TestTextEngine(), new Size(260, 100));
        page.Evaluate("location.href='/app'");
        Require(request is { Method: "GET" } && request.Address.AbsoluteUri == "https://page.example/app",
            "application navigation request was not resolved");
        const string html = "<main id=app>application-ready</main><script>document.getElementById('app').textContent='ran'</script>";
        Require(page.CompleteNavigation(request!, html), "approved HTML response was rejected");
        page.AdvanceFrame(16);
        using var next = page.TakeNavigation() ?? throw new InvalidOperationException("navigation HTML was not committed");
        next.Layout(new TestTextEngine(), new Size(260, 100));
        Require(next.Address?.AbsoluteUri == "https://page.example/app" && next.GetText("app") == "application-ready",
            "navigation HTML lost its address or ran scripts outside the trusted path");
    }

    private static void FragmentHistoryTruncatesAndRestoresScroll()
    {
        using var page = HtmlDocument.ParseTrusted("<style>body{margin:0}.row{height:40px}</style>" +
            string.Concat(Enumerable.Range(0, 16).Select(i => $"<div class=row id=r{i}></div>")));
        page.Layout(new TestTextEngine(), new Size(240, 80));
        page.ScrollTo(80);
        Require(page.NavigateFragment("#first") && page.HistoryLength == 2, "first fragment did not append history");
        page.ScrollTo(120);
        Require(page.NavigateFragment("#second") && page.HistoryLength == 3, "second fragment did not append history");
        Require(page.Back() && page.LocationHash == "#first", "back did not restore the previous fragment");
        float restored = page.ScrollY;
        Require(restored == 120, $"fragment back did not restore its stored scroll position {restored}");
        Require(page.NavigateFragment("#third") && page.HistoryLength == 3 && !page.CanGoForward,
            "new fragment did not truncate the forward history branch");
        Require(!page.Forward(), "truncated forward entry remained reachable");
    }

    private static void FormSubmissionEncodesTreeOrder()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <form id=get action='/search' method=get><input name=first value='a b'><input name=omit disabled value=x>
              <input type=checkbox name=flag checked><button name=send value=yes>go</button></form>
            <form id=post action='/save' method=post><input name=second value='c+d'><button name=commit value=ok>save</button></form>
            <output id=probe></output><script>
              const first=document.forms[0];
              probe.textContent=[typeof document.getElementById,typeof document.querySelector,typeof HTMLFormElement,
                typeof HTMLFormElement.prototype.requestSubmit,typeof first.requestSubmit,typeof first.addEventListener].join('|');
            </script>
            """);
        page.Address = new Uri("https://page.example/index");
        List<HtmlNavigationRequest> requests = [];
        page.NavigationRequested += requests.Add;
        page.Layout(new TestTextEngine(), new Size(320, 160));
        Require(page.GetText("probe") == "function|function|function|function|function|function",
            "form APIs were not visible on their expected prototypes: " + page.GetText("probe"));
        page.Evaluate("document.querySelector('#get').requestSubmit(document.querySelector('#get button'))");
        Require(requests.Count == 1 && requests[0].Method == "GET" &&
            requests[0].Address.AbsoluteUri.Contains("first=a+b", StringComparison.Ordinal) &&
            requests[0].Address.AbsoluteUri.Contains("flag=on", StringComparison.Ordinal) &&
            requests[0].Address.AbsoluteUri.Contains("send=yes", StringComparison.Ordinal) &&
            !requests[0].Address.AbsoluteUri.Contains("omit", StringComparison.Ordinal),
            "GET submission did not preserve successful-control order and encoding");
        page.Evaluate("document.querySelector('#post').requestSubmit(document.querySelector('#post button'))");
        Require(requests.Count == 2 && requests[1].Method == "POST" && requests[1].Address.AbsoluteUri == "https://page.example/save" &&
            requests[1].Body == "second=c%2Bd&commit=ok", "POST submission body or tree order was wrong");
    }

    private static void InlineModuleUpdatesListAfterFormInteraction()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <form id=form><input id=name name=name value=Alpha><button id=add type=button>Add</button></form>
            <ul id=list></ul>
            <script type=module>
              const list=document.getElementById('list');
              const add=document.getElementById('add');
              document.addEventListener('click',event=>{
                if(event.target!==add)return;
                const item=document.createElement('li');item.textContent=document.getElementById('name').value;list.appendChild(item);
              });
            </script>
            """, true);
        page.Layout(new TestTextEngine(), new Size(320, 160));
        var add = page.GetBoundingClientRect("add");
        page.Click(new Point(add.Left + 12, add.Top + 12));
        Require(page.GetText("list") == "Alpha", "inline module did not update the list from form interaction");
        page.SetAttribute("name", "value", "Beta");
        page.Click(new Point(add.Left + 12, add.Top + 12));
        Require(page.GetText("list") == "AlphaBeta", "subsequent module interaction did not append updated form data");
    }

    private static void SupersededAndDetachedNavigationCannotPublish()
    {
        using var page = HtmlDocument.ParseTrusted("<output id=out></output>");
        page.Address = new Uri("https://page.example/start");
        List<HtmlNavigationRequest> requests = [];
        page.NavigationRequested += requests.Add;
        page.Layout(new TestTextEngine(), new Size(240, 80));
        page.Evaluate("location.href='/first';location.href='/second'");
        Require(requests.Count == 2 && !page.CompleteNavigation(requests[0], "<p id=out>stale</p>"),
            "superseded navigation response was accepted");
        Require(page.CompleteNavigation(requests[1], "<p id=out>current</p>"), "current navigation response was rejected");
        page.Detach();
        Require(page.TakeNavigation() == null, "detached page retained a queued navigation response");
        Require(!page.CompleteNavigation(requests[1], "<p>late</p>"), "consumed navigation token was reused");
    }
}
