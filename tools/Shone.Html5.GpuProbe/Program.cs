using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Render.Gpu;
using AwAUI.Rhi.D3D11;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static class Program
{
    private const int Width = 1280, Height = 900, Warmup = 5, Samples = 30;
    private static readonly RenderOptions Options = new(Color.Transparent);

    private static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        if (args.Any(arg => arg is not ("--software" or "--raw")))
        {
            Console.Error.WriteLine("Usage: Shone.Html5.GpuProbe [--software] [--raw]");
            return 1;
        }

        Console.WriteLine($"G1 B8 Canvas2D direct vs command buffer (encode + replay); offscreen={Width}x{Height} scale=1; no screen presentation or WebView comparison");
        Console.WriteLine($"OS={RuntimeInformation.OSDescription} arch={RuntimeInformation.ProcessArchitecture} runtime={Environment.Version}");
        try
        {
            bool software = args.Contains("--software");
            bool raw = args.Contains("--raw");
            using var renderer = D3D11Renderer.Create(preferGpu: !software);
            var d3d = renderer as D3D11RenderBackend;
            string driver = d3d is null ? "software" : ClassifyAdapter(d3d.Device.Name);
            Console.WriteLine($"backend={renderer.Name} adapter={d3d?.Device.Name ?? "n/a"} driver={driver} (by adapter name)");
            if (d3d is null)
            {
                string reason = software ? "requested" : !OperatingSystem.IsWindows() ? "not Windows"
                    : string.Equals(Environment.GetEnvironmentVariable("AWAUI_RENDERER")?.Trim(), "software", StringComparison.OrdinalIgnoreCase)
                        ? "AWAUI_RENDERER" : "D3D11 initialization unavailable";
                Console.WriteLine($"software reason={reason}; GPU counters unavailable");
            }

            // Bypass the fallback target: a lost GPU must not silently turn a sample into CPU rendering.
            RenderBackend backend = d3d is null ? renderer : d3d.Gpu;
            using var single = backend.CreateOffscreenTarget(new PixelSize(Width, Height), 1);
            using var batch = backend.CreateOffscreenTarget(new PixelSize(Width, Height), 1);
            if (d3d is not null && (single is not GpuRenderTarget || batch is not GpuRenderTarget))
                throw new InvalidOperationException("D3D11 did not supply GPU targets.");

            foreach (int count in new[] { 100, 1_000, 10_000 })
                Probe(single, batch, count, raw);
            if (d3d?.IsSoftwareFallback == true)
                throw new InvalidOperationException(d3d.FallbackReason);
            Console.WriteLine($"pixels=verified hardwareBaseline={(driver == "hardware" ? "observed" : "unverified")} screen=unverified");
            return software || driver == "hardware" ? 0 : 2;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"G1 probe failed: {error}");
            return 1;
        }
    }

    // D3D11 can select WARP. A D3D11 context alone is not evidence of a hardware adapter.
    private static string ClassifyAdapter(string name)
    {
        string id = name.ToUpperInvariant();
        if (id.Contains("WARP") || id.Contains("BASIC RENDER") || id.Contains("SOFTWARE")) return "software";
        return id.Contains("NVIDIA") || id.Contains("RADEON") || id.Contains("INTEL") ? "hardware" : "unknown";
    }

    private static void Probe(RenderTarget single, RenderTarget batch, int count, bool raw)
    {
        Console.WriteLine($"rects={count} visiblePixels=480000 blend=src-over stateBreak=none (one paint/clip) backendBreak=unknown");
        var rectangles = new Rect[count];
        var individual = new Sample[Samples];
        var batched = new Sample[Samples];
        using var context = new DrawingContext();
        DrawingContext.FrameBuffer storage = default;
        var canvas = new Canvas2DContext(context, new TestTextEngine(), new Size(Width, Height));
        var recorder = new Canvas2D(canvas);
        var white = new CanvasStyle(Color.White);
        for (int frame = 0; frame < Warmup + 2 + Samples; frame++)
        {
            // Integer grid with gaps. Each frame shifts by one pixel; both paths see identical data.
            int columns = count switch { 100 => 10, 1_000 => 50, _ => 100 };
            int rows = count / columns;
            for (int i = 0; i < count; i++)
                rectangles[i] = new Rect(20 + frame + i % columns * (1200 / columns),
                    40 + i / columns * (800 / rows), 800 / columns, 600 / rows);

            int index = frame - Warmup - 2;
            bool checkpoint = index is -2 or -1;
            Sample a, b;
            if ((frame & 1) == 0)
            {
                a = Draw(single, false);
                b = Draw(batch, true);
            }
            else
            {
                b = Draw(batch, true);
                a = Draw(single, false);
            }
            if (checkpoint)
            {
                CheckPixels(single, batch, rectangles, frame);
                Report("single", a);
                Report("batch", b);
            }
            if (index < 0) continue;
            individual[index] = a;
            batched[index] = b;
        }
        Summarize("single", individual);
        Summarize("batch", batched);
        for (int i = 0; i < Samples; i++)
        {
            if (raw)
            {
                Report($"sample={i} single", individual[i]);
                Report($"sample={i} batch", batched[i]);
            }
            if (count == 10_000 && batched[i].Stats is { } stats &&
                (batched[i].Commands > 100 || stats.DrawCalls > 100 || stats.DrawCalls > individual[i].Stats!.DrawCalls))
                throw new InvalidOperationException($"Rectangle batching threshold missed at sample {i}.");
        }

        Sample Draw(RenderTarget target, bool grouped)
        {
            long startBytes = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            context.ResetForFrame(ref storage);
            if (grouped)
            {
                var commands = recorder.Commands;
                commands.SetFillColor(Color.White);
                foreach (Rect r in rectangles) commands.FillRect(r.X, r.Y, r.Width, r.Height);
                recorder.Flush();
            }
            else
            {
                canvas.FillStyle = white;
                foreach (Rect r in rectangles) canvas.FillRect(r.X, r.Y, r.Width, r.Height);
            }
            DisplayList list = context.FinishReusing(ref storage);
            double recordingUs = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
            target.Render(list, Options);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - startBytes;
            var gpu = target as GpuRenderTarget;
            var stats = gpu?.LastFrameStats;
            if (gpu is not null && (stats is null || stats.Instances != count || stats.DrawCalls <= 0 || stats.RenderPasses <= 0))
                throw new InvalidOperationException($"Invalid GPU statistics for {count} rectangles: {stats}");
            // A single FillRects call may emit multiple commands. Check actual opcodes and payloads.
            var reader = list.GetReader();
            int recorded = 0;
            while (reader.MoveNext())
            {
                if (reader.Op != (grouped ? DrawOp.FillRects : DrawOp.FillRect))
                    throw new InvalidOperationException($"Unexpected command: {reader.Op}");
                recorded += grouped ? reader.GetRects().Length : 1;
            }
            if (recorded != count)
                throw new InvalidOperationException($"Recorded {recorded} of {count} rectangles.");
            return new Sample(list.CommandCount, recordingUs, allocated, stats);
        }
    }

    private static void CheckPixels(RenderTarget single, RenderTarget batch, Rect[] rectangles, int frame)
    {
        // Read back only diagnostic checkpoints, never the normal samples. Catch identical omissions too.
        var expected = new uint[Width * Height];
        foreach (var r in rectangles)
            for (int y = (int)r.Y; y < r.Bottom; y++)
                expected.AsSpan(y * Width + (int)r.X, (int)r.Width).Fill(uint.MaxValue);
        var a = Read(single);
        var b = Read(batch);
        int different = 0, wrong = 0, visible = 0;
        for (int i = 0; i < expected.Length; i++)
        {
            if (a[i] != b[i]) different++;
            if (a[i] != expected[i] || b[i] != expected[i]) wrong++;
            if (a[i] == uint.MaxValue) visible++;
        }
        Console.WriteLine($"checkpoint={frame} whitePixels={visible} pixelDiff={different} wrongVsExpected={wrong}");
        if (wrong != 0 || visible != 480_000) throw new InvalidOperationException("Pixel verification failed.");

        static uint[] Read(RenderTarget target)
        {
            (target as GpuRenderTarget)?.WaitForGpu();
            var pixels = new uint[Width * Height];
            target.ReadPixels(new PixelRect(0, 0, Width, Height), MemoryMarshal.AsBytes(pixels.AsSpan()), PixelFormat.Rgba8888);
            return pixels;
        }
    }

    private readonly record struct Sample(int Commands, double ListUs, long Allocated, GpuFrameStats? Stats);

    private static void Report(string path, Sample sample)
    {
        Console.Write($"{path} commands={sample.Commands} listUs={sample.ListUs:F1} threadAllocBytes={sample.Allocated} ");
        if (sample.Stats is not { } s) { Console.WriteLine("GPU=unavailable"); return; }
        Console.WriteLine($"Instances={s.Instances} DrawCalls={s.DrawCalls} RenderPasses={s.RenderPasses} DstCopies={s.DstCopies} " +
            $"UploadBytes={s.UploadBytes} RecordTimeUs={s.RecordTime.TotalMicroseconds:F1} EncodeTimeUs={s.EncodeTime.TotalMicroseconds:F1} " +
            $"GpuTimeUs={s.GpuTime?.TotalMicroseconds.ToString("F1") ?? "unknown"}");
    }

    private static void Summarize(string path, Sample[] samples)
    {
        var times = samples.Select(x => x.ListUs).Order().ToArray();
        string draws = samples[0].Stats is null ? "unknown" : $"{samples.Min(x => x.Stats!.DrawCalls)}..{samples.Max(x => x.Stats!.DrawCalls)}";
        double Percentile(double p) => times[(int)Math.Ceiling(p * times.Length) - 1];
        Console.WriteLine($"{path} diagnosticFrames={Samples} warmup={Warmup} DrawCalls={draws} listUs(p50/p95/p99)={Percentile(.50):F1}/{Percentile(.95):F1}/{Percentile(.99):F1} " +
            $"threadAllocBytes(max)={samples.Max(x => x.Allocated)} GpuTime=unknown (no wait)");
    }
}
