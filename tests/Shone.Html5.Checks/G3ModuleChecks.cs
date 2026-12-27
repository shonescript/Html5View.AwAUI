using System.Text;
using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static class G3ModuleChecks
{
    private static readonly Uri Origin = new("https://modules.example/");

    internal static void Run()
    {
        LargeGraphs();
        SharedDependency();
        ParallelFailure();
        GraphLimit();
        Console.WriteLine("G3 dynamic modules PASS");
    }

    private static void LargeGraphs()
    {
        // Two independent graphs of 512 modules each also exercise the engine's
        // per-realm budget. Use a blob to probe cache overflow independently of
        // the host's 1024-request limit.
        CheckPage("large graphs", """
            globalThis.leaves = 0;
            await import('./a.js');
            const entry = await import('./b.js');
            const late = await import('./b-509.js');
            const json = await import('./b.json', { with: { type: 'json' } });
            if (late !== await import('./b-509.js') || entry.data !== json.default ||
                json.default.value !== 7 || globalThis.leaves !== 1020)
              throw Error('late JS or JSON module was not reused');
            const extra = URL.createObjectURL(new Blob(['export default 1'], {type:'text/javascript'}));
            try {
              await import(extra);
              throw Error('accepted module 1025');
            } catch (e) {
              if (e.name !== 'TypeError' || !e.message.includes('Dynamic module page cache limit')) throw e;
            } finally {
              URL.revokeObjectURL(extra);
            }
            if (entry !== await import('./b.js')) throw Error('full cache lost existing graph');
            """, path => path switch
            {
                "/a.js" or "/b.js" => Script(Imports(path[1], 510) +
                    $"import data from './{path[1]}.json' with {{type:'json'}}; export {{data}};"),
                "/a.json" or "/b.json" => Script("""{"value":7}"""),
                _ => Script($"if (globalThis.leaves++ % 510 !== {path[3..^3]}) throw Error('evaluation order');")
            }, expectedRequests: 1024, requireParallel: true);
    }

    private static void SharedDependency()
    {
        // Both requests converge on one canonical URL. Re-registration must
        // preserve the template already bound by the first graph.
        CheckPage("shared dependency", """
            globalThis.runs = 0;
            const [a, b] = await Promise.all([import('./left.js'), import('./right.js')]);
            const shared = await import('./shared.js');
            if (a.token !== b.token || a.token !== shared.token || globalThis.runs !== 1 ||
                shared !== await import('./one.js') || shared !== await import('./two.js'))
              throw Error('shared module identity or evaluation count');
            """, path => path switch
            {
                "/left.js" => Script("export {token} from './one.js';"),
                "/right.js" => Script("export {token} from './two.js';"),
                "/one.js" or "/two.js" => Script("globalThis.runs++; export const token = {};", new(Origin, "shared.js")),
                _ => throw new InvalidOperationException("Unexpected request for " + path)
            }, expectedRequests: 4);
    }

    private static void ParallelFailure()
    {
        using var page = HtmlDocument.ParseTrusted("<output id=result></output>");
        page.Address = Origin;
        var pending = new List<HtmlHostRequestToken>();
        page.SetRequestHandler(pending.Add);
        page.Layout(new TestTextEngine(), new Size(320, 120));
        page.Evaluate("""
            const out = document.getElementById('result');
            globalThis.partialRuns = 0;
            const load = name => import(name).then(() => 'unexpected', e => e.name);
            Promise.all([load('./a.js'), load('./b.js'), load('./c.js')]).then(async results => {
              if (!results.every(r => r === 'TypeError')) throw Error('failed graph resolved');
              const next = await import('./next.js');
              if (next.value !== 42 || globalThis.partialRuns !== 0) throw Error('failure isolation');
              out.textContent = 'ok';
            }).catch(e => out.textContent = String(e));
            """);

        int frame = 0;
        static string PathOf(HtmlHostRequestToken token) => new Uri(token.Request.Target).AbsolutePath;
        void WaitForRequests(int count)
        {
            for (int i = 0; pending.Count < count && i < 32; i++) page.AdvanceFrame(++frame);
            if (pending.Count != count || pending.GroupBy(t => PathOf(t)[1]).Any(group => group.Count() > 8))
                throw new InvalidOperationException($"G3 parallel modules: {pending.Count} requests, expected {count}");
        }

        WaitForRequests(3);
        foreach (var root in pending)
            page.CompleteHostRequest(root, Script(Imports(PathOf(root)[1], 32)));
        pending.Clear();
        WaitForRequests(16);
        // A slow first turn may fill both per-graph windows before the last
        // root returns. Releasing single slots must let that graph progress.
        var leaf = Script("globalThis.partialRuns++;");
        for (int i = 0; i < 3 && pending.Select(t => PathOf(t)[1]).Distinct().Count() < 3; i++)
        {
            page.CompleteHostRequest(pending[0], leaf);
            pending.RemoveAt(0);
            WaitForRequests(16);
        }
        var failures = pending.GroupBy(t => PathOf(t)[1]).Select(group => group.First()).ToArray();
        if (failures.Length != 3) throw new InvalidOperationException("G3 parallel modules: starved graph");
        foreach (var failure in failures)
        {
            pending.Remove(failure);
            page.FailHostRequest(failure, "simulated module failure");
        }
        // One sibling has already published a late success. The other live
        // tokens must all be retired when their graph rejects.
        page.CompleteHostRequest(pending[0], leaf);
        pending.RemoveAt(0);
        for (int i = 0; i < 32 && !pending.Any(t => PathOf(t) == "/next.js"); i++) page.AdvanceFrame(++frame);
        var next = pending.Single(t => PathOf(t) == "/next.js");
        pending.Remove(next);
        foreach (var sibling in pending)
            if (!sibling.Cancellation.IsCancellationRequested || page.CompleteHostRequest(sibling, leaf))
                throw new InvalidOperationException("G3 parallel modules: live sibling after graph failure");
        page.CompleteHostRequest(next, Script("export const value = 42;"));
        for (int i = 0; i < 16 && page.GetText("result").Length == 0; i++) page.AdvanceFrame(++frame);
        if (page.GetText("result") != "ok")
            throw new InvalidOperationException("G3 parallel modules: recovery failed " + page.GetText("result"));
    }

    private static void GraphLimit()
    {
        CheckPage("graph overflow", """
            try {
              await import('./wide.js');
              throw Error('accepted graph of 513 modules');
            } catch (e) {
              if (e.name !== 'TypeError' || !e.message.includes('Dynamic module graph module limit')) throw e;
            }
            const next = await import('./next.js');
            if (next.value !== 42) throw Error('subsequent import failed');
            """, path => path switch
            {
                "/wide.js" => Script(Imports('w', 512)),
                "/next.js" => Script("export const value = 42;"),
                _ => throw new InvalidOperationException("Fetched a dependency of the rejected graph: " + path)
            }, expectedRequests: 2);
    }

    private static string Imports(char prefix, int count)
    {
        var source = new StringBuilder();
        for (int i = 0; i < count; i++) source.Append($"import './{prefix}-{i}.js';\n");
        return source.ToString();
    }

    private static HtmlHostResponse Script(string source, Uri? finalUrl = null) =>
        new(200, null, Encoding.UTF8.GetBytes(source), finalUrl);

    private static void CheckPage(string name, string script, Func<string, HtmlHostResponse> respond, int expectedRequests,
        bool requireParallel = false)
    {
        using var page = HtmlDocument.ParseTrusted("<output id=result></output>");
        page.Address = Origin;
        // Return each burst in reverse order so loading and execution order differ.
        var pending = new Stack<HtmlHostRequestToken>();
        page.SetRequestHandler(pending.Push);
        page.Layout(new TestTextEngine(), new Size(320, 120));
        page.Evaluate($$"""
            const out = document.getElementById('result');
            (async () => {
              {{script}}
            })().then(() => out.textContent = 'ok', e => out.textContent = String(e));
            """);

        int requests = 0, peak = 0;
        string result = page.GetText("result");
        for (int frame = 1; result.Length == 0 && frame <= 2 * expectedRequests + 16; frame++)
        {
            peak = Math.Max(peak, pending.Count);
            while (pending.TryPop(out var token))
            {
                var address = new Uri(token.Request.Target);
                if (++requests > expectedRequests || !Origin.IsBaseOf(address) ||
                    !page.CompleteHostRequest(token, respond(address.AbsolutePath)))
                    throw new InvalidOperationException($"G3 {name}: unexpected module request {address}");
            }
            page.AdvanceFrame(frame);
            result = page.GetText("result");
        }
        if (result != "ok" || requests != expectedRequests || pending.Count != 0 ||
            requireParallel && (peak < 2 || peak > 8))
            throw new InvalidOperationException($"G3 {name}: '{result}', {requests}/{expectedRequests} requests, peak {peak}");
    }
}
