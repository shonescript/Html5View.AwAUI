using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    private readonly DomTree _imageDom;
    private bool _windowLoadPending;
    private bool ImagesReady => _imageDom.ImageEvents.Count != 0 || _windowLoadPending && _imageDom.PendingImages == 0;

    private static void BindImages(JsEngine engine, DomTree dom)
    {
        engine.SetFunction<int, bool>("__page_svg", dom.IsSvg);
        engine.SetFunction<string, int>("__page_svgElement", dom.CreateSvgElement);
        engine.SetFunction<int, string>("__page_currentSrc", id => dom.ImageInfo(id)?.Candidate.Source ?? "");
        engine.SetFunction<int, bool>("__page_complete", id => dom.ImageInfo(id)?.Complete ?? true);
        engine.SetFunction<int, float>("__page_naturalWidth", id => MathF.Floor((dom.ImageInfo(id)?.Natural.Width ?? 0) + .5f));
        engine.SetFunction<int, float>("__page_naturalHeight", id => MathF.Floor((dom.ImageInfo(id)?.Natural.Height ?? 0) + .5f));
    }

    private void DeliverImages(JsEngine engine)
    {
        if (_imageDom.ImageEvents is { Count: > 0 } batch)
        {
            _imageDom.ImageEvents = [];
            foreach (var (id, version) in batch)
                if (version == _imageDom.ImageInfo(id))
                    DispatchEvent(engine, version.Natural.IsEmpty ? "error" : "load", id);
        }
        if (_windowLoadPending && _imageDom.PendingImages == 0 && _imageDom.ImageEvents.Count == 0)
        {
            _windowLoadPending = false;
            DispatchEvent(engine, "load", -1);
        }
    }
}
