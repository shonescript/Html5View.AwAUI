using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static partial class Program
{
    private static void EnvironmentCases()
    {
        Case("H-0046", Logging);
        Case("H-0047", CatchMissing);
        Case("H-0048", WindowIdentity);
        Case("H-0049[1]", () => Metadata(true));
        Case("H-0049[2]", () => Metadata(false));
        Case("H-0050", AddressIdentity);
        Case("H-0051", ScrollOptions);
        Case("H-0432", ActivatePicker);
        Case("H-0434", QuotaRecovery);
        Case("H-0435", MissingPicker);
    }

    private static void Logging()
    {
        using var page = ScriptPage("", """
            const circular={};circular.parent=circular;
            console.log('owner',circular);console.warn('warning',17);
            log.textContent='logged';setTimeout(()=>{console.info();log.textContent+='!'},0);
            """);
        Require(page.GetText("log") == "logged", "logging interrupted the parser");
        page.AdvanceFrame(5);
        Require(page.GetText("log") == "logged!", "logging interrupted the timer");
    }

    private static void CatchMissing() => ScriptResult("""
        try { document.__missingTestMethod(); }
        catch (e) { console.error(e);out.textContent=e.name; }
        document.startViewTransition(()=>out.textContent+=':continued');
        """, "TypeError:continued");

    private static void WindowIdentity()
    {
        using var page = ScriptPage("", """
            if([frames,top,self,parent,globalThis,document.defaultView].some(w=>w!==window)||
               frames.length!==0||closed!==false||opener!==null||frameElement!==null)throw Error('window identity');
            const preferences=navigator.languages;
            if(!Array.isArray(preferences)||!Object.isFrozen(preferences)||navigator.language!==preferences[0]||
                navigator.cookieEnabled!==false||navigator.maxTouchPoints!==0)throw Error('navigator');
            try{preferences.pop()}catch{}
            function sample(){log.textContent=preferences.join('/')+'@'+screen.availWidth+'x'+screen.availHeight}
            sample();
            """);
        Require(page.GetText("log") == "zh-CN/zh/en@320x150", "defaults");
        page.AvailableScreen = new Size(1440, 880);
        page.Evaluate("sample()");
        Require(page.GetText("log") == "zh-CN/zh/en@1440x880", "screen not live");
    }

    private static void Metadata(bool standards)
    {
        using var page = HtmlDocument.ParseTrusted((standards ? "<!DOCTYPE html>" : "") + """
            <title id=t></title><script>
            function read(){
              if(document.hidden!==false||document.visibilityState!=='visible'||document.contentType!=='text/html'||
                [document.inputEncoding,document.charset,document.characterSet].some(s=>s!=='UTF-8')||
                document.domain!==''||origin!=='null')throw Error('document metadata');
              document.title=document.compatMode+' '+document.documentURI
            }
            read();
            </script>
            """);
        page.Layout(new TestTextEngine(), new Size(250, 100));
        string mode = standards ? "CSS1Compat" : "BackCompat";
        Require(page.GetText("t") == mode + " about:blank", mode);
        page.Evaluate("location.hash='mark';read()");
        Require(page.GetText("t") == mode + " about:blank#mark", "metadata after fragment");
    }

    private static void AddressIdentity()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <base href="https://cdn.invalid/assets/"><title id=t></title>
            <script>
            function sample(){document.domain='invalid';document.title=[document.documentURI,document.domain,origin].join(' ')}
            sample();
            </script>
            """);
        page.Address = new Uri("https://app.invalid:8087/one");
        page.Layout(new TestTextEngine(), new Size(280, 110));
        Require(page.GetText("t") == "https://app.invalid:8087/one app.invalid https://app.invalid:8087", "base replaced document identity");
        page.Address = new Uri("https://app.invalid:8087/two?q=1#jump");
        page.Evaluate("sample()");
        Require(page.GetText("t") == "https://app.invalid:8087/two?q=1#jump app.invalid https://app.invalid:8087", "stale address");
        RequireThrows<ArgumentException>(() => page.Address = new Uri("file:///tmp/test"), "local address accepted");
        page.Evaluate("location.hash='another';sample()");
        Require(page.GetText("t").StartsWith("https://app.invalid:8087/two?q=1#another "), "fragment history lost address");
    }

    private static void ScrollOptions()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <style>body{margin:0}#sheet{width:950px;height:820px}</style>
            <div id=sheet></div><output id=o></output><script>
            if(scroll!==scrollTo||screen.availWidth!==1280||screen.availHeight!==720)throw Error('aliases');
            const result=document.querySelector('output');
            function sample(){result.textContent+=pageXOffset+','+pageYOffset+';'}
            scroll(16,12);scrollTo({top:38});sample();scrollBy({left:7,top:-9});sample();
            scrollTo({left:46,top:71});scrollBy({top:5});sample();scrollBy(-66,7);
            </script>
            """);
        page.AvailableScreen = new Size(1280,720);
        page.Layout(new TestTextEngine(), new Size(360,180), 1.25f);
        Require(page.GetText("o") == "16,38;23,29;46,76;" && page.ScrollX == 0 && page.ScrollY == 83, page.GetText("o"));
        page.Evaluate("scroll({left:9999})");
        var rect = page.GetBoundingClientRect("sheet");
        Require(rect.Left == -590 && rect.Top == -83, $"unclamped {rect}");
        page.SetAttribute("sheet", "style", "width:200px");
        Require(page.GetBoundingClientRect("sheet").Left == 0 && page.ScrollX == 0, "stale offset after shrink");
    }

    private static void PageIntl() => ScriptResult("""
        const number=new Intl.NumberFormat('en-US');
        out.textContent=number.format(5312.75)+'|'+Intl.NumberFormat('zh-CN').format(2678);
        """, "5,312.75|2,678");

    private static void QuotaRecovery()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <output id=o></output><script>
            const o=document.querySelector('output'), fail=()=>{throw Error('canceled timer')};
            const a=setInterval(fail,20), b=setTimeout(fail,10);
            try{setTimeout(fail,0)}catch(e){o.textContent=e instanceof TypeError?'full':e.name}
            clearInterval(a);const c=setTimeout(fail,5);
            clearTimeout(c);clearTimeout(b);
            setTimeout(()=>o.textContent+=':reused',1);
            </script>
            """);
        RequireThrows<ArgumentOutOfRangeException>(()=>page.MaximumTimers=4097, "hard limit exceeded");
        page.MaximumTimers=2;
        page.Layout(new TestTextEngine(),new Size(170,80));
        Require(page.GetText("o") == "full","quota error");
        page.AdvanceFrame(50);
        Require(page.GetText("o") == "full:reused", "clearing did not free capacity");
        RequireThrows<InvalidOperationException>(()=>page.MaximumTimers=3,"changed active quota");
    }

    private static HtmlDocument PickerPage() => ScriptPage("""
        <button id=pick style="display:block;width:90px;height:40px">Choose</button><input type=color><input type=text>
        ""","""
        const [swatch,field]=document.querySelectorAll('input'), button=document.querySelector('button');
        function select(el){try{el.showPicker();return 'ok'}catch(e){return e.name}}
        log.textContent=select(swatch);
        swatch.onclick=e=>log.textContent+='|'+e.isTrusted+':'+select(swatch);
        swatch.click();
        button.onclick=e=>log.textContent+='|'+e.isTrusted+':'+select(swatch)+':'+select(field);
        """);

    private static void ClickPicker(HtmlDocument page)
    {
        var rect=page.GetBoundingClientRect("pick");
        page.Click(new Point(rect.Left+5,rect.Top+5));
    }

    private static void ActivatePicker()
    {
        using var page=PickerPage();
        List<string> requests=[];
        page.InputPickerRequested+=requests.Add;
        Require(page.GetText("log")=="NotAllowedError|false:NotAllowedError",page.GetText("log"));
        ClickPicker(page);
        // A successful picker consumes the click's activation before the second call.
        Require(requests.SequenceEqual(["color"]) && page.GetText("log").EndsWith("|true:ok:NotAllowedError"),page.GetText("log"));
        page.Evaluate("button.dispatchEvent(new Event('click'))");
        Require(requests.SequenceEqual(["color"]) && page.GetText("log").EndsWith("|false:NotAllowedError:NotAllowedError"),page.GetText("log"));
    }

    private static void MissingPicker()
    {
        using var page=PickerPage();
        ClickPicker(page);
        Require(page.GetText("log").EndsWith("|true:NotSupportedError:NotSupportedError"),page.GetText("log"));
        page.Evaluate("swatch.disabled=true;log.textContent=select(swatch)");
        Require(page.GetText("log")=="InvalidStateError","disabled picker");
    }
}
