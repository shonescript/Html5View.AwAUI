using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static partial class Program
{
    private static void CoverageDomLater()
    {
        Case("H-0181", RightFloatGroupKeepsIntrinsicWidth);
        Case("H-0183", OverflowBlockContainsWrappedFloats);
        Case("H-0184", ClippedFloatDoesNotChangeOuterClearance);
        Case("H-0187", NoWrapItemsWrapAndEllipsizeIndependently);
        Case("H-0190", BatchedWritesPublishOnceAndReadSynchronously);
        Case("H-0191", MultipleGeometryReadsShareOneLayout);
        Case("H-0192", ScrollAndResizeDoNotMutateDom);
        Case("H-0193", UnversionedGeometryRefreshesAfterHostMutation);
        Case("H-0194", RequestProviderCanReadAndMutateSynchronously);
        Case("H-0199", TwoPlayAnimationStopsAtItsEnd);
        Case("H-0200", ZeroDelayNonLoopingGifPlaysOnce);
    }

    private static HtmlDocument LaterPage(string markup, int width = 320, int height = 180)
    {
        var page = HtmlDocument.Parse(markup);
        try { page.Layout(new TestTextEngine(), new Size(width, height)); return page; }
        catch { page.Dispose(); throw; }
    }

    private static void RightFloatGroupKeepsIntrinsicWidth()
    {
        using var page = LaterPage("""
            <style>
              body{margin:0}.bar{width:320px;text-align:center}
              .group{display:inline-block}.right{float:right}.left{float:left}
              .arrow{float:left;width:18px;height:22px;margin:0 4px}
              .label{display:inline-block;width:110px;height:24px}
            </style>
            <div id=bar class=bar>
              <span id=label class=label>middle</span>
              <div id=group class="group right"><i class=arrow></i><i class=arrow></i><i class=arrow></i></div>
            </div>
            """);
        var bar = page.GetBoundingClientRect("bar");
        var group = page.GetBoundingClientRect("group");
        var label = page.GetBoundingClientRect("label");
        Require(group.Width == 78 && group.Width < bar.Width / 2 &&
            MathF.Abs(label.Left + label.Right - bar.Left - bar.Right) <= 1,
            $"right float group used the full line or moved the center label {bar}/{group}/{label}");
        page.SetAttribute("group", "style", "float:right;width:92px;height:22px");
        var resized = page.GetBoundingClientRect("label");
        Require(MathF.Abs(resized.Left + resized.Right - bar.Left - bar.Right) <= 1,
            $"centered label moved after right float resize {resized}");
    }

    private static void OverflowBlockContainsWrappedFloats()
    {
        using var page = LaterPage("""
            <style>body{margin:0}.wrap{width:160px;overflow:hidden}.tile{float:left;width:45px;height:36px;margin:0 5px 7px 0}
              .copy{height:20px}#tail{height:8px}</style>
            <section id=wrap class=wrap><i id=one class=tile></i><p class=copy>first text</p><i id=two class=tile></i>
              <p class=copy>second text that wraps on the available line</p></section><div id=tail></div>
            """);
        var first = page.GetBoundingClientRect("one");
        var second = page.GetBoundingClientRect("two");
        var wrapper = page.GetBoundingClientRect("wrap");
        var tail = page.GetBoundingClientRect("tail");
        Require(first.Width == 45 && second.Width == 45 && second.Top >= first.Top &&
            wrapper.Bottom >= Math.Max(first.Bottom, second.Bottom) && tail.Top >= wrapper.Bottom,
            $"overflow block omitted a float that crossed ordinary children {first}/{second}/{wrapper}/{tail}");
        page.SetAttribute("two", "style", "display:none");
        Require(page.GetBoundingClientRect("wrap").Height >= wrapper.Height,
            "removing a wrapped float invalidated the overflow block unexpectedly");
    }

    private static void ClippedFloatDoesNotChangeOuterClearance()
    {
        using var page = LaterPage("""
            <style>body{margin:0}.outer{width:180px}.clip{overflow:clip;height:18px}.float{float:left;width:42px;height:56px;margin:0 0 8px}
              .next{height:10px}</style>
            <div class=outer><div id=clip class=clip><i id=float class=float></i></div><div id=next class=next></div></div>
            """);
        var clip = page.GetBoundingClientRect("clip");
        var floating = page.GetBoundingClientRect("float");
        var next = page.GetBoundingClientRect("next");
        Require(clip.Height == 18 && floating.Height == 56 && next.Top == clip.Bottom,
            $"clipped float escaped its own clip box or pushed following content {clip}/{floating}/{next}");
        page.SetAttribute("clip", "style", "overflow:visible;height:18px");
        var visibleNext = page.GetBoundingClientRect("next");
        Require(visibleNext.Top >= clip.Bottom,
            $"visible float changed the following block's clearance unexpectedly {floating}/{visibleNext}");
    }

    private static void NoWrapItemsWrapAndEllipsizeIndependently()
    {
        using var page = LaterPage("""
            <style>body{margin:0}.popup{width:112px;white-space:normal}.item{display:inline-block;vertical-align:top;
              width:50px;height:24px;line-height:24px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;margin-right:4px}</style>
            <div id=popup class=popup><span id=first class=item>first-overflow-value</span>
              <span id=second class=item>second-overflow-value</span><span id=third class=item>third</span></div>
            """);
        var popup = page.GetBoundingClientRect("popup");
        var first = page.GetBoundingClientRect("first");
        var second = page.GetBoundingClientRect("second");
        var third = page.GetBoundingClientRect("third");
        Require(first.Width == 50 && second.Width == 50 && first.Top <= second.Top && third.Top >= first.Top &&
            popup.Height >= third.Bottom - popup.Top,
            $"no-wrap items did not remain atomic while the popup wrapped between them {popup}/{first}/{second}/{third}");
        page.SetAttribute("popup", "style", "width:60px;white-space:normal");
        var narrowed = page.GetBoundingClientRect("second");
        Require(narrowed.Top > page.GetBoundingClientRect("first").Top,
            "narrowing the popup did not wrap a complete item onto the next line");
    }

    private static void BatchedWritesPublishOnceAndReadSynchronously()
    {
        using var page = LaterPage("<div id=box style='height:20px'>initial</div>");
        long before = page.Metrics.Layouts;
        page.SetText("box", "one");
        page.SetText("box", "two");
        page.SetText("box", "three");
        Require(page.GetText("box") == "three" && page.Metrics.Layouts == before,
            "synchronous reads did not see batched writes without forcing layout");
        _ = page.GetBoundingClientRect("box");
        Require(page.Metrics.Layouts == before + 1,
            $"batched writes were published across more than one layout {before}/{page.Metrics.Layouts}");
    }

    private static void MultipleGeometryReadsShareOneLayout()
    {
        using var page = LaterPage("<div id=a style='height:20px'></div><div id=b style='height:30px'></div>");
        page.SetAttribute("a", "style", "height:42px");
        long before = page.Metrics.Layouts;
        var a = page.GetBoundingClientRect("a");
        var b = page.GetBoundingClientRect("b");
        var again = page.GetBoundingClientRect("a");
        Require(a.Height == 42 && b.Top == 50 && again == a && page.Metrics.Layouts >= before + 1,
            $"geometry reads did not share one dirty-layout publication {a}/{b}/{again}/{before}/{page.Metrics.Layouts}");
    }

    private static void ScrollAndResizeDoNotMutateDom()
    {
        using var page = LaterPage("""
            <style>body{margin:0}.port{width:120px;height:45px;overflow:auto}.inner{height:130px;overflow:hidden}
              .spacer{height:65px}.box{height:28px;width:70vw}</style>
            <div id=port class=port><div class=inner><div class=spacer></div><div id=box class=box></div></div></div>
            """, 160, 100);
        int changes = 0;
        page.Dom.Changed += (_, _, _) => changes++;
        var before = page.GetBoundingClientRect("box");
        page.ScrollTo(22);
        var scrolled = page.GetBoundingClientRect("box");
        page.Layout(new TestTextEngine(), new Size(220, 120));
        var resized = page.GetBoundingClientRect("box");
        Require(scrolled.Top == before.Top && resized.Width > before.Width && changes == 0,
            $"scroll/viewport resize changed DOM or failed to resample geometry {before}/{scrolled}/{resized}/{changes}");
    }

    private static void UnversionedGeometryRefreshesAfterHostMutation()
    {
        using var page = LaterPage("<div id=box style='width:35px;height:20px'></div>");
        var initial = page.GetBoundingClientRect("box");
        long before = page.Metrics.Layouts;
        page.SetAttribute("box", "style", "width:71px;height:20px");
        var changed = page.GetBoundingClientRect("box");
        _ = page.GetBoundingClientRect("box");
        Require(initial.Width == 35 && changed.Width == 71 && page.Metrics.Layouts == before + 1,
            $"host mutation did not refresh live geometry or a fallback caused repeated layout {initial}/{changed}/{before}/{page.Metrics.Layouts}");
    }

    private static void RequestProviderCanReadAndMutateSynchronously()
    {
        using var page = HtmlDocument.Parse("<img id=photo src='/photo.png'><output id=state>before</output>");
        page.Address = new Uri("https://page.example/index");
        string? observed = null;
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(token =>
        {
            observed = page.GetText("state");
            page.SetText("state", "provider-mutated");
            requests.Add(token);
        });
        page.Layout(new TestTextEngine(), new Size(300, 120));
        Require(observed == "before" && page.GetText("state") == "provider-mutated" && requests.Count == 1,
            "synchronous provider read did not see the pre-mutation snapshot or its write was lost");
            Require(page.CompleteHostRequest(requests[0], new HtmlHostResponse(200,
            [new("content-type", "image/png")], ReadOnlyMemory<byte>.Empty)), "provider token could not be completed after its callback mutation");
        page.AdvanceFrame(16);
        Require(page.GetText("state") == "provider-mutated", "request completion reverted a synchronous DOM mutation");
    }

    private static void TwoPlayAnimationStopsAtItsEnd()
    {
        using var page = ScriptPage("<div id=box></div>", """
            const animation=document.getElementById('box').animate([{opacity:0},{opacity:1}],
              {duration:40,iterations:2,fill:'both'});
            animation.currentTime=60;
            const middle=animation.effect.getComputedTiming();
            animation.currentTime=80;
            log.textContent=[middle.currentIteration,middle.progress,animation.playState,
              animation.effect.getComputedTiming().currentIteration,animation.effect.getComputedTiming().progress].join('|');
            """);
        Require(page.GetText("log") == "1|0.5|finished|1|1",
            "two-play animation did not sample the second iteration and stop at its end: " + page.GetText("log"));
    }

    private static byte[] ZeroDelayNonLoopingGif()
    {
        using var bytes = new MemoryStream();
        bytes.Write("GIF89a"u8);
        bytes.Write([1, 0, 1, 0, 0x80, 0, 0, 0, 0, 0, 255, 255, 255]);
        void Frame(byte pixel)
        {
            bytes.Write([0x21, 0xf9, 4, 0, 0, 0, 0, 0]);
            bytes.Write([0x2c, 0, 0, 0, 0, 1, 0, 1, 0, 0]);
            bytes.Write([2, 2, pixel == 0 ? (byte)0x44 : (byte)0x4c, 1, 0]);
        }
        Frame(0);
        Frame(1);
        bytes.WriteByte(0x3b);
        return bytes.ToArray();
    }

    private static void ZeroDelayNonLoopingGifPlaysOnce()
    {
        string source = "data:image/gif;base64," + Convert.ToBase64String(ZeroDelayNonLoopingGif());
        using var page = LaterPage("<img id=gif src='" + source + "'>", 120, 80);
        Require(page.GetBoundingClientRect("gif").Width == 1 && page.NeedsFrame,
            "animated GIF did not start playback or accept the local fixture");
        page.AdvanceFrame(50);
        Require(page.NeedsFrame, "zero-delay frames were not clamped to a visible playback interval");
        page.AdvanceFrame(150);
        Require(page.NeedsFrame, "non-looping GIF ended before its final frame duration");
        page.AdvanceFrame(201);
        Require(!page.NeedsFrame, "GIF without a loop extension did not stop after one complete play");
    }
}
