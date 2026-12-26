using AwAUI;
using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    private sealed record Painter(JsFunction Callback, string[] Properties);
    private sealed record PaintRequest(int Owner, CssPaintImage Image, Size Size, string[] Values);
    private readonly Dictionary<string, Painter> _painters = new(StringComparer.Ordinal);
    private PaintRequest?[]? _paintCache;
    private PaintRequest? _currentPaint;

    private void BindPaintWorklet(JsEngine engine)
    {
        engine.SetFunction("__page_registerPaint", (ref JsCallContext c) =>
        {
            string name = c.GetString(0)!;
            if (_painters.ContainsKey(name)) return false;
            if (_painters.Count >= 64 || c.ArgumentCount > 34) throw c.TypeError("CSS paint registration limit.");
            var properties = new string[c.ArgumentCount - 2];
            for (int i = 0; i < properties.Length; i++) properties[i] = c.GetString(i + 2)!;
            _painters.Add(name, new(JsFunction.FromValue(engine, c[1]), properties));
            _requestFrame?.Invoke();
            return true;
        });
        engine.SetFunction("__page_paintValues", (ref JsCallContext c) =>
        {
            var request = _currentPaint ?? throw c.TypeError("No current paint request.");
            var values = c.GetBoolean(0) ? request.Image.Arguments : request.Values;
            return c.CreateArray(Array.ConvertAll(values, static v => (JsValue)v));
        });
    }

    // Take all inputs after layout, before entering any painter. Never call page
    // code during display list playback, or retain an element wrapper in a tile.
    private void UpdatePaintTiles(JsEngine engine, LayoutTree tree)
    {
        tree.Ensure();
        List<PaintRequest>? pending = null;
        int remaining = PageCanvas.MaxCanvasPixels;
        foreach (int id in tree.BackgroundOwners)
        {
            if (tree.BackgroundSource(id)?.Paint is not { } image ||
                !_painters.TryGetValue(image.Name, out var painter)) continue;
            var size = tree.PaintTileSize(id);
            if (size.Width is not (> 0 and <= 8192) || size.Height is not (> 0 and <= 8192)) continue;
            int pixels = (int)Math.Ceiling(size.Width) * (int)Math.Ceiling(size.Height);
            if (pixels > remaining) continue;
            var values = new string[painter.Properties.Length];
            for (int i = 0; i < values.Length; i++)
            {
                var value = tree.ComputedValue(id, painter.Properties[i]);
                values[i] = value.Length <= 8192 ? value : "";
            }
            remaining -= pixels;
            (pending ??= []).Add(new(id, image, size, values));
            if (pending.Count == PageCanvas.MaxPaintSurfaces) break;
        }
        if (pending == null && _paintCache == null) return;
        var cache = _paintCache ??= new PaintRequest?[PageCanvas.MaxPaintSurfaces];
        tree.PaintTiles.Clear();
        for (int i = 0; i < cache.Length; i++)
        {
            int slot = -1 - i;
            var old = cache[i];
            if (pending == null || i >= pending.Count)
            {
                if (old != null)
                {
                    tree.ResizePaintTile(slot, 0, 0);
                    tree.ChangedPixels(old.Owner);
                    cache[i] = null;
                }
                continue;
            }
            var request = pending[i];
            if (old == null || old.Owner != request.Owner || old.Image != request.Image ||
                old.Size != request.Size || !request.Values.AsSpan().SequenceEqual(old.Values))
            {
                if (old != null && old.Owner != request.Owner) tree.ChangedPixels(old.Owner);
                var size = request.Size;
                tree.ResizePaintTile(slot, (int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height));
                _currentPaint = request;
                try
                {
                    var paint = _painters[request.Image.Name];
                    if (!engine.Invoke(paint.Callback, slot, size.Width, size.Height).AsBoolean())
                        tree.ResizePaintTile(slot, 0, 0);
                    Checkpoint(engine);
                }
                finally { _currentPaint = null; }
                tree.ChangedPixels(request.Owner);
                cache[i] = request;
            }
            tree.PaintTiles[request.Owner] = (slot, request.Image);
        }
        if (pending == null) _paintCache = null;
    }

    private const string PaintWorkletBindings = """
          class Worklet {
            constructor(){throw new TypeError('Illegal constructor')}
            async addModule(url,options={}){
              if(this!==CSS.paintWorklet)throw new TypeError('Expected a worklet');
              const credentials=options?.credentials??'same-origin';
              if(!['omit','same-origin','include'].includes(credentials))throw new TypeError('Invalid credentials mode');
              await import(new URL(String(url),document.baseURI).href);
            }
          }
          class PaintRenderingContext2D extends CanvasRenderingContext2D {}
          function registerPaint(name,ctor){
            name=String(name);
            if(!name||name.length>128||!CSS.supports('background-image','paint('+name+')')||/[\s,()]/.test(name))
              throw new TypeError('Invalid paint name');
            if(typeof ctor!=='function'||typeof ctor.prototype?.paint!=='function')throw new TypeError('Expected a painter class');
            const properties=[];
            for(let key of ctor.inputProperties??[]){
              key=String(key);
              if(!key||key.length>128||properties.length>=32)throw new TypeError('Invalid paint property');
              properties.push(key.startsWith('--')?key:key.toLowerCase());
            }
            const alpha=ctor.contextOptions?.alpha!==false;
            let painter;
            const render=(slot,width,height)=>{
              const context=new PaintRenderingContext2D(null);
              host.context(context,slot);
              try{
                if(!alpha)context.fillRect(0,0,width,height);
                const values=host.paintValues(false);
                const inputs=new StylePropertyMapReadOnly({
                  length:properties.length,item:i=>properties[i]??'',
                  getPropertyValue:key=>values[properties.indexOf(key)]??''
                });
                const args=host.paintValues(true).map(typedValue);
                painter??=new ctor();
                painter.paint(context,Object.freeze({width,height}),inputs,args);
                return true;
              }catch(error){host.report(error);return false}
              finally{host.dropPaintContext(context)}
            };
            if(!host.registerPaint(name,render,...properties))throw new DOMException('Painter already registered','InvalidModificationError');
          }
          Object.defineProperty(CSS,'paintWorklet',{value:Object.create(Worklet.prototype),enumerable:true});
          Object.assign(globalThis,{Worklet,PaintRenderingContext2D,registerPaint});
        """;
}
