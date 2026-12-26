using System.Numerics;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Text;

namespace Shone.Html5;

// Page-thread writer. Only immutable snapshots escape into the host's frame lists.
internal sealed partial class RetainedCanvas : PageCanvas
{
    private const int MaxCanvases = 16, MaxSources = 256;
    internal const int MaxSegments = 4096, MaxHistoryCommands = 131_072;
    private readonly TextEngine _text;
    private readonly Action<int> _invalidate;
    private readonly Dictionary<int, Surface> _surfaces = [];
    private Surface? _lastSurface;
    private int _paintSurfaces;
    private readonly Dictionary<int, Bitmap> _images = [];
    private readonly HashSet<Bitmap> _patternImages = [];
    private readonly Queue<Surface> _dirty = new();
    private bool _disposed;

    internal RetainedCanvas(TextEngine text, Action<int> invalidate)
    {
        _text = text ?? throw new ArgumentNullException(nameof(text));
        _invalidate = invalidate ?? throw new ArgumentNullException(nameof(invalidate));
    }

    private sealed class Surface(int id, TextEngine text)
    {
        private const int ReuseThreshold = 85_000;
        internal readonly int Id = id;
        internal PixelSize Size = new(300, 150), CommittedSize;
        internal Color? EncodedFill;
        internal readonly DrawingContext Recorder = new();
        internal CanvasImageBatch? ImageBatch;
        internal bool Batched;
        private Canvas2DContext? _context, _player;
        private int _previousBytes;
        // Only the first segment of a full repaint may borrow a slot. One
        // holds the published commands while the other is being recorded.
        private DrawingContext.FrameBuffer[]? _frames;
        private int _writeSlot;
        private bool _recordingFrame;
        internal Canvas2DContext Context => _context ??= new(Recorder, text, new Size(Size.Width, Size.Height), retained: true);
        internal readonly Canvas2DCommandBuffer Pending = new();
        // Sealed segments are readable by the page, but are not published to Paint until Commit.
        internal readonly List<DisplayList> Segments = [], Sealed = [];
        internal readonly Dictionary<Bitmap, long> PendingImages = [], CommittedImages = [];
        internal int HistoryCommands, OpenCommands, CopyDepth, PathCost;
        internal bool Dirty, Replace, PendingClear, Isolate;
        internal Rect Cleared;
        internal bool HasContent => OpenCommands != 0 || Pending.CommandCount != 0 || Sealed.Count != 0 ||
            !Replace && Segments.Count != 0;
        internal bool Flat => !Context.HasClip && Context.GetTransform().IsIdentity;
        internal bool Simple => Flat && !Context.HasEffects && Context.GlobalCompositeOperation == CanvasCompositeOperation.SourceOver;

        internal bool Intersects(Rect rect) => !rect.IsEmpty && rect.IsFinite && Size.Width > 0 && Size.Height > 0 &&
            rect.Right > 0 && rect.Bottom > 0 && rect.X < Size.Width && rect.Y < Size.Height;

        // Reserve a whole operation (including any style transition) before changing the buffer.
        internal void Reserve(int count)
        {
            int next = OpenCommands + Pending.CommandCount + count;
            if (next > Canvas2DCommandBuffer.MaxCommands)
                throw new InvalidOperationException($"Canvas {Id}: pending command budget {Canvas2DCommandBuffer.MaxCommands} exceeded. Commit first.");
            if ((Replace ? 0 : Segments.Count) + Sealed.Count >= MaxSegments || HistoryCommands + next > MaxHistoryCommands)
                throw new InvalidOperationException($"Canvas {Id}: history budget exceeded ({MaxSegments} segments, {MaxHistoryCommands} commands). Full clear or resize required.");
            Cleared = default;
        }

