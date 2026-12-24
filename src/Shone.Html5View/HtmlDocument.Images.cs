using System.Buffers.Binary;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Imaging;

namespace Shone.Html5;

/// <summary>An opaque, single-use request for a host-owned PNG asset. Never interpret Source as a file or URL.</summary>
public sealed class HtmlImageRequest
{
    private readonly CancellationTokenSource _cancellation = new();
    internal HtmlImageRequest(int id, long token, string source)
    {
        Id = id;
        Token = token;
        Source = source;
        Cancellation = _cancellation.Token;
    }
    public string Source { get; }
    public CancellationToken Cancellation { get; }
    internal int Id { get; }
    internal long Token { get; }
    internal void Finish(bool cancel)
    {
        if (cancel) _ = CancelAsync(); // Never run host code inside a DOM mutation.
        else _cancellation.Dispose();
    }

    private async Task CancelAsync()
    {
        try { await _cancellation.CancelAsync().ConfigureAwait(false); }
        catch (AggregateException) { /* Host cancellation callbacks cannot revive a retired request. */ }
        finally { _cancellation.Dispose(); }
    }
}

public sealed partial class HtmlDocument
{
    private const int MaxBytes = 2_000_000, MaxVersions = 256, MaxRequests = 256;
    private const long MaxPixels = 16_777_216;
    private static long s_request;
    private readonly Dictionary<int, HtmlImageRequest> _requests = [], _unsent = [];
    private readonly HashSet<int> _responsive = [];
    private readonly Dictionary<int, Bitmap> _images = [];
    private readonly List<Bitmap> _borrowed = [];
    private readonly HashSet<Bitmap> _published = [];
    private readonly List<(WeakReference<Bitmap> Bitmap, int Pixels)> _inFlight = [];
    private Action<HtmlImageRequest>? _loader;
    private long _pixels;
    internal int ImageVersions => _images.Count + _borrowed.Count;

    /// <summary>Opt in before first layout. Only asset:NAME keys are forwarded. Start nonblocking work,
    /// then call CompleteImage on the document thread. There is no built-in file or network loader.</summary>
    public void SetImageLoader(Action<HtmlImageRequest> loader)
    {
        Check();
        if (Initialized) throw new InvalidOperationException("Configure image loading before first layout.");
        _loader = loader ?? throw new ArgumentNullException(nameof(loader));
    }

    private void SendImageRequests()
    {
        if (_unsent.Count == 0) return;
        foreach (var request in _unsent.Values.ToArray())
        {
            if (_unsent.GetValueOrDefault(request.Id) != request) continue;
            _unsent.Remove(request.Id);
            _loader!(request);
        }
    }

    private void SuspendImages()
    {
        foreach (var request in _requests.Values.ToArray())
        {
            request.Finish(cancel: true);
            if (request.Source.Length > 0) _unsent[request.Id] = NewRequest(request.Id, request.Source);
            else
            {
                _requests.Remove(request.Id);
                FinishImage(request.Id, null);
            }
        }
    }

    private void ResizeImages()
    {
        foreach (int id in _responsive) UpdateSource(id);
    }

    private void RemoveSource(int id)
    {
        _dom.DeferredImages.Remove(id);
        _unsent.Remove(id);
        if (_requests.Remove(id, out var request)) request.Finish(cancel: true);
        _dom.ImageEvents.Remove(id);
        if (_dom.ImageStates.Remove(id, out var previous) && !previous.Complete) _dom.PendingImages--;
        if (_images.Remove(id, out var image))
        {
            _canvas!.RemoveImage(id);
            if (_canvas.Borrows(image)) _borrowed.Add(image);
            else Release(image);
        }
    }

    private void DisconnectImage(int id)
    {
        _responsive.Remove(id);
        RemoveSource(id);
        Tree.ForgetImage(id);
    }

    private void PromoteImages()
    {
        if (_dom.DeferredImages.Count == 0) return;
        ReadOnlySpan<float> margins = [256, 256, 256, 256, 0, 0, 0, 0];
        List<int>? visible = null;
        foreach (int id in _dom.DeferredImages)
            if (Tree.Intersection(id, 0, margins, out _, out _, out _)) (visible ??= []).Add(id);
        if (visible == null) return;
        foreach (int id in visible) UpdateSource(id, true);
        Tree.Ensure();
    }

    private void RefreshPicture(int parent)
    {
        for (int i = _dom.FirstChild(parent); i >= 0; i = _dom.NextSibling(i))
            if (_dom.Tag(i) == "img" && !_dom.IsSvg(i)) UpdateSource(i);
    }

    private void UpdateSource(int id, bool promote = false)
    {
        if (_dom.Attribute(id, "srcset") is { Length: > 0 } || _dom.Tag(_dom.Parent(id)) == "picture") _responsive.Add(id);
        else _responsive.Remove(id);
        var candidate = ImageCandidate.Select(_dom, id, Tree.Media);
        if (_dom.ImageInfo(id)?.Candidate == candidate) return;
        RemoveSource(id);
        if (candidate.Source.Length == 0 && _dom.Attribute(id, "src") == null && _dom.Attribute(id, "srcset") == null)
        {
            Tree.Image(id, null);
            return;
        }
        if (!promote && candidate.Source.Length != 0 &&
            string.Equals(_dom.Attribute(id,"loading"), "lazy", StringComparison.OrdinalIgnoreCase))
        {
            if (_dom.DeferredImages.Count >= 4096) throw new InvalidOperationException("Deferred image limit exceeded.");
            _dom.DeferredImages.Add(id);
            Tree.Image(id, null);
            return;
        }
        StartImage(id, candidate);
        const string prefix = "data:image/png;base64,";
        string source = candidate.Source;
        if (_loader != null && source.Length is > 6 and <= 128 && source.StartsWith("asset:", StringComparison.Ordinal) &&
            !source.AsSpan(6).ContainsAnyExcept("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_-") && _requests.Count < MaxRequests)
        {
            _unsent[id] = NewRequest(id, source);
            Tree.Image(id, null);
            return;
        }
        byte[]? png = null;
        if (source.Length <= MaxBytes && source.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            if (DataUrl.TryBase64(source.AsSpan(prefix.Length), MaxBytes, out var decoded)) png = decoded;
        }
        FinishImage(id, png);
    }

