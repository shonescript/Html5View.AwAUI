using AwAUI;
using AwAUI.Text.Testing;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Shone.Html5;

internal static partial class Program
{
    private static void CoverageMid()
    {
        Case("H-0149", WinningSheetFinalUrlAndSpriteOffset);
        Case("H-0150", ImageCountBytesAndPixelsStayIndependent);
        Case("H-0151", LateStylesAndDomContentLoaded);
        Case("H-0152", ReplacedStyleHrefAndSharedTransfer);
        Case("H-0154", StaleStyleCompletion);
        Case("H-0155", EmptyAndCachedStylesSettle);
        Case("H-0156", StylesheetConcurrencyAndSizeLimit);
        Case("H-0157", StyleGenerationLimitSettles);
        Case("H-0160", StructuredCloneValueAndTransfer);
        Case("H-0162", TimeoutDisposesFaultedRealm);
        Case("H-0163", CredentialedCorsFetchCompletes);
        Case("H-0153", PromiseFeedReplacesSkeleton);
        Case("H-0158", DetachCancelsPendingStylesheet);
        Case("H-0177", EmptyAfterClearsNestedFloat);
        Case("H-0178", TableFloatClearfixReservesHeight);
        Case("H-0179", CenteredInlineBlockIncludesFloatMargins);
        Case("H-0180", FloatedArrowGroupsLeaveCenteredMonthRoom);
    }

    private static void CompleteFrame(HtmlDocument page, HtmlHostRequestToken token, string body,
        Uri? finalUrl = null, int status = 200)
    {
        Require(page.CompleteHostRequest(token, new HtmlHostResponse(status,
            [new("content-type", "text/css; charset=utf-8")], Encoding.UTF8.GetBytes(body), finalUrl)),
            "host response was rejected");
        page.AdvanceFrame(16);
    }

