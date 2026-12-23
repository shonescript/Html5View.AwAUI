using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static class G3MediaChecks
{
    internal static void Run()
    {
        var landscape = new MediaViewport(800, 600, 1.25f);
        var portrait = new MediaViewport(600, 800, 1.25f);
        Check(MediaQuery.Parse("(width: 800px)").Matches(landscape), "exact CSS width");
        Check(MediaQuery.Parse("(min-width: 799px) and (max-width: 801px)").Matches(landscape), "width bounds and conjunction");
        Check(MediaQuery.Parse("(orientation: landscape)").Matches(landscape), "landscape orientation");
        Check(!MediaQuery.Parse("(orientation: landscape)").Matches(portrait), "portrait rejects landscape");
        Check(MediaQuery.Parse("(orientation: portrait)").Matches(portrait), "portrait orientation");
        Check(MediaQuery.Parse("(resolution: 1.25dppx)").Matches(landscape), "DPR resolution");
        Check(MediaQuery.Parse("(min-resolution: 120dpi)").Matches(landscape), "dpi conversion");
        Check(MediaQuery.Parse("screen and (max-height: 600px), (width: 1px)").Matches(landscape), "comma alternatives");
        Check(!MediaQuery.Parse("(width: 800foo)").Matches(landscape), "unsupported unit rejects");
        Check(MediaQuery.Parse("(width >= 800px) and (height < 601px)").Matches(landscape), "range operators");
        Check(!MediaQuery.Parse("(unknown: 1px)").Matches(landscape), "unknown feature rejects");
        Check(MediaQuery.Parse("not (orientation: portrait)").Matches(landscape), "not query");
        Check(!MediaQuery.Parse("(min-width: 1px)").Matches(new MediaViewport(float.NaN, 100, 1)), "nonfinite viewport rejects");
        Check(MediaQuery.Parse("only SCREEN and (orientation: portrait)").Matches(new(600, 600, 1)), "square is portrait");
        Check(MediaQuery.Parse("not print").Matches(landscape), "screen is not print");
        Check(MediaQuery.Parse("(resolution: 1.25x) and (-webkit-min-device-pixel-ratio: 1.25)").Matches(landscape), "pixel ratio");
        Check(MediaQuery.Parse("(height: 37.5em) and (min-width: 50rem)").Matches(landscape), "initial font units");
        foreach (string invalid in new[] { "and", "only", "screen and", "screen (width:800px)", "(width: 800 px)", "(width:800.01px)",
            "(resolution: 1.251dppx)", "(width: 100%)", "(resolution: 1.25)", "(width: 800px) (height:600px)", "not (width: broken)", new string('a', 4097) })
            Check(!MediaQuery.Parse(invalid).Matches(landscape), "invalid or unequal: " + invalid);
        CheckChanges();
        Console.WriteLine("G3 media query parsing and matchMedia changes PASS");
    }

    private static void CheckChanges()
    {
        var text = new TestTextEngine();
        using var page = HtmlDocument.ParseTrusted("""
            <body><div id=out></div><script>
            const out=document.getElementById('out'), wide=matchMedia('(min-width: 700px)'),
              sharp=window.matchMedia('(min-resolution: 1.5dppx)');
            if (!wide.matches || sharp.matches || innerWidth!==800 || window.innerHeight!==600 || devicePixelRatio!==1.25)
              throw Error('initial viewport');
            const removed=()=>out.textContent+='X';
            wide.addListener(removed); wide.removeListener(removed);
            wide.addEventListener('change',function(e){
              if(this!==wide || e.target!==wide || e.currentTarget!==wide || e.media!==wide.media || e.matches!==wide.matches ||
                 e.bubbles || e.cancelable || sharp.matches!==(devicePixelRatio>=1.5)) throw Error('change state');
              out.textContent+=e.matches?'W':'N';
              Promise.resolve().then(()=>out.textContent+='p');
            });
            wide.onchange=removed;
            wide.onchange=function(){out.textContent+=innerWidth;wide.onchange=null;};
            sharp.onchange=e=>out.textContent+=e.matches?'H':'L';
            </script></body>
            """);
        page.Layout(text, new Size(800, 600), 1.25f);
        page.Layout(text, new Size(760, 800), 1.25f);
        Check(page.GetText("out") == "", "no initial or same-side events");
        page.Layout(text, new Size(600, 800), 1.5f);
        Check(page.GetText("out") == "Np600H", "atomic matches and change order: " + page.GetText("out"));
        page.Layout(text, new Size(600, 800), 1.5f);
        page.Layout(text, new Size(600, 800), 1.25f);
        page.Layout(text, new Size(700, 800), 1.25f);
        Check(page.GetText("out") == "Np600HLWp", "DPR-only resize and reverse crossing: " + page.GetText("out"));
    }

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException("G3 media: " + label);
    }
}
