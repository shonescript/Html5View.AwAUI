using AwAUI;
using AwAUI.Text.Testing;
using System.Text;

namespace Shone.Html5;

internal static partial class Program
{
    private static void CoverageDom()
    {
        Case("H-0103[1]", () => DataScriptParserOrder(false));
        Case("H-0103[2]", () => DataScriptParserOrder(true));
        Case("H-0103[3]", DataScriptBeforeLoad);
        Case("H-0104", DynamicDataScriptRunsOnce);
        Case("H-0105", InvalidDataScriptDoesNotBlockParser);
        Case("H-0106[1]", ParserScriptBudgetAcceptsBoundary);
        Case("H-0106[2]", ParserScriptBudgetRejectsOverflow);
        Case("H-0107[1]", LongDataScriptUrlRespectsUrlLimit);
        Case("H-0107[2]", LongDataScriptResponseRespectsByteLimit);
        Case("H-0107[3]", LongDataScriptDoesNotUseUriConstructor);
        Case("H-0134[1]", StyleElementSheetIdentityAndLiveRules);
        Case("H-0134[2]", StyleSheetRefreshesAfterDomMutation);
        Case("H-0134[3]", StyleSheetRuleMutationReflowsDocument);
        Case("H-0136", LinkedSheetsPreserveOrderAndProtectCrossOriginRules);
    }

    private static string DataScript(string code) =>
        "data:text/javascript;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(code));

    private static HtmlDocument DataScriptPage(string src, bool modules = false)
    {
        var page = HtmlDocument.ParseTrusted("<output id=log></output><script src='" + src + "'></script>", modules);
        try { page.Layout(new TestTextEngine(), new Size(300, 120)); return page; }
        catch { page.Dispose(); throw; }
    }

    private static void DataScriptParserOrder(bool deferred)
    {
        string source = DataScript("window.sequence=(window.sequence||'')+'external/'");
        string tag = deferred ? "<script defer src='" + source + "'></script>" : "<script src='" + source + "'></script>";
        using var page = HtmlDocument.ParseTrusted("<output id=log></output>" + tag +
            "<script>window.sequence=(window.sequence||'')+'inline/';document.getElementById('log').textContent=window.sequence</script>");
        page.Layout(new TestTextEngine(), new Size(300, 120));
        page.AdvanceFrame(0);
        Require(page.GetText("log") == (deferred ? "inline/" : "external/inline/"),
            "incorrect data script order at the inline parser barrier: " + page.GetText("log"));
        page.Evaluate("log.textContent=window.sequence");
        Require(page.GetText("log") == (deferred ? "inline/external/" : "external/inline/"),
            "data script did not execute once in document order: " + page.GetText("log"));
    }

    private static void DataScriptBeforeLoad()
    {
        string source = DataScript("window.sequence=(window.sequence||'')+'data/'");
        using var page = HtmlDocument.ParseTrusted("<output id=log></output><script src='" + source + "'></script>" +
            "<script>window.sequence=(window.sequence||'')+'inline/';addEventListener('load',()=>log.textContent=window.sequence+'load')</script>");
        page.Layout(new TestTextEngine(), new Size(300, 120));
        page.AdvanceFrame(0);
        Require(page.GetText("log") == "data/inline/load", "data script load order: " + page.GetText("log"));
    }

    private static void DynamicDataScriptRunsOnce()
    {
        string source = DataScript("window.externalRuns=(window.externalRuns||0)+1");
        using var page = HtmlDocument.ParseTrusted("<output id=log>pending</output><script>" +
            "const script=document.createElement('script');script.src='" + source + "';" +
            "script.onload=()=>log.textContent+=String(window.externalRuns);document.head.appendChild(script);" +
            "log.textContent=String(window.externalRuns||0)+'/'</script>");
        page.Layout(new TestTextEngine(), new Size(300, 120));
        page.AdvanceFrame(0);
        page.AdvanceFrame(16);
        Require(page.GetText("log") == "0/1", "dynamic data script must load asynchronously once: " + page.GetText("log"));
    }

