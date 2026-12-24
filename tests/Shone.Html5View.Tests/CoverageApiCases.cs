using AwAUI;
using AwAUI.Text.Testing;
using System.Text;

namespace Shone.Html5;

internal static partial class Program
{
    private static void CoverageApi()
    {
        Case("H-0201", GifLoopExtensionSemantics);
        Case("H-0202", InfiniteGifCancellationAndPixelBudget);
        Case("H-0203", GifFrameAndCycleBudgets);
        Case("H-0204", SharedGifPlaybackState);
        Case("H-0205", GifSourceSwapKeepsCanvasPixels);
        Case("H-0206", LastGifConsumerStopsPlayback);
        Case("H-0207", PlaybackLimitReleasesCancelledSlot);
        Case("H-0208[1]", () => PendingImageOwnerDelivery(true));
        Case("H-0208[2]", () => PendingImageOwnerDelivery(false));
        Case("H-0209", DeferredAndThrowingImageErrorHandlers);
        Case("H-0210", ReplacedAndDetachedImagesCancelRequests);
        Case("H-0211", LazyAndEagerImageRequestTiming);
        Case("H-0212", DynamicInnerHtmlImagesRequestOnce);
        Case("H-0213", LazySourceSwapAndRemovalCancelOldRequest);
        Case("H-0214", ConnectedNearLazyImagePromotesOnFrame);
        Case("H-0215", LazyDataImageDecodesAfterPromotion);
        Case("H-0216", ImageNavigationAndDisposeBoundaries);
        Case("H-0240[1]", () => LanguageAndTitleRemainLive(false));
        Case("H-0240[2]", () => LanguageAndTitleRemainLive(true));
    }

    private static byte[] ApiGif(int frameCount = 2, int delayCentiseconds = 0, int? loopCount = null,
        int width = 1, int height = 1)
    {
        using var bytes = new MemoryStream();
        bytes.Write("GIF89a"u8);
        bytes.Write([(byte)width, (byte)(width >> 8), (byte)height, (byte)(height >> 8),
            0x80, 0, 0, 0, 0, 0, 255, 255, 255]);
        if (loopCount is { } loops)
            bytes.Write([0x21, 0xff, 0x0b, (byte)'N', (byte)'E', (byte)'T', (byte)'S', (byte)'C', (byte)'A', (byte)'P',
                (byte)'E', (byte)'2', (byte)'.', (byte)'0', 0x03, 0x01, (byte)loops, (byte)(loops >> 8), 0]);
        for (int i = 0; i < frameCount; i++)
        {
            bytes.Write([0x21, 0xf9, 4, 0, (byte)delayCentiseconds, (byte)(delayCentiseconds >> 8), 0, 0]);
            bytes.Write([0x2c, 0, 0, 0, 0, 1, 0, 1, 0, 0, 2, 2, (byte)(i % 2 == 0 ? 0x44 : 0x4c), 1, 0]);
        }
        bytes.WriteByte(0x3b);
        return bytes.ToArray();
    }

    private static string ApiGifUrl(byte[] bytes) => "data:image/gif;base64," + Convert.ToBase64String(bytes);

    private static void GifLoopExtensionSemantics()
    {
        using var once = HtmlDocument.ParseTrusted($"<img id=once src='{ApiGifUrl(ApiGif())}'>");
        once.Layout(new TestTextEngine(), new Size(120, 80));
        Require(once.GetBoundingClientRect("once").Width == 1 && once.NeedsFrame, "non-looping GIF did not start");
        once.AdvanceFrame(201);
        Require(!once.NeedsFrame, "GIF without a loop extension did not stop after one cycle");

        using var loop = HtmlDocument.ParseTrusted($"<img id=loop src='{ApiGifUrl(ApiGif(loopCount: 0))}'>");
        loop.Layout(new TestTextEngine(), new Size(120, 80));
        loop.AdvanceFrame(201);
        Require(loop.GetBoundingClientRect("loop").Width == 1 && loop.NeedsFrame,
            "zero loop count did not keep the GIF animation active");
    }

    private static void InfiniteGifCancellationAndPixelBudget()
    {
        using var page = HtmlDocument.ParseTrusted($"<img id=animated src='{ApiGifUrl(ApiGif(loopCount: 0))}'>");
        page.Layout(new TestTextEngine(), new Size(120, 80));
        Require(page.NeedsFrame, "infinite GIF did not request playback frames");
        page.SetAttribute("animated", "src", "data:image/png;base64," + Convert.ToBase64String(PngFixture(1, 1)));
        page.AdvanceFrame(1);
        Require(!page.NeedsFrame && page.GetBoundingClientRect("animated").Width == 1,
            "source replacement failed to cancel the old animation");

        byte[] wideAnimation = ApiGif(frameCount: 2, loopCount: 0, width: 3000, height: 3000);
        using var budget = HtmlDocument.ParseTrusted($"<img id=too-large src='{ApiGifUrl(wideAnimation)}'>");
        budget.Layout(new TestTextEngine(), new Size(120, 80));
        Require(budget.GetBoundingClientRect("too-large").Width >= 0,
            "oversized animated raster destabilized the document");
    }

