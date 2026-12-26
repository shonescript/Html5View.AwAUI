using Jaunt;

namespace Shone.Html5;

public sealed partial class HtmlDocument
{
    private sealed record PreparedClassic(string Source, string Name, JsScript? Script, Exception? Error);

    // Only immutable response bytes and the thread-safe Jaunt compiler leave
    // the owner thread. The existing completion queue orders all execution,
    // validates generations and drives the next frame while work is in flight.
    private static readonly SemaphoreSlim CompilerSlots = new(2, 2);
    private readonly Dictionary<HtmlHostRequestToken, (Task<PreparedClassic> Task, CancellationTokenSource Cancellation)> _preparing = [];

    private void PrepareClassic(HtmlHostRequestToken token, HtmlHostResponse response)
    {
        if (_notify == null || _script == null || _preparing.Count >= 6 ||
            response.StatusCode is < 200 or >= 300 || response.Body.Length is < 65536 or > 16 * 1024 * 1024)
            return;

        if (_pendingParserScript is { } pending && pending.Token == token)
        {
            string name = response.FinalUrl?.AbsoluteUri ?? _dom.Attribute(pending.Element, "src") ??
                $"script[{_parserScriptIndex + 1}]";
            pending.Preparation = StartPreparation(token, response, name);
            return;
        }
        foreach (var script in _scheduledScripts)
        {
            if (script.Token != token || script.Item.Module) continue;
            string name = response.FinalUrl?.AbsoluteUri ?? script.Address!.AbsoluteUri;
            script.Preparation = StartPreparation(token, response, name);
            break;
        }
    }

    private Task<PreparedClassic> StartPreparation(HtmlHostRequestToken token, HtmlHostResponse response, string name)
    {
        var sourceCancellation = new CancellationTokenSource();
        var cancellation = sourceCancellation.Token;
        var task = Task.Run(async () =>
        {
            await CompilerSlots.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                cancellation.ThrowIfCancellationRequested();
                string source = DecodeExternalScript(response.Body.Span);
                try { return new PreparedClassic(source, name, PageScript.CompileClassic(source, name, cancellation), null); }
                catch (Exception error) when (error is JsCompileException or TimeoutException or JsLimitExceededException)
                {
                    return new PreparedClassic(source, name, null, error);
                }
            }
            finally { CompilerSlots.Release(); }
        }, cancellation);
        _preparing.Add(token, (task, sourceCancellation));
        return task;
    }

    private static string ClassicSource(HtmlHostResponse response, Task<PreparedClassic>? task) =>
        task is { IsCompletedSuccessfully: true } ? task.Result.Source : DecodeExternalScript(response.Body.Span);

    private void CancelPreparation(HtmlHostRequestToken token)
    {
        // A downloaded response is no longer a live host request. Stop waiting
        // for its compiler now, but still deliver the queued response for byte
        // accounting and the existing generation check.
        if (!_preparing.Remove(token, out var work)) return;
        work.Cancellation.Cancel();
        _ = work.Task.ContinueWith(static (finished, state) =>
        {
            if (finished.IsFaulted) _ = finished.Exception;
            ((CancellationTokenSource)state!).Dispose();
        }, work.Cancellation, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private void CancelPreparations()
    {
        foreach (var token in _preparing.Keys.ToArray()) CancelPreparation(token);
        if (_pendingParserScript != null) _pendingParserScript.Preparation = null;
        foreach (var script in _scheduledScripts) script.Preparation = null;
    }
}