    private void StartImage(int id, ImageCandidate candidate)
    {
        if (_dom.ImageStates.Count >= 4096) throw new InvalidOperationException("Image element budget exceeded.");
        _dom.ImageStates[id] = new(candidate);
        _dom.PendingImages++;
    }

    private HtmlImageRequest NewRequest(int id, string source) =>
        _requests[id] = new HtmlImageRequest(id, Interlocked.Increment(ref s_request), source);

    // G2's deterministic manual request seam follows the same cancellation and version path.
    internal long BeginImage(string elementId)
    {
        Check();
        int id = Find(elementId);
        if (_dom.Tag(id) != "img" || _dom.IsSvg(id) || !Initialized) throw new InvalidOperationException("Expected an initialized image element.");
        RemoveSource(id);
        Tree.Image(id, null);
        StartImage(id, new("", 1));
        return NewRequest(id, "").Token;
    }

    internal bool CompleteImage(string elementId, long token, byte[] png)
    {
        if (_disposed) return false;
        Check();
        return _requests.TryGetValue(_dom.ById(elementId), out var request) && request.Token == token && CompleteImage(request, png);
    }

    /// <summary>Return false for a stale, cancelled or already consumed request. A null or invalid PNG signals error.</summary>
    public bool CompleteImage(HtmlImageRequest request, byte[]? png)
    {
        if (_disposed) return false;
        Check();
        ArgumentNullException.ThrowIfNull(request);
        int id = request.Id;
        if (_requests.GetValueOrDefault(id) != request) return false;
        _requests.Remove(id);
        request.Finish(cancel: false);
        FinishImage(id, png);
        Request();
        return true;
    }

    private void FinishImage(int id, byte[]? png)
    {
        var state = _dom.ImageStates[id];
        var image = png == null ? null : Decode(png);
        if (image != null)
        {
            _images[id] = image;
            _pixels += (long)image.Width * image.Height;
            _canvas!.SetImage(id, image);
            state.Natural = new Size(image.Width / state.Candidate.Density, image.Height / state.Candidate.Density);
        }
        state.Complete = true;
        _dom.PendingImages--;
        if (_trusted) _dom.ImageEvents[id] = state;
        Tree.Image(id, image);
    }

    private Bitmap? Decode(byte[] png)
    {
        if (png.Length is < 45 or > MaxBytes || !PngCodec.CanDecode(png) ||
            BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(8)) != 13 || !png.AsSpan(12, 4).SequenceEqual("IHDR"u8)) return null;
        int w = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16));
        int h = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20));
        if (w is < 1 or > 4096 || h is < 1 or > 4096 || !ReserveVersion(w * h)) return null;
        // Reject duplicate headers before the codec can allocate from a different dimension pair.
        int offset = 33;
        while (true)
        {
            if (png.Length - offset < 12) return null;
            int length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(offset));
            var kind = png.AsSpan(offset + 4, 4);
            if (length < 0 || length > png.Length - offset - 12 || kind.SequenceEqual("IHDR"u8)) return null;
            offset += length + 12;
            if (kind.SequenceEqual("IEND"u8)) break;
        }
        try { return PngCodec.Decode(png); }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IOException or ArgumentException or OverflowException) { return null; }
    }

    private void CollectImages()
    {
        for (int i = _borrowed.Count - 1; i >= 0; i--)
        {
            var image = _borrowed[i];
            if (_canvas!.Borrows(image)) continue;
            _borrowed.RemoveAt(i);
            Release(image);
        }
    }

    private bool ReserveVersion(int pixels)
    {
        if (ImageVersions + _inFlight.Count < MaxVersions && _pixels + pixels <= MaxPixels) return true;
        CollectImages();
        for (int i = _inFlight.Count - 1; i >= 0; i--)
        {
            var entry = _inFlight[i];
            if (entry.Bitmap.TryGetTarget(out _)) continue;
            _pixels -= entry.Pixels;
            _inFlight.RemoveAt(i);
        }
        return ImageVersions + _inFlight.Count < MaxVersions && _pixels + pixels <= MaxPixels;
    }

    private void Release(Bitmap image)
    {
        int pixels = image.Width * image.Height;
        // DisplayLists borrow bitmaps. Never dispose a published version while a renderer may
        // still reference it. Keep charging its budget without rooting it or forcing a GC.
        if (_published.Remove(image))
        {
            if (!_disposed) _inFlight.Add((new(image), pixels));
            return;
        }
        _pixels -= pixels;
        image.Dispose();
    }

    private void DisposeImages()
    {
        foreach (var request in _requests.Values) request.Finish(cancel: true);
        _requests.Clear();
        _unsent.Clear();
        _loader = null;
        foreach (var image in _images.Values) Release(image);
        foreach (var image in _borrowed) Release(image);
        _images.Clear();
        _borrowed.Clear();
        _inFlight.Clear();
        _dom.DeferredImages.Clear();
        _dom.ImageStates.Clear();
        _dom.ImageEvents.Clear();
        _layout?.ClearImages();
    }
}