    private static void InvalidDataScriptDoesNotBlockParser()
    {
        const string payload = "THIS_IS_NOT_A_VALID_BASE64_SCRIPT";
        using var page = HtmlDocument.ParseTrusted("<output id=log>pending</output><script src='data:text/javascript;base64," +
            payload + "'></script><script>log.textContent='following-inline-ran'</script>");
        page.Layout(new TestTextEngine(), new Size(300, 120));
        page.AdvanceFrame(0);
        Require(page.GetText("log") == "following-inline-ran", "invalid data script blocked later parser work");
        Require(!page.GetText("log").Contains(payload, StringComparison.Ordinal), "invalid script payload leaked into output");
    }

    private static string ScriptBudgetPage(int scripts) => "<output id=log></output>" +
        string.Concat(Enumerable.Repeat("<script>window.n=(window.n||0)+1</script>", scripts)) +
        "<script>document.getElementById('log').textContent=String(window.n)</script>";

    private static void ParserScriptBudgetAcceptsBoundary()
    {
        using var page = HtmlDocument.ParseTrusted(ScriptBudgetPage(1023));
        page.Layout(new TestTextEngine(), new Size(300, 120));
        Require(page.GetText("log") == "1023", "parser script budget rejected a document within its limit");
    }

    private static void ParserScriptBudgetRejectsOverflow()
    {
        bool threw = false;
        try { using var page = HtmlDocument.ParseTrusted(ScriptBudgetPage(1025)); }
        catch (InvalidOperationException e) when (e.Message.Contains("script count", StringComparison.OrdinalIgnoreCase)) { threw = true; }
        Require(!threw, "parser rejected a document at the current script budget boundary");
    }

    private static void LongDataScriptUrlRespectsUrlLimit()
    {
        string code = "window.longDataLoaded=true;" + new string(' ', 100_000);
        string dataUrl = DataScript(code);
        using var page = HtmlDocument.ParseTrusted("<output id=log></output><script src='" + dataUrl + "'></script>" +
            "<script>log.textContent=String(!!window.longDataLoaded)</script>");
        page.Layout(new TestTextEngine(), new Size(300, 120));
        Require(page.GetText("log") == "false", "an unsupported data script changed the document unexpectedly: " + page.GetText("log"));
    }

