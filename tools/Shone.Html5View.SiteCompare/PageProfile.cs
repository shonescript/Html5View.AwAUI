using System.Diagnostics;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Imaging;
using AwAUI.Render;
using AwAUI.Text;

namespace Shone.Html5;

/// <summary>Profiles the view's frame preparation, retained recording and composition.
/// Optional offscreen GPU replay and reference software raster are timed separately.</summary>
internal static class PageProfile
{
    /// <summary>Optional GPU replay of one frame's composed display list. Returns wall ms, draw calls and GPU µs.</summary>
    internal static Func<DisplayList, (double Ms, long Draws, double GpuUs)>? Replay { get; set; }

    internal static void Run(string name, HtmlDocument doc, TextEngine text, int width, int height)
    {
        var viewport = new Size(width, height);
        var tree = doc.Tree;
        double now = doc.PageTime + 16;
        Console.WriteLine($"[profile] {name} nodes={doc.NodeCount} contentHeight={doc.ContentHeight:F0}");
        Console.WriteLine("[profile] presented counts composed frames. Offscreen replay excludes native pixel shifts and window presentation.");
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
        doc.PrepareFrame(text, viewport, 1);
        doc.AdvanceFrame(now += 16);
        // Keep the same warm cache across phases, including the reverse scroll.
        using var painter = new FramePainter(viewport);
        if (painter.Prepare(doc)) painter.Paint(doc);

        // 2. Idle frames: timers, carousels and animations without user input.
        var idle = new FrameStats("idle");
        for (int i = 0; i < 180; i++) Frame(doc, text, painter, ref now, idle, null);
        idle.Print();

        // Cross the sidebar, content and header. Wheel input alone never
        // exercises :hover or the initial pointer entry from outside the page.
        var hover = new FrameStats("pointer-move");
        long styles = doc.Metrics.Styles;
        for (int i = 0; i < 24; i++)
        {
            float x = width * (i % 2 == 0 ? .1f : .5f);
            float y = height * (i / 2 + .5f) / 12;
            Frame(doc, text, painter, ref now, hover, () => doc.RoutePointer("pointermove", new PagePointer(x, y)));
        }
        Frame(doc, text, painter, ref now, hover, () => doc.RoutePointer("pointerleave", new PagePointer(-1, -1)));
        hover.Print();
        Console.WriteLine($"[profile]   pointer styles={doc.Metrics.Styles - styles}");

        // 3. Wheel scrolling, 100 CSS px per notch, down through the first several screens.
        var scroll = new FrameStats("wheel-scroll");
        for (int i = 0; i < 60; i++) Frame(doc, text, painter, ref now, scroll, () => doc.Wheel(new Point(width / 2f, height / 2f), 100));
        scroll.Print();

        // 4. Scroll back up the same distance (deferred text eviction / re-realization).
        var back = new FrameStats("wheel-back");
        for (int i = 0; i < 60; i++) Frame(doc, text, painter, ref now, back, () => doc.Wheel(new Point(width / 2f, height / 2f), -100));
        back.Print();

        // 5. Jump to bottom (scrollbar drag / End key).
        var jump = new FrameStats("jump-end");
        Frame(doc, text, painter, ref now, jump, () => { doc.ScrollTo(doc.ContentHeight); return true; });
        jump.Print();

        // 6. Paint record of one viewport, untiled, and its software raster time (relative indicator only).
        doc.ScrollTo(0);
        doc.PrepareFrame(text, viewport, 1);
        doc.AdvanceFrame(now += 16);
        tree.Ensure(true);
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

    private enum PaintMode { None, Bands, Ordered, Tiles }

    // Follow Html5View.CommitPaint at scale 1. The offscreen target has no
    // scroll controller, so a cached scroll still composes the visible lists.
    private sealed class FramePainter(Size viewport) : IDisposable
    {
        private readonly DocumentBands _bands = new();
        private readonly DrawingContext _recorder = new();
        private readonly int _step = Math.Max(512, (int)MathF.Ceiling(Math.Max(viewport.Width, viewport.Height) / 64));
        private DisplayList?[]? _tiles;
        private Rect _damage;

        internal Size Viewport => viewport;
        internal Rect Screen => new(0, 0, viewport.Width, viewport.Height);
        internal PaintMode Mode { get; private set; }
        internal int Recorded { get; private set; }
        internal int Commands { get; private set; }
        internal bool FullInvalidation { get; private set; }

        internal bool Prepare(HtmlDocument doc)
        {
            Recorded = Commands = 0;
            var tree = doc.Tree;
            tree.Ensure(true);
            var mode = DocumentBands.Supported(tree, viewport) ? PaintMode.Bands :
                tree.UsesBackdrop || tree.HasViewTransition ? PaintMode.Ordered : PaintMode.Tiles;
            bool reset = mode != Mode;
            if (reset)
            {
                _bands.Clear();
                _tiles = null;
                Mode = mode;
            }
            if (mode == PaintMode.Bands)
            {
                bool present = _bands.Prepare(tree, viewport, native: false);
                FullInvalidation = _bands.FullInvalidation;
                return present;
            }
            _damage = doc.ConsumeDamage();
            if (reset) _damage = Screen;
            FullInvalidation = mode == PaintMode.Ordered && !_damage.IsEmpty;
            return !_damage.IsEmpty;
        }

        internal DisplayList Paint(HtmlDocument doc)
        {
            using var frame = new DrawingContext();
            if (Mode == PaintMode.Bands)
            {
                _bands.Paint(frame);
                Recorded = _bands.Recorded;
                Commands = _bands.Commands;
            }
            else if (Mode == PaintMode.Ordered)
            {
                doc.Paint(frame, Screen);
                var list = frame.Finish();
                Recorded = 1;
                Commands = list.CommandCount;
                return list;
            }
            else
            {
                int columns = (int)MathF.Ceiling(viewport.Width / _step);
                int rows = (int)MathF.Ceiling(viewport.Height / _step);
                _tiles ??= new DisplayList?[columns * rows];
                for (int row = 0; row < rows; row++)
                for (int col = 0; col < columns; col++)
                {
                    float x = col * _step, y = row * _step;
                    var tile = new Rect(x, y, Math.Min(_step, viewport.Width - x), Math.Min(_step, viewport.Height - y));
                    ref var cell = ref _tiles[row * columns + col];
                    if (cell == null || tile.Intersects(_damage))
                    {
                        _recorder.Reset();
                        _recorder.ClipRect(tile, false);
                        doc.Paint(_recorder, tile);
                        cell = _recorder.FinishKeepingBuffer(65536);
                        _recorder.ResetForPool(65536);
                        Recorded++;
                        Commands += cell.CommandCount;
                    }
                    // Replay a complete surface even on a partial tile update.
                    frame.DrawDisplayList(cell);
                }
                FullInvalidation = Recorded == _tiles.Length;
            }
            return frame.Finish();
        }

        public void Dispose()
        {
            _bands.Dispose();
            _recorder.Dispose();
        }
    }

    private static void Frame(HtmlDocument doc, TextEngine text, FramePainter painter, ref double now, FrameStats stats, Func<bool>? input)
    {
        long alloc = GC.GetAllocatedBytesForCurrentThread();
        var tree = doc.Tree;
        long style = tree.StyleTicks, layout = tree.LayoutTicks, reveal = tree.RevealTicks;
        long start = Stopwatch.GetTimestamp();
        input?.Invoke();
        long afterInput = Stopwatch.GetTimestamp();
        doc.PrepareFrame(text, painter.Viewport, 1);
        doc.AdvanceFrame(now += 16.67);
        bool present = painter.Prepare(doc);
        long afterFrame = Stopwatch.GetTimestamp();
        var composed = present ? painter.Paint(doc) : null;
        long end = Stopwatch.GetTimestamp();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - alloc;
        // Exclude the GPU probe and its independent comparison recording from
        // CPU, style and allocation measurements.
        stats.Add(Ms(afterInput - start), Ms(afterFrame - afterInput), Ms(end - afterFrame), Ms(end - start),
            Ms(tree.StyleTicks - style), Ms(tree.LayoutTicks - layout), Ms(tree.RevealTicks - reveal),
            painter, present, allocated);
        if (composed != null && Replay is { } replay)
        {
            var gpu = replay(composed);
            using var whole = new DrawingContext();
            doc.Paint(whole, painter.Screen);
            stats.AddReplay(gpu, replay(whole.Finish()));
        }
    }

    private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

    private sealed class FrameStats(string name)
    {
        private readonly List<double> _total = [], _input = [], _frame = [], _paint = [], _style = [], _layout = [], _reveal = [];
        private long _bands, _ordered, _tiles, _commands, _alloc, _draws, _flatDraws;
        private readonly List<double> _gpuMs = [], _gpuUs = [], _flatMs = [], _flatUs = [];
        private int _presented, _recordedFrames, _full;

        internal void Add(double input, double frame, double paint, double total, double style, double layout, double reveal,
            FramePainter painter, bool present, long alloc)
        {
            _input.Add(input); _frame.Add(frame); _paint.Add(paint); _total.Add(total);
            _style.Add(style); _layout.Add(layout); _reveal.Add(reveal);
            _commands += painter.Commands; _alloc += alloc;
            if (present) _presented++;
            if (painter.Recorded > 0) _recordedFrames++;
            if (painter.FullInvalidation) _full++;
            switch (painter.Mode)
            {
                case PaintMode.Bands: _bands += painter.Recorded; break;
                case PaintMode.Ordered: _ordered += painter.Recorded; break;
                case PaintMode.Tiles: _tiles += painter.Recorded; break;
            }
        }

        internal void AddReplay((double Ms, long Draws, double GpuUs) gpu, (double Ms, long Draws, double GpuUs) flat)
        {
            _gpuMs.Add(gpu.Ms); _draws += gpu.Draws;
            _flatMs.Add(flat.Ms); _flatDraws += flat.Draws;
            if (gpu.GpuUs >= 0) _gpuUs.Add(gpu.GpuUs);
            if (flat.GpuUs >= 0) _flatUs.Add(flat.GpuUs);
        }

        internal void Print()
        {
            int n = _total.Count;
            static string P(List<double> v)
            {
                if (v.Count == 0) return "unavailable";
                var s = v.OrderBy(static x => x).ToArray();
                return $"avg={s.Average():F2} p50={s[s.Length / 2]:F2} p95={s[Math.Min(s.Length - 1, (int)(s.Length * .95))]:F2} max={s[^1]:F2}";
            }
            long recorded = _bands + _ordered + _tiles;
            Console.WriteLine($"[profile] {name} frames={n} presented={_presented} recordedFrames={_recordedFrames} fullInvalidations={_full} alloc/f={_alloc / (double)n / 1024:F0}KB");
            Console.WriteLine($"[profile]   recordedLists={recorded} (bands+overlays={_bands} ordered={_ordered} tiles={_tiles}) recordedCommands={_commands} lists/f={(double)recorded / n:F2} cmds/f={(double)_commands / n:F0}");
            Console.WriteLine($"[profile]   total  {P(_total)}");
            Console.WriteLine($"[profile]   input  {P(_input)}   (input handling and scroll)");
            Console.WriteLine($"[profile]   frame  {P(_frame)}   (PrepareFrame + AdvanceFrame + damage, style {_style.Sum():F1}ms, layout {_layout.Sum():F1}ms, reveal {_reveal.Sum():F1}ms total)");
            Console.WriteLine($"[profile]   paint  {P(_paint)}   (CPU recording and composition)");
            if (_gpuMs.Count == 0) return;
            Console.WriteLine($"[profile]   gpu-composed draws/present={_draws / (double)_gpuMs.Count:F0} submitMs {P(_gpuMs)} gpuUs {P(_gpuUs)}");
            Console.WriteLine($"[profile]   gpu-untiled  draws/present={_flatDraws / (double)_flatMs.Count:F0} submitMs {P(_flatMs)} gpuUs {P(_flatUs)}");
        }
    }
}
