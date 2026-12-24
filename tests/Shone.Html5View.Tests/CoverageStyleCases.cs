using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static partial class Program
{
    private static void CoverageStyle()
    {
        Case("H-0023", PercentagePaddingAndTransform);
        Case("H-0024", GridComputedTracksInvalidate);
        Case("H-0025", InheritedValuesWithoutLayout);
        Case("H-0026", ComputedStyleRefreshesAfterMutation);
        Case("H-0027", AnimationListsCascadeIndependently);
        Case("H-0028", AnimationNoneAndInvalidDeclarations);
        Case("H-0029", DimensionalAnimationTimeMath);
        Case("H-0030", SparseKeyframesResolveVariables);
        Case("H-0031", ImportantAnimationTracksAreIndependent);
        Case("H-0032", SuppressedAnimationKeepsTimeline);
        Case("H-0033", CssTimingFunctionsAtStops);
        Case("H-0034", InvalidTimingFunctionsAreRejected);
        Case("H-0035", ElementAnimateInterpolatesAndPreservesStyle);
        Case("H-0036", AnimationFinishCancelEventsAndPromises);
        Case("H-0037", AnimationUsesDocumentClock);
        Case("H-0038", AnimationTimingBoundariesAndImportantStyle);
        Case("H-0039", InfiniteAlternateAndEffectConstructor);
        Case("H-0040", CssAndWaapiShareFrameClock);
        Case("H-0041", PausedAnimationResumesAfterClockStops);
    }

    private static void PercentagePaddingAndTransform()
    {
        using var page = ScriptPage("""
            <main id=parent style="width:200px;height:100px">
              <div id=box style="box-sizing:border-box;width:100px;height:60px;padding:10% 20%;transform:scale(2)"></div>
            </main>
            """, "const box=document.getElementById('box'),s=getComputedStyle(box),r=box.getBoundingClientRect();log.textContent=[s.paddingTop,s.paddingLeft,s.width,s.height,r.width,r.height].join('|')");
        Require(page.GetText("log") == "20px|40px|100px|60px|200|120", "used padding or transformed/untransformed border box mismatch: " + page.GetText("log"));
        page.SetAttribute("parent", "style", "width:300px;height:100px");
        page.Evaluate("{const refreshed=getComputedStyle(document.getElementById('box'));log.textContent=[refreshed.paddingTop,refreshed.paddingLeft,refreshed.width,refreshed.height].join('|')}");
        Require(page.GetText("log") == "30px|60px|120px|60px", "used padding did not follow the containing block width or box-sizing minimum: " + page.GetText("log"));
    }

    private static void GridComputedTracksInvalidate()
    {
        using var page = ScriptPage("""
            <div id=grid style="display:grid;width:100px;grid-template-columns:40px 1fr;grid-template-rows:12px;grid-auto-rows:auto;gap:2px">
              <div>a</div><div>b</div><div>c</div><div id=label>short</div>
            </div>
            """, "log.textContent=getComputedStyle(document.getElementById('grid')).gridTemplateRows");
        var before = page.GetText("log");
        Require(before.StartsWith("12px ", StringComparison.Ordinal) && before.Split(' ').Length == 2,
            "computed grid rows omitted the implicit row: " + before);
        page.SetText("label", "a much longer label that wraps over several lines");
        page.Evaluate("log.textContent=getComputedStyle(document.getElementById('grid')).gridTemplateRows");
        var after = page.GetText("log");
        Require(after.StartsWith("12px ", StringComparison.Ordinal) && after != before,
            $"final grid tracks did not refresh after an item size change {before}/{after}");
    }

    private static void InheritedValuesWithoutLayout()
    {
        using var page = HtmlDocument.Parse("""
            <main style="font-size:20px;color:#123456;--edge:3px;text-decoration-line:underline;text-decoration-color:currentColor">
              <div id=child style="font-size:2em;padding:var(--edge);text-decoration-color:inherit"></div>
            </main>
            """);
        var style = Style(page, "child");
        Require(style.FontSize == 40 && style.PaddingTop == 3 && style.PaddingLeft == 3 &&
            style.Foreground == style.DecorationColor && !page.Initialized,
            $"inherited units, variables, or decoration color required layout or changed values {style.FontSize}/{style.PaddingTop}");
        page.SetAttribute("child", "style", "font-size:30px;padding:var(--edge);text-decoration-color:inherit");
        style = Style(page, "child");
        Require(style.FontSize == 30 && style.PaddingTop == 3 && style.Foreground == style.DecorationColor,
            "computed values did not update after a declaration mutation");
    }

    private static void ComputedStyleRefreshesAfterMutation()
    {
        using var page = ScriptPage("<div id=box style='width:20px;color:red'></div>", "const box=document.getElementById('box'),live=getComputedStyle(box);log.textContent=live.width+'|'+live.color");
        Require(page.GetText("log").StartsWith("20px|", StringComparison.Ordinal), "initial computed style was unavailable");
        page.SetAttribute("box", "style", "width:35px;color:blue");
        page.Evaluate("log.textContent=live.width+'|'+live.color");
        Require(page.GetText("log").StartsWith("35px|", StringComparison.Ordinal) && page.GetText("log").Contains("0, 0, 255", StringComparison.Ordinal),
            "a live computed style did not refresh after layout publication and mutation: " + page.GetText("log"));
        page.Evaluate("box.style.width='48px';log.textContent=live.width");
        Require(page.GetText("log") == "48px", "synchronous script mutation was not visible through the existing style object");
    }

    private static void AnimationListsCascadeIndependently()
    {
        using var page = ScriptPage("""
            <style>
              @keyframes drift { from { opacity:0 } to { opacity:1 } }
              @keyframes fade { from { opacity:1 } to { opacity:0 } }
              #box { animation:drift 2s linear 3 both, fade 4s ease 2 forwards; animation-name:drift,fade,drift; }
            </style><div id=box></div>
            """, "const s=getComputedStyle(document.getElementById('box'));log.textContent=[s.animationName,s.animationDuration,s.animationIterationCount,s.animationFillMode].join('|')");
        Require(page.GetText("log") == "drift, fade, drift|2s, 4s, 2s|3, 2, 3|both, forwards, both",
            "animation longhands did not cascade independently or repeat by the name-list length: " + page.GetText("log"));
    }

    private static void AnimationNoneAndInvalidDeclarations()
    {
        using var page = ScriptPage("""
            <style>
              @keyframes pulse { from { opacity:0 } to { opacity:1 } }
              #box { animation:pulse 2s linear 4 both reverse paused; animation:none;
                animation-duration:5s!important; animation-direction:alternate!important;
                animation:pulse 1s ease 3 forwards; animation-duration:-1s; }
            </style><div id=box></div>
            """, "const s=getComputedStyle(document.getElementById('box'));log.textContent=[s.animationName,s.animationDuration,s.animationIterationCount,s.animationFillMode,s.animationDirection,s.animationTimingFunction,s.animationPlayState].join('|')");
        Require(page.GetText("log") == "pulse|5s|3|forwards|alternate|ease|running",
            "animation shorthand reset or invalid declaration changed a valid/important component: " + page.GetText("log"));
    }

    private static void DimensionalAnimationTimeMath()
    {
        using var page = ScriptPage("""
            <style>
              @keyframes wait { from { opacity:0 } to { opacity:1 } }
              #box { animation-name:wait; animation-duration:calc((1s + 2s) * 2 / 3); animation-delay:calc(2s + 250ms); }
            </style><div id=box></div>
            """, "const s=getComputedStyle(document.getElementById('box'));log.textContent=s.animationDuration+'|'+s.animationDelay");
        Require(page.GetText("log") == "2s|2.25s", "dimensional/scalar time expressions did not resolve: " + page.GetText("log"));
    }

    private static void SparseKeyframesResolveVariables()
    {
        using var page = ScriptPage("""
            <style>
              @keyframes sparse { 0% { opacity:var(--low)!important;transform:translateX(var(--start)) } 50% { transform:translateX(10px) } 100% { opacity:var(--high)!important;transform:translateX(var(--end)) } }
              #box { --low:0;--high:1;--start:0px;--end:20px;opacity:.25;animation:sparse 100ms linear both; }
            </style><div id=box></div>
            """, "const s=getComputedStyle(document.getElementById('box'));log.textContent=s.opacity+'|'+s.transform");
        page.AdvanceFrame(25);
        page.Evaluate("log.textContent=getComputedStyle(document.getElementById('box')).transform");
        Require(page.GetText("log").Contains(", 5, 0", StringComparison.Ordinal),
            "sparse transform track did not interpolate between the resolved first keyframe and midpoint: " + page.GetText("log"));
        page.SetAttribute("box", "style", "--low:0;--high:1;--start:0px;--end:40px;opacity:.25;animation:sparse 100ms linear both");
        page.AdvanceFrame(75);
        page.Evaluate("{const refreshed=getComputedStyle(document.getElementById('box'));log.textContent=refreshed.opacity+'|'+refreshed.transform}");
        Require(page.GetText("log").StartsWith("0.25|", StringComparison.Ordinal) && page.GetText("log").Contains(", 25, 0", StringComparison.Ordinal),
            "important keyframe opacity should be ignored while sparse variables are re-resolved: " + page.GetText("log"));
    }

    private static void ImportantAnimationTracksAreIndependent()
    {
        using var page = ScriptPage("""
            <style>
              @keyframes mix { from { opacity:0;transform:translateX(0px) } to { opacity:1;transform:translateX(100px) } }
              #box { opacity:.7!important;transform:scale(2);animation:mix 100ms linear both; }
            </style><div id=box style="width:10px;height:10px"></div>
            """, "const box=document.getElementById('box'),a=box.getAnimations()[0];a.currentTime=50;log.textContent=getComputedStyle(box).opacity+'|'+getComputedStyle(box).transform");
        var values = page.GetText("log").Split('|');
        Require(values.Length == 2 && Math.Abs(float.Parse(values[0], System.Globalization.CultureInfo.InvariantCulture) - .7f) < .01f &&
            values[1].Contains("matrix", StringComparison.Ordinal), "important opacity suppressed unrelated transform track or lost base style: " + page.GetText("log"));
    }

    private static void SuppressedAnimationKeepsTimeline()
    {
        using var page = ScriptPage("""
            <style>
              @keyframes blocked { from { transform:translateX(0px) } to { transform:translateX(100px) } }
              #box { transform:scale(2)!important;animation:blocked 100ms linear both; }
            </style><div id=box></div>
            """, "const box=document.getElementById('box'),a=box.getAnimations()[0];log.textContent=[box.getAnimations().length,a.animationName,a.playState,a.currentTime].join('|')");
        Require(page.GetText("log") == "1|blocked|running|0", "a fully suppressed keyframe track lost its animation identity: " + page.GetText("log"));
        page.AdvanceFrame(40);
        page.Evaluate("{const current=document.getElementById('box').getAnimations()[0];log.textContent=[current.animationName,current.currentTime,current.playState].join('|')}");
        Require(page.GetText("log").StartsWith("blocked|", StringComparison.Ordinal) && page.GetText("log").EndsWith("|running", StringComparison.Ordinal),
            "suppressed animation did not keep advancing on its timeline: " + page.GetText("log"));
    }

    private static void CssTimingFunctionsAtStops()
    {
        string[] functions = ["linear", "ease", "ease-in", "ease-out", "ease-in-out", "step-start", "step-end",
            "steps(4,start)", "steps(4,end)", "cubic-bezier(.25,.1,.25,1)", "linear(0, .5 50%, 1)"];
        foreach (var text in functions)
        {
            Require(CssEasing.Parse(text, out var curve), "valid timing function was rejected: " + text);
            float start = text == "step-start" ? 1 : text == "steps(4,start)" ? .25f : 0;
            Require(Math.Abs(curve.Evaluate(0) - start) < .0001f && Math.Abs(curve.Evaluate(1) - 1) < .0001f,
                "timing function did not sample its CSS stop endpoints: " + text);
        }
        Require(CssEasing.Parse("steps(4,end)", out var steps) && steps.Evaluate(.5f) == .5f,
            "step timing did not sample an internal stop");
        Require(CssEasing.Parse("linear(0, .5 50%, 1)", out var linear) && linear.Evaluate(.5f) == .5f,
            "piecewise linear timing did not sample its declared stop");
    }

    private static void InvalidTimingFunctionsAreRejected()
    {
        foreach (string text in new[] { "steps(0)", "steps(2,sideways)", "cubic-bezier(-.1,0,.5,1)", "cubic-bezier(0,0,1.1,1)", "linear(0, .5 50px, 1)" })
            Require(!CssEasing.Parse(text, out _), "invalid timing function was accepted: " + text);
    }

    private static void ElementAnimateInterpolatesAndPreservesStyle()
    {
        using var page = ScriptPage("<div id=box style='opacity:.2;color:blue'></div>", "const box=document.getElementById('box'),a=box.animate([{opacity:0},{opacity:1}],{duration:100,fill:'both'});a.currentTime=50;log.textContent=[getComputedStyle(box).opacity,getComputedStyle(box).color,a.effect.target===box].join('|')");
        var fields = page.GetText("log").Split('|');
        Require(fields.Length == 3 && Math.Abs(float.Parse(fields[0], System.Globalization.CultureInfo.InvariantCulture) - .5f) < .01f &&
            fields[1].Contains("0, 0, 255", StringComparison.Ordinal) && fields[2] == "true",
            "Element.animate did not interpolate its effect while retaining unrelated author styles: " + page.GetText("log"));
    }

    private static void AnimationFinishCancelEventsAndPromises()
    {
        using var page = ScriptPage("<div id=box></div>", """
            const box=document.getElementById('box'),done=[];
            const first=box.animate([{opacity:0},{opacity:1}],{duration:20,fill:'both'});
            first.addEventListener('finish',()=>done.push('finish-event'));
            const firstPromise=first.finished.then(()=>done.push('finish-promise'));
            first.finish();
            const second=box.animate([{opacity:1},{opacity:0}],{duration:200,fill:'both'});
            second.addEventListener('cancel',()=>done.push('cancel-event'));
            const secondPromise=second.finished.catch(e=>done.push(e.name));
            second.cancel();
            Promise.all([firstPromise,secondPromise]).then(()=>log.textContent=done.join('|'));
            """);
        Require(page.GetText("log") == "finish-event|cancel-event|finish-promise|AbortError",
            "finish/cancel handlers or promises did not settle in the expected order: " + page.GetText("log"));
    }

    private static void AnimationUsesDocumentClock()
    {
        using var page = ScriptPage("<div id=box></div>", "const a=document.getElementById('box').animate([{opacity:0},{opacity:1}],{duration:60,fill:'both'});log.textContent=[document.timeline.currentTime,a.currentTime,a.playState].join('|')");
        page.AdvanceFrame(25);
        page.Evaluate("log.textContent=[document.timeline.currentTime,document.getElementById('box').getAnimations().find(a=>a instanceof Animation).currentTime,document.getElementById('box').getAnimations().find(a=>a instanceof Animation).playState].join('|')");
        var fields = page.GetText("log").Split('|');
        Require(fields.Length == 3 && double.Parse(fields[0], System.Globalization.CultureInfo.InvariantCulture) >= 25 &&
            double.Parse(fields[1], System.Globalization.CultureInfo.InvariantCulture) >= 25 && fields[2] == "running",
            "WAAPI animation did not advance with the document clock: " + page.GetText("log"));
        page.AdvanceFrame(75);
        page.Evaluate("log.textContent=document.getElementById('box').getAnimations().find(a=>a instanceof Animation).playState");
        Require(page.GetText("log") == "finished", "animation did not finish at its active end time");
    }

    private static void AnimationTimingBoundariesAndImportantStyle()
    {
        using var page = ScriptPage("<div id=box style='opacity:.75!important'></div>", """
            const box=document.getElementById('box'),a=box.animate([{opacity:0},{opacity:1}],{duration:100,delay:20,fill:'both'});
            a.currentTime=10;const before=a.effect.getComputedTiming();
            a.currentTime=70;const active=a.effect.getComputedTiming();
            a.currentTime=120;const after=a.effect.getComputedTiming();
            log.textContent=[before.progress,active.progress,after.progress,after.currentIteration,getComputedStyle(box).opacity].join('|');
            """);
        Require(page.GetText("log") == "0|0.5|1|0|0.75",
            "computed timing boundaries or important underlying style changed: " + page.GetText("log"));
    }

    private static void InfiniteAlternateAndEffectConstructor()
    {
        using var page = ScriptPage("<div id=box></div>", """
            const box=document.getElementById('box');let message='';
            const effect=new KeyframeEffect(box,{opacity:[0,1]},{duration:100,iterations:Infinity,direction:'alternate',fill:'both'});
            const a=new Animation(effect);a.currentTime=150;
            const timing=effect.getComputedTiming();
            try{new KeyframeEffect(box,[{opacity:0},{opacity:1}],{duration:-1})}catch(e){message=e.name}
            log.textContent=[effect.getTiming().iterations,timing.currentIteration,timing.progress,a.playState,message,effect.getKeyframes().length].join('|');
            """);
        Require(page.GetText("log") == "Infinity|1|0.5|paused|TypeError|2",
            "KeyframeEffect construction, infinite alternation, or timing validation changed: " + page.GetText("log"));
    }

    private static void CssAndWaapiShareFrameClock()
    {
        using var page = ScriptPage("""
            <style>@keyframes cssmotion { from {opacity:0} to {opacity:1} }#box{animation:cssmotion 200ms linear infinite}</style>
            <div id=box></div>
            """, "const box=document.getElementById('box');box.animate([{opacity:0},{opacity:1}],{duration:200,iterations:Infinity});log.textContent=String(document.getAnimations().length)");
        Require(page.GetText("log") == "2", "CSS and WAAPI animations were not both published");
        page.AdvanceFrame(35);
        page.Evaluate("const rows=document.getAnimations();log.textContent=[rows.length,rows[0].currentTime,rows[1].currentTime,document.timeline.currentTime].join('|')");
        var fields = page.GetText("log").Split('|');
        Require(fields.Length == 4 && fields[0] == "2" &&
            Math.Abs(double.Parse(fields[1], System.Globalization.CultureInfo.InvariantCulture) - double.Parse(fields[2], System.Globalization.CultureInfo.InvariantCulture)) < 1 &&
            double.Parse(fields[3], System.Globalization.CultureInfo.InvariantCulture) >= 35,
            "CSS and WAAPI did not sample the same document frame boundary: " + page.GetText("log"));
    }

    private static void PausedAnimationResumesAfterClockStops()
    {
        using var page = ScriptPage("<div id=box></div>", "const a=document.getElementById('box').animate([{opacity:0},{opacity:1}],{duration:500,fill:'both'});a.pause();log.textContent=a.currentTime");
        var paused = double.Parse(page.GetText("log"), System.Globalization.CultureInfo.InvariantCulture);
        page.AdvanceFrame(80);
        page.Evaluate("log.textContent=document.getElementById('box').getAnimations().find(a=>a instanceof Animation).currentTime");
        Require(double.Parse(page.GetText("log"), System.Globalization.CultureInfo.InvariantCulture) == paused,
            "paused animation advanced while the scheduler was stopped");
        page.Evaluate("{const resumedAnimation=document.getElementById('box').getAnimations().find(item=>item instanceof Animation);resumedAnimation.play();log.textContent=resumedAnimation.currentTime+'|'+resumedAnimation.playState}");
        page.AdvanceFrame(105);
        page.Evaluate("{const resumedAnimation=document.getElementById('box').getAnimations().find(item=>item instanceof Animation);log.textContent=resumedAnimation.currentTime+'|'+resumedAnimation.playState}");
        var resumed = page.GetText("log").Split('|');
        Require(resumed.Length == 2 && double.Parse(resumed[0], System.Globalization.CultureInfo.InvariantCulture) > paused && resumed[1] == "running",
            "paused animation did not resume from its frozen current time: " + page.GetText("log"));
        page.Evaluate("{const resumedAnimation=document.getElementById('box').getAnimations().find(item=>item instanceof Animation);resumedAnimation.cancel();log.textContent=resumedAnimation.playState}");
        Require(page.GetText("log") == "idle", "cancel did not stop a resumed animation");
    }
}
