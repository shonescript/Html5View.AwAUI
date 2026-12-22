using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Shone.Html5;

// Fail closed on partial logs, mixed fixture revisions, a different viewport, or a stale marker.
// Neither CapturePreview nor a render-target readback is an external presentation clock.
internal static class G2Compare
{
    internal static void Run(string directory)
    {
        var native = Read(directory, "native.jsonl");
        var reference = Read(directory, "webview.jsonl");
        string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(G2Fixture.Html)));
        foreach (var input in new[] { native, reference })
        {
            var header = input[0];
            if (header.GetProperty("g2").GetString() != "preflight" || header.GetProperty("sha256").GetString() != digest ||
                header.GetProperty("expectedFrames").GetInt32() != G2Fixture.Steps + 1 ||
                input[^1].GetProperty("g2").GetString() != "summary" || input[^1].GetProperty("result").GetString() != "pass" ||
                input[^1].GetProperty("checked").GetInt32() != G2Fixture.Steps + 1 || input[^1].GetProperty("exitCode").GetInt32() != 0)
                throw new InvalidDataException("Failed probe or incompatible fixture.");
        }
        if (reference[0].GetProperty("source").GetString() != "WebView2.CapturePreview" ||
            native[0].GetProperty("source").GetString() != "UIHost.CaptureSnapshot")
            throw new InvalidDataException("Missing independent probe.");

        int lastHostFrame = -1;
        for (int step = 0; step <= G2Fixture.Steps; step++)
        {
            var a = native[step + 1];
            var b = reference[step + 1];
            var observed = a.GetProperty("observed");
            if (a.GetProperty("g2").GetString() != "frame" || b.GetProperty("g2").GetString() != "frame" ||
                a.GetProperty("checks").GetString() != "pass" || b.GetProperty("checks").GetString() != "pass" ||
                observed.GetProperty("step").GetInt32() != step || observed.GetProperty("frame").GetInt32() != step ||
                a.GetProperty("pixelFrame").GetInt32() != step || b.GetProperty("pixelFrame").GetInt32() != step)
                throw new InvalidDataException($"Missing, repeated, or out of order frame at {step}.");
            foreach (string field in new[] { "observed", "probeColor", "pixels" })
                if (!JsonElement.DeepEquals(a.GetProperty(field), b.GetProperty(field)))
                    throw new InvalidDataException($"Mismatch at {step}, {field}: {a.GetProperty(field)} vs {b.GetProperty(field)}");
            var gpu = a.GetProperty("windowGpu");
            int frame = gpu.GetProperty("hostFrame").GetInt32();
            if (frame <= lastHostFrame || gpu.GetProperty("drawCalls").GetInt32() <= 0)
                throw new InvalidDataException($"Invalid GPU sample at {step}.");
            lastHostFrame = frame;
        }
        Console.WriteLine($"PASS: {G2Fixture.Steps + 1} paired snapshots; fixture={digest}, DPR={native[1].GetProperty("observed").GetProperty("devicePixelRatio")}.");
        Console.WriteLine("G2 PERFORMANCE GATE PENDING: screen timing, paired latency, drop rates and memory budgets are not certified by snapshots.");
    }

    private static JsonElement[] Read(string directory, string file)
    {
        var lines = File.ReadAllLines(Path.Combine(directory, file));
        if (lines.Length != G2Fixture.Steps + 3) throw new InvalidDataException($"Incomplete {file}.");
        return lines.Select(line => JsonElement.Parse(line)).ToArray();
    }
}
