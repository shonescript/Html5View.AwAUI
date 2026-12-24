using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static partial class Program
{
    private static void CoverageEarlyPending()
    {
        Case("H-0006", StepBudgetIsIndependentFromLoopBudget);
        Case("H-0007", ScriptCallErrorReportsTargetAndPosition);
        Case("H-0008[1]", DetachedPageRemainsValid);
        Case("H-0008[2]", () => WebGlProbeWarnsOnce("webgl"));
        Case("H-0009[1]", () => CredentialModeIsForwarded("omit"));
        Case("H-0009[2]", () => CredentialModeIsForwarded("include"));
        Case("H-0108", DataScriptIsInertForUntrustedPage);
        Case("H-0110", ComputedTreeCanBeReadThroughDom);
        Case("H-0111", DomTextEscapesMarkupAsText);
        Case("H-0112", CompactStringRendersAsElementText);
        Case("H-0113", BrowserSourceMarkupParsesAsDocument);
        Case("H-0114", StringifyLikeValueCanBeRendered);
        Case("H-0115[1]", () => MarkdownFallbackBoundary("") );
        Case("H-0115[2]", () => MarkdownFallbackBoundary("plain text"));
        Case("H-0115[3]", () => MarkdownFallbackBoundary("# heading"));
        Case("H-0115[4]", () => MarkdownFallbackBoundary("- item"));
        Case("H-0115[5]", () => MarkdownFallbackBoundary("**bold**"));
        Case("H-0116", RawHtmlIsTextWhenInsertedThroughSetText);
        Case("H-0117", UntrustedPolicySuppressesScripts);
        Case("H-0118[1]", () => LocalUtf8ContentIsRecognized("plain"));
        Case("H-0118[2]", () => LocalUtf8ContentIsRecognized("<p>markup</p>"));
        Case("H-0118[3]", () => LocalUtf8ContentIsRecognized("\uFEFF<p>bom</p>"));
        Case("H-0118[4]", () => LocalUtf8ContentIsRecognized("日本語"));
        Case("H-0119", Utf16ContentIsNotDecodedAsWireBytes);
        Case("H-0120", ApplicationSourceHonorsBrowserPolicy);
        Case("H-0137", SelfInsertionIsReportedAsHierarchyError);
        Case("H-0138", AncestorCycleIsRejectedWithoutNavigation);
    }

    private static void StepBudgetIsIndependentFromLoopBudget() => FaultBudget(false);

    private static void ScriptCallErrorReportsTargetAndPosition()
    {
        using var page = HtmlDocument.ParseTrusted("<output id=out>before</output><script>\nconst broken = ;\n</script>");
        List<(string Source, Exception Error)> errors = [];
        page.ScriptError += (source, error) => errors.Add((source, error));
        page.Layout(new TestTextEngine(), new Size(240, 80));
        Require(errors.Count == 1 && errors[0].Source == "script[1]" &&
            errors[0].Error is Jaunt.JsCompileException && page.GetText("out") == "before",
            "script call diagnostics lost the target or source position");
    }

    private static void DetachedPageRemainsValid()
    {
        using var page = HtmlDocument.ParseTrusted("<output id=out>before</output><canvas id=c></canvas>");
        page.Layout(new TestTextEngine(), new Size(240, 80));
        page.Detach();
        page.SetText("out", "after");
        Require(page.GetText("out") == "after" && !page.GetBoundingClientRect("c").IsEmpty,
            "detaching a page invalidated its DOM or layout");
    }

    private static void CredentialModeIsForwarded(string credentials)
    {
        using var page = HtmlDocument.ParseTrusted("<output id=out></output><script>fetch('https://api.example/data',{credentials:'" + credentials + "'}).catch(()=>{});</script>");
        page.Address = new Uri("https://page.example/index");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(), new Size(240, 80));
        Require(requests.Count == 1 && requests[0].Request.FetchPolicy is { } policy &&
            policy.Credentials == credentials && policy.Origin == "https://page.example",
            "credential mode was not exposed to the host");
    }

    private static void DataScriptIsInertForUntrustedPage()
    {
        using var page = HtmlDocument.ParseUntrusted("<output id=out>before</output><script src='data:text/javascript,window.x=1'></script>");
        page.Layout(new TestTextEngine(), new Size(240, 80));
        Require(page.GetText("out") == "before" && !page.HasScriptRuntime,
            "untrusted document enabled a classic data script");
    }

    private static void ComputedTreeCanBeReadThroughDom()
    {
        using var page = HtmlDocument.ParseTrusted("<main id=root><p id=one>alpha</p><p id=two>beta</p></main>");
        int root = page.Dom.ById("root"), one = page.Dom.ById("one");
        Require(root > 0 && one > 0 && page.Dom.Parent(one) == root && page.Dom.TextContent(root) == "alphabeta",
            "computed node tree was not available through the DOM projection");
    }

    private static void DomTextEscapesMarkupAsText()
    {
        using var page = HtmlDocument.ParseTrusted("<output id=out></output>");
        page.SetText("out", "<b>& text");
        Require(page.GetText("out") == "<b>& text" && page.Dom.QueryWithin(page.Dom.ById("out"), "b") < 0,
            "text projection interpreted markup instead of escaping it");
    }

    private static void CompactStringRendersAsElementText()
    {
        using var page = HtmlDocument.ParseTrusted("<section id=compact>compact value</section>");
        Require(page.GetText("compact") == "compact value" && page.Dom.Tag(page.Dom.ById("compact")) == "section",
            "compact string content was not retained as an element body");
    }

    private static void BrowserSourceMarkupParsesAsDocument()
    {
        using var page = HtmlDocument.Parse("<html><body><h1 id=title>Browser source</h1></body></html>");
        Require(page.GetText("title") == "Browser source" && page.Dom.Query("html") > 0,
            "application supplied browser source did not parse as a document");
    }

    private static void StringifyLikeValueCanBeRendered()
    {
        using var page = HtmlDocument.ParseTrusted("<output id=out></output>");
        page.SetText("out", "[object Object]");
        Require(page.GetText("out") == "[object Object]", "stringified value was not rendered as text");
    }

    private static void MarkdownFallbackBoundary(string value)
    {
        using var page = HtmlDocument.ParseUntrusted("<output id=out></output>");
        page.SetText("out", value);
        Require(page.GetText("out") == value, "fallback text changed while rendering a source value");
    }

    private static void RawHtmlIsTextWhenInsertedThroughSetText()
    {
        using var page = HtmlDocument.ParseTrusted("<output id=out></output>");
        page.SetText("out", "<em>raw</em>");
        Require(page.GetText("out") == "<em>raw</em>" && page.Dom.QueryWithin(page.Dom.ById("out"), "em") < 0,
            "raw HTML was interpreted instead of preserved as markdown text");
    }

    private static void UntrustedPolicySuppressesScripts()
    {
        using var page = HtmlDocument.ParseUntrusted("<output id=out>before</output><script>out.textContent='after'</script>");
        page.Layout(new TestTextEngine(), new Size(240, 80));
        Require(page.GetText("out") == "before" && !page.HasScriptRuntime,
            "untrusted source ignored the script policy");
    }

    private static void LocalUtf8ContentIsRecognized(string value)
    {
        using var page = HtmlDocument.ParseUntrusted(value.StartsWith('<') || value.StartsWith('\uFEFF') ? value : "<p id=x>" + value + "</p>");
        Require(page.NodeCount > 1, "UTF-8 content was not recognized as markup");
    }

    private static void Utf16ContentIsNotDecodedAsWireBytes()
    {
        using var page = HtmlDocument.ParseUntrusted("<p id=x>\u4e2d\u6587</p>");
        Require(page.GetText("x") == "中文", "UTF-16 characters changed during string parsing");
    }

    private static void ApplicationSourceHonorsBrowserPolicy()
    {
        using var page = HtmlDocument.ParseUntrusted("<output id=out>before</output><script>out.textContent='after'</script>");
        page.Layout(new TestTextEngine(), new Size(240, 80));
        Require(page.GetText("out") == "before" && !page.HasScriptRuntime,
            "application supplied source bypassed the browser script policy");
    }

    private static void SelfInsertionIsReportedAsHierarchyError()
    {
        using var page = ScriptPage("<div id=x><span id=y></span></div>", "const x=document.getElementById('x');try{x.appendChild(x);log.textContent='no-error'}catch(e){log.textContent=e.name}");
        Require(page.GetText("log") == "HierarchyRequestError", "self insertion was not rejected as a hierarchy error");
    }

    private static void AncestorCycleIsRejectedWithoutNavigation()
    {
        using var page = ScriptPage("<div id=x><span id=y></span></div>", "const x=document.getElementById('x'),y=document.getElementById('y');try{y.appendChild(x);log.textContent='no-error'}catch(e){log.textContent=e.name}");
        Require(page.GetText("log") == "HierarchyRequestError", "ancestor cycle was accepted by DOM mutation");
    }
}
