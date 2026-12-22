using System.Diagnostics;
using Jaunt;

namespace Shone.Html5;

internal readonly record struct JauntCost(long Ticks, long Bytes)
{
    internal static JauntCost Capture() => new(Stopwatch.GetTimestamp(), GC.GetAllocatedBytesForCurrentThread());
    internal JauntCost Since(JauntCost start) => new(Ticks - start.Ticks, Bytes - start.Bytes);
}

internal readonly record struct JauntTurn(JauntCost Execution, JauntCost Checkpoint);

// G1 only: controlled in-process fixtures, not a sandbox or a source loader.
internal sealed class TrustedJauntSession : IDisposable
{
    internal const int QueueLimit = 64;
    private static long s_generation;
    private static readonly JsEngineOptions Options = new()
    {
        CompileOptions = new JsCompileOptions
        {
            Timeout = TimeSpan.FromSeconds(5), MaxSourceLength = 16_384, MaxNodes = 8192, MaxNestingDepth = 128
        },
        Limits = new JsLimits
        {
            Timeout = TimeSpan.FromSeconds(5), MaxInstructions = 100_000, MaxStackDepth = 128,
            MaxPendingJobs = 256, MaxTrackedBytes = 32 * 1024 * 1024, MaxStringLength = 256 * 1024
        }
    };

    private readonly int _owner = Environment.CurrentManagedThreadId;
    private readonly Queue<(JsScript Script, CancellationToken Token)> _tasks = new();
    private JsEngine? _engine;
    private bool _running;

    internal long Generation { get; } = Interlocked.Increment(ref s_generation);
    internal JsEngineStatistics Statistics => IdleEngine().GetStatistics();

    internal TrustedJauntSession(Func<int> read, Action<int> write)
    {
        _engine = new JsEngine(Options);
        try
        {
            _engine.SetFunction<int>("readProbe", read);
            _engine.SetFunction<int>("writeProbe", write);
        }
        catch
        {
            _engine.Dispose();
            throw;
        }
    }

    internal static JsScript CompileTrusted(string source, CancellationToken token = default) =>
        JsCompiler.CompileScript(source, Options.CompileOptions, token);

    // Completions must first return to the owner; no host operation keeps a root alive.
    internal bool TryPost(long generation, JsScript script, CancellationToken token = default)
    {
        IdleEngine();
        ArgumentNullException.ThrowIfNull(script);
        if (generation != Generation || token.IsCancellationRequested || _tasks.Count >= QueueLimit)
            return false;
        _tasks.Enqueue((script, token));
        return true;
    }

    internal JauntTurn RunNext()
    {
        var engine = IdleEngine();
        var (script, token) = _tasks.Dequeue();
        token.ThrowIfCancellationRequested(); // Never started: the realm is still clean.
        _running = true;
        bool cancelled = false;
        try
        {
            var start = JauntCost.Capture();
            using var root = engine.BeginExecution(cancellationToken: token);
            root.Evaluate(script);
            token.ThrowIfCancellationRequested();
            var split = JauntCost.Capture();
            root.Complete(); // Jaunt alone drains Promise jobs, including nested jobs.
            token.ThrowIfCancellationRequested();
            var end = JauntCost.Capture();
            return new(split.Since(start), end.Since(split));
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
            throw;
        }
        finally
        {
            _running = false;
            if (engine.IsFaulted || cancelled)
                Dispose();
        }
    }

    private JsEngine IdleEngine()
    {
        CheckOwner();
        return _engine ?? throw new ObjectDisposedException(nameof(TrustedJauntSession));
    }

    private void CheckOwner()
    {
        if (Environment.CurrentManagedThreadId != _owner || _running)
            throw new InvalidOperationException("Jaunt session requires its owner thread and forbids reentry.");
    }

    public void Dispose()
    {
        CheckOwner();
        _tasks.Clear();
        _engine?.Dispose();
        _engine = null;
    }
}
