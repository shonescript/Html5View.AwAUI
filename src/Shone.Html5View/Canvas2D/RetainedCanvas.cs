using System.Numerics;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Text;

namespace Shone.Html5;

// Page-thread writer. Only Finish() snapshots escape into the host's frame lists.
internal sealed class RetainedCanvas : PageCanvas
{
    private const int MaxCanvases = 16, MaxSources = 256;
    internal const int MaxSegments = 4096, MaxHistoryCommands = 131_072;
    private readonly TextEngine _text;
    private readonly Action<int> _invalidate;
    private readonly Dictionary<int, Surface> _surfaces = [];
    private readonly Dictionary<int, Bitmap> _images = [];
    private readonly Queue<Surface> _dirty = new();
    private readonly DrawingContext _recorder = new();
    private bool _disposed;

    internal RetainedCanvas(TextEngine text, Action<int> invalidate)
    {
        _text = text ?? throw new ArgumentNullException(nameof(text));
        _invalidate = invalidate ?? throw new ArgumentNullException(nameof(invalidate));
    }

    private sealed class Surface(int id)
    {
        internal readonly int Id = id;
        internal PixelSize Size = new(300, 150), CommittedSize;
        internal Color Fill = Color.Black;
        internal Color? EncodedFill;
        internal Canvas2DContext? Context;
        internal readonly Canvas2DCommandBuffer Pending = new();
        internal readonly List<DisplayList> Segments = [];
        internal readonly Dictionary<Bitmap, long> PendingImages = [], CommittedImages = [];
        internal int HistoryCommands;
        internal bool Dirty, Replace, PendingClear, Isolate;

        internal bool Intersects(Rect rect) => !rect.IsEmpty && rect.IsFinite && Size.Width > 0 && Size.Height > 0 &&
            rect.Right > 0 && rect.Bottom > 0 && rect.X < Size.Width && rect.Y < Size.Height;

        // Reserve a whole operation (including any style transition) before changing the buffer.
        internal void Reserve(int count)
        {
            int next = Pending.CommandCount + count;
            if (next > Canvas2DCommandBuffer.MaxCommands)
                throw new InvalidOperationException($"Canvas {Id}: pending command budget {Canvas2DCommandBuffer.MaxCommands} exceeded. Commit first.");
            if (!Replace && (Segments.Count >= MaxSegments || HistoryCommands + next > MaxHistoryCommands))
                throw new InvalidOperationException($"Canvas {Id}: history budget exceeded ({MaxSegments} segments, {MaxHistoryCommands} commands). Full clear or resize required.");
        }

        internal void ResetPending()
        {
            Pending.Clear();
            PendingImages.Clear();
            PendingClear = false;
            EncodedFill = null;
        }
    }