        internal void ReplaceContent(bool resize)
        {
            if (resize)
            {
                _context = _player = null;
                _previousBytes = 0;
                PathCost = 0;
            }
            Recorder.Reset(0);
            _recordingFrame = false;
            Pending.Clear();
            PendingImages.Clear();
            Sealed.Clear();
            PendingClear = false;
            Cleared = default;
            EncodedFill = null;
            OpenCommands = HistoryCommands = CopyDepth = 0;
            Replace = true;
        }

        // Only simple draws enter Pending. Freeze color/alpha and image versions at submission;
        // replay with a neutral player, independent of subsequent changes to the logical state.
        private void Flush()
        {
            if (OpenCommands == 0)
            {
                int capacity = Math.Max(_previousBytes, 64 + 16 * Pending.FillRectangles.Length + 48 * Pending.Images.Count);
                _recordingFrame = Replace && Sealed.Count == 0 && Batched &&
                    Size == CommittedSize && _previousBytes >= ReuseThreshold;
                if (_recordingFrame)
                {
                    _frames ??= new DrawingContext.FrameBuffer[2];
                    Recorder.ResetForFrame(ref _frames[_writeSlot], capacity);
                }
                else Recorder.ResetForRetained(capacity);
            }
            if (Pending.CommandCount == 0) return;
            _player ??= new Canvas2DContext(Recorder, text, new Size(Size.Width, Size.Height));
            Canvas2DCommandPlayer.Replay(Pending, _player);
            OpenCommands += Pending.CommandCount;
            Pending.Clear();
            EncodedFill = null;
        }

        internal void Begin(int cost = 1, bool raw = false, bool fill = false)
        {
            if (!raw) cost += Context.ClipCost;
            Reserve(cost);
            Flush();
            OpenCommands += cost;
            PendingClear |= raw || Context.GlobalCompositeOperation != CanvasCompositeOperation.SourceOver;
            if (fill && Context.FillStyle.PatternValue?.Image is { } tile) PendingImages.TryAdd(tile,tile.Version);
            if (!raw) Context.BeginDraw();
        }

        internal void Seal()
        {
            CheckImages(Id, PendingImages);
            if (OpenCommands == 0 && Pending.CommandCount == 0) return;
            Flush();
            var segment = _recordingFrame ? Recorder.FinishReusing(ref _frames![_writeSlot]) : Recorder.Finish();
            _recordingFrame = false;
            if (segment.CommandBytes.Length > 1 << 20) _frames = null;
            // Transformed draws bypass Pending. Estimate the next segment from the last one.
            int bytes = Math.Min(segment.CommandBytes.Length, 1 << 20);
            _previousBytes = bytes <= 4096 ? bytes : (bytes + 4095) & ~4095;
            Recorder.Reset(0);
            if (!segment.IsEmpty) Sealed.Add(segment);
            HistoryCommands += OpenCommands;
            OpenCommands = 0;
        }

        internal void PublishSegments()
        {
            if (Replace)
            {
                Segments.Clear();
                CommittedImages.Clear();
                Isolate = false;
                Replace = false;
                // All canvas copies, readbacks and fallback paints pass through
                // DrawDisplayList, which snapshots borrowed commands on capture.
                _writeSlot ^= 1;
            }
            Segments.AddRange(Sealed);
            Sealed.Clear();
            if (ImageBatch != null && (CommittedSize != Size || !CanvasImageBatch.Candidate(Segments, Size)))
            {
                ImageBatch.Dispose();
                ImageBatch = null;
                Batched = false;
            }
            if (!Batched || _previousBytes < ReuseThreshold) _frames = null;
        }
    }

    private Surface Get(int id)
    {
        if (_lastSurface is { } last && last.Id == id) return last;
        return _lastSurface = GetSurface(id);
    }

