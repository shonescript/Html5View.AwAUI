using System.Buffers.Binary;
using System.Globalization;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Imaging;
using AwAUI.Text;

namespace Shone.Html5;

/// <summary>One thread-affine document and its single viewport. No file or network loader.</summary>
public sealed class HtmlDocument : IDisposable
{
    private readonly int _owner = Environment.CurrentManagedThreadId;
    private readonly bool _trusted;
    private readonly DomTree _dom;
    private readonly List<Bitmap> _images = [];
    private readonly Dictionary<int, long> _requests = [];
    private static long s_request;
    private long _pixels, _frames;
    private bool _disposed, _pending = true, _updating, _refreshSheets;
    private LayoutTree? _layout;
    private RetainedCanvas? _canvas;
    private PageScript? _script;
    private Action? _notify;

    private HtmlDocument(string html, bool trusted)
    {
        _dom = DomTree.Parse(html, pauseForScripts: trusted, document: true);
        _trusted = trusted;
    }

    public static HtmlDocument Parse(string html) => new(html, false);

    /// <summary>Executes inline scripts on the owner thread at first layout. Only for trusted application content; not a sandbox.</summary>
    public static HtmlDocument ParseTrusted(string html) => new(html, true);

    public int NodeCount => _dom.Count;
    public DocumentMetrics Metrics => _layout?.Metrics(_frames) ?? default;
    public float ScrollY => _layout?.ScrollY ?? 0;
    public float ContentHeight { get { Check(); Tree.Ensure(true); return Tree.ContentHeight; } }
    public bool NeedsFrame => !_disposed && (_pending || _script?.HasFrameCallbacks == true);
    private LayoutTree Tree => _layout ?? throw new InvalidOperationException("Layout must be initialized first.");
    internal bool Initialized => _layout != null && !_disposed;

