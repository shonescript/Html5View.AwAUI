using System.Text.Json;
using AwAUI.WebView;

namespace Shone.Html5;

internal static class G3Probe
{
    internal static async Task<string> ReadAsync(WebViewController controller, Action<Action> post, CancellationToken ct,
        string expression, string stage, Func<JsonElement, bool> ready)
    {
        // Navigation can finish while the native child is still 2x2. Only a valid
        // but unfinished result can be sampled again. Every COM call starts on the UI thread.
        string? last = null;
        for (int attempt = 0; attempt < 240; attempt++)
        {
            var completion = new TaskCompletionSource<(bool Ok, string? Json, string? Error)>(TaskCreationOptions.RunContinuationsAsynchronously);
            post(async () =>
            {
                if (ct.IsCancellationRequested) { completion.TrySetCanceled(ct); return; }
                try
                {
                    var result = await controller.EvaluateScriptAsync(expression).ConfigureAwait(false);
                    completion.TrySetResult((result.Succeeded, result.JsonResult, result.ErrorMessage));
                }
                catch (Exception error) { completion.TrySetException(error); }
            });
            var value = await completion.Task.WaitAsync(ct).ConfigureAwait(false);
            if (!value.Ok || value.Json == null)
                throw new InvalidDataException($"{stage} EvaluateScript failed after navigation: {value.Error}");
            last = value.Json;
            using var parsed = JsonDocument.Parse(last);
            if (ready(parsed.RootElement)) return last;
            await Task.Delay(50, ct).ConfigureAwait(false);
        }
        throw new InvalidDataException($"{stage} result did not settle: {last}");
    }

    internal static async Task RunAsync(WebViewController controller, Action<Action> post, CancellationToken ct, G3ProbeCase scenario)
    {
        scenario.ReportInput();
        string script = "[document.getElementById('out').textContent,innerWidth,innerHeight,devicePixelRatio,document.getElementById('swatch')?.getBoundingClientRect().width??0,document.getElementById('swatch')?.getBoundingClientRect().height??0]";
        string json = await ReadAsync(controller, post, ct, script, scenario.Name, static result =>
            result[0].GetString() is not (null or "pending" or "PENDING") &&
            result[1].GetInt32() == 1280 && result[2].GetInt32() == 900).ConfigureAwait(false);
        using var resultData = JsonDocument.Parse(json);
        var data = resultData.RootElement;
        string value = data[0].GetString() ?? "";
        scenario.CheckResult(value);
        double width = data[1].GetDouble(), height = data[2].GetDouble(), dpr = data[3].GetDouble();
        double swatchWidth = data[4].GetDouble(), swatchHeight = data[5].GetDouble();
        Console.WriteLine($"G3 viewport={width}x{height} DPR={dpr} swatch={swatchWidth}x{swatchHeight}");
        if (width != 1280 || height != 900 || !(dpr > 0) || scenario.HasSwatch && (swatchWidth != 96 || swatchHeight != 48))
            throw new InvalidDataException("G3 viewport/DPR geometry mismatch.");
        using var bitmap = await controller.CaptureSnapshotAsync(ct).ConfigureAwait(false) ?? throw new InvalidDataException("Missing G3 snapshot.");
        if (Math.Abs(bitmap.Width - 1280 * dpr) > 1 || Math.Abs(bitmap.Height - 900 * dpr) > 1)
            throw new InvalidDataException($"G3 snapshot {bitmap.Width}x{bitmap.Height} does not match viewport at DPR {dpr}.");
        scenario.CheckPixels((x,y) => bitmap.GetPixel(x * bitmap.Width / 1280, y * bitmap.Height / 900));
        Console.WriteLine($"G3 key pixels verified snapshot={bitmap.Width}x{bitmap.Height}; WebView GPU draws/batch breaks=unavailable");
    }
}