    private Surface GetSurface(int id)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_surfaces.TryGetValue(id, out var surface)) return surface;
        // Negative surface keys are private to the paint worklet, never DOM IDs.
        if (id < 0)
        {
            if (id < -MaxPaintSurfaces) throw new InvalidOperationException("CSS paint surface budget exceeded.");
            _paintSurfaces++;
        }
        else if (_surfaces.Count - _paintSurfaces >= MaxCanvases)
            throw new InvalidOperationException($"Canvas {id}: page canvas budget {MaxCanvases} exceeded.");
        _surfaces.Add(id, surface = new Surface(id, _text));
        return surface;
    }

    private void Changed(Surface surface)
    {
        if (surface.Dirty) return;
        surface.Dirty = true;
        _dirty.Enqueue(surface);
        if (surface.Id >= 0) _invalidate(surface.Id);
    }

    internal override void TransferCanvas(int id)
    {
        var surface = Get(id);
        surface.ReplaceContent(resize: false);
        Changed(surface);
    }

    internal override void Resize(int id, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        if (width > 8192 || height > 8192 || (long)width * height > MaxCanvasPixels)
            throw new InvalidOperationException("Canvas pixel budget exceeded.");
        var surface = Get(id);
        surface.Size = new PixelSize(width, height);
        surface.ReplaceContent(resize: true);
        Changed(surface);
    }

    internal override void SetFill(int id, string css)
    {
        var surface = Get(id);
        if (Canvas2DStyleParser.TryParseColor(css, out var color)) surface.Context.FillStyle = color;
    }

    internal override void FillRect(int id, float x, float y, float width, float height)
    {
        var surface = Get(id);
        var context = surface.Context;
        if (!context.CanDraw || width == 0 || height == 0 || surface.Size.Width == 0 || surface.Size.Height == 0) return;
        if (!surface.Simple || context.FillStyle.Kind != CanvasStyleKind.Color)
        {
            surface.Begin(fill:true);
            try { context.FillRect(x, y, width, height); }
            finally { context.EndDraw(); }
            Changed(surface);
            return;
        }
        var color = context.FillStyle.ColorValue;
        if (color.IsTransparent || !surface.Intersects(Canvas2DContext.NormalizeRect(x, y, width, height))) return;
        if (context.GlobalAlpha < 1) color = color.WithAlpha(color.A * context.GlobalAlpha);
        bool transition = surface.EncodedFill != color;
        surface.Reserve(transition ? 2 : 1);
        if (transition)
        {
            surface.Pending.SetFillColor(color);
            surface.EncodedFill = color;
        }
        surface.Pending.FillRect(x, y, width, height);
        Changed(surface);
    }

    internal override void ClearRect(int id, float x, float y, float width, float height)
    {
        var surface = Get(id);
        // A transparent canvas may be cleared every frame even when its HUD is
        // disabled. A no-op clear must not consume a retained segment or a frame.
        if (!surface.HasContent) return;
        var rect = Canvas2DContext.NormalizeRect(x, y, width, height);
        if (rect.IsEmpty || surface.Size.Width == 0 || surface.Size.Height == 0) return;
        if (!surface.Flat)
        {
            surface.Begin();
            try { surface.Context.ClearRect(x, y, width, height); }
            finally { surface.Context.EndDraw(); }
            surface.PendingClear = true;
            Changed(surface);
            return;
        }
        if (!surface.Intersects(rect)) return;
        if (rect.X <= 0 && rect.Y <= 0 && rect.Right >= surface.Size.Width && rect.Bottom >= surface.Size.Height)
        {
            // Drop the pending prefix now, but Paint must still see the old generation until Commit.
            surface.ReplaceContent(resize: false);
        }
        else
        {
            // Only whole pixels enclosed by the preceding untransformed clear
            // are known transparent. A draw invalidates this region at Reserve.
            var clipped = rect.Intersect(new Rect(0, 0, surface.Size.Width, surface.Size.Height));
            if (!surface.Cleared.IsEmpty && clipped.Left >= surface.Cleared.Left && clipped.Top >= surface.Cleared.Top &&
                clipped.Right <= surface.Cleared.Right && clipped.Bottom <= surface.Cleared.Bottom) return;
            surface.Reserve(1);
            surface.Pending.ClearRect(x, y, width, height);
            float left = MathF.Ceiling(clipped.Left), top = MathF.Ceiling(clipped.Top);
            surface.Cleared = new Rect(left, top, MathF.Max(0, MathF.Floor(clipped.Right) - left),
                MathF.Max(0, MathF.Floor(clipped.Bottom) - top));
            surface.PendingClear = true;
        }
        Changed(surface);
    }

    internal Action<Bitmap>? Published { get; set; }
    internal bool Borrows(Bitmap image)
    {
        if (_patternImages.Contains(image)) return true;
        foreach (var surface in _surfaces.Values)
            if (surface.PendingImages.ContainsKey(image) || surface.CommittedImages.ContainsKey(image)) return true;
        return false;
    }

    internal void RemoveImage(int id) => _images.Remove(id);
    internal bool AcceptsImage(int id) => _images.Count < MaxSources || _images.ContainsKey(id);

    internal override void SetImage(int id, Bitmap image)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(image);
        ObjectDisposedException.ThrowIf(image.IsDisposed, image);
        if (!AcceptsImage(id))
            throw new InvalidOperationException($"Image {id}: canvas source budget {MaxSources} exceeded.");
        _images[id] = image;
    }

    internal void DrawImage(int id, int source, float x, float y, float width, float height) =>
        DrawImage(id, source, false, [x, y, width, height]);

    internal override void DrawImage(int id, int source, bool canvas, ReadOnlySpan<float> args)
    {
        var surface = Get(id);
        var context = surface.Context;
        if (!context.CanDraw || surface.Size.Width == 0 || surface.Size.Height == 0) return;
        var from = canvas ? Get(source) : null;
        Bitmap? image = null;
        if (from == null && !_images.TryGetValue(source, out image)) return;
        var size = from?.Size ?? new PixelSize(image!.Width, image.Height);
        var src = args.Length == 8 ? Canvas2DContext.NormalizeRect(args[0], args[1], args[2], args[3])
            : new Rect(0, 0, size.Width, size.Height);
        var dst = args.Length == 2 ? new Rect(args[0], args[1], size.Width, size.Height)
            : Canvas2DContext.NormalizeRect(args[^4], args[^3], args[^2], args[^1]);
        if (src.IsEmpty || dst.IsEmpty || !src.IsFinite || !dst.IsFinite) return;
        bool simple = surface.Simple;
        if (simple && !surface.Intersects(dst)) return;
        if (from != null)
        {
            Copy(surface, from, src, dst);
            return;
        }
        // Bind the actual borrowed object now, not the image element's potentially newer value at Commit.
        if (simple && context.ImageSmoothingEnabled && context.GlobalAlpha == 1)
        {
            surface.Reserve(1);
            surface.Pending.DrawImage(image!, src.X, src.Y, src.Width, src.Height, dst.X, dst.Y, dst.Width, dst.Height);
        }
        else
        {
            surface.Begin();
            try { context.DrawImage(image!, src, dst); }
            finally { context.EndDraw(); }
        }
        surface.PendingImages.TryAdd(image!, image!.Version);
        Changed(surface);
    }

    private void Copy(Surface target, Surface source, Rect src, Rect dst)
    {
        Rect visible = src.Intersect(new Rect(0, 0, source.Size.Width, source.Size.Height));
        if (visible.IsEmpty) return;
        float sx = dst.Width / src.Width, sy = dst.Height / src.Height;
        var mapping = new Matrix3x2(sx, 0, 0, sy, dst.X - sx * src.X, dst.Y - sy * src.Y);
        Rect clip = visible.TransformBounds(mapping);
        if (clip.IsEmpty || !clip.IsFinite) return;
        if (source.CopyDepth >= 16) throw new InvalidOperationException("Canvas copy depth exceeded.");
        // Freeze before writing, including on self-copy. Count expanded replay work, not just
        // references, so a chain of overlapping copies cannot amplify into an unbounded frame.
        source.Seal();
        if (!source.Replace) CheckImages(source.Id, source.CommittedImages);
        target.Begin(1 + source.HistoryCommands);
        var dc = target.Recorder;
        // The source crop is inside the layer. Porter-Duff modes that replace the
        // transparent region still operate over the entire active destination clip.
        bool layer = target.Context.BeginShadowAndAlphaLayer(clip,source.PendingClear || !source.Replace && source.Isolate);
        dc.Save();
        try
        {
            dc.ClipRect(clip);
            dc.Transform(mapping);
            if (!source.Replace)
            {
                foreach (var segment in source.Segments) dc.DrawDisplayList(segment);
                foreach (var pair in source.CommittedImages) target.PendingImages.TryAdd(pair.Key, pair.Value);
            }
            foreach (var segment in source.Sealed) dc.DrawDisplayList(segment);
            if (source != target)
                foreach (var pair in source.PendingImages) target.PendingImages.TryAdd(pair.Key, pair.Value);
            target.CopyDepth = Math.Max(target.CopyDepth, source.CopyDepth + 1);
        }
        finally
        {
            dc.Restore();
            if (layer) dc.PopLayer();
            target.Context.EndDraw();
        }
        Changed(target);
    }

    // DisplayList stores references, not pixels. The host must keep each published version immutable and alive.
    private static void CheckImages(int id, Dictionary<Bitmap, long> images)
    {
        foreach (var (image, version) in images)
            if (image.IsDisposed || image.Version != version)
                throw new InvalidOperationException($"Canvas {id}: borrowed image version {version} changed or was disposed. Supply a new bitmap per version.");
    }

    internal override void Commit()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        while (_dirty.TryPeek(out var surface))
        {
            surface.Seal();
            surface.PublishSegments();
            surface.Isolate |= surface.PendingClear;
            surface.PendingClear = false;
            foreach (var (image, version) in surface.PendingImages) surface.CommittedImages.TryAdd(image, version);
            surface.PendingImages.Clear();
            surface.CommittedSize = surface.Size;
            surface.Dirty = false;
            _dirty.Dequeue();
        }
    }

    internal override void Paint(int id, DrawingContext target, Rect bounds)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (bounds.IsEmpty || !bounds.IsFinite || !_surfaces.TryGetValue(id, out var surface) || surface.Segments.Count == 0) return;
        CheckImages(id, surface.CommittedImages);
        foreach (var image in surface.CommittedImages.Keys)
            if (_snapshots.Contains(image)) _publishedSnapshots.Add(image);
            else Published?.Invoke(image);
        var size = surface.CommittedSize;
        target.Save();
        target.ClipRect(bounds);
        // Partial Clear must erase previous segments of this canvas, never the page behind it.
        if (surface.Isolate) target.PushLayer(new LayerOptions(1, bounds: bounds));
        target.Transform(new Matrix3x2(bounds.Width / size.Width, 0, 0, bounds.Height / size.Height, bounds.X, bounds.Y));
        var batched = CanvasImageBatch.TryDraw(surface.Segments, size, ref surface.ImageBatch);
        surface.Batched = batched != null;
        if (batched != null)
            target.DrawDisplayList(batched);
        else
            foreach (var segment in surface.Segments) target.DrawDisplayList(segment);
        if (surface.Isolate) target.PopLayer();
        target.Restore();
    }

    public override void Dispose()
    {
        if (_disposed) return;
        Readback = null;
        _disposed = true;
        _lastSurface = null;
        foreach (var surface in _surfaces.Values)
        {
            surface.ImageBatch?.Dispose();
            surface.Recorder.Dispose();
        }
        _dirty.Clear();
        _images.Clear();
        _patternImages.Clear();
        _surfaces.Clear();
        ReleaseSnapshots(disposing: true);
    }
}
