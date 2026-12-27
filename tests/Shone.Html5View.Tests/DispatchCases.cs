using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static partial class Program
{
    private static void RecognizeSource(bool complete)
    {
        const string content = "<title>Travel</title><section id=page>North";
        using var page = HtmlDocument.Parse(complete ? "\uFEFF \n<!-- preface --><!doctype html>" + content + "</section>" : content);
        var dom = page.Dom;
        int title = dom.QueryWithin(dom.Head, "title");
        Require(title > 0 && dom.TextContent(title) == "Travel" && page.GetText("page") == "North", "document or fragment lost markup");
        page.SetText("page", "<aside>South</aside>");
        Require(dom.Query("aside") < 0 && page.GetText("page") == "<aside>South</aside>", "text treated as markup");
    }

    private static HtmlDocument Interactive(string script)
    {
        var page = HtmlDocument.ParseTrusted("""
            <main id=left><button id=key style="width:90px;height:38px">Open</button></main>
            <aside id=right></aside><output id=trace></output>
            <script>
            const find = id => document.getElementById(id);
            const key = find('key'), trace = find('trace');
            """ + script + "</script>");
        page.Layout(new TestTextEngine(), new Size(250, 120));
        page.AdvanceFrame(0);
        return page;
    }

    private static void Press(HtmlDocument doc)
    {
        var r = doc.GetBoundingClientRect("key");
        doc.Click(new Point(r.Left + 6, r.Top + 6));
    }

    private static void DispatchSnapshot()
    {
        using var page = Interactive("""
            const note = (target, code, action) => function(ev) {
                trace.textContent += ev.currentTarget === this && this === target &&
                    ev.target === key && ev.type === 'click' ? code : '?';
                if (action) action(ev);
            };
            const log = note(key,'+'), obsolete = note(key,'-');
            const move = note(key,'K', ev => {
                key.removeEventListener('click',obsolete);
                key.addEventListener('click',log);
                find('right').appendChild(key);
                Promise.resolve().then(()=>trace.textContent += ev.currentTarget === null ? '.' : '!');
            });
            for (const fn of [move,move,obsolete]) key.addEventListener('click',fn);
            for (const [obj,code] of [[find('left'),'L'],[find('right'),'R'],[document,'D'],[window,'W']])
                obj.addEventListener('click',note(obj,code));
            """);
        // Both activation paths finish the dispatch before running queued jobs.
        page.Evaluate("document.getElementById('key').click()");
        Require(page.GetText("trace") == "KLDW.", "first dispatch " + page.GetText("trace"));
        Require(page.Dom.Parent(page.Dom.ById("key")) == page.Dom.ById("right"), "button did not move");
        page.Evaluate("document.getElementById('key').click()");
        Require(page.GetText("trace") == "KLDW.K+RDW.", "second dispatch " + page.GetText("trace"));
        Press(page);
        Require(page.GetText("trace") == "KLDW.K+RDW.K+RDW.", "host event checkpoints " + page.GetText("trace"));
    }

    private static void StopAtTarget()
    {
        using var page = Interactive("""
            function block(ev) { ev.stopPropagation(); key.textContent='A'; }
            key.addEventListener('click',block,{once:true});
            key.addEventListener('click',()=>key.textContent+='B');
            find('left').addEventListener('click',()=>key.textContent+='C');
            window.addEventListener('click',()=>key.textContent+='D');
            """);
        int notifications = 0;
        page.Attach(() => notifications++);
        // Attach schedules a frame. Drain it before counting notifications caused by clicks.
        Require(page.NeedsFrame && notifications == 0, "expected a pending attachment frame");
        page.AdvanceFrame(1);
        Press(page);
        Require(page.GetText("key") == "AB" && notifications == 1, $"stop propagation {page.GetText("key")}/{notifications}");
        page.AdvanceFrame(16);
        Press(page);
        Require(page.GetText("key") == "ABBCD" && notifications == 2, "once listener blocked next bubble or frame");
        page.Detach();
    }

    private static void OuterReplacement()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <table><tbody id=rows><tr id=source><td>Draft &amp; notes</td></tr><tr id=end><td>Z</td></tr></tbody></table>
            <article id=panel><i id=unused>gone</i></article><output id=status></output>
            <script>
            const byId = name=>document.getElementById(name), saved=byId('source');
            saved.outerHTML='<tr id=north><td>N</td></tr><tr id=south><td>S</td></tr>';
            saved.outerHTML='<tr id=ghost></tr>';
            const staging=document.createDocumentFragment(), mark=document.createElement('b');
            staging.appendChild(mark);
            mark.outerHTML='<em id=label>West</em> coast';
            byId('panel').appendChild(staging);
            byId('unused').outerHTML=null;
            if (!mark.isConnected && !saved.isConnected && saved.outerHTML.includes('Draft &amp; notes')) {
                try { document.documentElement.outerHTML = '<html></html>'; }
                catch(ex) { byId('status').textContent = ex.name; }
            }
            </script>
            """);
        page.Layout(new TestTextEngine(), new Size(400, 200));
        Require(page.GetText("status") == "NoModificationAllowedError", "detached serialization or document protection");
        var dom = page.Dom;
        int row = dom.FirstChild(dom.ById("rows"));
        foreach (string name in new[] { "north", "south", "end" })
        {
            Require(row > 0 && dom.Tag(row) == "tr" && row == dom.ById(name), "table context " + name);
            row = dom.NextSibling(row);
        }
        Require(row < 0 && page.GetText("north") == "N" && page.GetText("panel") == "West coast", "fragment text or row count");
        Require(dom.ById("source") < 0 && dom.ById("ghost") < 0 && dom.ById("unused") < 0, "obsolete ID retained");
        int original = dom.ById("label"), panel = dom.ById("panel"), changes = 0;
        dom.Changed += (id, change, _) => { if (id == panel && change == DomChange.Children) changes++; };
        RequireThrows<InvalidOperationException>(() => dom.SetOuterHtml(original,
            "<b id=speculative>" + string.Concat(Enumerable.Repeat("<span>", 300))), "excessive depth accepted");
        Require(changes == 0 && dom.ById("speculative") < 0 && dom.ById("label") == original &&
            page.GetText("panel") == "West coast", "failed replacement was observable");
        page.Evaluate("byId('label').outerHTML='<strong id=label>East</strong>'");
        Require(changes == 1 && !dom.Connected(original), "replacement notification count or detached handle");
        Require(page.GetText("panel") == "East coast" && dom.Tag(dom.ById("label")) == "strong", "same-ID replacement");
    }
}
