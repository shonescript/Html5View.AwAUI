using System.Diagnostics;
using Jaunt;
using static Shone.Html5.TrustedJauntSession;

namespace Shone.Html5;

internal static class JauntChecks
{
    internal static void Run()
    {
        var first = Measure(); // Before any other Jaunt check in this process.
        CheckOrder();
        CheckOwnership();
        CheckCancellation();
        for (int i = 0; i < 5; i++) Measure();
        var samples = new Sample[30];
        int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
        for (int i = 0; i < samples.Length; i++) samples[i] = Measure();
        Console.WriteLine("Jaunt G1 checks PASS: FIFO, Promise checkpoints, ownership, cancellation, limits, disposal. " +
            $"Warm samples={samples.Length}, process GC Δ={GC.CollectionCount(0) - g0}/{GC.CollectionCount(1) - g1}/{GC.CollectionCount(2) - g2}");
        Console.WriteLine($"Per measured turn: host reads={first.Reads}, writes={first.Writes} (including one pair in checkpoint). " +
            "Times in µs; allocations on owner thread; warm percentiles are descriptive only.");
        Report("engine+realm+callbacks", s => s.Init);
        Report("parse+compile", s => s.Compile);
        Report("first root+evaluate+accessor setup", s => s.First.Execution);
        Report("first checkpoint", s => s.First.Checkpoint);
        Report("reused realm, new root+evaluate", s => s.Reused.Execution);
        Report("reused realm, checkpoint", s => s.Reused.Checkpoint);

        void Report(string label, Func<Sample, JauntCost> select)
        {
            var initial = select(first);
            var warm = samples.Select(select).OrderBy(cost => cost.Ticks).ToArray();
            static double Us(JauntCost cost) => cost.Ticks * 1_000_000d / Stopwatch.Frequency;
            double P(int percentile) => Us(warm[(warm.Length * percentile - 1) / 100]);
            Console.WriteLine($"  {label}: first={Us(initial):F2} µs/{initial.Bytes} B; " +
                $"warm p50/p95/p99={P(50):F2}/{P(95):F2}/{P(99):F2} µs, mean={warm.Average(c => c.Bytes):F1} B");
        }
    }

    private readonly record struct Sample(JauntCost Init, JauntCost Compile, JauntTurn First, JauntTurn Reused, int Reads, int Writes);

    private static Sample Measure()
    {
        const string source = """
            if (!globalThis.probe) {
                globalThis.probe = Object.defineProperty({}, 'value', { get: readProbe, set: writeProbe });
            }
            for (let i = 0; i < 1000; ++i) probe.value = probe.value + 1;
            Promise.resolve().then(() => { probe.value = probe.value + 1; });
            """;
        int reads = 0, writes = 0, value = 0;
        var start = JauntCost.Capture();
        using var session = new TrustedJauntSession(() => { reads++; return value; }, v => { writes++; value = v; });
        var initialized = JauntCost.Capture();
        var script = CompileTrusted(source);
        var compiled = JauntCost.Capture();
        var first = Turn();
        for (int i = 0; i < 5; ++i) Turn();
        var reused = Turn();
        Require(session.Statistics.UnhandledRejections == 0, "unexpected rejection during measurement");
        return new(initialized.Since(start), compiled.Since(initialized), first, reused, reads, writes);

        JauntTurn Turn()
        {
            reads = writes = 0;
            int before = value;
            Post(session, script);
            var result = session.RunNext();
            Require(reads == 1001 && writes == 1001 && value == before + 1001, "host property round-trip/count");
            return result;
        }
    }