    private static void WinningSheetFinalUrlAndSpriteOffset()
    {
        using var page = HtmlDocument.Parse("<link rel=stylesheet href='/css/low.css'><link rel=stylesheet href='/css/high.css'><div id=sprite></div>");
        page.Address = new Uri("https://page.example/app/index.html");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(), new Size(320, 160));
        Require(requests.Count == 2 && requests[0].Request.Target == "https://page.example/css/low.css" &&
            requests[1].Request.Target == "https://page.example/css/high.css", "stylesheet addresses");
        CompleteFrame(page, requests[1], "#sprite{display:block;width:40px;height:24px;background-image:url('../img/sprite.png');background-position:-9px -5px}",
            new Uri("https://cdn.example/assets/css/theme.css"));
        CompleteFrame(page, requests[0], "#sprite{background-image:url('/loser.png');background-position:0 0}");
        Require(requests.Count == 3 && requests[2].Request.Target == "https://cdn.example/assets/img/sprite.png",
            "background URL did not use the winning sheet's final address");
        int sprite = page.Dom.ById("sprite");
        var backdrop = page.Tree.ContainerStyleAt(sprite).Backdrop;
        Require(backdrop?.Candidate.Source == "https://cdn.example/assets/img/sprite.png" &&
            backdrop.Position.X == -9 && backdrop.Position.Y == -5, "sprite offset or source was lost");
    }

    private static void ImageCountBytesAndPixelsStayIndependent()
    {
        byte[] tiny = PngFixture(1, 1);
        byte[] metadata = PngFixture(1, 1, 4096);
        byte[] wider = PngFixture(3, 1);
        string Url(byte[] data) => "data:image/png;base64," + Convert.ToBase64String(data);
        using var page = HtmlDocument.Parse($"<img id=a src='{Url(tiny)}'><img id=b src='{Url(metadata)}'><img id=c src='{Url(wider)}'>");
        page.Layout(new TestTextEngine(), new Size(320, 120));
        var a = page.GetBoundingClientRect("a");
        var b = page.GetBoundingClientRect("b");
        var c = page.GetBoundingClientRect("c");
        Require(page.ImageVersions == 3 && a.Width == 1 && b.Width == 1 && c.Width == 3 &&
            tiny.Length < metadata.Length && tiny.Length != wider.Length,
            $"image count, encoded bytes, and decoded pixels were conflated {page.ImageVersions}/{a}/{b}/{c}");
        page.SetAttribute("b", "src", Url(PngFixture(2, 2, 17)));
        var changed = page.GetBoundingClientRect("b");
        Require(page.ImageVersions == 3 && changed.Width == 2 && changed.Height == 2,
            "replaced image did not update decoded pixel dimensions independently of image count");
    }

    private static byte[] PngFixture(int width, int height, int metadataBytes = 0)
    {
        using var result = new MemoryStream();
        result.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        void Chunk(string name, byte[] data)
        {
            Span<byte> word = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(word, (uint)data.Length);
            result.Write(word);
            byte[] type = Encoding.ASCII.GetBytes(name);
            result.Write(type);
            result.Write(data);
            uint crc = 0xffffffff;
            foreach (byte value in type.Concat(data))
            {
                crc ^= value;
                for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xedb88320u);
            }
            BinaryPrimitives.WriteUInt32BigEndian(word, ~crc);
            result.Write(word);
        }
        byte[] header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)height);
        header[8] = 8;
        header[9] = 6;
        Chunk("IHDR", header);
        if (metadataBytes > 0)
            Chunk("tEXt", Encoding.ASCII.GetBytes("Comment\0" + new string('x', metadataBytes)));
        byte[] scanlines = new byte[height * (1 + width * 4)];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int at = y * (1 + width * 4) + 1 + x * 4;
                scanlines[at] = 255;
                scanlines[at + 3] = 255;
            }
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true)) zlib.Write(scanlines);
        Chunk("IDAT", compressed.ToArray());
        Chunk("IEND", []);
        return result.ToArray();
    }

    private static void LateStylesAndDomContentLoaded()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <output id=log></output><script>
            const log=document.querySelector('#log');
            document.addEventListener('DOMContentLoaded',()=>log.textContent+='dom/');
            for(const href of ['/late/a.css','/late/b.css']){
              const link=document.createElement('link');link.rel='stylesheet';link.href=href;
              link.addEventListener('load',()=>log.textContent+=href.slice(-5)+'/');
              document.head.appendChild(link);
            }
            </script>
            """);
        page.Address = new Uri("https://page.example/start");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(), new Size(320, 160));
        Require(requests.Count == 2 && requests[0].Request.Target.EndsWith("/late/a.css", StringComparison.Ordinal) &&
            requests[1].Request.Target.EndsWith("/late/b.css", StringComparison.Ordinal), "late link request order");
        page.AdvanceFrame(0);
        Require(page.GetText("log").StartsWith("dom/", StringComparison.Ordinal), "DOMContentLoaded waited for late CSS");
        CompleteFrame(page, requests[1], "#b{width:2px}");
        CompleteFrame(page, requests[0], "#a{width:1px}");
        Require(page.GetText("log").StartsWith("dom/", StringComparison.Ordinal) &&
            page.GetText("log").Split('/').Length == 4, "late stylesheet completion events were lost");
    }

    private static void ReplacedStyleHrefAndSharedTransfer()
    {
        using var page = HtmlDocument.Parse("<link id=a rel=stylesheet href='/shared.css'><link id=b rel=stylesheet href='/shared.css'><div id=box></div>");
        page.Address = new Uri("https://page.example/index");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(), new Size(320, 160));
        Require(requests.Count == 1, "equal hrefs did not share a transfer");
        page.SetAttribute("a", "href", "/replacement.css");
        page.AdvanceFrame(1);
        Require(requests.Count == 2 && !requests[0].Cancellation.IsCancellationRequested,
            "replacing one href cancelled a transfer still owned by another link");
        CompleteFrame(page, requests[1], "#box{width:41px}");
        CompleteFrame(page, requests[0], "#box{height:23px}");
        var box = page.GetBoundingClientRect("box");
        Require(box.Width == 41 && box.Height == 23, $"shared and replacement sheets did not both apply {box}");
    }

    private static void StaleStyleCompletion()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <link id=sheet rel=stylesheet href='/old.css'><output id=log></output><script>
            const sheet=document.querySelector('#sheet'), log=document.querySelector('#log');
            sheet.addEventListener('load',()=>log.textContent+='load/');
            sheet.addEventListener('error',()=>log.textContent+='error/');
            addEventListener('load',()=>log.textContent+='window/');
            </script>
            """);
        page.Address = new Uri("https://page.example/index");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(), new Size(320, 160));
        Require(requests.Count == 1, "initial stylesheet missing");
        Require(page.CompleteHostRequest(requests[0], new HtmlHostResponse(200,
            [new("content-type", "text/css")], "#box{width:88px}"u8.ToArray())), "initial response rejected");
        page.SetAttribute("sheet", "href", "/current.css");
        page.AdvanceFrame(1);
        Require(requests.Count == 2, "replacement stylesheet was not requested");
        Require(!page.GetText("log").Contains("load/", StringComparison.Ordinal), "stale completion dispatched a stylesheet event");
        CompleteFrame(page, requests[1], "#box{width:37px}");
        Require(page.GetText("log").Contains("load/", StringComparison.Ordinal), "current stylesheet event missing");
    }

    private static void EmptyAndCachedStylesSettle()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <link id=sheet rel=stylesheet href='/empty.css'><output id=log></output><script>
            const link=document.querySelector('#sheet'),log=document.querySelector('#log');
            link.onload=()=>log.textContent+='load/';link.onerror=()=>log.textContent+='error/';
            </script>
            """);
        page.Address = new Uri("https://page.example/index");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(), new Size(320, 160));
        Require(requests.Count == 1, "empty stylesheet request missing");
        CompleteFrame(page, requests[0], "");
        Require(page.GetText("log") == "load/", "empty CSS did not settle as success");
        page.SetAttribute("sheet", "disabled", "");
        page.SetAttribute("sheet", "disabled", null);
        page.AdvanceFrame(32);
        Require(requests.Count == 1 && page.GetText("log") == "load/load/", "cache hit repeated transfer or lost load event");
        page.SetAttribute("sheet", "href", "/failure.css");
        page.AdvanceFrame(48);
        Require(requests.Count == 2, "new stylesheet not admitted after cache hit");
        CompleteFrame(page, requests[1], "ignored", status: 404);
        Require(page.GetText("log").EndsWith("error/", StringComparison.Ordinal), "failed stylesheet did not settle");
    }

    private static void StylesheetConcurrencyAndSizeLimit()
    {
        using var page = HtmlDocument.Parse(string.Concat(Enumerable.Range(0, 5).Select(i =>
            $"<link rel=stylesheet href='/s{i}.css'>")) + "<div id=box style='width:7px;height:5px'></div>");
        page.Address = new Uri("https://page.example/index");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(), new Size(320, 160));
        Require(requests.Count == 4, $"stylesheet transfer concurrency was {requests.Count}, expected 4");
        byte[] oversized = new byte[524_289];
        Require(page.CompleteHostRequest(requests[0], new HtmlHostResponse(200,
            [new("content-type", "text/css")], oversized)), "oversized response transport completion rejected");
        page.AdvanceFrame(16);
        Require(requests.Count == 5, "available transfer slot was not refilled after oversized CSS");
        Require(page.GetBoundingClientRect("box").Width == 7, "oversized stylesheet was installed");
    }

    private static void StyleGenerationLimitSettles()
    {
        using var page = HtmlDocument.Parse("<link id=sheet rel=stylesheet href='/start.css'><div id=box style='width:7px;height:5px'></div>");
        page.Address = new Uri("https://page.example/index");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(), new Size(320, 160));
        for (int i = 0; i < 130; i++) page.SetAttribute("sheet", "href", $"/v{i}.css");
        page.AdvanceFrame(1);
        Require(requests.Count <= 2 && requests[0].Cancellation.IsCancellationRequested,
            "stale generations occupied the transfer queue");
        Require(page.GetBoundingClientRect("box").Width == 7, "stale generation changed layout");
    }

    private static void StructuredCloneValueAndTransfer()
    {
        using var page = HtmlDocument.ParseTrusted("<output id=out></output><script>" + """
            const buffer=new ArrayBuffer(4), view=new Uint8Array(buffer);view.set([3,5,7,9]);
            const clone=structuredClone({view,items:[1,{ok:true}]});
            const moved=structuredClone(buffer,{transfer:[buffer]});
            document.querySelector('#out').textContent=[clone.view.join(','),clone.items[1].ok,
              buffer.byteLength,new Uint8Array(moved).join(',')].join('|');
            """ + "</script>");
        page.Layout(new TestTextEngine(), new Size(320, 160));
        Require(page.GetText("out") == "3,5,7,9|true|0|3,5,7,9", "structuredClone did not copy or transfer data");
        page.Evaluate("document.querySelector('#out').textContent=String(structuredClone(new Map([[1,'x']])).get(1))");
        Require(page.GetText("out") == "x", "structuredClone lost Map after first clone");
    }

    private static void TimeoutDisposesFaultedRealm()
    {
        using var page = HtmlDocument.ParseTrusted("<output id=out>before</output><script>while(true){}</script>" +
            "<script>document.querySelector('#out').textContent='ran-after-timeout'</script>");
        List<string> errors = [];
        page.ScriptError += (source, error) => errors.Add(source + ":" + error.GetType().Name);
        page.Layout(new TestTextEngine(), new Size(320, 120));
        Require(errors.Count == 1 && !page.HasScriptRuntime && page.GetText("out") == "before",
            "script timeout cascaded or left a faulted realm attached");
        page.SetText("out", "host-write");
        Require(page.GetText("out") == "host-write", "DOM became unusable after realm timeout");
    }

    private static void CredentialedCorsFetchCompletes()
    {
        using var page = HtmlDocument.ParseTrusted("<output id=out></output><script>" + """
            fetch('https://api.example/data',{credentials:'include'})
              .then(response=>response.text()).then(value=>document.querySelector('#out').textContent=value);
            """ + "</script>");
        page.Address = new Uri("https://page.example/index");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(), new Size(320, 120));
        Require(requests.Count == 1 && requests[0].Request.Target == "https://api.example/data",
            "credentialed cross-origin fetch was not sent to the host");
        Require(requests[0].Request.FetchPolicy is { Credentials: "include", Origin: "https://page.example" },
            "the host did not receive the requested credential mode and origin");
        Require(page.CompleteHostRequest(requests[0], new HtmlHostResponse(200,
            [new("access-control-allow-origin", "https://page.example"),
             new("access-control-allow-credentials", "true"), new("content-type", "text/plain")],
            "credentialed"u8.ToArray())), "credentialed CORS response rejected");
        page.AdvanceFrame(16);
        Require(page.GetText("out") == "credentialed", "credentialed CORS fetch did not resolve");
    }

    private static void PromiseFeedReplacesSkeleton()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <main id=feed><p id=skeleton>Loading</p></main>
            <script>
            fetch('/feed').then(response=>response.json()).then(data=>{
              document.querySelector('#feed').innerHTML=data.items.map(name=>`<article class=card>${name}</article>`).join('');
            });
            </script>
            <style>body{margin:0}.card{display:block;height:22px}</style>
            """);
        page.Address = new Uri("https://page.example/index");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(), new Size(320, 120));
        Require(requests.Count == 1 && page.GetText("skeleton") == "Loading", "feed was eager or missed loading request");
        Require(page.CompleteHostRequest(requests[0], new HtmlHostResponse(200,
            [new("content-type", "application/json")], "{\"items\":[\"Alpha\",\"Beta\"]}"u8.ToArray())),
            "feed response rejected");
        page.AdvanceFrame(16);
        var first = page.GetBoundingClientRect("feed");
        Require(page.GetText("feed") == "AlphaBeta" && first.Height == 44,
            $"feed promise did not replace skeleton with laid out cards {page.GetText("feed")}/{first}");
    }

    private static void DetachCancelsPendingStylesheet()
    {
        using var oldPage = HtmlDocument.Parse("<link rel=stylesheet href='/pending.css'><div id=box style='width:11px;height:5px'></div>");
        oldPage.Address = new Uri("https://page.example/old");
        List<HtmlHostRequestToken> oldRequests = [];
        oldPage.SetRequestHandler(oldRequests.Add);
        oldPage.Layout(new TestTextEngine(), new Size(320, 120));
        Require(oldRequests.Count == 1, "pending document stylesheet missing");
        oldPage.Detach();
        Require(oldRequests[0].Cancellation.IsCancellationRequested &&
            !oldPage.CompleteHostRequest(oldRequests[0], new HtmlHostResponse(200, null, "#box{width:90px}"u8.ToArray())),
            "detached document retained a live style request");

        using var replacement = HtmlDocument.Parse("<link rel=stylesheet href='/current.css'><div id=box></div>");
        replacement.Address = new Uri("https://page.example/current");
        List<HtmlHostRequestToken> currentRequests = [];
        replacement.SetRequestHandler(currentRequests.Add);
        replacement.Layout(new TestTextEngine(), new Size(320, 120));
        Require(currentRequests.Count == 1, "replacement document stylesheet missing");
        CompleteFrame(replacement, currentRequests[0], "#box{width:37px}");
        Require(replacement.GetBoundingClientRect("box").Width == 37 &&
            oldPage.GetBoundingClientRect("box").Width == 11, "old style response changed old document state");
    }

    private static void EmptyAfterClearsNestedFloat()
    {
        using var page = HtmlDocument.Parse("""
            <style>
              body{margin:0}.outer{width:180px}.inner{margin-left:8px}
              .inner::after{content:"";display:table;clear:both}
              .float{float:left;width:36px;height:32px;margin:0 7px 6px 0}
              #next{height:8px}
            </style>
            <div class=outer><section id=inner class=inner><div id=float class=float></div></section><div id=next></div></div>
            """);
        page.Layout(new TestTextEngine(), new Size(240, 160));
        var floating = page.GetBoundingClientRect("float");
        var next = page.GetBoundingClientRect("next");
        Require(next.Top >= floating.Bottom + 6, $"empty after did not clear nested float {floating}/{next}");
        page.SetAttribute("float", "style", "display:none");
        Require(page.GetBoundingClientRect("next").Top < next.Top, "removing nested float retained clearance");
    }

    private static void TableFloatClearfixReservesHeight()
    {
        using var page = HtmlDocument.Parse("""
            <style>body{margin:0}.wrap{width:220px}.head::after{content:"";display:table;clear:both}
              .sort{float:right;width:18px;height:34px;margin:3px 4px 5px 0}.row{height:18px}#tail{height:6px}</style>
            <div class=wrap><table><tbody><tr><td><div id=head class=head><button id=sort class=sort></button></div>
              <div class=row></div></td></tr></tbody></table><div id=tail></div></div>
            """);
        page.Layout(new TestTextEngine(), new Size(260, 180));
        var sort = page.GetBoundingClientRect("sort");
        var tail = page.GetBoundingClientRect("tail");
        Require(tail.Top >= sort.Bottom + 5, $"table clearfix omitted floated control margin {sort}/{tail}");
        page.SetAttribute("sort", "style", "float:right;width:18px;height:12px;margin:3px 4px 5px 0");
        Require(page.GetBoundingClientRect("tail").Top < tail.Top, "table clearfix did not reflow after float shrink");
    }

    private static void CenteredInlineBlockIncludesFloatMargins()
    {
        using var page = HtmlDocument.Parse("""
            <style>body{margin:0}.line{text-align:center;width:240px}.book{display:inline-block;text-align:left}
              .book::after{content:"";display:table;clear:both}.page{float:left;width:42px;height:36px;margin:0 9px}</style>
            <div id=line class=line><div id=book class=book><i id=left class=page></i><i id=right class=page></i></div></div>
            """);
        page.Layout(new TestTextEngine(), new Size(260, 140));
        var line = page.GetBoundingClientRect("line");
        var book = page.GetBoundingClientRect("book");
        Require(book.Width == 120 && MathF.Abs(book.Left + book.Right - (line.Left + line.Right)) <= 1,
            $"centered inline-block omitted float margins or was off center {line}/{book}");
        page.SetAttribute("right", "style", "float:left;width:58px;height:36px;margin:0 9px");
        var changed = page.GetBoundingClientRect("book");
        Require(changed.Width == 136 && MathF.Abs(changed.Left + changed.Right - (line.Left + line.Right)) <= 1,
            $"inline-block did not center after float size change {changed}");
    }

    private static void FloatedArrowGroupsLeaveCenteredMonthRoom()
    {
        using var page = HtmlDocument.Parse("""
            <style>body{margin:0}.bar{width:300px;text-align:center}.group{display:inline-block}
              .bar::after{content:"";display:table;clear:both}.left{float:left}.right{float:right}
              .arrow{float:left;width:18px;height:24px;margin:0 3px}.month{display:inline-block;width:116px;height:28px}</style>
            <div id=bar class=bar><div id=previous class="group left"><i class=arrow></i><i class=arrow></i></div>
              <div id=next class="group right"><i class=arrow></i><i class=arrow></i></div><div id=month class=month>Month</div></div>
            """);
        page.Layout(new TestTextEngine(), new Size(320, 120));
        var bar = page.GetBoundingClientRect("bar");
        var month = page.GetBoundingClientRect("month");
        var previous = page.GetBoundingClientRect("previous");
        var next = page.GetBoundingClientRect("next");
        Require(MathF.Abs(month.Left + month.Right - (bar.Left + bar.Right)) <= 1 &&
            previous.Right <= month.Left && next.Left >= month.Right,
            $"floated arrow groups collided with centered month {previous}/{month}/{next}");
        page.SetAttribute("previous", "style", "float:left;width:70px;height:24px");
        page.SetAttribute("next", "style", "float:right;width:70px;height:24px");
        var resized = page.GetBoundingClientRect("month");
        Require(MathF.Abs(resized.Left + resized.Right - (bar.Left + bar.Right)) <= 1,
            $"centered month moved after arrow group resize {resized}");
    }
}