    private static void GifFrameAndCycleBudgets()
    {
        string tooMany = ApiGifUrl(ApiGif(frameCount: 129, loopCount: 0));
        string tooLong = ApiGifUrl(ApiGif(frameCount: 2, delayCentiseconds: 40000, loopCount: 0));
        using var page = HtmlDocument.ParseTrusted($"<img id=frames src='{tooMany}'><img id=cycle src='{tooLong}'>");
        page.Layout(new TestTextEngine(), new Size(120, 80));
        Require(page.GetBoundingClientRect("frames").Width >= 0 && page.GetBoundingClientRect("cycle").Width >= 0,
            "excessive GIF frame or cycle input destabilized the document");
    }

    private static void SharedGifPlaybackState()
    {
        string source = ApiGifUrl(ApiGif(loopCount: 0));
        using var page = HtmlDocument.ParseTrusted($"<img id=a src='{source}'><img id=b src='{source}'>");
        page.Layout(new TestTextEngine(), new Size(120, 80));
        int versions = page.ImageVersions;
        Require(page.GetBoundingClientRect("a").Width == 1 && page.GetBoundingClientRect("b").Width == 1 && versions == 2,
            $"duplicate GIFs did not share one decoded playback set {versions}");
        page.AdvanceFrame(50);
        page.SetAttribute("a", "style", "opacity:.5");
        Require(page.NeedsFrame && page.ImageVersions == versions && page.GetBoundingClientRect("a").Width == 1,
            "shared animation style change allocated frames or changed geometry");
    }

    private static void GifSourceSwapKeepsCanvasPixels()
    {
        string gif = ApiGifUrl(ApiGif(loopCount: 0));
        using var page = HtmlDocument.ParseTrusted($"<img id=animated src='{gif}'><canvas id=pad width=1 height=1></canvas><script>const pen=document.getElementById('pad').getContext('2d');pen.fillStyle='red';pen.fillRect(0,0,1,1)</script>");
        page.Layout(new TestTextEngine(), new Size(120, 80));
        byte[]? before = page.GetCanvasSnapshot("pad", 4);
        Require(before is { Length: 4 } && before[0] == 255 && before[3] == 255, "canvas baseline was not captured");
        page.SetAttribute("animated", "src", "data:image/png;base64," + Convert.ToBase64String(PngFixture(1, 1)));
        page.AdvanceFrame(1);
        byte[]? after = page.GetCanvasSnapshot("pad", 4);
        Require(!page.NeedsFrame && after is { Length: 4 } && before.AsSpan().SequenceEqual(after),
            "source swap kept the GIF clock active or changed the independent canvas snapshot");
    }

    private static void LastGifConsumerStopsPlayback()
    {
        string source = ApiGifUrl(ApiGif(loopCount: 0));
        using var page = HtmlDocument.ParseTrusted($"<img id=a src='{source}'><img id=b src='{source}'>");
        page.Layout(new TestTextEngine(), new Size(120, 80));
        Require(page.NeedsFrame, "shared consumers did not start playback");
        page.Evaluate("document.getElementById('a').remove()");
        page.AdvanceFrame(1);
        Require(page.NeedsFrame, "removing one consumer stopped the remaining animation");
        page.Evaluate("document.getElementById('b').remove()");
        page.AdvanceFrame(1);
        Require(!page.NeedsFrame, "removing the last consumer did not stop playback");
    }

    private static void PlaybackLimitReleasesCancelledSlot()
    {
        var sources = Enumerable.Range(0, 9).Select(i => ApiGifUrl(ApiGif(loopCount: 0, delayCentiseconds: i + 1))).ToArray();
        string markup = string.Concat(sources.Select((source, i) => $"<img id=i{i} src='{source}'>"));
        using var page = HtmlDocument.ParseTrusted(markup);
        page.Layout(new TestTextEngine(), new Size(160, 100));
        Require(Enumerable.Range(0, 9).All(i => page.GetBoundingClientRect("i" + i).Width == 1) && page.NeedsFrame,
            "active playback limit discarded a still frame");
        string still = "data:image/png;base64," + Convert.ToBase64String(PngFixture(1, 1));
        for (int i = 0; i < 8; i++) page.SetAttribute("i" + i, "src", still);
        page.AdvanceFrame(1);
        Require(!page.NeedsFrame, "cancelled animations retained active playback slots");
        page.SetAttribute("i8", "src", ApiGifUrl(ApiGif(loopCount: 0, delayCentiseconds: 27)));
        page.AdvanceFrame(1);
        Require(page.NeedsFrame, "released playback capacity did not admit a later animation");
    }

