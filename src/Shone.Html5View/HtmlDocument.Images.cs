using System.Buffers.Binary;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Imaging;

namespace Shone.Html5;

/// <summary>An opaque, single-use request for a host-owned image. Never interpret Source as a file or URL.</summary>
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
    private const int MaxBytes = HtmlHostResponse.MaxResourceBytes, MaxVersions = 1024, MaxRequests = 1024;
    private const int MaxActiveImageRequests = 4, MaxQueuedImageRequests = 1024;
    private const long MaxPixels = 24_000_000;
    private const long MaxPixelsPerImage = 8_000_000;
    private static long s_request;
    private readonly Dictionary<int, HtmlImageRequest> _requests = [], _unsent = [];
    private readonly Dictionary<int, HtmlHostRequestToken> _imageHostRequests = [];
    private sealed record QueuedImageRequest(int Id, DomTree.ImageState State);
    private readonly LinkedList<QueuedImageRequest> _queuedImageRequests = new();
    private readonly Dictionary<int, LinkedListNode<QueuedImageRequest>> _queuedImageById = [];
    private readonly HashSet<int> _responsive = [];
    private long _imageVisibility = -1;
    private readonly Dictionary<int, Bitmap> _images = [];
    private readonly List<Bitmap> _borrowed = [];
    private readonly HashSet<Bitmap> _published = [];
    private readonly List<(WeakReference<Bitmap> Bitmap, int Pixels)> _inFlight = [];
    private Action<HtmlImageRequest>? _loader;
    private long _pixels;
    internal int ImageVersions => _images.Count + _borrowed.Count + _animationFrames + _vectorSources.Count;
    private readonly HashSet<int> _vectorSources = [];

    /// <summary>Opt in before first layout for host-owned asset:NAME keys. HTTP(S) image
    /// resources use the document request handler when style resources are enabled.</summary>
    public void SetImageLoader(Action<HtmlImageRequest> loader)
    {
        Check();
        if (Initialized) throw new InvalidOperationException("Configure image loading before first layout.");
        _loader = loader ?? throw new ArgumentNullException(nameof(loader));
    }

    private void SendImageRequests()
    {
        if (_unsent.Count != 0)
        {
            foreach (var request in _unsent.Values.ToArray())
            {
                if (_unsent.GetValueOrDefault(request.Id) != request) continue;
                _unsent.Remove(request.Id);
                try { _loader!(request); }
                catch
                {
                    if (_requests.GetValueOrDefault(request.Id) == request)
                    {
                        _requests.Remove(request.Id);
                        request.Finish(cancel:true);
                        FinishImage(request.Id,null);
                    }
                    throw;
                }
            }
        }
        SendQueuedImageRequests();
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

        // Detach cancels all host requests after this method returns. Retire each active
        // network-image state before that cancellation can deliver its completion callback,
        // then keep the replacement state pending so the normal image dispatcher can resume
        // the request when the document is attached to a viewport again.
        foreach (int id in _imageHostRequests.Keys.ToArray())
        {
            _imageHostRequests.Remove(id);
            if (_dom.ImageInfo(id) is not { Complete: false } current) continue;
            var resumed = new DomTree.ImageState(current.Candidate);
            _dom.ImageStates[id] = resumed;
            if (_queuedImageById.ContainsKey(id)) continue;
            if (_queuedImageRequests.Count < MaxQueuedImageRequests)
            {
                var node = _queuedImageRequests.AddLast(new QueuedImageRequest(id, resumed));
                _queuedImageById[id] = node;
            }
            else FinishImage(id, null);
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
        if (_queuedImageById.Remove(id, out var queued)) _queuedImageRequests.Remove(queued);
        if (_requests.Remove(id, out var request)) request.Finish(cancel: true);
        if (_imageHostRequests.Remove(id, out var hostRequest)) CancelHostRequest(hostRequest);
        _dom.ImageEvents.Remove(id);
        if (_vectorSources.Remove(id)) Tree.ForgetImage(id);
        StopAnimation(id);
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
        if (_dom.DeferredImages.Count == 0 || _imageVisibility == Tree.VisibilityRevision) return;
        _imageVisibility = Tree.VisibilityRevision;
        ReadOnlySpan<float> margins = [256, 256, 256, 256, 0, 0, 0, 0];
        List<int>? visible = null;
        foreach (int id in _dom.DeferredImages)
            if (Tree.Intersection(id, 0, margins, out _, out _, out _)) (visible ??= []).Add(id);
        if (visible == null) return;
        foreach (int id in visible) UpdateSource(id, true);
        // A render may build many detached images before attaching a visible
        // subtree. Prioritize images that have just entered the lazy-load
        // margin over speculative requests, preserving their relative order.
        for (int i = visible.Count - 1; i >= 0; i--)
        {
            if (!_queuedImageById.TryGetValue(visible[i], out var item)) continue;
            _queuedImageRequests.Remove(item);
            _queuedImageRequests.AddFirst(item);
        }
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
        if (candidate.Source.Length == 0 && (_dom.Tag(id)=="video" ||
            _dom.Attribute(id, "src") == null && _dom.Attribute(id, "srcset") == null))
        {
            Tree.Image(id, null);
            return;
        }
        if (!promote && candidate.Source.Length != 0 &&
            string.Equals(_dom.Attribute(id,"loading"), "lazy", StringComparison.OrdinalIgnoreCase))
        {
            if (_dom.DeferredImages.Count >= 4096) throw new InvalidOperationException("Deferred image limit exceeded.");
            _dom.DeferredImages.Add(id);
            _imageVisibility = -1;
            Tree.Image(id, null);
            return;
        }
        StartImage(id, candidate);
        LoadImageSource(id,candidate.Source);
    }

    private void LoadImageSource(int id,string source)
    {
        if (source.StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
        {
            // Keep object URLs local. A downloaded photo can be reused as a
            // detached Image, canvas source or CSS background without a GET.
            if (_script != null && _script.TryReadBlobUrl(source, out var body, out var type) &&
                body.Length is > 0 and <= MaxBytes)
            {
                string mime = type.Split(';', 2)[0].Trim().ToLowerInvariant();
                if (mime == "image/svg+xml" && body.Length <= 131072)
                {
                    try { FinishImage(id, null, new System.Text.UTF8Encoding(false, true).GetString(body.Span)); return; }
                    catch (System.Text.DecoderFallbackException) { }
                }
                else if (mime is "" or "application/octet-stream" || MatchesMedia(body.Span, mime))
                {
                    FinishImage(id, body.ToArray());
                    return;
                }
            }
            FinishImage(id, null);
            return;
        }
        if (_loader != null && source.Length is > 6 and <= 128 && source.StartsWith("asset:", StringComparison.Ordinal) &&
            !source.AsSpan(6).ContainsAnyExcept("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_-") && _requests.Count < MaxRequests)
        {
            _unsent[id] = NewRequest(id, source);
            if(id>=0)Tree.Image(id, null);
            return;
        }
        if (source.Length <= MaxBytes && source.StartsWith("data:image/",StringComparison.OrdinalIgnoreCase) &&
            source.IndexOf(',') is > 10 and <= 80 and var comma)
        {
            var header=source[5..comma].ToLowerInvariant();
            if (header is "image/svg+xml" or "image/svg+xml;charset=utf-8" or "image/svg+xml;utf8" && source.Length<=3*131072)
            {
                FinishImage(id,null,Uri.UnescapeDataString(source[(comma+1)..]));
                return;
            }
            if (header is "image/png;base64" or "image/jpeg;base64" or "image/gif;base64" or "image/webp;base64" or
                "image/svg+xml;base64" or "image/svg+xml;charset=utf-8;base64" &&
                DataUrl.TryBase64(source.AsSpan(comma+1),MaxBytes,out var bytes))
            {
                string media=header[..header.IndexOf(';')];
                if (media=="image/svg+xml")
                {
                    if(bytes.Length<=131072)
                    {
                        try { FinishImage(id,null,new System.Text.UTF8Encoding(false,true).GetString(bytes));return; }
                        catch(System.Text.DecoderFallbackException) { }
                    }
                }
                else if (MatchesMedia(bytes,media)) { FinishImage(id,bytes);return; }
            }
        }
        if (_allowStyleResources && _requestHandler != null && StyleAddress(source, out var target))
        {
            var state = _dom.ImageInfo(id);
            if (state == null) return;
            if (_imageHostRequests.Count < MaxActiveImageRequests)
            {
                StartNetworkImage(id, target, state);
                return;
            }
            if (_queuedImageRequests.Count < MaxQueuedImageRequests)
            {
                var node = _queuedImageRequests.AddLast(new QueuedImageRequest(id, state));
                _queuedImageById[id] = node;
                return;
            }
            FinishImage(id, null);
            return;
        }
        FinishImage(id,null);
    }

    private void SendQueuedImageRequests()
    {
        while (!_disposed && _imageHostRequests.Count < MaxActiveImageRequests && _queuedImageRequests.First is { } node)
        {
            _queuedImageRequests.RemoveFirst();
            var queued = node.Value;
            if (_queuedImageById.GetValueOrDefault(queued.Id) == node) _queuedImageById.Remove(queued.Id);
            if (_dom.ImageInfo(queued.Id) != queued.State) continue;
            if (!_allowStyleResources || _requestHandler == null ||
                !StyleAddress(queued.State.Candidate.Source, out var target))
            {
                FinishImage(queued.Id, null);
                continue;
            }
            StartNetworkImage(queued.Id, target, queued.State);
        }
    }

    private void StartNetworkImage(int id, string target, DomTree.ImageState state)
    {
        if (_dom.ImageInfo(id) != state) return;
        try
        {
            var token = StartScriptFetch("GET", target, default,
                [new("Accept", "image/png,image/jpeg,image/gif,image/webp,image/svg+xml")],
                new(false, false, "strict-origin-when-cross-origin", "same-origin"),
                (response, _) => CompleteNetworkImage(id, target, state, response));
            if (_dom.ImageInfo(id) == state) _imageHostRequests[id] = token;
            else CancelHostRequest(token);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // A rejected host request is an image failure. The document remains usable.
            if (_dom.ImageInfo(id) == state) FinishImage(id, null);
        }
    }

    private void CompleteNetworkImage(int id, string source, DomTree.ImageState state, HtmlHostResponse? response)
    {
        if (_disposed || _dom.ImageInfo(id) != state) return;
        _imageHostRequests.Remove(id);
        if (!StyleAddress(state.Candidate.Source, out var current))
        {
            FinishImage(id, null);
            SendQueuedImageRequests();
            Request();
            return;
        }
        if (current != source)
        {
            if (_queuedImageRequests.Count < MaxQueuedImageRequests)
            {
                var node = _queuedImageRequests.AddFirst(new QueuedImageRequest(id, state));
                _queuedImageById[id] = node;
            }
            else FinishImage(id, null);
            SendQueuedImageRequests();
            Request();
            return;
        }
        byte[]? bytes = null;
        string? svg = null;
        if (response is { StatusCode: >= 200 and < 300, Body.Length: > 0 and <= MaxBytes })
        {
            string? mime = null;
            foreach (var header in response.Headers)
                if (header.Name.Equals("content-type", StringComparison.OrdinalIgnoreCase))
                {
                    if (mime != null) { mime = null; break; }
                    mime = header.Value.Split(';', 2)[0].Trim().ToLowerInvariant();
                }
            if (mime == "image/svg+xml")
            {
                if (response.Body.Length <= 131072)
                    try { svg = new System.Text.UTF8Encoding(false, true).GetString(response.Body.Span); }
                    catch (System.Text.DecoderFallbackException) { }
            }
            else if (mime == null || MatchesMedia(response.Body.Span, mime)) bytes = response.BodyBytes;
        }
        FinishImage(id, bytes, svg);
        SendQueuedImageRequests();
        Request();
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

    /// <summary>Return false for a stale or consumed request. Accepts PNG, JPEG, GIF and WebP assets.</summary>
    public bool CompleteImage(HtmlImageRequest request, byte[]? png)
        => CompleteImageCore(request,png,null);

    /// <summary>Completes an authorized asset request using a self-contained SVG image.</summary>
    public bool CompleteSvgImage(HtmlImageRequest request,string? svg)
        => CompleteImageCore(request,null,svg is { Length: <=131072 } ? svg : null);

    private bool CompleteImageCore(HtmlImageRequest request,byte[]? png,string? svg)
    {
        if (_disposed) return false;
        Check();
        ArgumentNullException.ThrowIfNull(request);
        int id = request.Id;
        if (_requests.GetValueOrDefault(id) != request) return false;
        _requests.Remove(id);
        request.Finish(cancel: false);
        FinishImage(id, png,svg);
        Request();
        return true;
    }

    private void FinishImage(int id, byte[]? png,string? svg=null)
    {
        if(id<0){FinishBackground(id,png,svg);return;}
        var state = _dom.ImageStates[id];
        var image = png == null || _dom.Tag(id)=="img" && !_canvas!.AcceptsImage(id)
            ? null : DecodeAsset(id,png,state.Candidate.Source);
        PageSvg? vector=null;
        if (svg!=null && ReserveVersion(0) && _vectorSources.Count<64)
        {
            vector=SvgImage.LoadImage(svg,_embeddedText!);
            if(vector!=null)
            {
                _vectorSources.Add(id);
                state.Natural = new Size(vector.IntrinsicSize.Width/state.Candidate.Density,vector.IntrinsicSize.Height/state.Candidate.Density);
            }
        }
        if (image != null)
        {
            if(!_animatedSources.ContainsKey(id))
            {
                _images[id] = image;
                _pixels += (long)image.Width * image.Height;
            }
            if(_dom.Tag(id)=="img")_canvas!.SetImage(id, image);
            state.Natural = new Size(image.Width / state.Candidate.Density, image.Height / state.Candidate.Density);
        }
        state.Complete = true;
        _dom.PendingImages--;
        if (_trusted && _dom.Tag(id)=="img")
        {
            _dom.ImageEvents[id] = state;
            // Detached Image() instances do not pass through the connected-node
            // invalidation path. Explicitly wake the document so their queued
            // load/error event is delivered on the next script turn.
            if (_updating && !_commitDrained) _deferredWakePending = true;
            Request();
        }
        if(vector!=null)Tree.ImageVector(id,vector);
        else Tree.Image(id, image);
    }

    private Bitmap? Decode(byte[] png)
    {
        if (png.Length is < 45 or > MaxBytes || !PngCodec.CanDecode(png) ||
            BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(8)) != 13 || !png.AsSpan(12, 4).SequenceEqual("IHDR"u8)) return null;
        int w = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16));
        int h = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20));
        if (w is < 1 or > 8192 || h is < 1 or > 8192 || (long)w * h > MaxPixelsPerImage || !ReserveVersion(w * h)) return null;
        // Reject duplicate headers before the codec can allocate from a different dimension pair.
        int offset = 33;
        while (true)
        {
            if (png.Length - offset < 12) return null;
            int length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(offset));
            var kind = png.AsSpan(offset + 4, 4);
            if (length < 0 || length > png.Length - offset - 12 || kind.SequenceEqual("IHDR"u8)) return null;
            offset += length + 12;
            if (kind.SequenceEqual("IEND"u8))
            {
                if(length!=0 || offset!=png.Length)return null;
                break;
            }
        }
        try
        {
            if (LowBitDepthPng.IsLowBit(png)) return LowBitDepthPng.Decode(png, w, h, (long)w * h);
            return ImageDecoder.Decode(png,(long)w*h);
        }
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

    private bool ReserveVersion(int pixels,int count=1)
    {
        if (ImageVersions + _inFlight.Count + count <= MaxVersions && _pixels + pixels <= MaxPixels) return true;
        CollectImages();
        for (int i = _inFlight.Count - 1; i >= 0; i--)
        {
            var entry = _inFlight[i];
            if (entry.Bitmap.TryGetTarget(out _)) continue;
            _pixels -= entry.Pixels;
            _inFlight.RemoveAt(i);
        }
        return ImageVersions + _inFlight.Count + count <= MaxVersions && _pixels + pixels <= MaxPixels;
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
        _imageHostRequests.Clear();
        _queuedImageRequests.Clear();
        _queuedImageById.Clear();
        _loader = null;
        foreach (var playback in _playbacks)
            foreach(var frame in playback.Frames) Release(frame);
        _playbacks.Clear();
        _animatedSources.Clear();
        _vectorSources.Clear();
        _animationFrames=_playingImages=0;
        foreach (var image in _images.Values) Release(image);
        foreach (var image in _borrowed) Release(image);
        _images.Clear();
        _borrowed.Clear();
        _published.Clear();
        _responsive.Clear();
        _inFlight.Clear();
        _pixels=0;
        _dom.DeferredImages.Clear();
        _dom.ImageStates.Clear();
        _dom.ImageEvents.Clear();
        _layout?.ClearImages();
    }
}
