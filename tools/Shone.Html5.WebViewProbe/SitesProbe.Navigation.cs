using System.Diagnostics;
using System.Text.Json;
using AwAUI.UI;
using AwAUI.WebView;

namespace Shone.Html5;

internal sealed class NavigationTrace
{
    public int Attempts { get; set; }
    public long ElapsedMs { get; set; }
    public string? Started { get; set; }
    public string? Completed { get; set; }
    public string? Observed { get; set; }
    public string? DocumentState { get; set; }
    public string? FontState { get; set; }
    public int? ReportLength { get; set; }
    public string? ReadySignal { get; set; }
    public string? LastProbeError { get; set; }
    public string? ResetError { get; set; }
}

internal static partial class SitesProbe
{
    private const string LocalState = """
        (() => {
          const report = document.getElementById('report') || document.getElementById('report-escaped');
          return { url: location.href, state: document.readyState, body: !!document.body,
            fonts: document.fonts?.status || 'unsupported', report: report ? report.textContent.length : -1 };
        })()
        """;

    private static bool SameFile(Uri requested, string? observed) =>
        Uri.TryCreate(observed, UriKind.Absolute, out var current) && current.IsFile &&
        string.Equals(current.LocalPath, requested.LocalPath, StringComparison.OrdinalIgnoreCase) &&
        current.Query == requested.Query && current.Fragment == requested.Fragment;

    private static async Task NavigateAsync(Window window, WebViewController controller, Uri target,
        NavigationTrace trace, int timeout, CancellationToken ct)
    {
        if (target.IsFile && !target.IsUnc && !File.Exists(target.LocalPath))
            throw new FileNotFoundException($"Navigation target {target.LocalPath} does not exist.");
        var clock = Stopwatch.StartNew();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        var token = limit.Token;
        var completed = new TaskCompletionSource<WebNavigationCompletedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool retried = false;
        void Starting(WebNavigationStartingEventArgs e)
        {
            if (e.IsMainFrame) trace.Started = e.Uri.AbsoluteUri;
        }
        void Completed(WebNavigationCompletedEventArgs e)
        {
            // A late reset event belongs to the previous site.
            if (target.Scheme != "about" && e.Uri.Scheme == "about" && e.IsSuccess) return;
            if (target.Scheme == "about" && e.Uri.Scheme != "about") return;
            trace.Completed = e.Uri.AbsoluteUri;
            completed.TrySetResult(e);
        }
        void Start()
        {
            if (token.IsCancellationRequested) return;
            try
            {
                trace.Attempts++;
                controller.Navigate(target);
            }
            catch (Exception ex) { completed.TrySetException(ex); }
        }
        void Dispatch()
        {
            if (window.Host?.Dispatcher is { } dispatcher) dispatcher.Post(Start);
            else Start();
        }
        controller.NavigationStarting += Starting;
        controller.NavigationCompleted += Completed;
        try
        {
            Dispatch();
            if (!target.IsFile)
            {
                CheckCompletion(await completed.Task.WaitAsync(token).ConfigureAwait(false));
                trace.ReadySignal = "NavigationCompleted";
                return;
            }

            // Do not wait exclusively on the platform event for file URLs.
            // A delayed report is published after load, and a previous page
            // can still answer ExecuteScript until the navigation commits.
            while (true)
            {
                await Task.Delay(100, token).ConfigureAwait(false);
                if (completed.Task.IsCompleted) CheckCompletion(await completed.Task.ConfigureAwait(false));
                var state = await EvaluateAsync(window, controller, LocalState, token, useNavigationDeadline: true).ConfigureAwait(false);
                if (!state.Ok || state.Json is null or "null")
                {
                    trace.LastProbeError = state.Error ?? "Document not available yet.";
                    continue;
                }
                using var observed = JsonDocument.Parse(state.Json);
                var root = observed.RootElement;
                trace.Observed = root.GetProperty("url").GetString();
                trace.DocumentState = root.GetProperty("state").GetString();
                trace.FontState = root.GetProperty("fonts").GetString();
                trace.ReportLength = root.GetProperty("report").GetInt32();
                if (SameFile(target, trace.Observed) && trace.DocumentState == "complete" &&
                    root.GetProperty("body").GetBoolean() && trace.FontState != "loading" && trace.ReportLength != 0)
                {
                    if (completed.Task.IsCompleted) CheckCompletion(await completed.Task.ConfigureAwait(false));
                    trace.ReadySignal = completed.Task.IsCompleted ? "NavigationCompleted and document" : "document";
                    return;
                }
                // Retry a dropped initial navigation only if the blank startup
                // document is still active and no navigation has started.
                if (!retried && trace.Attempts == 1 && trace.Started == null && !completed.Task.IsCompleted &&
                    trace.Observed == "about:blank" && clock.ElapsedMilliseconds >= Math.Min(2000, timeout / 2))
                {
                    retried = true;
                    Dispatch();
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && limit.IsCancellationRequested)
        {
            throw new TimeoutException($"Navigation exceeded {timeout} ms (started={trace.Started ?? "none"}, " +
                $"completed={trace.Completed ?? "none"}, observed={trace.Observed ?? "none"}, state={trace.DocumentState}, " +
                $"fonts={trace.FontState}, reportLength={trace.ReportLength}, probe={trace.LastProbeError}).");
        }
        finally
        {
            limit.Cancel();
            controller.NavigationStarting -= Starting;
            controller.NavigationCompleted -= Completed;
            trace.ElapsedMs = clock.ElapsedMilliseconds;
        }

        static void CheckCompletion(WebNavigationCompletedEventArgs e)
        {
            if (!e.IsSuccess) throw new InvalidOperationException($"Navigation failed ({e.PlatformErrorCode}) {e.ErrorMessage}");
        }
    }
}