    private Surface Get(int id)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_surfaces.TryGetValue(id, out var surface)) return surface;
        if (_surfaces.Count >= MaxCanvases)
            throw new InvalidOperationException($"Canvas {id}: page canvas budget {MaxCanvases} exceeded.");
        _surfaces.Add(id, surface = new Surface(id));
        return surface;
    }

    private void Changed(Surface surface)
    {
        if (surface.Dirty) return;
        surface.Dirty = true;
        _dirty.Enqueue(surface);
        _invalidate(surface.Id);
    }

    internal override void Resize(int id, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        var surface = Get(id);
        surface.Size = new PixelSize(width, height);
        surface.Context = null;
        surface.Fill = Color.Black;
        surface.ResetPending();
        surface.Replace = true;
        Changed(surface);
    }

    internal override void SetFill(int id, string css)
    {
        var surface = Get(id);
        if (Canvas2DStyleParser.TryParseColor(css, out var color)) surface.Fill = color;
    }

    internal override void FillRect(int id, float x, float y, float width, float height)
    {
        var surface = Get(id);
        if (surface.Fill.IsTransparent || !surface.Intersects(Canvas2DContext.NormalizeRect(x, y, width, height))) return;
        bool transition = surface.EncodedFill != surface.Fill;
        surface.Reserve(transition ? 2 : 1);
        if (transition)
        {
            surface.Pending.SetFillColor(surface.Fill);
            surface.EncodedFill = surface.Fill;
        }
        surface.Pending.FillRect(x, y, width, height);
        Changed(surface);
    }

    internal override void ClearRect(int id, float x, float y, float width, float height)
    {
        var surface = Get(id);
        var rect = Canvas2DContext.NormalizeRect(x, y, width, height);
        if (!surface.Intersects(rect)) return;
        if (rect.X <= 0 && rect.Y <= 0 && rect.Right >= surface.Size.Width && rect.Bottom >= surface.Size.Height)
        {
            // Drop the pending prefix now, but Paint must still see the old generation until Commit.
            surface.ResetPending();
            surface.Replace = true;
        }
        else
        {
            surface.Reserve(1);
            surface.Pending.ClearRect(x, y, width, height);
            surface.PendingClear = true;
        }
        Changed(surface);
    }

    internal void RemoveImage(int id) => _images.Remove(id);

    internal override void SetImage(int id, Bitmap image)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(image);
        ObjectDisposedException.ThrowIf(image.IsDisposed, image);
        if (_images.Count >= MaxSources && !_images.ContainsKey(id))
            throw new InvalidOperationException($"Image {id}: canvas source budget {MaxSources} exceeded.");
        _images[id] = image;
    }

    internal override void DrawImage(int id, int source, float x, float y, float width, float height)
    {
        var surface = Get(id);
        if (!_images.TryGetValue(source, out var image) || !surface.Intersects(Canvas2DContext.NormalizeRect(x, y, width, height))) return;
        surface.Reserve(1);
        // Bind the actual borrowed object now, not the image element's potentially newer value at Commit.
        surface.PendingImages.TryAdd(image, image.Version);
        surface.Pending.DrawImage(image, 0, 0, image.Width, image.Height, x, y, width, height);
        Changed(surface);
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
            DisplayList? segment = null;
            if (surface.Pending.CommandCount != 0)
            {
                CheckImages(surface.Id, surface.PendingImages);
                surface.Context ??= new Canvas2DContext(_recorder, _text, new Size(surface.Size.Width, surface.Size.Height));
                _recorder.ResetForRetained(64 + 16 * surface.Pending.FillRectangles.Length + 48 * surface.Pending.Images.Count);
                Canvas2DCommandPlayer.Replay(surface.Pending, surface.Context);
                segment = _recorder.Finish();
                _recorder.Reset(0); // release scratch resource references even on idle pages
            }
            if (surface.Replace)
            {
                surface.Segments.Clear();
                surface.CommittedImages.Clear();
                surface.HistoryCommands = 0;
                surface.Isolate = false;
                surface.Replace = false;
            }
            if (segment is { IsEmpty: false })
            {
                surface.Segments.Add(segment);
                surface.HistoryCommands += surface.Pending.CommandCount;
                surface.Isolate |= surface.PendingClear;
                foreach (var (image, version) in surface.PendingImages) surface.CommittedImages.TryAdd(image, version);
            }
            surface.CommittedSize = surface.Size;
            surface.ResetPending();
            surface.Dirty = false;
            _dirty.Dequeue();
        }
    }

    internal override void Paint(int id, DrawingContext target, Rect bounds)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (bounds.IsEmpty || !bounds.IsFinite || !_surfaces.TryGetValue(id, out var surface) || surface.Segments.Count == 0) return;
        CheckImages(id, surface.CommittedImages);
        var size = surface.CommittedSize;
        target.Save();
        target.ClipRect(bounds);
        // Partial Clear must erase previous segments of this canvas, never the page behind it.
        if (surface.Isolate) target.PushLayer(new LayerOptions(1, bounds: bounds));
        target.Transform(new Matrix3x2(bounds.Width / size.Width, 0, 0, bounds.Height / size.Height, bounds.X, bounds.Y));
        foreach (var segment in surface.Segments) target.DrawDisplayList(segment);
        if (surface.Isolate) target.PopLayer();
        target.Restore();
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _recorder.Dispose();
        _dirty.Clear();
        _images.Clear();
        _surfaces.Clear();
    }
}
