using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    private MediaViewport _mediaViewport;
    private JsFunction? _notifyMedia;

    private void BindMedia(JsEngine engine, MediaViewport viewport)
    {
        _mediaViewport = viewport;
        // Owned by the realm, not a process-wide query cache. Duplicate lists keep independent listeners.
        var queries = new Dictionary<string, MediaQuery>(StringComparer.Ordinal);
        engine.SetFunction<string, bool>("__page_mediaMatch", query =>
        {
            if (!queries.TryGetValue(query, out var parsed))
            {
                if (queries.Count >= 1024) throw new InvalidOperationException("Media query limit exceeded.");
                queries.Add(query, parsed = MediaQuery.Parse(query));
            }
            return parsed.Matches(_mediaViewport);
        });
        engine.SetFunction<JsValue>("__page_watchMedia", callback => _notifyMedia = JsFunction.FromValue(engine, callback));
        engine.SetFunction<float>("__page_mediaWidth", () => MathF.Floor(_mediaViewport.Width + .5f));
        engine.SetFunction<float>("__page_mediaHeight", () => MathF.Floor(_mediaViewport.Height + .5f));
        engine.SetFunction<float>("__page_mediaDpr", () => _mediaViewport.Dpr);
    }

    internal void UpdateMedia(MediaViewport viewport)
    {
        CheckOwner();
        ObjectDisposedException.ThrowIf(_engine is null, this);
        if (_running) throw new InvalidOperationException("Media viewport updates require an idle page script.");
        if (viewport == _mediaViewport) return;
        _mediaViewport = viewport;
        if (_notifyMedia is null) return;
        var engine = Enter();
        try
        {
            var step = JsFunction.FromValue(engine, engine.Invoke(_notifyMedia));
            Checkpoint(engine);
            double more;
            do
            {
                more = engine.Invoke(step).AsNumber();
                Checkpoint(engine);
            } while (more != 0);
            ReportErrors();
        }
        finally { Exit(engine); }
    }

    private const string MediaBindings = """
          const mediaLists = [];
          class MediaQueryList extends EventTarget {
            constructor() { throw new TypeError('Illegal constructor'); }
            get onchange() { return listeners.get(this)?.find(r => r.type === 'change' && r.handler)?.callback ?? null; }
            set onchange(value) {
              const list = listeners.get(this), r = list?.find(r => r.type === 'change' && r.handler);
              if (typeof value !== 'function') drop(list, r);
              else if (r) r.callback = value;
              else add(this, value, 'change', false, false, true);
            }
            addListener(callback) { this.addEventListener('change', callback); }
            removeListener(callback) { this.removeEventListener('change', callback); }
          }
          class MediaQueryListEvent extends Event {
            constructor(type, options = {}) {
              super(type, options);
              Object.defineProperties(this, {
                media: {value: String(options.media ?? ''), enumerable:true},
                matches: {value: !!options.matches, enumerable:true}
              });
            }
          }
          function* mediaChanges() {
            // Publish every new result before the first callback, freezing the delivery set.
            const changed = [];
            for (const item of mediaLists) {
              const matches = host.mediaMatch(item.media);
              if (matches !== item.matches) { item.matches = matches; changed.push(item); }
            }
            for (const item of changed) {
              const event = new MediaQueryListEvent('change', item);
              yield* dispatch('change', undefined, false, false, event, item.target);
            }
          }
          function updateMedia() {
            const steps = mediaChanges();
            return () => steps.next().done ? 0 : 1;
          }
          Object.assign(globalThis, { MediaQueryList, MediaQueryListEvent, matchMedia(query) {
            if (!arguments.length) throw new TypeError('Expected a media query');
            const media = semanticString(query).trim();
            if (media.length > 4096 || mediaLists.length >= 1024) throw new RangeError('Media query limit exceeded');
            const target = Object.create(MediaQueryList.prototype);
            const item = { media, target, matches: host.mediaMatch(media) };
            Object.defineProperties(target, {
              media: {value:media, enumerable:true}, matches: {get() { return item.matches; }, enumerable:true}
            });
            if (!mediaLists.length) host.watchMedia(updateMedia);
            mediaLists.push(item);
            return target;
          }});
          Object.defineProperties(globalThis, {
            innerWidth: { configurable:true, get:host.mediaWidth },
            innerHeight: { configurable:true, get:host.mediaHeight },
            devicePixelRatio: { configurable:true, get:host.mediaDpr }
          });
        """;
}
