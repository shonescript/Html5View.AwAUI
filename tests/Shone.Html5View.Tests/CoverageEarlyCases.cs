using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static partial class Program
{
    private static void CoverageEarly()
    {
        Case("H-0001[1]", SvgGeometryMutation);
        Case("H-0001[2]", SvgStylesheetMutation);
        Case("H-0002[1]", HitTestingAndCssSupport);
        Case("H-0002[2]", HitTestingTracksRemoval);
        Case("H-0003[1]", ErrorEventPayloadAndTarget);
        Case("H-0003[2]", OnErrorLegacySignatureAndCancellation);
        Case("H-0004[1]", () => WebGlProbeWarnsOnce("webgl"));
        Case("H-0004[2]", () => WebGlProbeWarnsOnce("experimental-webgl"));
        Case("H-0005[1]", () => ThrowingWebGlWarningIsContained("webgl"));
        Case("H-0005[2]", () => ThrowingWebGlWarningIsContained("webgl2"));
        Case("H-0010", CanvasTextUsesFallbackMetrics);
        Case("H-0022", NoScriptVisibilityFollowsScriptMode);
    }

    private static HtmlDocument EarlyPage(string html, int width = 240, int height = 120)
    {
        var page = HtmlDocument.ParseTrusted(html);
        try
        {
            page.Layout(new TestTextEngine(), new Size(width, height));
            return page;
        }
        catch
        {
            page.Dispose();
            throw;
        }
    }

    private static void SvgGeometryMutation()
    {
        using var page = EarlyPage("""
            <style>body{margin:0}#art{display:block;width:40px;height:20px}</style>
            <svg id=art viewBox="0 0 40 20"><rect id=shape x=1 y=2 width=8 height=6 fill="red"/></svg>
            """);
        var initial = page.GetBoundingClientRect("art");
        Require(initial.Width == 40 && initial.Height == 20, $"SVG viewport geometry {initial}");
        page.SetAttribute("shape", "width", "14");
        page.AdvanceFrame(16);
        var after = page.GetBoundingClientRect("art");
        Require(after == initial, $"shape-only SVG geometry changed its viewport {after}");
    }

    private static void SvgStylesheetMutation()
    {
        using var page = EarlyPage("""
            <style id=sheet>body{margin:0}#art{display:block;width:40px;height:20px}</style>
            <svg id=art viewBox="0 0 40 20"><rect width=40 height=20 fill="blue"/></svg>
            """);
        var before = page.GetBoundingClientRect("art");
        page.SetText("sheet", "body{margin:0}#art{display:block;width:72px;height:24px}");
        var after = page.GetBoundingClientRect("art");
        Require(before.Width == 40 && before.Height == 20 && after.Width == 72 && after.Height == 24,
            $"SVG stylesheet mutation was not observable {before}/{after}");
    }

    private static void HitTestingAndCssSupport()
    {
        using var page = EarlyPage("""
            <style>body{margin:0}#under,#over{position:absolute;left:0;top:0;width:60px;height:40px}#over{z-index:2}</style>
            <div id=under></div><div id=over></div>
            <output id=log></output>
            <script>const hit=document.elementFromPoint(5,5);log.textContent=[hit&&hit.id,CSS.supports('display','grid'),CSS.supports('display','not-a-mode')].join('|')</script>
            """);
        Require(page.GetText("log") == "over|true|false", $"hit test or feature query mismatch {page.GetText("log")}");
    }

    private static void HitTestingTracksRemoval()
    {
        using var page = EarlyPage("""
            <style>body{margin:0}#under,#over{position:absolute;left:0;top:0;width:60px;height:40px}#over{z-index:2}</style>
            <div id=under></div><div id=over></div><output id=log></output>
            <script>log.textContent=document.elementFromPoint(5,5).id</script>
            """);
        Require(page.GetText("log") == "over", "initial topmost target missing");
        page.Evaluate("document.getElementById('over').remove(); document.getElementById('log').textContent=document.elementFromPoint(5,5).id");
        Require(page.GetText("log") == "under", "hit testing retained a removed overlay");
    }

    private static void ErrorEventPayloadAndTarget()
    {
        using var page = EarlyPage("<output id=log></output><script>" + """
            const payload={tag:'identity'};
            const event=new ErrorEvent('error',{message:'broken',filename:'inline.js',lineno:7,colno:3,error:payload,cancelable:true,bubbles:true});
            let seen='';
            window.addEventListener('error',e=>{seen=[e instanceof ErrorEvent,e.target===window,e.currentTarget===window,e.eventPhase,e.message,e.filename,e.lineno,e.colno,e.error===payload,e.isTrusted].join('|')},{once:true});
            const accepted=window.dispatchEvent(event);
            log.textContent=seen+'|'+accepted+'|'+event.currentTarget;
            """ + "</script>");
        Require(page.GetText("log") == "true|true|true|2|broken|inline.js|7|3|true|false|true|null",
            $"ErrorEvent payload or target semantics changed {page.GetText("log")}");
    }

    private static void OnErrorLegacySignatureAndCancellation()
    {
        using var page = EarlyPage("<output id=log></output><script>" + """
            let args='';
            window.onerror=(message,source,line,column,error)=>{args=[message,source,line,column,error.tag].join('|');return true};
            const accepted=window.dispatchEvent(new ErrorEvent('error',{message:'bad',filename:'asset.js',lineno:9,colno:4,error:{tag:'payload'},cancelable:true}));
            log.textContent=args+'|'+accepted;
            """ + "</script>");
        Require(page.GetText("log") == "bad|asset.js|9|4|payload|false",
            $"window.onerror arguments or preventDefault result changed {page.GetText("log")}");
    }

    private static void WebGlProbeWarnsOnce(string contextType)
    {
        using var page = HtmlDocument.ParseTrusted("<canvas id=c></canvas><output id=log></output><script>" +
            $"let warnings=0;let errors=0;console.warn=()=>warnings++;const c=document.getElementById('c');" +
            $"const first=c.getContext('{contextType}');const second=c.getContext('webgl2');" +
            "log.textContent=[first===null,second===null,warnings].join('|')</script>");
        int scriptErrors = 0;
        page.ScriptError += (_, _) => scriptErrors++;
        page.Layout(new TestTextEngine(), new Size(240, 120));
        Require(page.GetText("log") == "true|true|1" && page.WebGlRequested && scriptErrors == 0,
            $"WebGL fallback did not warn once or raised a script error {page.GetText("log")}");
    }

    private static void ThrowingWebGlWarningIsContained(string contextType)
    {
        using var page = HtmlDocument.ParseTrusted("<canvas id=c></canvas><output id=log></output><script>" +
            $"console.warn=()=>{{throw Error('console hook')}};const result=document.getElementById('c').getContext('{contextType}');" +
            "log.textContent=String(result===null)</script>");
        int scriptErrors = 0;
        page.ScriptError += (_, _) => scriptErrors++;
        page.Layout(new TestTextEngine(), new Size(240, 120));
        Require(page.GetText("log") == "true" && page.WebGlRequested,
            $"throwing console hook broke WebGL fallback {page.GetText("log")}");
        Require(scriptErrors == 0, $"throwing console hook leaked a script error {scriptErrors}");
    }

    private static void CanvasTextUsesFallbackMetrics()
    {
        using var page = EarlyPage("<canvas id=c width=160 height=60></canvas><output id=log></output><script>" + """
            const ctx=document.getElementById('c').getContext('2d');
            ctx.font='20px FontThatDoesNotExist';
            const first=ctx.measureText('fallback');
            ctx.font='20px sans-serif';
            const second=ctx.measureText('fallback');
            log.textContent=[first.width,first.actualBoundingBoxAscent,second.width,second.actualBoundingBoxAscent].join('|');
            """ + "</script>");
        var values = page.GetText("log").Split('|');
        Require(values.Length == 4 && values.All(value => float.TryParse(value, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var n) && float.IsFinite(n) && n > 0) &&
            float.Parse(values[0], System.Globalization.CultureInfo.InvariantCulture) == float.Parse(values[2], System.Globalization.CultureInfo.InvariantCulture),
            $"unavailable Canvas font did not use consistent fallback metrics {page.GetText("log")}");
    }

    private static void NoScriptVisibilityFollowsScriptMode()
    {
        using var trusted = EarlyPage("<noscript id=fallback>fallback</noscript><div id=normal>normal</div>");
        using var inert = HtmlDocument.ParseUntrusted("<noscript id=fallback>fallback</noscript><div id=normal>normal</div>");
        inert.Layout(new TestTextEngine(), new Size(240, 120));
        var enabledFallback = trusted.GetBoundingClientRect("fallback");
        var inertFallback = inert.GetBoundingClientRect("fallback");
        Require(enabledFallback.Width == 0 && enabledFallback.Height == 0 && inertFallback.Width > 0 && inertFallback.Height > 0,
            $"noscript visibility did not follow script mode {enabledFallback}/{inertFallback}");
        trusted.SetText("fallback", "changed");
        inert.SetText("fallback", "changed");
        Require(trusted.GetText("fallback") == "changed" && inert.GetText("fallback") == "changed",
            "noscript content did not remain mutable");
    }
}