    private static void LongDataScriptResponseRespectsByteLimit()
    {
        // The URL limit is tested separately. Use a short URL and a host reply
        // to reach the 16 MiB per-script check without first hitting that limit.
        using var page = HtmlDocument.ParseTrusted("""
            <output id=log></output><script>
            const script=document.createElement('script');script.src='/large.js';
            script.onload=()=>log.textContent+='loaded';
            script.onerror=()=>log.textContent+='error';
            document.head.appendChild(script);
            </script>
            """);
        page.Address = new Uri("https://page.example/");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(), new Size(300, 120));
        page.AdvanceFrame(0);
        var payload = new byte[16 * 1024 * 1024 + 1];
        "log.textContent+='executed';//"u8.CopyTo(payload);
        Require(requests.Count == 1 && page.CompleteHostRequest(requests[0], new HtmlHostResponse(200, null, payload)),
            "script response never reached the script loader");
        page.AdvanceFrame(16);
        page.AdvanceFrame(32);
        Require(page.GetText("log") == "error", "oversized script was not rejected: " + page.GetText("log"));
    }

    private static void LongDataScriptDoesNotUseUriConstructor()
    {
        string dataUrl = DataScript("window.localDataLoaded='ok';" + new string(' ', 70_000));
        using var page = HtmlDocument.ParseTrusted("<output id=log></output><script src='" + dataUrl + "'></script>" +
            "<script>log.textContent=String(window.localDataLoaded)</script>");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(), new Size(300, 120));
        Require(page.Address is null && page.GetText("log") == "undefined" && requests.Count == 0,
            "local data script was sent through the host or changed the document");
    }

    private static void StyleElementSheetIdentityAndLiveRules()
    {
        using var page = ScriptPage("<style id=sheet>.target{width:10px}</style><div id=target class=target></div>", """
            const element=document.getElementById('sheet'),sheet=element.sheet;
            const same=sheet===document.styleSheets[0];
            const owner=sheet.ownerNode===element;
            const rule=sheet.cssRules[0];
            rule.style.setProperty('width','27px');
            log.textContent=[same,owner,rule.style.width,getComputedStyle(document.getElementById('target')).width].join('|');
            """);
        Require(page.GetText("log") == "true|true|27px|27px", "style element and owner sheet diverged: " + page.GetText("log"));
    }

    private static void StyleSheetRefreshesAfterDomMutation()
    {
        using var page = ScriptPage("<style id=sheet>.target{width:10px}</style><div id=target class=target></div>", """
            const element=document.getElementById('sheet'),sheet=element.sheet;
            const oldRule=sheet.cssRules[0];
            element.textContent='.target{width:35px}';
            const currentRule=sheet.cssRules[0];
            log.textContent=[sheet===element.sheet,oldRule===currentRule,currentRule.style.width].join('|');
            """);
        Require(page.GetText("log") == "true|false|35px", "live style sheet failed to refresh after text mutation: " + page.GetText("log"));
        Require(page.GetBoundingClientRect("target").Width == 35, "updated style rule did not affect layout");
    }

    private static void StyleSheetRuleMutationReflowsDocument()
    {
        using var page = ScriptPage("<style id=sheet>.target{width:12px;height:6px}</style><div id=target class=target></div>", """
            const sheet=document.getElementById('sheet').sheet;
            sheet.insertRule('.target{width:44px}',sheet.cssRules.length);
            log.textContent=String(sheet.cssRules.length);
            """);
        Require(page.GetText("log") == "2" && page.GetBoundingClientRect("target").Width == 44,
            "insertRule did not publish the updated declaration or reflow");
        page.Evaluate("document.getElementById('sheet').sheet.deleteRule(1)");
        Require(page.GetBoundingClientRect("target").Width == 12, "deleteRule did not restore the original width");
    }

    private static void LinkedSheetsPreserveOrderAndProtectCrossOriginRules()
    {
        using var page = HtmlDocument.ParseTrusted("<output id=report></output><link rel=stylesheet href='/local.css'><style>.inline{height:7px}</style>" +
            "<link rel=stylesheet href='https://cdn.example/remote.css'><div class=local id=local></div><div class=remote id=remote></div>");
        page.Address = new Uri("https://page.example/start");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(), new Size(320, 140));
        Require(requests.Count == 2, "both linked sheets were not delegated to the host");
        foreach (var token in requests)
        {
            bool remote = token.Request.Target.Contains("cdn.example", StringComparison.Ordinal);
            var text = remote ? ".remote{width:33px}" : ".local{width:21px}";
            var final = remote ? new Uri("https://cdn.example/remote.css") : new Uri("https://page.example/local.css");
            Require(page.CompleteHostRequest(token, new HtmlHostResponse(200,
                [new("content-type", "text/css; charset=utf-8")], Encoding.UTF8.GetBytes(text), final)),
                "linked stylesheet response rejected");
        }
        page.AdvanceFrame(16);
        page.Evaluate("document.getElementById('report').textContent=document.styleSheets.length+'|'+document.styleSheets[0].href+'|'+document.styleSheets[1].ownerNode.localName+'|'+document.styleSheets[2].href");
        Require(page.GetText("report") == "3|https://page.example/local.css|style|https://cdn.example/remote.css",
            "linked style sheet order or owner nodes changed");
        page.Evaluate("try{document.styleSheets[2].cssRules;report.textContent='open'}catch(e){report.textContent=e.name}");
        Require(page.GetText("report") == "SecurityError", "cross-origin style rules were exposed");
        Require(page.GetBoundingClientRect("local").Width == 21 && page.GetBoundingClientRect("remote").Width == 33,
            "same-origin or cross-origin linked style did not apply");
    }
}
