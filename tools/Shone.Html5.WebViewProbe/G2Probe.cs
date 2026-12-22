using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using AwAUI;
using AwAUI.WebView;

namespace Shone.Html5;

internal sealed class G2Probe
{
    // Installed after navigation, never concatenated to the common HTML. The two callbacks
    // allow the page's own Promise/rAF mutation to settle; they are NOT presentation evidence.
    private const string Bridge = """
        (() => {
            const target = document.getElementById('probe');
            const sprite = document.getElementById('sprite');
            if (!target || typeof advance !== 'function' || !sprite.complete || sprite.naturalWidth !== 16 || sprite.naturalHeight !== 16) return false;
            const observe = step => requestAnimationFrame(() => requestAnimationFrame(() => {
                const {left, top, width, height} = target.getBoundingClientRect();
                awaui.postMessage(JSON.stringify({step, frame, clicks, text:target.textContent, left, top, width, height,
                                                  scrollY, innerWidth, innerHeight, devicePixelRatio}));
            }));
            function start() {
                if (innerWidth !== 1280 || innerHeight !== 900) return;
                removeEventListener('resize', start);
                awaui.addEventListener(message => {
                    const n = Number(message);
                    try { advance(n); observe(n); }
                    catch (error) { awaui.postMessage(JSON.stringify({error:String(error)})); }
                });
                observe(0);
            }
            addEventListener('resize', start);
            start();
            return true;
        })()
        """;

    internal int Step { get; private set; }
    private int _checked;

    internal static async Task InstallBridgeAsync(WebViewController controller, Action<string> fail)
    {
        try
        {
            var result = await controller.EvaluateScriptAsync(Bridge).ConfigureAwait(false);
            if (!result.Succeeded || result.JsonResult != "true")
                fail($"G2 bridge or fixture initialization failed: {result.ErrorMessage ?? result.JsonResult}");
        }
        catch (Exception ex) { fail(ex.Message); }
    }

    internal static void WriteHeader(string? version)
    {
        var bytes = Encoding.UTF8.GetBytes(G2Fixture.Html);
        string digest = Convert.ToHexString(SHA256.HashData(bytes));
        Console.WriteLine($$"""{"g2":"preflight","source":"WebView2.CapturePreview","presentation":"unverified","os":"{{JsonEncodedText.Encode(Environment.OSVersion.ToString())}}","runtime":"{{JsonEncodedText.Encode(version ?? "unknown")}}","htmlBytes":{{bytes.Length}},"sha256":"{{digest}}","expectedFrames":{{G2Fixture.Steps + 1}}}""");
    }

    internal void ReportError(string reason) =>
        Console.WriteLine($$"""{"g2":"error","step":{{Step}},"message":"{{JsonEncodedText.Encode(reason)}}"}""");

    internal void Finish(int exitCode)
    {
        string result = exitCode == 0 && _checked == G2Fixture.Steps + 1 ? "pass" : "fail";
        Console.WriteLine($$"""{"g2":"summary","result":"{{result}}","checked":{{_checked}},"exitCode":{{exitCode}},"presentation":"unverified"}""");
    }

    internal async Task RunAsync(WebViewController controller, ChannelReader<string> messages, Action<string> send, CancellationToken ct)
    {
        for (Step = 0; Step <= G2Fixture.Steps; Step++)
        {
            if (Step > 0) send(Step.ToString(CultureInfo.InvariantCulture));
            string message = await messages.ReadAsync(ct).ConfigureAwait(false);
            using var json = JsonDocument.Parse(message);
            var data = json.RootElement;
            if (data.TryGetProperty("error", out var error)) throw new InvalidDataException(error.GetString());
            if (data.GetProperty("step").GetInt32() != Step || data.GetProperty("frame").GetInt32() != Step ||
                data.GetProperty("clicks").GetInt32() != (Step < 5 ? 0 : 1) ||
                data.GetProperty("text").GetString() != (Step < 5 ? "Ready" : "Clicked"))
                throw new InvalidDataException($"Script result mismatch: {message}");
            double dpr = data.GetProperty("devicePixelRatio").GetDouble();
            if (data.GetProperty("innerWidth").GetInt32() != 1280 || data.GetProperty("innerHeight").GetInt32() != 900 ||
                !double.IsFinite(dpr) || dpr <= 0)
                throw new InvalidDataException($"Viewport mismatch: {message}");
            float top = data.GetProperty("top").GetSingle();
            G2Fixture.CheckGeometry(Step, data.GetProperty("left").GetSingle(), top,
                data.GetProperty("width").GetSingle(), data.GetProperty("height").GetSingle());
            if (data.GetProperty("scrollY").GetSingle() != 160 - top)
                throw new InvalidDataException($"Scroll mismatch: {message}");

            using var bitmap = await controller.CaptureSnapshotAsync(ct).ConfigureAwait(false)
                ?? throw new InvalidDataException("WebView2 did not return a snapshot.");
            if (Math.Abs(bitmap.Width - 1280 * dpr) > 1 || Math.Abs(bitmap.Height - 900 * dpr) > 1)
                throw new InvalidDataException($"Unexpected {bitmap.Width}x{bitmap.Height} snapshot at DPR {dpr}.");
            Color Sample(int x, int y) => bitmap.GetPixel(x * bitmap.Width / 1280, y * bitmap.Height / 900);
            int pixelFrame = G2Fixture.CheckAndReadFrame(Step, Sample);
            if (Step == 12) CheckNegativeControls(Sample);
            _checked++;
            Console.WriteLine($$"""{"g2":"frame","observed":{{message}},"pixelFrame":{{pixelFrame}},"probeColor":"{{Sample(128, (int)top + 48)}}","pixels":[{{bitmap.Width}},{{bitmap.Height}}],"checks":"pass"}""");
        }
    }

    // Corrupt only the validator input, never the page or its actual screenshot.
    private static void CheckNegativeControls(Func<int, int, Color> sample)
    {
        static void MustReject(string label, Action check)
        {
            try { check(); }
            catch (InvalidDataException) { return; }
            throw new InvalidDataException($"Validator accepted {label}.");
        }
        MustReject("old geometry", () => G2Fixture.CheckGeometry(12, 80, 160, 288, 64));
        MustReject("wrong frame", () => G2Fixture.Check(12, (x, y) => y == 232 ? Color.Parse("#f89538") : sample(x, y)));
        MustReject("missing grid", () => G2Fixture.Check(12, (x, y) => y == 305 ? Color.White : sample(x, y)));
        MustReject("missing sprite", () => G2Fixture.Check(12, (x, y) => y == 520 ? Color.White : sample(x, y)));
    }
}
