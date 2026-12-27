using AwAUI;

namespace Shone.Html5;

internal static partial class Program
{
    private static void SvgParityCases()
    {
        Case("A-0625", MaskedAutoWidthLogos);
        Case("A-0627", SpriteMutationAndResize);
        Case("A-0629", UnsupportedSvgResourcesAreContained);
        Case("A-0630", FilterPreservesSiblingOrder);
        Case("A-0632", SpriteAnimationRestoresBase);
        Case("A-0635", SvgTextOrderAndAnchors);
    }

    private static void MaskedAutoWidthLogos()
    {
        using var page = Create("""
            <style>#port{mask-image:linear-gradient(90deg,transparent,#000 12%,#000 88%,transparent)}</style>
            <body style="margin:0"><div id=port style="display:flex;width:90px;overflow:hidden;gap:12px">
            <div id=track style="display:flex;flex:none;gap:12px;padding-right:12px;transform:translateX(-50%)">
              <svg viewBox="0 0 2 1" style="display:block;width:auto;height:24px"><path fill="red" d="M0 0H2V1H0Z"/></svg>
              <svg id=logo viewBox="0 0 2 1" style="display:block;width:auto;height:24px"><path fill="blue" d="M0 0H2V1H0Z"/></svg>
            </div></div>
            """);
        var track = page.GetBoundingClientRect("track");
        var logo = page.GetBoundingClientRect("logo");
        Require(track.Width == 120 && logo.Width == 48, $"intrinsic svg flex widths {track}/{logo}, natural {page.Tree.CachedVector(page.Dom.ById("logo"))?.IntrinsicSize}");
        byte[] pixels = Snapshot(page);
        Require(Pixel(pixels, 24, 12) == Color.Parse("#0000ff"), $"translated logo not painted at its flex slot {Pixel(pixels,24,12)} rect {logo}");
        Require(Pixel(pixels, 54, 12) == Color.White, $"masked overflow escaped its clip {Pixel(pixels,54,12)}");
        page.SetAttribute("logo", "style", "display:block;width:auto;height:32px");
        page.AdvanceFrame(1);
        Require(page.GetBoundingClientRect("logo").Width == 64, "auto width did not track SVG aspect ratio after resize");
    }

    private static void SpriteMutationAndResize()
    {
        using var page = Create("""
            <body style="margin:0"><svg style="display:none"><symbol id=s viewBox="0 0 10 10">
              <path id=p fill="#ff0000" d="M0 0H10V10H0Z"/></symbol></svg>
            <svg id=icon width=20 height=20><use href="#s"/><rect width=6 height=6 fill="blue"/></svg>
            """);
        Require(Pixel(Snapshot(page), 10, 10) == Color.Parse("#ff0000"), "sprite did not initially paint");
        page.SetAttribute("p", "fill", "#00ff00");
        page.AdvanceFrame(1);
        Require(Pixel(Snapshot(page), 10, 10) == Color.Parse("#00ff00"), "referenced source mutation was not repainted");
        var oldArt = page.Tree.CachedVector(page.Dom.ById("icon"));
        page.SetAttribute("icon", "style", "width:40px;height:40px");
        page.AdvanceFrame(2);
        var enlarged = Snapshot(page);
        Require(Pixel(enlarged, 30, 30) == Color.Parse("#00ff00"), "resized use retained stale artwork bounds");
        Require(!ReferenceEquals(oldArt, page.Tree.CachedVector(page.Dom.ById("icon"))), "resize retained stale vector");
        Require(Pixel(enlarged, 3, 3) == Color.Parse("#0000ff") && Pixel(enlarged, 10, 10) == Color.Parse("#00ff00"),
            "absolute coordinates scaled with a symbol in a root without a viewBox");
        Require(Cached(page, "icon").IntrinsicSize == new Size(20, 20), "paint viewport changed the intrinsic SVG size");

        using var hover = Create("""
            <style>svg{display:block;fill:blue}svg:hover{fill:red}</style>
            <body style="margin:0"><svg id=swatch width=20 height=20><rect width="20" height="20"/></svg>
            """);
        Require(Pixel(Snapshot(hover), 10, 10) == Color.Parse("#0000ff"), "initial SVG fill");
        hover.RoutePointer("pointermove", new PagePointer(10, 10));
        hover.AdvanceFrame(1);
        Require(Pixel(Snapshot(hover), 10, 10) == Color.Parse("#ff0000"), "SVG hover retained cached fill");
        hover.RoutePointer("pointerleave", new PagePointer(-1, -1));
        hover.AdvanceFrame(2);
        Require(Pixel(Snapshot(hover), 10, 10) == Color.Parse("#0000ff"), "SVG hover fill did not reset");
    }

    private static void UnsupportedSvgResourcesAreContained()
    {
        string oversized = new string('x', 524288);
        using var page = HtmlDocument.Parse($"""
            <body style="margin:0"><svg width=20 height=20><use href="outside.svg#badge"/>
              <image href="file:///missing.png" width=20 height=20/><foreignObject><div style="background:red">x</div></foreignObject></svg>
            <svg id=bad width=20 height=20><rect width=20 height=20 fill=red data-heavy="{oversized}"/></svg>
            <svg id=good width=20 height=20><circle cx=10 cy=10 r=8 fill="#0099ff"/></svg>
            """);
        int requests = 0;
        page.SetImageLoader(_ => requests++);
        page.Layout(new AwAUI.Text.Testing.TestTextEngine(), new Size(Width, Height));
        page.AdvanceFrame(0);
        byte[] pixels = Snapshot(page);
        Rect good = page.GetBoundingClientRect("good");
        int gx = (int)good.X + 10, gy = (int)good.Y + 10;
        Require(Pixel(pixels, 10, 10) == Color.White, "unsupported external SVG content painted");
        Rect bad = page.GetBoundingClientRect("bad");
        Require(Pixel(pixels, (int)bad.X + 10, (int)bad.Y + 10) == Color.White, $"over-budget SVG element partially painted at {bad}");
        Require(Pixel(pixels, gx, gy) == Color.Parse("#0099ff"), $"a later valid SVG failed after rejected content at {good}");
        Require(requests == 0, "inert SVG resource issued a host image request");
    }