    private void Check()
    {
        if (Environment.CurrentManagedThreadId != _owner) throw new InvalidOperationException("Use the document owner thread.");
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    internal void Attach(Action notify)
    {
        Check();
        if (_notify != null) throw new InvalidOperationException("The document already has a viewport.");
        _notify = notify;
    }

    internal void Detach() => _notify = null;

    private void Request()
    {
        if (_pending || _updating) return;
        _pending = true;
        _notify?.Invoke();
    }

    /// <summary>Establish the text engine and CSS viewport. Headless callers then advance and paint explicitly.</summary>
    public void Layout(TextEngine text, Size viewport)
    {
        Check();
        ArgumentNullException.ThrowIfNull(text);
        if (!float.IsFinite(viewport.Width) || !float.IsFinite(viewport.Height) || viewport.Width <= 0 || viewport.Height <= 0)
            throw new ArgumentOutOfRangeException(nameof(viewport));
        if (_layout != null)
        {
            if (_layout.Viewport != viewport) { _layout.Resize(viewport); Request(); }
            _layout.Ensure();
            return;
        }
        try
        {
            _canvas = new RetainedCanvas(text, id => { Tree.ChangedPixels(id); Request(); });
            if (_refreshSheets) _dom.CollectStyleSheets();
            _layout = new LayoutTree(_dom, text, _canvas, viewport);
            _dom.Changed += OnChange;
            _dom.ResourceConnected += InitializeResource;
            for (int i = 1; i < _dom.Count; i++)
                if (_dom.Connected(i) && _dom.Tag(i) is "canvas" or "img") InitializeResource(i);
            if (_trusted)
            {
                _script = new PageScript(_dom, Tree.Geometry, _canvas, Request, ScrollTo, () => ScrollY);
                for (int i = 0; i < _dom.Scripts.Count; i++)
                {
                    _script.Evaluate(_dom.Scripts[i]);
                    _dom.ContinueAfterScript();
                }
            }
            Tree.Ensure();
            _canvas.Commit();
        }
        catch { Dispose(); throw; }
    }

    private void InitializeResource(int id)
    {
        if (_dom.Tag(id) == "canvas") ResizeCanvas(id);
        else UpdateSource(id);
    }

    private void OnChange(int id, DomChange change, string? name)
    {
        if (!_dom.Connected(id))
        {
            if (change == DomChange.Attribute && _dom.Tag(id) == "canvas" && name is "width" or "height") _dom.PrepareCanvas(id);
            return;
        }
        if (change == DomChange.Attribute)
        {
            if (_dom.Tag(id) == "canvas" && name is "width" or "height") ResizeCanvas(id);
            if (_dom.Tag(id) == "img" && name == "src") UpdateSource(id);
        }
        Request();
    }

    private void ResizeCanvas(int id)
    {
        int Read(string name, int fallback) => int.TryParse(_dom.Attribute(id, name), NumberStyles.None,
            CultureInfo.InvariantCulture, out int n) ? n : fallback;
        int width = Read("width", 300), height = Read("height", 150);
        if (width > 8192 || height > 8192 || (long)width * height > 16_777_216)
            throw new InvalidOperationException("Canvas dimensions exceed the document budget.");
        _canvas!.Resize(id, width, height);
    }

    private void UpdateSource(int id)
    {
        _requests.Remove(id);
        _canvas!.RemoveImage(id);
        Tree.Image(id, null);
        const string prefix = "data:image/png;base64,";
        string? source = _dom.Attribute(id, "src");
        if (source == null || !source.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return;
        if (source.Length > 2_000_000) throw new InvalidOperationException("Inline image exceeds the encoded byte budget.");
        var bytes = Convert.FromBase64String(source[prefix.Length..]);
        Install(id, bytes);
    }

    // A completion belongs to a specific request and document, not just a reused HTML id.
    // The owner thread receives bounded, host-provided PNG data. Never dereference arbitrary URLs.
    internal long BeginImage(string elementId)
    {
        Check();
        int id = Find(elementId);
        if (_dom.Tag(id) != "img" || !Initialized) throw new InvalidOperationException("Expected an initialized image element.");
        return _requests[id] = Interlocked.Increment(ref s_request);
    }

    internal bool CompleteImage(string elementId, long token, byte[] png)
    {
        if (_disposed) return false;
        Check();
        int id = _dom.ById(elementId);
        if (!_requests.TryGetValue(id, out long current) || current != token) return false;
        _requests.Remove(id);
        Install(id, png);
        Request();
        return true;
    }

    private void Install(int id, byte[] png)
    {
        if (png.Length is < 33 or > 2_000_000 || !PngCodec.CanDecode(png) || !png.AsSpan(12, 4).SequenceEqual("IHDR"u8))
            throw new InvalidDataException("Invalid or oversized PNG.");
        int w = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16));
        int h = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20));
        if (w is < 1 or > 4096 || h is < 1 or > 4096 || _pixels + (long)w * h > 16_777_216 || _images.Count >= 256)
            throw new InvalidOperationException("Decoded image budget exceeded.");
        var image = PngCodec.Decode(png);
        _images.Add(image); // An earlier version may still be referenced by committed canvas operations.
        _pixels += (long)w * h;
        _canvas!.SetImage(id, image);
        Tree.Image(id, image);
    }

    private int Find(string elementId)
    {
        int id = _dom.ById(elementId);
        return id >= 0 ? id : throw new KeyNotFoundException(elementId);
    }

    public string GetText(string elementId) { Check(); return _dom.TextContent(Find(elementId)); }
    public string GetInnerHtml(string elementId) { Check(); return _dom.InnerHtml(Find(elementId)); }
    /// <summary>Parses in the target element's context. Fragment scripts never execute.</summary>
    public void SetInnerHtml(string elementId, string html)
    {
        Check();
        _dom.SetInnerHtml(Find(elementId), html);
        _refreshSheets = !Initialized;
    }
    public void SetText(string elementId, string text)
    {
        Check();
        _dom.SetText(Find(elementId), text);
        _refreshSheets = !Initialized;
    }
    public void SetAttribute(string elementId, string name, string? value) { Check(); _dom.SetAttribute(Find(elementId), name, value); }
    public Rect GetBoundingClientRect(string elementId) { Check(); return Tree.Geometry(Find(elementId)); }
    public void ScrollTo(float y)
    {
        Check();
        float old = ScrollY;
        Tree.Scroll(y);
        if (ScrollY != old) Request();
    }

    public void Click(Point local)
    {
        Check();
        if (!Initialized) return;
        int hit = Tree.HitTest(local);
        if (hit <= 0) return;
        if (_script == null) _dom.ActivateSummary(hit);
        else _script.DispatchClick(hit);
    }

    internal void Evaluate(string source)
    {
        Check();
        (_script ?? throw new InvalidOperationException("No trusted realm.")).Evaluate(source);
    }

    public void AdvanceFrame(double timestampMilliseconds)
    {
        Check();
        if (!Initialized || _updating) throw new InvalidOperationException("Invalid frame transaction.");
        if (!NeedsFrame) return;
        _updating = true;
        try
        {
            if (_script?.HasFrameCallbacks == true) _script.RunFrame(timestampMilliseconds);
            Tree.Ensure();
            _canvas!.Commit();
            _frames++;
            _pending = false;
        }
        finally { _updating = false; }
    }

    internal Rect ConsumeDamage() => Tree.ConsumeDamage();
    internal void RecalculateForComparison() { Check(); Tree.Recalculate(); }
    internal void Paint(DrawingContext dc, Rect clip) => Tree.Paint(dc, clip);

    public void Dispose()
    {
        if (_disposed) return;
        Check();
        _disposed = true;
        _notify = null;
        _dom.AbandonParser();
        _script?.Dispose();
        _canvas?.Dispose();
        _requests.Clear();
        foreach (var image in _images) image.Dispose();
        _images.Clear();
    }
}
