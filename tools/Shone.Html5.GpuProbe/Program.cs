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

    [STAThread]
    private static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        if (Console.IsOutputRedirected) Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        if (args is ["--g2"]) return G2Window.Run();
        if (args is ["--g3-demo"]) return G3DemoWindow.Run();
        if (args is ["--site-profile", var siteUrl]) return SiteProfile.Run(siteUrl);
        var scenario = G3ProbeCase.Select(args);
        bool grid = args is ["--g4-grid"];
        bool flow = args is ["--g4-flow"];
        bool nesting = args is ["--g4-nesting"];
        bool g4 = grid || flow || nesting || args is ["--g4"];
        if (!g4 && scenario == null && args.Any(arg => arg is not ("--software" or "--raw")))
        {
            Console.Error.WriteLine("Usage: Shone.Html5.GpuProbe [--software] [--raw] | --g2 | --g3-demo | --g3-tasks | --g3-semantics | --g3-responsive | --g3-box | --g3-flex | --g3-interaction | --g3-images | --g3-observers | --g3-canvas | --g4 | --g4-grid | --g4-flow | --g4-nesting");
            return 1;
        }

        string title = scenario != null ? $"G3 {scenario.Name}" : grid ? "G4 Grid" : flow ? "G4 flow" : nesting ? "G4 nesting" : g4 ? "G4 tables" : "G1 B8 Canvas2D direct vs command buffer (encode + replay)";
        Console.WriteLine($"{title}; offscreen={Width}x{Height} scale=1; no screen presentation or WebView comparison");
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
            using var batch = backend.CreateOffscreenTarget(new PixelSize(Width, Height), 1);
            if (scenario != null)
            {
                if (d3d is null || driver != "hardware" || batch is not GpuRenderTarget gpu)
                    throw new InvalidOperationException("G3 requires a hardware D3D11 target.");
                G3Probe.Run(gpu, scenario);
                if (d3d.IsSoftwareFallback) throw new InvalidOperationException(d3d.FallbackReason);
                Console.WriteLine($"{title} PASS; screen=unverified");
                return 0;
            }
            if (g4)
            {
                if (d3d is null || driver != "hardware" || batch is not GpuRenderTarget gpu)
                    throw new InvalidOperationException("G4 requires a hardware D3D11 target.");
                if (nesting) ProbeNesting(gpu); else ProbeG4(gpu, grid, flow);
                if (d3d.IsSoftwareFallback) throw new InvalidOperationException(d3d.FallbackReason);
                Console.WriteLine($"{title} PASS pixels=verified screen=unverified");
                return 0;
            }
            using var single = backend.CreateOffscreenTarget(new PixelSize(Width, Height), 1);
            if (d3d is not null && (single is not GpuRenderTarget || batch is not GpuRenderTarget))
                throw new InvalidOperationException("D3D11 did not supply GPU targets.");

            foreach (int count in new[] { 100, 1_000, 10_000 })
                Probe(single, batch, count, raw);
            ProbeMixed(batch);
            ReportResources("mixed", d3d?.Gpu);
            ProbeSprites(batch, raw);
            ReportResources("sprites", d3d?.Gpu);
            if (d3d?.IsSoftwareFallback == true)
                throw new InvalidOperationException(d3d.FallbackReason);
            Console.WriteLine($"pixels=verified hardwareBaseline={(driver == "hardware" ? "observed" : "unverified")} screen=unverified");
            return software || driver == "hardware" ? 0 : 2;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"{title} GPU probe failed: {error}");
            return 1;
        }
    }

    // D3D11 can select WARP. A D3D11 context alone is not evidence of a hardware adapter.
    internal static string ClassifyAdapter(string name)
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

    private static void ProbeNesting(GpuRenderTarget target)
    {
        using var doc = HtmlDocument.ParseTrusted(G4NestingFixture.Html);
        doc.Layout(new TestTextEngine(), new Size(Width, Height));
        using var dc = new DrawingContext();
        doc.Paint(dc, new Rect(0, 0, Width, Height));
        var list = dc.Finish();
        target.Render(list, new RenderOptions(Color.White));
        var stats = CheckStats(target)!;
        var bytes = ReadFrame(target);
        G4NestingFixture.CheckPixels((x, y) =>
        {
            int i = (y * Width + x) * 4;
            return Color.FromRgb(bytes[i], bytes[i + 1], bytes[i + 2]);
        });
        Console.WriteLine($"G4 nesting pixels=verified commands={list.CommandCount} instances={stats.Instances} DrawCalls={stats.DrawCalls} RenderPasses={stats.RenderPasses} screen=unverified");
    }

    private static void ProbeG4(GpuRenderTarget target, bool grid, bool flow)
    {
        const int columns = 40, rows = 25, pitch = 30;
        // Leave visible gutters in the Grid scene so the full-frame comparison checks every track.
        int gap = grid || flow ? 2 : 0, cell = pitch - gap;
        string stage = grid ? "G4 Grid" : flow ? "G4 flow" : "G4";
        string row = "<tr>" + string.Concat(Enumerable.Repeat("<td></td>", columns)) + "</tr>";
        string dense = flow ? $$"""
            <!doctype html><style>body{margin:0}main{width:{{columns * pitch - gap}}px;columns:{{columns}};column-gap:{{gap}}px}
            section{height:{{pitch}}px;break-inside:avoid;display:flow-root}i{float:left;width:100%;height:{{cell}}px;background:blue}</style>
            <main>{{string.Concat(Enumerable.Repeat("<section><i></i></section>", columns * rows))}}</main>
            """ : grid ? $$"""
            <!doctype html><style>body{margin:0}#tiles{display:grid;width:{{columns * pitch - gap}}px;gap:{{gap}}px;
            grid-template-columns:repeat({{columns}}, {{cell}}px);grid-auto-rows:{{cell}}px}#tiles div{background:blue}</style>
            <div id=tiles>{{string.Concat(Enumerable.Repeat("<div></div>", columns * rows))}}</div>
            """ : $$"""
            <!doctype html><style>body{margin:0}table{table-layout:fixed;width:{{columns * cell}}px;border-spacing:0}
            tr{height:{{cell}}px}td{padding:0;background:blue}</style>
            <table>{{string.Concat(Enumerable.Repeat(row, rows))}}</table>
            """;
        Draw(grid ? G4GridFixture.Html : flow ? G4FlowFixture.Html : G4Fixture.Html, false);
        Draw(dense, true);

        void Draw(string html, bool solid)
        {
            using var doc = HtmlDocument.ParseTrusted(html);
            doc.Layout(new TestTextEngine(), new Size(Width, Height));
            doc.AdvanceFrame(0);
            if (!solid && doc.GetText("out") is not "PASS")
                throw new InvalidOperationException($"{stage} fixture: " + doc.GetText("out"));

            using var dc = new DrawingContext();
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            doc.Paint(dc, new Rect(0, 0, Width, Height));
            var list = dc.Finish();
            double listUs = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
            target.Render(list, new RenderOptions(Color.White));
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            var stats = CheckStats(target)!;
            int singles = 0, grouped = 0, batches = 0;
            var reader = list.GetReader();
            while (reader.MoveNext())
            {
                if (reader.Op == DrawOp.FillRect) singles++;
                if (reader.Op != DrawOp.FillRects) continue;
                grouped += reader.GetRects().Length;
                batches++;
            }
            string scene = solid ? "dense stateBreak=none" : flow ? "mixed stateBreak=paint" : "mixed stateBreak=paint,text";
            Report($"{stage} {scene} blend=src-over backendBreak=unknown rects={singles + grouped} FillRect={singles} FillRects={batches}",
                new Sample(list.CommandCount, listUs, allocated, stats));
            if (solid)
            {
                CheckFrame(target, $"{stage} dense", (x, y) =>
                    x < columns * pitch && y < rows * pitch && x % pitch < cell && y % pitch < cell
                        ? (0, 0, 255) : (255, 255, 255));
                if (singles != 0 || grouped != columns * rows || batches != 1 || stats.Instances != grouped || stats.DrawCalls >= grouped)
                    throw new InvalidOperationException($"{stage} same-color cells were not batched.");
                return;
            }
            var pixels = ReadFrame(target);
            Color SamplePixel(int x, int y)
            {
                int i = (y * Width + x) * 4;
                return Color.FromRgba(pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]);
            }
            if (flow) G4FlowFixture.CheckPixels(SamplePixel);
            else if (grid) G4GridFixture.CheckPixels(SamplePixel);
            else G4Fixture.CheckPixels(SamplePixel);
            Console.WriteLine($"{stage} mixed #out=PASS keyPixels=verified");
        }
    }

    private static void ProbeMixed(RenderTarget target)
    {
        Console.WriteLine("G2 B8 mixed: 4 fills, 2 ordered FillRects runs + 1 clear; stateBreak=paint,clip,Clear blend,segment; backendBreak=unknown");
        using var canvas = new RetainedCanvas(new TestTextEngine(), _ => { });
        using var dc = new DrawingContext();
        long startBytes = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        canvas.Resize(1, 128, 80);
        canvas.SetFill(1, "rgba(255,0,0,0.5)");
        canvas.FillRect(1, -20, -20, 104, 120);
        canvas.FillRect(1, 44, 0, 104, 80);
        canvas.SetFill(1, "blue");
        canvas.FillRect(1, 16, 10, 16, 60);
        canvas.FillRect(1, 32, 10, 16, 60);
        canvas.Commit();
        canvas.ClearRect(1, 24, 20, 16, 40);
        canvas.Commit();
        dc.FillRect(new Rect(0, 0, Width, Height), Color.White);
        canvas.Paint(1, dc, new Rect(40, 20, 128, 80));
        var list = dc.Finish();
        double recordingUs = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
        target.Render(list, Options);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - startBytes;
        var stats = CheckStats(target);
        var segments = list.Resources.OfType<DisplayList>().ToArray();
        if (segments.Length != 2 || segments[0].CommandCount != 2 || segments[1].CommandCount != 1)
            throw new InvalidOperationException("Unexpected retained segment boundaries.");
        var runs = segments[0].GetReader();
        while (runs.MoveNext())
            if (runs.Op != DrawOp.FillRects || runs.GetRects().Length != 2)
                throw new InvalidOperationException("Mixed state barrier lost.");
        byte[] batchedPixels = CheckFrame(target, "G2 mixed", (x, y) =>
        {
            x -= 40;
            y -= 20;
            if (x is < 0 or >= 128 || y is < 0 or >= 80 || (x is >= 24 and < 40 && y is >= 20 and < 60)) return (255, 255, 255);
            if (x is >= 16 and < 48 && y is >= 10 and < 70) return (0, 0, 255);
            int rest = x is >= 44 and < 84 ? 64 : 127;
            return (255, rest, rest);
        }, halfAlpha: true);
        // The analytic 0.5-alpha result can quantize differently across renderers. Within
        // this specific backend require exact equality to independent, unbatched draws.
        using var direct = new DrawingContext();
        var extent = new Rect(40, 20, 128, 80);
        direct.FillRect(new Rect(0, 0, Width, Height), Color.White);
        direct.Save();
        direct.ClipRect(extent);
        direct.PushLayer(new LayerOptions(1, bounds: extent));
        direct.Translate(40, 20);
        direct.FillRect(new Rect(-20, -20, 104, 120), new Color(1, 0, 0, .5f));
        direct.FillRect(new Rect(44, 0, 104, 80), new Color(1, 0, 0, .5f));
        direct.FillRect(new Rect(16, 10, 16, 60), new Color(0, 0, 1));
        direct.FillRect(new Rect(32, 10, 16, 60), new Color(0, 0, 1));
        direct.FillRect(new Rect(24, 20, 16, 40), new Paint(Color.Transparent, BlendMode.Clear, antiAlias: false));
        direct.PopLayer();
        direct.Restore();
        target.Render(direct.Finish(), Options);
        var scalar = ReadFrame(target);
        if (!scalar.AsSpan().SequenceEqual(batchedPixels)) throw new InvalidOperationException("Mixed batch differs from scalar replay.");
        Console.WriteLine("G2 mixed exact batch vs scalar pixel diff=0");
        Report("G2 mixed childCommands=3", new Sample(list.CommandCount + 3, recordingUs, allocated, stats));
    }

    private static void ReportResources(string name, GpuRenderBackend? gpu)
    {
        if (gpu is null) return;
        var s = gpu.Statistics;
        Console.WriteLine($"G2 {name} backend ImageTextures={s.ImageTextures} ImageTextureBytes={s.ImageTextureBytes} " +
            $"ImageTexturesCreated={s.ImageTexturesCreated} RetainedLayerBytes={s.RetainedLayerBytes} PooledTextures={s.PooledTextures} totalVRAM=unknown");
    }

    private static void ProbeSprites(RenderTarget target, bool raw)
    {
        Console.WriteLine("G2 B9 retained image replay (no JS): 1000 sprites, 2 borrowed 8x8 RGBA images; stateBreak=imageVersion,segment; backendBreak=unknown");
        using var blue = new Bitmap(new PixelSize(8, 8));
        using var green = new Bitmap(new PixelSize(8, 8));
        blue.Clear(Color.FromRgb(0, 0, 255));
        green.Clear(Color.FromRgb(0, 255, 0));
        using var canvas = new RetainedCanvas(new TestTextEngine(), _ => { });
        using var dc = new DrawingContext();
        var samples = new Sample[Samples];
        var bounds = new Rect(0, 0, Width, Height);
        canvas.Resize(1, Width, Height);
        const int last = Warmup + 2 + Samples - 1;
        for (int frame = 0; frame <= last; frame++)
        {
            long startBytes = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            canvas.ClearRect(1, 0, 0, Width, Height);
            canvas.SetImage(7, blue);
            for (int i = 0; i < 1000; i++)
            {
                if (i == 500) canvas.SetImage(7, green);
                canvas.DrawImage(1, 7, frame + i % 50 * 8, 20 + i / 50 * 8, 8, 8);
            }
            canvas.Commit();
            dc.Reset();
            dc.FillRect(bounds, Color.White);
            canvas.Paint(1, dc, bounds);
            var list = dc.Finish();
            double recordingUs = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
            target.Render(list, Options);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - startBytes;
            var stats = CheckStats(target);
            var segment = list.Resources.OfType<DisplayList>().Single();
            if (segment.CommandCount != 1000) throw new InvalidOperationException("Sprite count mismatch.");
            var sample = new Sample(segment.CommandCount + list.CommandCount, recordingUs, allocated, stats);
            int index = frame - Warmup - 2;
            if (index is -2 or -1)
            {
                CheckFrame(target, "G2 sprites", (x, y) => SpritePixel(x - frame, y));
                Report($"checkpoint={frame} sprites", sample);
            }
            if (index >= 0) samples[index] = sample;
        }
        Summarize("sprites", samples);
        if (raw)
            for (int i = 0; i < samples.Length; i++) Report($"sample={i} sprites", samples[i]);
        // Rebind the source and append a single overlapping tile without touching the old segment.
        long before = GC.GetAllocatedBytesForCurrentThread();
        long timestamp = Stopwatch.GetTimestamp();
        canvas.SetImage(7, blue);
        canvas.DrawImage(1, 7, last, 100, 8, 8);
        canvas.Commit();
        dc.Reset();
        dc.FillRect(bounds, Color.White);
        canvas.Paint(1, dc, bounds);
        var incremental = dc.Finish();
        double elapsedUs = Stopwatch.GetElapsedTime(timestamp).TotalMicroseconds;
        target.Render(incremental, Options);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        var retained = CheckStats(target);
        CheckFrame(target, "G2 incremental sprites", (x, y) =>
            x >= last && x < last + 8 && y is >= 100 and < 108 ? (0, 0, 255) : SpritePixel(x - last, y));

        int commands = incremental.CommandCount + incremental.Resources.OfType<DisplayList>().Sum(s => s.CommandCount);
        Report("G2 incremental sprites", new Sample(commands, elapsedUs, bytes, retained));

        static (int, int, int) SpritePixel(int x, int y) =>
            x is < 0 or >= 400 || y is < 20 or >= 180 ? (255, 255, 255) : y < 100 ? (0, 0, 255) : (0, 255, 0);
    }

    private static GpuFrameStats? CheckStats(RenderTarget target)
    {
        if (target is not GpuRenderTarget gpu) return null;
        var stats = gpu.LastFrameStats;
        if (stats is not { DrawCalls: > 0, Instances: > 0, RenderPasses: > 0 })
            throw new InvalidOperationException($"Missing GPU statistics: {stats}");
        return stats;
    }

    private static byte[] ReadFrame(RenderTarget target)
    {
        (target as GpuRenderTarget)?.WaitForGpu();
        var pixels = new byte[Width * Height * 4];
        target.ReadPixels(new PixelRect(0, 0, Width, Height), pixels, PixelFormat.Rgba8888);
        return pixels;
    }

    private static byte[] CheckFrame(RenderTarget target, string name, Func<int, int, (int, int, int)> expected, bool halfAlpha = false)
    {
        var pixels = ReadFrame(target);
        int wrong = 0, maxError = 0;
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                int i = 4 * (y * Width + x);
                var (r, g, b) = expected(x, y);
                int error = Math.Max(Math.Abs(pixels[i] - r), Math.Max(Math.Abs(pixels[i + 1] - g), Math.Abs(pixels[i + 2] - b)));
                maxError = Math.Max(maxError, Math.Max(error, 255 - pixels[i + 3]));
                bool blended = halfAlpha && r == 255 && g == b && g is 64 or 127;
                if (error > (blended ? 1 : 0) || pixels[i + 3] != 255) wrong++;
            }
        Console.WriteLine($"{name} wrongVsExpected={wrong} maxChannelError={maxError} opaqueTolerance=0 halfAlpha={halfAlpha}");
        if (wrong != 0) throw new InvalidOperationException($"{name} pixel verification failed.");
        return pixels;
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