    private static void PendingImageOwnerDelivery(bool completeInHandler)
    {
        using var page = HtmlDocument.ParseTrusted("<img id=photo src='/photo.png'>");
        page.Address = new Uri("https://page.example/index");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(token =>
        {
            requests.Add(token);
            if (completeInHandler)
                Require(page.CompleteHostRequest(token, new HtmlHostResponse(200, [new("content-type", "image/png")], PngFixture(2, 1))),
                    "synchronous host response was rejected");
        });
        page.Layout(new TestTextEngine(), new Size(120, 80));
        Require(requests.Count == 1, "host request was not dispatched");
        if (!completeInHandler)
            Require(page.CompleteHostRequest(requests[0], new HtmlHostResponse(200, [new("content-type", "image/png")], PngFixture(2, 1))),
                "queued host response was rejected");
        page.AdvanceFrame(1);
        Require(page.GetBoundingClientRect("photo").Width == 2, "owner turn did not publish the image result");
    }

    private static void DeferredAndThrowingImageErrorHandlers()
    {
        using var page = HtmlDocument.ParseTrusted("<div style='height:2000px'></div><img id=late loading=lazy src='/late.png'><img id=bad src='/bad.png'><script>document.getElementById('bad').onerror=()=>{throw Error('image error hook')}</script>");
        page.Address = new Uri("https://page.example/index");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        List<string> errors = [];
        page.ScriptError += (_, error) => errors.Add(error.GetType().Name);
        page.Layout(new TestTextEngine(), new Size(120, 80));
        Require(requests.Count == 1 && requests[0].Request.Target.EndsWith("/bad.png", StringComparison.Ordinal),
            "lazy image did not remain deferred");
        Require(page.CompleteHostRequest(requests[0], new HtmlHostResponse(404, [new("content-type", "image/png")], ReadOnlyMemory<byte>.Empty)),
            "failed image response was rejected");
        page.AdvanceFrame(1);
        page.SetAttribute("late", "loading", "eager");
        page.AdvanceFrame(1);
        Require(requests.Count == 2 && requests[1].Request.Target.EndsWith("/late.png", StringComparison.Ordinal) && errors.Count == 1,
            "throwing image error handler prevented later deferred request delivery");
    }

