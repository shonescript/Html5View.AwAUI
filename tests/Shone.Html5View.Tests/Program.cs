using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static partial class Program
{
    private static int _passed, _failed;

    private static void Case(string id, Action test,
        [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(test))] string name = "") =>
        Run($"{id} {name}", test);

    private static string? _filter;

    // An exact branch runs by itself. A method id selects all its registered parameters.
    private static void Main(string[] args)
    {
        if (args.Length != 0)
        {
            if (args is not ["--case", var id] || string.IsNullOrWhiteSpace(id))
            {
                Console.Error.WriteLine("Usage: --case <method-id or branch-id>");
                Environment.ExitCode = 2;
                return;
            }
            _filter = id;
        }
        Run("parse and inert scripts", ParseAndInertScripts);
        Run("trusted script defaults and explicit restriction", TrustedScriptDefaults);
        Case("H-0290", RecoverList);
        Case("H-0294", InertDocument);
        Case("H-0109[1]", () => RecognizeSource(true));
        Case("H-0109[2]", () => RecognizeSource(false));
        Case("H-0295", DispatchSnapshot);
        Case("H-0296", StopAtTarget);
        Case("H-0303", OuterReplacement);
        CoverageEarly();
        CoverageEarlyPending();
        CoverageAwPending();
        CoverageCanvasCases();
        CoverageLower();
        CoverageEarlyMid();
        CoverageDom();
        CoverageDomLater();
        CoverageApi();
        CoverageLanguageMedia();
        CoverageMidPending();
        CoverageTail();
        CoveragePostTail();
        CoverageStyle();
        CoverageMid();
        CoverageUpperPending();
        CoverageFinalTail();
        CascadeCases();
        GeometryCases();
        SharedCases();
        RuntimeCases();
        EnvironmentCases();
        ProjectionCases();
        ParserCases();
        FrameCases();
        ResourceCases();
        StreamCases();
        WebApiCases();
        DomApiCases();
        StylesheetCases();
        ColorCases();
        CoverageLate();
        Run("tree mutation and serialization", TreeMutation);
        Run("layout and dynamic geometry", LayoutAndMutation);
        Run("resize and responsive styles", ResizeAndResponsive);
        Run("fragment navigation and history", NavigationAndHistory);
        Run("host image loading and stale completion", ImageLoading);
        Run("frame lifecycle and disposal", FrameLifecycle);
        Console.WriteLine($"Html5View: {_passed} passed, {_failed} failed");
        if (_passed + _failed == 0)
        {
            Console.Error.WriteLine($"No matching test for {_filter}");
            Environment.ExitCode = 2;
        }
        else Environment.ExitCode = _failed == 0 ? 0 : 1;
    }

    private static void Run(string name, Action test)
    {
        if (_filter != null && !name.StartsWith(_filter + " ", StringComparison.Ordinal) &&
            !name.StartsWith(_filter + "[", StringComparison.Ordinal)) return;
        try { test(); }
        catch (Exception e)
        {
            _failed++;
            Console.Error.WriteLine($"FAIL {name} {e}");
            return;
        }
        _passed++;
        Console.WriteLine($"PASS {name}");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void ParseAndInertScripts()
    {
        using var document = HtmlDocument.ParseUntrusted("<main id='root'><p id='value'>ok</p><script>document.getElementById('value').textContent='unsafe'</script></main>");
        Require(document.NodeCount >= 4, "parsed nodes missing");
        Require(document.GetText("value") == "ok", "Parse must leave scripts inert");
        document.Layout(new TestTextEngine(), new Size(320, 200));
        Require(document.GetText("value") == "ok", "layout executed an untrusted script");
    }

    private static void TrustedScriptDefaults()
    {
        using (var trusted = HtmlDocument.Parse("<output id=value>before</output><script>document.getElementById('value').textContent='ran'</script>"))
        {
            trusted.Layout(new TestTextEngine(), new Size(320, 80));
            Require(trusted.GetText("value") == "ran", "trusted Parse did not run the default script");
        }
        using (var disabled = HtmlDocument.Parse("<output id=value>before</output><script>document.getElementById('value').textContent='ran'</script><script>document.getElementById('value').textContent='ran2'</script>"))
        {
            disabled.DisableScripts();
            disabled.EnableScripts();
            disabled.DisableScripts();
            disabled.Layout(new TestTextEngine(), new Size(320, 80));
            Require(disabled.GetText("value") == "before", "DisableScripts did not suppress execution");
        }
        using var inert = HtmlDocument.ParseUntrusted("<output id=value>before</output><script>document.getElementById('value').textContent='ran'</script>");
        inert.Layout(new TestTextEngine(), new Size(320, 80));
        Require(inert.GetText("value") == "before", "ParseUntrusted executed a script");

        List<HtmlHostRequestToken> requests = [];
        using (var resources = HtmlDocument.Parse("<link rel=stylesheet href='https://cdn.example/theme.css'><div id=box>body</div>"))
        {
            resources.Address = new Uri("https://example.org/page");
            resources.SetRequestHandler(requests.Add);
            resources.Layout(new TestTextEngine(), new Size(320, 80));
            Require(requests.Count == 1 && requests[0].Request.Target == "https://cdn.example/theme.css",
                "trusted external stylesheet was not enabled by default");
        }
        requests.Clear();
        using (var restricted = HtmlDocument.Parse("<link rel=stylesheet href='https://cdn.example/theme.css'><div id=box>body</div>"))
        {
            restricted.Address = new Uri("https://example.org/page");
            restricted.SetRequestHandler(requests.Add);
            restricted.DisableStyleResources();
            restricted.Layout(new TestTextEngine(), new Size(320, 80));
            Require(requests.Count == 0, "DisableStyleResources did not suppress stylesheet requests");
        }
    }

    private static void RecoverList()
    {
        using var document = HtmlDocument.Parse("<title>Rock &amp; roll</title><ul id=menu><li id=alpha>A&nbsp;&lt;B<li id=omega>&#x661F;</ul>");
        var dom = document.Dom;
        Require(dom.TextContent(dom.QueryWithin(0, "head > title")) == "Rock & roll", "title entity");
        int list = dom.QueryWithin(0, "body > ul"), first = dom.FirstChild(list), next = dom.NextSibling(first);
        Require(first == dom.ById("alpha") && next == dom.ById("omega") && next > 0 &&
            dom.Tag(first) == "li" && dom.Tag(next) == "li" && dom.NextSibling(next) < 0, "sibling order/identity");
        Require(dom.TextContent(first) == "A\u00a0<B" && dom.TextContent(next) == "星", "list entities");
        document.SetInnerHtml("menu", "<li id=omega>&#9733;");
        Require(dom.ById("omega") != next && !dom.Connected(next) && document.GetText("omega") == "★", "replacement identity");
    }

    private static void InertDocument()
    {
        using var page = HtmlDocument.ParseUntrusted("""
            <title id=label>Original</title><button id=action style="width:70px;height:32px"
              onclick="document.title='handler'">Run</button>
            <script>
            document.title='executed';
            document.querySelector('button').addEventListener('click',()=>document.title='listener');
            throw Error('unexpected execution')
            </script>
            """);
        int changes = 0;
        page.Dom.Changed += (_, _, _) => changes++;
        double version = page.Dom.ChildVersion(page.Dom.ById("label"));
        page.Layout(new TestTextEngine(), new Size(160, 100));
        page.AdvanceFrame(0);
        var button = page.GetBoundingClientRect("action");
        Require(button.Width > 0 && button.Height > 0, "button missing");
        page.Click(new Point(button.Left + 4, button.Top + 4));
        page.AdvanceFrame(16);
        Require(!page.HasScriptRuntime && page.GetText("label") == "Original", "script runtime or title mutation");
        Require(changes == 0 && version == page.Dom.ChildVersion(page.Dom.ById("label")), "disabled scripts notified mutations");
        page.SetText("label", "host");
        Require(changes > 0 && page.GetText("label") == "host", "mutation observer positive control");
    }

    private static void TreeMutation()
    {
        using var document = HtmlDocument.Parse("<main id='root'><p id='value'>old</p></main>");
        document.SetText("value", "changed");
        Require(document.GetText("value") == "changed", "SetText failed");
        document.SetAttribute("value", "data-state", "ready");
        document.SetInnerHtml("root", "<b id='new'>new</b>");
        Require(document.GetText("new") == "new", "SetInnerHtml failed");
        RequireThrows<KeyNotFoundException>(() => document.GetText("value"), "removed ID remained addressable");
        document.SetInnerHtml("root", "<i id='new'>again</i>");
        Require(document.GetText("new") == "again", "replacement subtree did not update");
    }

    private static void LayoutAndMutation()
    {
        using var document = HtmlDocument.Parse("<style>body{margin:0}#a{height:20px}#b{height:30px}</style><div id='a'></div><div id='b'></div>");
        document.Layout(new TestTextEngine(), new Size(200, 100));
        document.AdvanceFrame(0);
        var before = document.GetBoundingClientRect("b");
        Require(before.Top == 20 && before.Height == 30, $"unexpected initial geometry {before}");
        document.SetAttribute("a", "style", "height:45px");
        var after = document.GetBoundingClientRect("b");
        Require(after.Top == 45 && after.Height == 30, $"write/read geometry was stale {after}");
        document.AdvanceFrame(16);
        Require(document.GetBoundingClientRect("b") == after, "frame changed settled geometry");
    }

    private static void ResizeAndResponsive()
    {
        using var document = HtmlDocument.Parse("<style>body{margin:0}#box{width:20px;height:20px}@media(min-width:300px){#box{width:80px}}</style><div id='box'></div>");
        document.Layout(new TestTextEngine(), new Size(200, 100));
        var small = document.GetBoundingClientRect("box");
        document.Layout(new TestTextEngine(), new Size(400, 100));
        var large = document.GetBoundingClientRect("box");
        Require(small.Width == 20 && large.Width == 80, $"responsive width mismatch {small.Width}/{large.Width}");
        RequireThrows<ArgumentOutOfRangeException>(() => document.Layout(new TestTextEngine(), new Size(0, 10)), "invalid viewport accepted");
    }

    private static void NavigationAndHistory()
    {
        using var document = HtmlDocument.Parse("<a id='jump' href='#target'>go</a><div id='target' style='height:4px'></div>");
        document.Layout(new TestTextEngine(), new Size(240, 120));
        document.Click(new Point(12, 10));
        Require(document.NavigateFragment("target") && document.LocationHash == "#target", "fragment navigation failed");
        Require(document.CanGoBack && document.Back() && document.LocationHash == "", "fragment back failed");
        Require(document.Forward() && document.LocationHash == "#target", "fragment forward failed");
        Require(!document.NavigateFragment("bad\nfragment"), "control characters accepted in fragment");
    }

    private static void ImageLoading()
    {
        using var document = HtmlDocument.Parse("<img id='picture' width='10' height='8' src='asset:a'>");
        HtmlImageRequest? request = null;
        document.SetImageLoader(value => request = value);
        document.Layout(new TestTextEngine(), new Size(100, 100));
        document.AdvanceFrame(0);
        Require(request is not null && request.Source == "asset:a", "host image request missing");
        var old = request;
        document.SetAttribute("picture", "src", "asset:b");
        document.AdvanceFrame(1);
        var current = request;
        Require(current is not null && current != old, "source update did not issue a new host request");
        byte[] invalid = [1, 2, 3];
        Require(!document.CompleteImage(old!, invalid), "stale image completion accepted");
        Require(document.CompleteImage(current!, invalid), "current failed image response was not consumed");
        Require(!document.CompleteImage(current!, invalid), "single-use image request was reused");
    }

    private static void FrameLifecycle()
    {
        var document = HtmlDocument.Parse("<div id='x'>ok</div>");
        document.Layout(new TestTextEngine(), new Size(100, 80));
        document.AdvanceFrame(0);
        document.AdvanceFrame(16);
        document.Dispose();
        RequireThrows<ObjectDisposedException>(() => document.GetText("x"), "disposed document remained usable");
    }

    private static void RequireThrows<T>(Action action, string message) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException(message);
    }
}
