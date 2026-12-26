using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    private readonly DomTree _imageDom;
    private bool _windowLoadPending;
    internal bool WindowLoaded { get; private set; }
    internal bool HasPendingScripts => PendingExternalScripts != 0 || _openModules.Count != 0 ||
        _dynamicModuleGraphs.Count != 0 || _insertedScripts != null;
    private Dictionary<int,bool>? _frameEvents;
    private HashSet<int>? _loadingFrames;
    internal int PendingStyleLinks { get; set; }
    internal int PendingDeferScripts { get; set; }
    internal int PendingExternalScripts { get; set; }
    private bool CanLoadWindow => _windowLoadPending && _imageDom.PendingImages == 0 && PendingStyleLinks == 0 &&
        PendingExternalScripts == 0 &&
        _loadingFrames is not { Count: > 0 };
    private bool ImagesReady => _fontPending || _frameEvents?.Count>0 || _imageDom.ImageEvents.Count != 0 || CanLoadWindow;

    internal void FrameLoading(int id) => (_loadingFrames ??= []).Add(id);

    internal void FrameEvent(int id,bool? loaded)
    {
        _loadingFrames?.Remove(id);
        if (loaded==null) { _frameEvents?.Remove(id); return; }
        (_frameEvents??=[])[id]=loaded.Value;
        _requestFrame?.Invoke();
    }

    private static void BindImages(JsEngine engine, DomTree dom)
    {
        engine.SetFunction<int, bool>("__page_svg", dom.IsSvg);
        engine.SetFunction("__page_svgMetrics", (ref JsCallContext c) =>
        {
            int id = c.GetInt32(0);
            if (!dom.IsSvg(id)) throw new ArgumentException("Expected SVG element.");
            var metrics = new SvgMetrics(dom, c.GetNumber(1));
            metrics.Measure(id);
            return c.CreateArray([metrics.Origin.X, metrics.Origin.Y, metrics.Size.X, metrics.Size.Y,
                metrics.Length, metrics.Sample.X, metrics.Sample.Y]);
        });
        engine.SetFunction<string, int>("__page_svgElement", dom.CreateSvgElement);
        engine.SetFunction<int, string>("__page_currentSrc", id => dom.ImageInfo(id)?.Candidate.Source ?? "");
        engine.SetFunction<int, bool>("__page_complete", id => !dom.DeferredImages.Contains(id) && (dom.ImageInfo(id)?.Complete ?? true));
        engine.SetFunction<int, float>("__page_naturalWidth", id => MathF.Floor((dom.ImageInfo(id)?.Natural.Width ?? 0) + .5f));
        engine.SetFunction<int, float>("__page_naturalHeight", id => MathF.Floor((dom.ImageInfo(id)?.Natural.Height ?? 0) + .5f));
    }

    private void DeliverImages(JsEngine engine)
    {
        if (_fontPending) DeliverFontFaces(engine);
        if(_frameEvents is {Count:>0} events)
        {
            foreach(int id in events.Keys.ToArray())
                if(events.Remove(id,out bool loaded)&&(_imageDom.ComposedConnected(id) || _imageDom.Tag(id) == "script"))
                    DispatchEvent(engine,loaded?"load":"error",id);
        }
        if (_imageDom.ImageEvents is { Count: > 0 } batch)
        {
            _imageDom.ImageEvents = [];
            foreach (var (id, version) in batch)
                if (version == _imageDom.ImageInfo(id))
                    DispatchEvent(engine, version.Natural.IsEmpty ? "error" : "load", id);
        }
        if (CanLoadWindow && _frameEvents?.Count is not > 0 && _imageDom.ImageEvents.Count == 0)
        {
            _windowLoadPending = false;
            WindowLoaded = true;
            DispatchEvent(engine, "load", -1);
        }
    }
}
