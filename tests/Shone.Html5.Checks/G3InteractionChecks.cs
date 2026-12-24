using AwAUI;
using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.UI;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static class G3InteractionChecks
{
    private static void Check(bool test, string message)
    {
        if (!test) throw new InvalidOperationException("G3 interaction: " + message);
    }

    internal static void Run()
    {
        var text = new TestTextEngine();
        var size = new Size(320, 200);
        using var page = HtmlDocument.ParseTrusted(G3InteractionFixture.Html);
        page.Layout(text, size);
        page.AdvanceFrame(0);
        Check(page.GetText("out") == "PASS", "shared fixture");
        using var backend = new SoftwareRenderBackend();
        using var target = backend.CreateOffscreenTarget(new PixelSize(320, 200), 1);
        byte[] Snapshot(HtmlDocument doc)
        {
            using var dc = new DrawingContext();
            doc.Paint(dc, new Rect(0, 0, 320, 200));
            target.Render(dc.Finish(), new RenderOptions(Color.White));
            var bytes = new byte[320 * 200 * 4];
            target.ReadPixels(new PixelRect(0, 0, 320, 200), bytes, PixelFormat.Rgba8888);
            return bytes;
        }
        var original = Snapshot(page);
        G3InteractionFixture.CheckPixels((x,y) =>
        {
            int i = (y * 320 + x) * 4;
            return Color.FromRgb(original[i], original[i + 1], original[i + 2]);
        });
        page.Evaluate("s.addRange(r)");
        page.AdvanceFrame(1);
        var highlighted = Snapshot(page);
        Check(!highlighted.SequenceEqual(original) && page.SelectedText == "😄Bc", "highlight and UTF16");
        page.RecalculateForComparison();
        Check(highlighted.SequenceEqual(Snapshot(page)), "full highlight equality");
        page.Evaluate("""
            function assert(condition,label) { if (!condition) throw Error(label); }
            s.removeAllRanges(); s.setBaseAndExtent(by('tail').firstChild,1,by('words').firstChild,1);
            assert(s.anchorOffset===1 && s.focusNode===by('words').firstChild && String(s)==='😄Bc','reverse selection');
            const clone=s.getRangeAt(0).cloneRange();
            by('tail').firstChild.data='z';
            assert(clone.endOffset===0 && s.anchorOffset===0 && String(s)==='😄B','character data replacement');
            by('tail').remove();
            assert(clone.endContainer===by('words') && clone.endOffset===1,'removed subtree');
            by('words').insertBefore(document.createTextNode('O'),by('words').firstChild);
            assert(clone.endOffset===2 && clone.toString()==='😄B','insert before live boundary');
            clone.selectNodeContents(by('words')); assert(clone.toString()==='OA😄B','element boundary');
            let bad=false; try { clone.setStart(by('words'),99); } catch(e) { bad=e.name==='IndexSizeError'; }
            assert(bad && clone.toString()==='OA😄B','invalid offset atomicity');
            by('words').textContent='new'; assert(s.isCollapsed && clone.collapsed,'replace all');
            innerBox.style.overflow='auto'; outerBox.style.overflow='auto';
            let calls=0; innerBox.onscroll=e=>{assert(!e.bubbles && e.target===innerBox,'scroll event');calls++};
            """);
        page.AdvanceFrame(2);
        var metrics = page.Metrics;
        Check(page.Wheel(new Point(10,20), 20) && page.Wheel(new Point(10,20), 20), "inner wheel");
        Check(page.GetBoundingClientRect("bar").Y == -28 && page.Metrics.Layouts == metrics.Layouts, "scroll without layout");
        page.AdvanceFrame(3);
        page.Evaluate("assert(calls===1 && innerBox.scrollTop===72 && outerBox.scrollTop===8,'coalesced inner')");
        Check(page.Wheel(new Point(10,20), 20), "boundary transfer");
        page.Evaluate("""
            assert(outerBox.scrollTop===28,'outer wheel');
            innerBox.innerHTML='<div style="height:10px"></div>'; assert(innerBox.scrollTop===0,'clamp after mutation');
            innerBox.style.overflow='clip'; innerBox.innerHTML='<div style="height:200px"></div>'; innerBox.scrollTop=80;
            assert(innerBox.scrollTop===0,'clip never scrolls');
            """);
        using var links = HtmlDocument.ParseTrusted("""
            <style>body { margin:0 } a {display:block; height:30px}</style>
            <a id=a href="#end"><span>jump</span></a><a id=b href="https://example.invalid/test">external</a>
            <div style="height:400px"></div><div style="height:40px" id=end></div><div id=result></div>
            <script>
            const a=document.getElementById('a'), b=document.getElementById('b');
            a.onclick=e=>e.preventDefault(); b.onkeydown=e=>{ if(e.key==='Enter') e.preventDefault() };
            </script>
            """);
        List<string> requests = [];
        links.LinkRequested += requests.Add;
        links.Layout(text,size);
        links.Click(new Point(3,5));
        Check(links.ScrollY==0 && requests.Count==0,"cancelled descendant click");
        links.Evaluate("a.onclick=null");
        links.Click(new Point(3,5));
        Check(links.ScrollY>0 && links.GetBoundingClientRect("end").Bottom<=200,"fragment action");
        links.ScrollTo(0);
        links.Evaluate("b.focus()");
        links.KeyDown("Enter");
        Check(requests.Count==0,"keydown prevented");
        links.Evaluate("b.onkeydown=null");
        links.KeyDown("Enter");
        links.Evaluate("b.href='javascript:void(0)'; b.click(); b.href='file:///offline'; b.click(); b.removeAttribute('href'); b.click()");
        Check(requests.SequenceEqual(["https://example.invalid/test"]),"only host notification; unsafe schemes rejected");
        using var inert = HtmlDocument.ParseUntrusted("<style>body{margin:0}a{display:block;height:30px}</style><a href='#t'>link</a><div style='height:400px'></div><div id=t style='height:30px'></div>");
        inert.Layout(text,size);
        Check(inert.KeyDown("Tab") && inert.KeyDown("Enter") && inert.ScrollY>0,"inert keyboard activation");
        using var drag = HtmlDocument.ParseTrusted("""
            <style>body { margin:0; line-height:24px; white-space:pre-wrap }</style><div id=t>one😃
            two</div>
            """);
        drag.Layout(text,size);
        drag.PointerDown(new Point(0,8));
        drag.PointerMove(new Point(150,35));
        drag.PointerUp(new Point(150,35));
        Check(drag.SelectedText=="one😃\ntwo", "pointer drag across lines: " + drag.SelectedText);
        drag.Evaluate("if (getSelection().focusOffset!==9) throw Error('pointer UTF16');");
        string? copied = null;
        Check(drag.KeyDown("c", control: true, copy: value => copied = value) && copied == drag.SelectedText, "explicit copy shortcut");
        drag.KeyDown("ArrowLeft", shift:true);
        Check(drag.SelectedText=="one😃\ntw", "keyboard extension");
        drag.KeyDown("ArrowRight");
        Check(drag.SelectedText=="", "collapse keyboard selection");
        drag.Evaluate("getSelection().collapse(document.getElementById('t').firstChild,5)");
        drag.KeyDown("ArrowLeft", shift:true);
        Check(drag.SelectedText == "😃", "keyboard moves by extended grapheme");
        using var nested = HtmlDocument.ParseTrusted("""
            <style>body{margin:0} #port{position:relative;overflow:auto;width:100px;height:60px}
            #head{position:sticky;top:0;height:15px;background:red} #item{position:relative;top:10px;height:30px;background:blue}
            #abs{position:absolute;left:50px;top:60px;width:20px;height:12px;background:green}
            #fixed{position:fixed;top:10px;left:115px;width:10px;height:10px;background:black}</style>
            <div style="height:20px"></div><div id=port><div id=head></div><div id=item></div><div style="height:180px"></div><div id=abs></div><div id=fixed></div></div><div id=out></div>
            <script>const p=document.getElementById('port'); p.scrollTop=30;
            document.onclick=e=>document.getElementById('out').textContent=e.target.id;</script>
            """);
        nested.Layout(text, size);
        nested.AdvanceFrame(0);
        Check(nested.GetBoundingClientRect("head").Y == 20 && nested.GetBoundingClientRect("abs").Y == 50 &&
            nested.GetBoundingClientRect("fixed").Y == 10 && nested.GetBoundingClientRect("item").Y == 15, "sticky, absolute, fixed and relative offsets");
        nested.Click(new Point(55,55));
        Check(nested.GetText("out") == "abs", "scrolled hit");
        nested.Click(new Point(10,17));
        Check(nested.GetText("out") != "item", "clip hit rejection");
        nested.Evaluate("p.scrollTop=100");
        Check(nested.GetBoundingClientRect("head").Y == 20, "sticky retained in index after scroll");
        nested.Click(new Point(10,25));
        Check(nested.GetText("out") == "head", "sticky hit");
        nested.AdvanceFrame(1);
        var afterScroll = Snapshot(nested);
        nested.RecalculateForComparison();
        Check(afterScroll.SequenceEqual(Snapshot(nested)), "scrolled pixel comparison");
        using var mixed = HtmlDocument.ParseTrusted("""
            <style>body{margin:0;line-height:24px}</style><div id=row>one   two<span style="white-space:pre">   x</span><br>z</div><div>next</div><div style="display:none">hidden</div>
            """);
        mixed.Layout(text, size);
        mixed.PointerDown(new Point(0, 10));
        mixed.PointerUp(new Point(180, 10));
        mixed.Evaluate("if(getSelection().focusNode!==document.querySelector('span').firstChild || getSelection().focusOffset!==4) throw Error('mixed source offsets')");
        Check(mixed.SelectedText == "one two   x", "mixed CSS whitespace copy: " + mixed.SelectedText);
        mixed.KeyDown("a", control: true);
        Check(mixed.SelectedText == "one two   x\nz\nnext", "copy visible block and break text: " + mixed.SelectedText);
        using var columns = HtmlDocument.ParseTrusted("<style>body{margin:0}#c{columns:2;column-gap:0;column-fill:auto;height:24px;white-space:pre;line-height:24px}</style><div id=c>one\ntwo</div>");
        columns.Layout(text, size);
        columns.PointerDown(new Point(0, 8));
        columns.PointerUp(new Point(250, 8));
        Check(columns.SelectedText == "one\ntwo", "column fragments keep source offsets: " + columns.SelectedText);
        columns.Evaluate("if(getSelection().focusOffset!==7)throw Error('column offset')");
        using var tab = HtmlDocument.ParseTrusted("""
            <style>body{margin:0} #a{display:block;height:20px}#port{width:120px; height:50px;overflow-y:auto}</style>
            <a id=a href='#t'>one</a><a style='display:none' href='#bad'>hidden</a><div id=port><div style='height:110px'></div><a id=t href='#'>two</a></div>
            <script>const by=id=>document.getElementById(id);</script>
            """);
        tab.Layout(text, size);
        tab.AdvanceFrame(0);
        var beforeFocus = Snapshot(tab);
        Check(tab.KeyDown("Tab"), "initial tab");
        tab.AdvanceFrame(1);
        Check(!beforeFocus.SequenceEqual(Snapshot(tab)), "link focus visible");
        tab.KeyDown("Enter");
        tab.Evaluate("if(by('port').scrollTop<=0 || by('t').getBoundingClientRect().top>=70) throw Error('nested fragment')");
        tab.KeyDown("Tab");
        tab.Evaluate("if(document.activeElement!==by('t')) throw Error('tab skips hidden')");
        tab.KeyDown("Tab", shift: true);
        tab.Evaluate("if(document.activeElement!==by('a')) throw Error('shift tab')");
        using var wrapped = HtmlDocument.ParseTrusted("<style>body{margin:0;line-height:24px;white-space:pre}</style><a href='https://example.invalid/' id=x>abcdefghi\nz</a>");
        wrapped.Layout(text, size);
        int opened = 0;
        wrapped.LinkRequested += _ => opened++;
        wrapped.Click(new Point(35, 35));
        Check(opened == 0, "blank part of wrapped link");
        wrapped.Click(new Point(2, 35));
        Check(opened == 1, "second-line link fragment");
        wrapped.Evaluate("const x=document.getElementById('x'); x.onclick=()=>x.remove(); x.click()");
        Check(opened == 1, "removed link has no default action");
        CheckHost();
        Console.WriteLine("G3 interaction PASS: clipping, wheel, scroll events, links, keyboard, drag, live range and pixels");
    }

    private static void CheckHost()
    {
        var platform = new HeadlessPlatform();
        using var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Size = new Size(320, 200) });
        using var backend = new SoftwareRenderBackend();
        using var page = HtmlDocument.Parse("<style>body{margin:0}a{display:block;line-height:24px;height:30px}</style><a href='https://example.invalid/page'>test</a>");
        int clicks = 0;
        page.LinkRequested += _ => clicks++;
        using var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher);
        window.Show();
        host.Mount(new Html5View { Document = page });
        platform.RunFrame();
        void Send(RawPointerEventType type, int x, int time) => window.SendPointer(new RawPointerEvent(type, PointerType.Mouse, 1,
            new Point(x, 10), type == RawPointerEventType.Move ? PointerButtons.None : PointerButtons.Left,
            type == RawPointerEventType.Up ? PointerButtons.None : PointerButtons.Left, KeyModifiers.None, TimeSpan.FromMilliseconds(time)));
        Send(RawPointerEventType.Down, 0, 10);
        Send(RawPointerEventType.Move, 100, 20);
        Send(RawPointerEventType.Up, 100, 30);
        platform.RunFrame();
        Check(page.SelectedText == "test" && clicks == 0, "host drag suppresses link activation");
        Send(RawPointerEventType.Down, 1, 100);
        Send(RawPointerEventType.Up, 1, 110);
        Check(page.SelectedText.Length == 0 && clicks == 1, "host click after drag");
        window.SendKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.Enter, KeyModifiers.None, false, 0, TimeSpan.FromMilliseconds(120)));
        Check(clicks == 2, "host Enter follows link");
    }
}