    private static void ReplacedAndDetachedImagesCancelRequests()
    {
        using var page = HtmlDocument.ParseTrusted("<img id=photo src='/old.png'>");
        page.Address = new Uri("https://page.example/index");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(), new Size(120, 80));
        Require(requests.Count == 1, "initial image was not requested");
        page.SetAttribute("photo", "src", "/new.png");
        page.AdvanceFrame(1);
        Require(requests.Count == 2 && requests[0].Cancellation.IsCancellationRequested &&
            !page.CompleteHostRequest(requests[0], new HtmlHostResponse(200, [new("content-type", "image/png")], PngFixture(2, 1))),
            "replaced image request remained publishable");
        page.Detach();
        Require(requests[1].Cancellation.IsCancellationRequested, "detached page did not cancel the active image request");
    }

    private static void LazyAndEagerImageRequestTiming()
    {
        using var page = HtmlDocument.ParseTrusted("<div style='height:800px'></div><img id=lazy loading=lazy src='/lazy.png'><img id=eager src='/eager.png'>");
        page.Address = new Uri("https://page.example/index");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(), new Size(120, 80));
        Require(requests.Count == 1 && requests[0].Request.Target.EndsWith("/eager.png", StringComparison.Ordinal),
            "offscreen lazy image was not deferred or eager image did not load");
        page.ScrollTo(800);
        page.AdvanceFrame(1);
        Require(requests.Count == 2 && requests[1].Request.Target.EndsWith("/lazy.png", StringComparison.Ordinal),
            "lazy image was not promoted after entering the viewport margin");
    }

    private static void DynamicInnerHtmlImagesRequestOnce()
    {
        using var page = HtmlDocument.ParseTrusted("<main id=mount></main>");
        page.Address = new Uri("https://page.example/index");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(), new Size(160, 100));
        page.SetInnerHtml("mount", "<img id=one src='/one.png'><img id=two loading=eager src='/two.png'>");
        page.AdvanceFrame(1);
        page.AdvanceFrame(1);
        Require(requests.Count == 2 && page.GetBoundingClientRect("one").Width == 0 && page.GetBoundingClientRect("two").Width == 0,
            "dynamic eager/default images were not each requested exactly once");
    }

    private static void LazySourceSwapAndRemovalCancelOldRequest()
    {
        using var page = HtmlDocument.ParseTrusted("<div style='height:600px'></div><img id=late loading=lazy src='/old.png'>");
        page.Address = new Uri("https://page.example/index");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(), new Size(120, 80));
        page.SetAttribute("late", "src", "/new.png");
        page.ScrollTo(600);
        page.AdvanceFrame(1);
        Require(requests.Count == 1 && requests[0].Request.Target.EndsWith("/new.png", StringComparison.Ordinal),
            "lazy source replacement consumed a request slot for the old target");
        page.Evaluate("document.getElementById('late').remove()");
        Require(requests[0].Cancellation.IsCancellationRequested, "removing the promoted lazy image did not cancel its request");
    }

    private static void ConnectedNearLazyImagePromotesOnFrame()
    {
        using var page = HtmlDocument.ParseTrusted("<div style='height:700px'></div><main id=mount></main>");
        page.Address = new Uri("https://page.example/index");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(), new Size(120, 80));
        page.ScrollTo(600);
        page.SetInnerHtml("mount", "<img id=near loading=lazy src='/near.png'>");
        page.AdvanceFrame(1);
        Require(requests.Count == 1 && requests[0].Request.Target.EndsWith("/near.png", StringComparison.Ordinal),
            "connected near-viewport observer insertion needed an extra frame pump");
        page.AdvanceFrame(1);
        Require(requests.Count == 1, "lazy promotion dispatched the same request more than once");
    }

    private static void LazyDataImageDecodesAfterPromotion()
    {
        string data = "data:image/png;base64," + Convert.ToBase64String(PngFixture(3, 2));
        using var page = HtmlDocument.ParseTrusted($"<div style='height:500px'></div><img id=near loading=lazy src='{data}'>");
        page.Layout(new TestTextEngine(), new Size(120, 80));
        Require(page.GetBoundingClientRect("near").Width == 0, "offscreen lazy data image decoded before promotion");
        page.ScrollTo(500);
        page.AdvanceFrame(1);
        Require(page.GetBoundingClientRect("near").Width == 3 && page.GetBoundingClientRect("near").Height == 2,
            "lazy data image did not decode after layout supplied a box");
    }

    private static void ImageNavigationAndDisposeBoundaries()
    {
        string data = "data:image/png;base64," + Convert.ToBase64String(PngFixture(1, 1));
        using (var page = HtmlDocument.ParseTrusted($"<img id=photo src='{data}'>"))
        {
            page.Address = new Uri("https://page.example/index");
            List<HtmlHostRequestToken> resources = [];
            List<HtmlNavigationRequest> navigations = [];
            page.SetRequestHandler(resources.Add);
            page.NavigationRequested += navigations.Add;
            page.Layout(new TestTextEngine(), new Size(120, 80));
            page.Evaluate("location.href='https://cdn.example/photo.png'");
            Require(resources.Count == 0 && navigations.Count == 1 && navigations[0].Address.AbsoluteUri == "https://cdn.example/photo.png",
                "direct image navigation was refetched as an image resource");
        }
        var pending = HtmlDocument.ParseTrusted("<img id=photo src='/pending.png'>");
        pending.Address = new Uri("https://page.example/index");
        List<HtmlHostRequestToken> requests = [];
        pending.SetRequestHandler(requests.Add);
        pending.Layout(new TestTextEngine(), new Size(120, 80));
        Require(requests.Count == 1, "pending image request missing");
        pending.Dispose();
        Require(requests[0].Cancellation.IsCancellationRequested, "disposing the page did not stop its pending image request");
    }

    private static void LanguageAndTitleRemainLive(bool dynamic)
    {
        using var page = HtmlDocument.ParseTrusted("<html lang=en><head><title id=title>Before</title></head><body id=body lang=fr><output id=log></output></body></html>");
        page.Layout(new TestTextEngine(), new Size(120, 80));
        if (dynamic)
        {
            page.SetAttribute("body", "lang", "de");
            page.SetText("title", "After");
        }
        page.Evaluate("log.textContent=[document.documentElement.lang,document.getElementById('body').lang,document.title].join('|')");
        Require(page.GetText("log") == (dynamic ? "en|de|After" : "en|fr|Before"),
            "language inheritance or live title text was not reflected across elements: " + page.GetText("log"));
    }
}