    private static void CheckOrder()
    {
        List<int> log = [];
        using var page = new TrustedJauntSession(() => 0, log.Add);
        var initial = page.Statistics.Executions;
        Post(page, CompileTrusted("""
            writeProbe(1);
            new Promise(resolve => { globalThis.finish = resolve; }).then(v => writeProbe(v));
            Promise.resolve().then(() => { writeProbe(3); Promise.resolve().then(() => writeProbe(5)); });
            Promise.resolve().then(() => writeProbe(4));
            writeProbe(2);
            """));
        var completion = CompileTrusted("writeProbe(6); finish(8); writeProbe(7);");
        Post(page, completion);
        page.RunNext();
        Require(log.SequenceEqual([1, 2, 3, 4, 5]) && page.Statistics.Executions == initial + 1, "first checkpoint");
        page.RunNext();
        Require(log.SequenceEqual([1, 2, 3, 4, 5, 6, 7, 8]) && page.Statistics.Executions == initial + 2, "later Promise settlement");

        Throws<JsCompileException>(() => CompileTrusted("let = ;"));
        Post(page, CompileTrusted("Promise.resolve().then(() => writeProbe(9)); writeProbe('bad');"));
        Require(Throws<JsException>(() => page.RunNext()).Name == "TypeError" && log.Count == 9 && log[^1] == 9,
            "invalid binding must not call setter; ordinary throw still checkpoints");
        Post(page, CompileTrusted("Promise.reject('expected'); writeProbe(10);"));
        page.RunNext();
        Require(page.Statistics.UnhandledRejections == 1 && log[^1] == 10, "rejection reporting or realm recovery");

        Post(page, completion);
        page.Dispose();
        Throws<ObjectDisposedException>(() => page.RunNext());
        Throws<ObjectDisposedException>(() => page.TryPost(page.Generation, completion));
        using var replacement = new TrustedJauntSession(() => 0, log.Add);
        Require(!replacement.TryPost(page.Generation, completion), "stale completion admitted");
        Post(replacement, CompileTrusted("if (typeof finish !== 'undefined') throw Error('realm leak'); writeProbe(11);"));
        replacement.RunNext();
        Require(log.Count == 11 && log[^1] == 11, "work escaped disposed realm");
    }

    private static void CheckOwnership()
    {
        TrustedJauntSession? active = null;
        int callbacks = 0;
        using var page = new TrustedJauntSession(() => 0, _ =>
        {
            Throws<InvalidOperationException>(() => active!.RunNext());
            Throws<InvalidOperationException>(() => active!.Dispose());
            callbacks++;
        });
        active = page;
        var script = CompileTrusted("writeProbe(1);");
        for (int i = 0; i < QueueLimit; i++) Post(page, script);
        Require(!page.TryPost(page.Generation, script), "unbounded queue");
        Exception? failure = null;
        var other = new Thread(() =>
        {
            try { page.RunNext(); }
            catch (Exception ex) { failure = ex; }
        });
        other.Start();
        other.Join();
        Require(failure is InvalidOperationException && callbacks == 0, "foreign owner admitted");
        page.RunNext();
        Require(callbacks == 1, "reentry or callback count");
    }

    private static void CheckCancellation()
    {
        using var queued = new CancellationTokenSource();
        using var running = new CancellationTokenSource();
        List<int> log = [];
        using var page = new TrustedJauntSession(() => 0, v => { log.Add(v); running.Cancel(); });
        var sentinel = CompileTrusted("writeProbe(99);");
        Require(page.TryPost(page.Generation, sentinel, queued.Token), "queue before cancellation");
        queued.Cancel();
        Require(!page.TryPost(page.Generation, sentinel, queued.Token), "already cancelled work admitted");
        Throws<OperationCanceledException>(() => page.RunNext());
        var cancel = CompileTrusted("writeProbe(1); for (let i = 0; i < 10000; i++) readProbe(); writeProbe(2);");
        Require(page.TryPost(page.Generation, cancel, running.Token), "post after skipped task");
        Post(page, sentinel);
        var error = Throws<OperationCanceledException>(() => page.RunNext());
        Require(error.CancellationToken == running.Token && log.SequenceEqual([1]), "active root cancellation");
        Throws<ObjectDisposedException>(() => page.RunNext());

        CheckLimit("for (let i = 0; i < 200000; i++) readProbe();", JsLimitKind.Instructions);
        CheckLimit("for (let i = 0; i < 257; i++) Promise.resolve().then(() => writeProbe(42));", JsLimitKind.PendingJobs);
        Require(log.SequenceEqual([1]), "jobs escaped a faulted root");

        void CheckLimit(string source, JsLimitKind kind)
        {
            using var bounded = new TrustedJauntSession(() => 0, log.Add);
            Post(bounded, CompileTrusted(source));
            Require(Throws<JsLimitExceededException>(() => bounded.RunNext()).Kind == kind, $"budget: {kind}");
            Throws<ObjectDisposedException>(() => bounded.RunNext());
        }
    }

    private static void Post(TrustedJauntSession session, JsScript script) =>
        Require(session.TryPost(session.Generation, script), "task rejected");

    private static T Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T ex) { return ex; }
        throw new InvalidOperationException($"Jaunt: expected {typeof(T).Name}");
    }

    private static void Require(bool success, string label)
    {
        if (!success) throw new InvalidOperationException($"Jaunt: {label}");
    }
}
