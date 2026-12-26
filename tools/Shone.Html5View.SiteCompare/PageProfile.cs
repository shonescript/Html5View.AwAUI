using System.Diagnostics;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Imaging;
using AwAUI.Render;
using AwAUI.Text;
using Shone.Html5;

namespace Shone.Html5.SiteCompare;

/// <summary>CPU-side frame profile of a loaded page. Emulates the Html5View commit path:
/// input → Layout/AdvanceFrame → ConsumeDamage → 512 DIP tile recording. GPU replay is not measured;
/// software raster is reported separately and only as a relative indicator.</summary>
internal static class PageProfile
{
    private const int Tile = 512;

    /// <summary>Optional GPU replay of one frame's composed display list. Returns wall ms, draw calls and GPU µs.</summary>
    internal static Func<DisplayList, (double Ms, long Draws, double GpuUs)>? Replay { get; set; }

    internal static void Run(string name, HtmlDocument doc, TextEngine text, int width, int height)
    {
        var viewport = new Size(width, height);
        var tree = doc.Tree;
        double now = doc.PageTime + 16;
        Console.WriteLine($"[profile] {name} nodes={doc.NodeCount} contentHeight={doc.ContentHeight:F0}");
        var load = doc.Metrics;
        Console.WriteLine($"[profile] load-cumulative style={Ms(tree.StyleTicks):F0}ms layout={Ms(tree.LayoutTicks):F0}ms reveal={Ms(tree.RevealTicks):F0}ms " +
            $"styles={load.Styles} layouts={load.Layouts} paragraphs={load.Paragraphs} geometryFlushes={load.GeometryFlushes} frames={load.Frames}");

        // 1. Full restyle + relayout (what a stylesheet/font change or resize costs).
        for (int i = 0; i < 3; i++)
        {
            var before = doc.Metrics;
            long style = tree.StyleTicks, layout = tree.LayoutTicks, reveal = tree.RevealTicks;
            long alloc = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            doc.RecalculateForComparison();
            double total = Ms(Stopwatch.GetTimestamp() - start);
            var after = doc.Metrics;
            Console.WriteLine($"[profile] full-recalc#{i} total={total:F1}ms style={Ms(tree.StyleTicks - style):F1}ms layout={Ms(tree.LayoutTicks - layout):F1}ms reveal={Ms(tree.RevealTicks - reveal):F1}ms " +
                $"styles={after.Styles - before.Styles} layouts={after.Layouts - before.Layouts} paragraphs={after.Paragraphs - before.Paragraphs} alloc={(GC.GetAllocatedBytesForCurrentThread() - alloc) / 1048576.0:F1}MB");
        }
        doc.ScrollTo(0);
        doc.Layout(text, viewport);
        doc.AdvanceFrame(now += 16);
        doc.ConsumeDamage();

        // 2. Idle frames: timers, carousels and animations without user input.
        var idle = new FrameStats("idle");
        for (int i = 0; i < 180; i++) Frame(doc, text, viewport, ref now, idle, null);
        idle.Print();

        // 3. Wheel scrolling, 100 CSS px per notch, down through the first several screens.
        var scroll = new FrameStats("wheel-scroll");
        for (int i = 0; i < 60; i++) Frame(doc, text, viewport, ref now, scroll, () => doc.Wheel(new Point(width / 2f, height / 2f), 100));
        scroll.Print();

        // 4. Scroll back up the same distance (deferred text eviction / re-realization).
        var back = new FrameStats("wheel-back");
        for (int i = 0; i < 60; i++) Frame(doc, text, viewport, ref now, back, () => doc.Wheel(new Point(width / 2f, height / 2f), -100));
        back.Print();

        // 5. Jump to bottom (scrollbar drag / End key).
        var jump = new FrameStats("jump-end");
        Frame(doc, text, viewport, ref now, jump, () => { doc.ScrollTo(doc.ContentHeight); return true; });
        jump.Print();

        // 6. Paint record of one viewport, untiled, and its software raster time (relative indicator only).
        doc.ScrollTo(0);
        doc.Layout(text, viewport);
        doc.AdvanceFrame(now += 16);
        doc.ConsumeDamage();
        using var recorder = new DrawingContext();
        long t0 = Stopwatch.GetTimestamp();
        doc.Paint(recorder, new Rect(0, 0, width, height));
        var list = recorder.Finish();
        long t1 = Stopwatch.GetTimestamp();
        using var backend = new SoftwareRenderBackend();
        using var target = backend.CreateOffscreenTarget(new PixelSize(width, height), 1);
        target.Render(list, new RenderOptions(Color.White));
        long t2 = Stopwatch.GetTimestamp();
        target.Render(list, new RenderOptions(Color.White));
        long t3 = Stopwatch.GetTimestamp();
        Console.WriteLine($"[profile] viewport-record={Ms(t1 - t0):F2}ms commands={list.CommandCount} bytes={list.CommandBytes.Length} " +
            $"sw-raster-first={Ms(t2 - t1):F1}ms sw-raster-warm={Ms(t3 - t2):F1}ms");
    }

