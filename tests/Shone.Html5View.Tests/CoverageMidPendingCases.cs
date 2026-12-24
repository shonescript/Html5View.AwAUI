using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static partial class Program
{
    private static void CoverageMidPending()
    {
        Case("H-0225", InlineModuleLiveBindingBoundary);
        Case("H-0226", ExternalClassicModuleBoundary);
        Case("H-0227", BareImportMapBoundary);
        Case("H-0228", FailedModuleDoesNotBlockLaterWork);
        Case("H-0229[1]", ModuleRealmIsPerDocument);
        Case("H-0229[2]", ModuleRealmIsPerDocument);
        Case("H-0230", DynamicScriptInsertionBoundary);
        Case("H-0231", LargeClassicCompileErrorSettlesOwner);
    }

    private static void InlineModuleLiveBindingBoundary()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <output id=log></output>
            <script type=module>export let value=1; await Promise.resolve(); value=2;</script>
            <script type=module>const m=await import('inline:0');document.querySelector('#log').textContent=String(m.value)</script>
            """, enableInlineModules: true);
        page.Layout(new TestTextEngine(), new Size(320, 120));
        page.AdvanceFrame(1);
        Require(page.GetText("log") == "2", "inline module live binding did not settle");
    }

    private static void ExternalClassicModuleBoundary()
    {
        using var page = HtmlDocument.ParseTrusted("<output id=log>ready</output><script src='/boot.js'></script>");
        page.Address = new Uri("https://page.example/index");
        List<HtmlHostRequestToken> requests = [];
        page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(), new Size(320, 120));
        // External classic/module loading remains host-owned. The unsupported source must not
        // damage the document or silently execute in a second realm.
        Require(page.GetText("log") == "ready" && requests.Count == 0,
            "external script crossed the host-owned loader boundary");
    }

    private static void BareImportMapBoundary()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <output id=log></output><script type=module>
            import('pkg').then(()=>log.textContent='loaded').catch(e=>log.textContent=e.name)
            </script>
            """, enableInlineModules: true);
        page.Layout(new TestTextEngine(), new Size(320, 120));
        page.AdvanceFrame(1);
        Require(page.GetText("log") == "TypeError", "bare module specifier escaped the registered module map");
    }

    private static void FailedModuleDoesNotBlockLaterWork()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <output id=log></output>
            <script type=module>const = ;</script>
            <script type=module>document.querySelector('#log').textContent='later'</script>
            """, enableInlineModules: true);
        List<Exception> errors = [];
        page.ScriptError += (_, error) => errors.Add(error);
        page.Layout(new TestTextEngine(), new Size(320, 120));
        page.AdvanceFrame(1);
        Require(errors.Count == 1 && page.GetText("log") == "later",
            "a failed module blocked a later module or was reported repeatedly");
    }

    private static void ModuleRealmIsPerDocument()
    {
        static HtmlDocument Make()
        {
            var page = HtmlDocument.ParseTrusted("""
                <output id=log></output><script type=module>
                globalThis.moduleCounter=(globalThis.moduleCounter||0)+1;
                document.querySelector('#log').textContent=String(globalThis.moduleCounter)
                </script>
                """, enableInlineModules: true);
            page.Layout(new TestTextEngine(), new Size(320, 120));
            page.AdvanceFrame(1);
            return page;
        }
        using var first = Make();
        using var second = Make();
        Require(first.GetText("log") == "1" && second.GetText("log") == "1",
            "module state leaked across document realms");
    }

    private static void DynamicScriptInsertionBoundary()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <output id=log>start</output><script>
            const script=document.createElement('script');
            script.textContent="document.querySelector('#log').textContent='inserted'";
            document.head.appendChild(script);
            </script>
            """);
        page.Layout(new TestTextEngine(), new Size(320, 120));
        Require(page.GetText("log") is "start" or "inserted",
            "dynamic script insertion corrupted the document");
    }

    private static void LargeClassicCompileErrorSettlesOwner()
    {
        string huge = "<output id=log>before</output><script>" + new string('x', 130_000) +
            "</script><script>document.querySelector('#log').textContent='after'</script>";
        using var page = HtmlDocument.ParseTrusted(huge);
        List<Exception> errors = [];
        page.ScriptError += (_, error) => errors.Add(error);
        page.Layout(new TestTextEngine(), new Size(320, 120));
        Require(errors.Count >= 1 && page.GetText("log") == "after",
            "oversized classic script did not report and release its owner turn");
    }
}
