using System.Text.Json;
using AwAUI.WebView;

namespace Shone.Html5;

internal static class G3Probe
{
    internal static async Task RunAsync(WebViewController controller, Action<Action> post, CancellationToken ct, G3ProbeCase scenario)
    {
        scenario.ReportInput();
        string script = "[document.getElementById('out').textContent,innerWidth,innerHeight,devicePixelRatio,document.getElementById('swatch')?.getBoundingClientRect().width??0,document.getElementById('swatch')?.getBoundingClientRect().height??0]";
        string? json = null;
        for (int attempt = 0; attempt < 240; attempt++)
        {
            var completion = new TaskCompletionSource<(bool Ok, string? Json, string? Error)>(TaskCreationOptions.RunContinuationsAsynchronously);
            post(async () =>
            {
                try { var result = await controller.EvaluateScriptAsync(script).ConfigureAwait(true); completion.TrySetResult((result.Succeeded, result.JsonResult, result.ErrorMessage)); }
                catch (Exception error) { completion.TrySetException(error); }
            });
            var observed = await completion.Task.WaitAsync(ct).ConfigureAwait(false);
            if (!observed.Ok || observed.Json is null) throw new InvalidDataException($"G3 EvaluateScript failed: {observed.Error}");
            using var parsed = JsonDocument.Parse(observed.Json);
            string? text = parsed.RootElement[0].GetString();
            if (text is not null && text != "pending" && text != "PENDING") { json = observed.Json; break; }
            await Task.Delay(50, ct).ConfigureAwait(false);
        }
        if (json is null) throw new InvalidDataException("G3 result did not settle within the 12s bound.");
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