    private static void Frame(HtmlDocument doc, TextEngine text, Size viewport, ref double now, FrameStats stats, Func<bool>? input)
    {
        long alloc = GC.GetAllocatedBytesForCurrentThread();
        var tree = doc.Tree;
        long style = tree.StyleTicks, layout = tree.LayoutTicks, reveal = tree.RevealTicks;
        long start = Stopwatch.GetTimestamp();
        input?.Invoke();
        long afterInput = Stopwatch.GetTimestamp();
        doc.Layout(text, viewport);
        doc.AdvanceFrame(now += 16.67);
        var damage = doc.ConsumeDamage();
        long afterFrame = Stopwatch.GetTimestamp();
        int commands = 0, tiles = 0;
        (double Ms, long Draws, double GpuUs) gpu = default, flat = default;
        long recordedAt = 0;
        if (!damage.IsEmpty)
        {
            // Html5View maps damage to 512 DIP tiles anchored at the viewport origin.
            using var frame = new DrawingContext();
            for (float y = 0; y < viewport.Height; y += Tile)
            for (float x = 0; x < viewport.Width; x += Tile)
            {
                var tile = new Rect(x, y, Math.Min(Tile, viewport.Width - x), Math.Min(Tile, viewport.Height - y));
                if (!tile.Intersects(damage)) continue;
                using var recorder = new DrawingContext();
                recorder.ClipRect(tile, false);
                doc.Paint(recorder, tile);
                var list = recorder.Finish();
                commands += list.CommandCount;
                frame.DrawDisplayList(list);
                tiles++;
            }
            recordedAt = Stopwatch.GetTimestamp();
            if (Replay != null)
            {
                gpu = Replay(frame.Finish());
                // Same frame as one untiled viewport recording, for comparison.
                using var whole = new DrawingContext();
                doc.Paint(whole, new Rect(0, 0, viewport.Width, viewport.Height));
                flat = Replay(whole.Finish());
            }
        }
        long end = recordedAt != 0 ? recordedAt : Stopwatch.GetTimestamp();
        stats.Add(Ms(afterInput - start), Ms(afterFrame - afterInput), Ms(end - afterFrame), Ms(end - start),
            Ms(tree.StyleTicks - style), Ms(tree.LayoutTicks - layout), Ms(tree.RevealTicks - reveal),
            tiles, commands, damage.IsEmpty ? 0 : damage.Width * damage.Height >= viewport.Width * viewport.Height * .99f ? 2 : 1,
            GC.GetAllocatedBytesForCurrentThread() - alloc, gpu, flat);
    }

    private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

    private sealed class FrameStats(string name)
    {
        private readonly List<double> _total = [], _input = [], _frame = [], _paint = [], _style = [], _layout = [], _reveal = [];
        private long _tiles, _commands, _alloc, _draws, _flatDraws;
        private readonly List<double> _gpuMs = [], _gpuUs = [], _flatMs = [], _flatUs = [];
        private int _damaged, _full;

        internal void Add(double input, double frame, double paint, double total, double style, double layout, double reveal,
            int tiles, int commands, int damage, long alloc, (double Ms, long Draws, double GpuUs) gpu, (double Ms, long Draws, double GpuUs) flat)
        {
            _input.Add(input); _frame.Add(frame); _paint.Add(paint); _total.Add(total);
            _style.Add(style); _layout.Add(layout); _reveal.Add(reveal);
            _tiles += tiles; _commands += commands; _alloc += alloc;
            if (damage != 0) _damaged++;
            if (damage == 2) _full++;
            if (gpu.Draws > 0) { _gpuMs.Add(gpu.Ms); _gpuUs.Add(gpu.GpuUs); _draws += gpu.Draws; _flatMs.Add(flat.Ms); _flatUs.Add(flat.GpuUs); _flatDraws += flat.Draws; }
        }

        internal void Print()
        {
            int n = _total.Count;
            static string P(List<double> v)
            {
                var s = v.OrderBy(static x => x).ToArray();
                return $"avg={s.Average():F2} p50={s[s.Length / 2]:F2} p95={s[Math.Min(s.Length - 1, (int)(s.Length * .95))]:F2} max={s[^1]:F2}";
            }
            Console.WriteLine($"[profile] {name} frames={n} damaged={_damaged} full={_full} tiles/f={(double)_tiles / n:F1} cmds/f={(double)_commands / n:F0} alloc/f={_alloc / (double)n / 1024:F0}KB");
            Console.WriteLine($"[profile]   total  {P(_total)}");
            Console.WriteLine($"[profile]   input  {P(_input)}   (hit-test + JS wheel dispatch + scroll)");
            Console.WriteLine($"[profile]   frame  {P(_frame)}   (Layout + AdvanceFrame: scripts, style {_style.Sum():F1}ms, layout {_layout.Sum():F1}ms, reveal {_reveal.Sum():F1}ms total)");
            Console.WriteLine($"[profile]   paint  {P(_paint)}   (CPU tile recording)");
            if (_gpuMs.Count == 0) return;
            Console.WriteLine($"[profile]   gpu-tiled   draws/f={_draws / (double)_gpuMs.Count:F0} wall {P(_gpuMs)} gpuUs {P(_gpuUs)}");
            Console.WriteLine($"[profile]   gpu-untiled draws/f={_flatDraws / (double)_flatMs.Count:F0} wall {P(_flatMs)} gpuUs {P(_flatUs)}");
        }
    }
}