    private static void FilterPreservesSiblingOrder()
    {
        using var page = Create("""
            <body style="margin:0"><svg width=120 height=50 style="display:block">
              <defs><filter id=f><feGaussianBlur stdDeviation="3"/></filter>
                <filter id=shade><feDropShadow dx="8" dy="0" stdDeviation="2" flood-color="#000" flood-opacity=".5"/></filter></defs>
              <rect x=4 y=4 width=28 height=32 fill=blue></rect>
              <rect x=40 y=4 width=28 height=32 fill=blue filter="url(#f)"/>
              <rect x=50 y=4 width=8 height=32 fill=red></rect>
              <g filter="url(#shade)"><rect x=82 y=4 width=22 height=32 fill=blue></rect></g>
            </svg>
            """);
        byte[] pixels = Snapshot(page);
        Require(Pixel(pixels, 10, 20) == Color.Parse("#0000ff"), "first SVG sibling changed color");
        Require(Pixel(pixels, 54, 20) == Color.Parse("#ff0000"), "later sibling did not paint above filtered artwork");
        Require(Pixel(pixels, 90, 20) == Color.Parse("#0000ff"), "unfiltered following sibling was lost");
        Require(Pixel(pixels, 32, 20) == Color.White && Pixel(pixels, 31, 20) == Color.Parse("#0000ff"),
            "unfiltered edge was softened");
        Require(Pixel(pixels, 38, 20) != Color.White && Pixel(pixels, 41, 20) != Color.Parse("#0000ff"),
            $"Gaussian blur missing {Pixel(pixels,38,20)} {Pixel(pixels,41,20)}");
        var shadow = Pixel(pixels, 108, 20);
        Require(shadow.R == shadow.G && shadow.G == shadow.B && shadow.R is > .42f and < .79f, $"drop shadow {shadow}");
        page.SetAttribute("shade", "id", "removed");
        page.AdvanceFrame(1);
        Require(Pixel(Snapshot(page), 108, 20) == Color.White, "removed shadow remained");
    }

    private static void SpriteAnimationRestoresBase()
    {
        using var page = Create("""
            <body style="margin:0"><svg style="display:none"><symbol id=b viewBox="0 0 80 20">
              <g transform="translate(60 0)"><rect width=12 height=12 fill=blue></rect>
              <animateTransform attributeName=transform type=translate values="0 0;20 0;40 0" begin="100ms" dur="1s" repeatCount="2"></animateTransform>
              </g></symbol></svg><svg width=80 height=20><use href="#b"/></svg>
            """);
        Require(Pixel(Snapshot(page), 66, 6) == Color.Parse("#0000ff"), "base sprite position missing");
        page.AdvanceFrame(100);
        var atBegin = Snapshot(page);
        Require(Pixel(atBegin, 6, 6) == Color.Parse("#0000ff"), $"begin offset was not sampled, original {Pixel(atBegin,66,6)} target {Pixel(atBegin,26,6)} work={page.NeedsFrame}");
        page.AdvanceFrame(600);
        byte[] middle = Snapshot(page);
        Require(Pixel(middle, 26, 6) == Color.Parse("#0000ff") && Pixel(middle, 66, 6) == Color.White,
            "repeat midpoint transform was not composed");
        page.AdvanceFrame(1100);
        Require(Pixel(Snapshot(page), 6, 6) == Color.Parse("#0000ff"), "second iteration did not wrap to its first keyframe");
        page.AdvanceFrame(2100);
        Require(Pixel(Snapshot(page), 66, 6) == Color.Parse("#0000ff"), "animation did not restore the base after repeat cycles");
        Require(!page.NeedsFrame, "completed finite sprite animation kept requesting frames");

    }

    private static void SvgTextOrderAndAnchors()
    {
        using var page = Create("""
            <body style="margin:0"><svg width=120 height=50 viewBox="0 0 120 50" font-size=10>
              <text x=5 y=12 fill=red>AB</text><text x=60 y=12 text-anchor=middle fill=blue>中文</text>
              <text x=115 y=12 text-anchor=end fill=green>CD</text>
              <text x=5 y=35 fill="#111111"><tspan fill=red>&amp;</tspan> + 黑</text>
            </svg>
            """);
        byte[] pixels = Snapshot(page);
        Require(Pixel(pixels, 20, 8) == Color.Parse("#ff0000"), "left-anchored text missing");
        Require(Pixel(pixels, 55, 8) == Color.Parse("#0000ff") && Pixel(pixels, 65, 8) == Color.Parse("#0000ff"), "middle anchor was not centered");
        Require(Pixel(pixels, 100, 8) == Color.Parse("#008000"), "end anchor was not aligned");
        Require(Pixel(pixels, 10, 31) == Color.Parse("#ff0000") && Pixel(pixels, 20, 31) == Color.White &&
                Pixel(pixels, 30, 31) == Color.Parse("#111111") && Pixel(pixels, 50, 31) == Color.Parse("#111111"), $"mixed tspan content order or paint inheritance failed {Pixel(pixels,10,31)} {Pixel(pixels,20,31)} {Pixel(pixels,30,31)} {Pixel(pixels,40,31)}");
    }
}
