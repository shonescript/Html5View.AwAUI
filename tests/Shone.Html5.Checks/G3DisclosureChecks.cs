using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static class G3DisclosureChecks
{
    internal static void Run()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <style>body{margin:0}details{line-height:20px}</style>
            <details name=g open id=a><div style='height:24px'>A</div></details>
            <details name=g open id=b><summary>B</summary><div style='height:36px'>B</div></details>
            <details name=G open id=c></details><div id=out></div>
            <script>
            const a=document.getElementById('a'),b=document.getElementById('b'),c=document.getElementById('c');
            if(!a.open||b.open||!c.open||a.querySelector('summary'))throw Error('group parsing or synthetic node');
            </script>
            """);
        page.Layout(new TestTextEngine(), new Size(320,180));
        page.AdvanceFrame(0);
        page.Evaluate("""
            const out=document.getElementById('out');
            a.ontoggle=e=>out.textContent+='a'+e.oldState+e.newState;
            b.addEventListener('toggle',e=>{if(e.bubbles||e.cancelable)throw Error('toggle flags');out.textContent+='b'+e.oldState+e.newState;});
            b.open=true;b.open=false;b.open=true;
            if(a.open||!b.open||!c.open||out.textContent)throw Error('synchronous exclusivity/asynchronous toggle');
            """);
        page.AdvanceFrame(1);
        Check(page.GetText("out") == "bclosedopenaopenclosed", "coalesced toggle: "+page.GetText("out"));
        Check(page.GetBoundingClientRect("a").Height == 20, "missing default summary");
        page.Evaluate("a.addEventListener('click',e=>e.preventDefault(),{once:true})");
        page.Click(new Point(4, 8));
        Check(page.GetBoundingClientRect("a").Height == 20, "cancel default summary");
        page.Click(new Point(4, 8));
        var rect = page.GetBoundingClientRect("a");
        Check(rect.Height == 44 && page.GetBoundingClientRect("b").Height == 20, "default summary click");
        page.RecalculateForComparison();
        Check(page.GetBoundingClientRect("a") == rect, "incremental geometry");
        page.Evaluate("""
            a.remove(); b.open=true; document.body.appendChild(a);
            if(a.open||!b.open)throw Error('insertion priority');
            c.name='g'; if(c.open||!b.open)throw Error('renaming group');
            a.innerHTML='<summary style="height:30px">real</summary>';
            if(a.offsetHeight!==30)throw Error('fallback not removed');
            """);
        Console.WriteLine("G3 details PASS: groups, insertion, fallback summary and deferred toggle");
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException(message);
    }
}
