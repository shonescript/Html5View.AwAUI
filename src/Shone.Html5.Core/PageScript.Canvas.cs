using System.Numerics;
using AwAUI;
using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    // Realm-local identities. No script-supplied numeric source handles, callbacks or resource loaders.
    private static void BindCanvas(JsEngine engine, PageCanvas canvas, DomTree dom)
    {
        var contexts = new Dictionary<JsValue, int>();
        var images = new Dictionary<JsValue, (int Id, bool Canvas)>();
        BindBitmaps(engine, canvas, images);
        var gradients = new Dictionary<JsValue, PageGradient>();
        var wrappers = new Dictionary<PageGradient, JsValue>();
        var patterns = new Dictionary<JsValue, PagePattern>();
        var patternWrappers = new Dictionary<PagePattern, JsValue>();
        var paths = new Dictionary<JsValue,PagePath>();
        // Coerce only on the uncommon non-numeric path. Unary plus also rejects
        // objects whose primitive value is a BigInt, like Web IDL ToNumber.
        JsValue number = default;
        engine.SetFunction<JsValue>("__page_canvasNumber", convert => number = convert);
        double Numeric(ref JsCallContext c, int index)
        {
            ref readonly var value = ref c.Arguments[index];
            return value.IsNumber ? value.AsNumber() : c.Call(number, default, c.Arguments.Slice(index, 1)).AsNumber();
        }
        float Coordinate(ref JsCallContext c, int index) => (float)Numeric(ref c, index);
        JsValue lastContext = default;
        int lastId = 0;
        engine.SetFunction<JsValue, int, JsValue>("__page_context", (context, id) => { contexts.Add(context, id); return default; });
        engine.SetFunction<JsValue>("__page_dropPaintContext", context =>
        {
            if (context == lastContext) lastContext = default;
            contexts.Remove(context);
        });
        engine.SetFunction("__page_source", (ref JsCallContext c) =>
        {
            images.Add(c[0], (c.GetInt32(1), c.GetBoolean(2)));
            return default;
        });
        int Id(ref JsCallContext c)
        {
            var receiver = c.This;
            if (receiver.IsObject && receiver == lastContext) return lastId;
            if (!contexts.TryGetValue(receiver, out int id)) throw c.TypeError("Expected a canvas context.");
            lastContext = receiver;
            return lastId = id;
        }

        engine.SetFunction("__page_canvasPng",(ref JsCallContext c)=>
        {
            if(!images.TryGetValue(c.This,out var source) || !source.Canvas) throw c.TypeError("Expected a canvas.");
            var png=canvas.ExportPng(source.Id);
            if (png==null) return default;
            if (!c.GetBoolean(0)) return png.Length==0 ? "data:," : "data:image/png;base64,"+Convert.ToBase64String(png);
            return png.Length==0 ? default : (JsValue)Convert.ToBase64String(png);
        });
        engine.SetFunction("__page_pathNew",(ref JsCallContext c)=>
        {
            if(paths.Count>=256) throw c.TypeError("Page path budget exceeded.");
            var geometry=canvas.NewPath();
            if(paths.TryGetValue(c[1],out var source)) geometry.Add(source,Matrix3x2.Identity);
            else SvgMetrics.CopyPathData(dom,c.GetString(1)!,geometry);
            paths.Add(c[0],geometry);
            return default;
        });
        engine.SetFunction("__page_pathAdd",(ref JsCallContext c)=>
        {
            if(!paths.TryGetValue(c.This,out var target) || !paths.TryGetValue(c[0],out var source))
                throw c.TypeError("Expected Path2D objects.");
            Span<float> v=stackalloc float[6];
            for(int i=0;i<6;i++) if(!float.IsFinite(v[i]=(float)c.GetNumber(i+1)))return default;
            target.Add(source,new Matrix3x2(v[0],v[1],v[2],v[3],v[4],v[5]));
            return default;
        });
        engine.SetFunction("__page_usePath",(ref JsCallContext c)=>
        {
            if(!paths.TryGetValue(c[0],out var path))throw c.TypeError("Expected a Path2D.");
            CanvasAction action=c.GetString(1) switch
            {
                "fill"=>CanvasAction.Fill,"stroke"=>CanvasAction.Stroke,"clip"=>CanvasAction.Clip,
                "hit"=>CanvasAction.HitFill,"edge"=>CanvasAction.HitStroke,_=>throw c.TypeError("Invalid path operation.")
            };
            return canvas.UsePath(Id(ref c),path,action,c.GetBoolean(2),(float)c.GetNumber(3),(float)c.GetNumber(4));
        });

        // Keep the high frequency calls directly on the shared prototype, with no JS rest array.
        engine.SetFunction("__page_fillRect", (ref JsCallContext c) => Rectangle(ref c, false), 4);
        engine.SetFunction("__page_clearRect", (ref JsCallContext c) => Rectangle(ref c, true), 4);
        JsValue Rectangle(ref JsCallContext c, bool clear)
        {
            int id = Id(ref c);
            if (c.ArgumentCount < 4) throw c.TypeError("Expected rectangle coordinates.");
            float x = Coordinate(ref c, 0), y = Coordinate(ref c, 1);
            float w = Coordinate(ref c, 2), h = Coordinate(ref c, 3);
            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(w) || !float.IsFinite(h)) return default;
            if (clear) canvas.ClearRect(id, x, y, w, h);
            else canvas.FillRect(id, x, y, w, h);
            return default;
        }
        JsValue lastImage = default;
        (int Id, bool Canvas) lastSource = default;
        engine.SetFunction("__page_image", (ref JsCallContext c) =>
        {
            int id = Id(ref c);
            var source = lastSource;
            if (c.ArgumentCount is not (3 or 5 or >= 9))
                throw c.TypeError("Expected an image or canvas and 2, 4 or 8 coordinates.");
            var input = c[0];
            if (!input.IsObject || input != lastImage)
            {
                if (!images.TryGetValue(input, out source))
                    throw c.TypeError("Expected an image or canvas and 2, 4 or 8 coordinates.");
                // Only DOM identities persist. ImageBitmap.close removes negative handles.
                if (source.Id >= 0) (lastImage, lastSource) = (input, source);
            }
            Span<float> args = stackalloc float[8];
            int count = Math.Min(c.ArgumentCount - 1, args.Length);
            for (int i = 0; i < count; i++)
                if (!float.IsFinite(args[i] = Coordinate(ref c, i + 1))) return default;
            canvas.DrawImage(id, source.Id, source.Canvas, args[..count]);
            return default;
        }, 3);
        void Bind(string name, CanvasAction action, int count)
        {
            if(action is >=CanvasAction.ClosePath and <=CanvasAction.Ellipse)
                engine.SetFunction("__page_path_"+name,(ref JsCallContext c)=>
                {
                    if(!paths.TryGetValue(c.This,out var path) || c.ArgumentCount<count)throw c.TypeError("Invalid Path2D call.");
                    Span<float> args=stackalloc float[count];
                    for(int i=0;i<count;i++)if(!float.IsFinite(args[i]=Coordinate(ref c,i)))return default;
                    path.Command(action,args);
                    return default;
                },count);
            engine.SetFunction("__page_canvas_" + name, (ref JsCallContext c) =>
            {
                int id = Id(ref c);
                if (c.ArgumentCount < count) throw c.TypeError("Missing canvas arguments.");
                if (count == 0)
                {
                    canvas.Execute(id, action, []);
                    return default;
                }
                Span<float> args = stackalloc float[8];
                for (int i = 0; i < count; i++)
                    if (!float.IsFinite(args[i] = Coordinate(ref c, i))) return default;
                canvas.Execute(id, action, args[..count]);
                return default;
            }, count);
        }
        Bind("save", CanvasAction.Save, 0); Bind("restore", CanvasAction.Restore, 0); Bind("reset", CanvasAction.Reset, 0);
        Bind("translate", CanvasAction.Translate, 2); Bind("scale", CanvasAction.Scale, 2); Bind("rotate", CanvasAction.Rotate, 1);
        Bind("transform", CanvasAction.Transform, 6); Bind("setTransform", CanvasAction.SetTransform, 6);
        Bind("resetTransform", CanvasAction.ResetTransform, 0);
        Bind("beginPath", CanvasAction.BeginPath, 0); Bind("closePath", CanvasAction.ClosePath, 0);
        Bind("moveTo", CanvasAction.MoveTo, 2); Bind("lineTo", CanvasAction.LineTo, 2);
        Bind("quadraticCurveTo", CanvasAction.QuadraticCurveTo, 4); Bind("bezierCurveTo", CanvasAction.BezierCurveTo, 6);
        Bind("rect", CanvasAction.Rect, 4); Bind("roundRect", CanvasAction.RoundRect, 8);
        Bind("arc", CanvasAction.Arc, 6); Bind("arcTo", CanvasAction.ArcTo, 5); Bind("ellipse", CanvasAction.Ellipse, 8);
        Bind("fill", CanvasAction.Fill, 1); Bind("clip", CanvasAction.Clip, 1); Bind("stroke", CanvasAction.Stroke, 0);
        Bind("strokeRect", CanvasAction.StrokeRect, 4);
        engine.SetFunction("__page_contains", (ref JsCallContext c) =>
            canvas.Contains(Id(ref c), (float)c.GetNumber(0), (float)c.GetNumber(1), c.GetBoolean(2)));
        engine.SetFunction("__page_containsStroke", (ref JsCallContext c) =>
            canvas.ContainsStroke(Id(ref c), (float)c.GetNumber(0), (float)c.GetNumber(1)));
        engine.SetFunction("__page_getTransform", (ref JsCallContext c) =>
        {
            var m = canvas.Transform(Id(ref c));
            var result = c.CreateObject();
            c.SetProperty(result, "a", m.M11); c.SetProperty(result, "b", m.M12);
            c.SetProperty(result, "c", m.M21); c.SetProperty(result, "d", m.M22);
            c.SetProperty(result, "e", m.M31); c.SetProperty(result, "f", m.M32);
            return result;
        });
        engine.SetFunction("__page_setGlobalAlpha", (ref JsCallContext c) =>
        {
            int id = Id(ref c);
            if (c.ArgumentCount == 0) return default;
            double alpha = Numeric(ref c, 0);
            if (alpha is >= 0 and <= 1) canvas.SetGlobalAlpha(id, (float)alpha);
            return default;
        }, 1);
        engine.SetFunction("__page_canvasStyle", (ref JsCallContext c) =>
        {
            int id = Id(ref c);
            string name = c.GetString(0)!;
            if (c.ArgumentCount == 1)
                return canvas.GetStyle(id, name) switch
                {
                    PageGradient gradient => wrappers[gradient], PagePattern pattern => patternWrappers[pattern],
                    string s => s, float n => n, bool b => b,
                    _ => throw c.TypeError("Invalid canvas property.")
                };
            if (gradients.TryGetValue(c[1], out var g)) canvas.SetStyle(id, name, g);
            else if (patterns.TryGetValue(c[1], out var p)) canvas.SetStyle(id, name, p);
            else if (c[1].IsNumber) canvas.SetStyle(id, name, (float)c.GetNumber(1));
            else if (name == "imageSmoothingEnabled") canvas.SetStyle(id, name, c.GetBoolean(1));
            else if (c.GetString(1) is { Length: <= 512 } css) canvas.SetStyle(id, name, css);
            return default;
        });
        engine.SetFunction("__page_pattern", (ref JsCallContext c) =>
        {
            if (c.ArgumentCount != 3 || !images.TryGetValue(c[0], out var source))
                throw c.TypeError("Expected a same-realm image or canvas source.");
            if (patterns.Count >= 256) throw c.TypeError("Canvas pattern budget exceeded.");
            int repetition = c.GetInt32(1);
            var pattern = canvas.Pattern(Id(ref c), source.Id, repetition,source.Canvas);
            if (pattern == null) return default;
            patterns.Add(c[2], pattern);
            patternWrappers.Add(pattern, c[2]);
            return c[2];
        });
        engine.SetFunction("__page_patternTransform", (ref JsCallContext c) =>
        {
            if (c.ArgumentCount != 6 || !patterns.TryGetValue(c.This, out var pattern))
                throw c.TypeError("Expected a CanvasPattern transform.");
            Span<float> values = stackalloc float[6];
            for (int i = 0; i < values.Length; i++)
            {
                double value = c.GetNumber(i);
                if (!double.IsFinite(value) || !float.IsFinite(values[i] = (float)value))
                    throw c.TypeError("CanvasPattern transform must be finite.");
            }
            var transform = new Matrix3x2(values[0], values[1], values[2], values[3], values[4], values[5]);
            pattern.SetTransform(in transform);
            return default;
        });
        engine.SetFunction("__page_gradient", (ref JsCallContext c) =>
        {
            if (c.ArgumentCount is not (4 or 5 or 7)) throw c.TypeError("Invalid gradient arguments.");
            if (gradients.Count >= 256) throw c.TypeError("Page gradient budget exceeded.");
            Span<float> args = stackalloc float[c.ArgumentCount - 1];
            for (int i = 0; i < args.Length; i++)
                if (!float.IsFinite(args[i] = (float)c.GetNumber(i+1))) throw c.TypeError("Non-finite gradient.");
            var gradient = canvas.Gradient(Id(ref c), args);
            gradients.Add(c[0], gradient);
            wrappers.Add(gradient, c[0]);
            return c[0];
        });
        engine.SetFunction("__page_stop", (ref JsCallContext c) => gradients.TryGetValue(c.This, out var g)
            ? g.AddStop((float)c.GetNumber(0), c.GetString(1)!) : throw c.TypeError("Expected a gradient."));
        engine.SetFunction("__page_measure", (ref JsCallContext c) =>
        {
            var m = canvas.Measure(Id(ref c), c.GetString(0)!);
            var result = c.CreateObject();
            c.SetProperty(result, "width", m.Width);
            c.SetProperty(result, "actualBoundingBoxLeft", m.Left); c.SetProperty(result, "actualBoundingBoxRight", m.Right);
            c.SetProperty(result, "actualBoundingBoxAscent", m.Ascent); c.SetProperty(result, "actualBoundingBoxDescent", m.Descent);
            c.SetProperty(result, "fontBoundingBoxAscent", m.Ascent); c.SetProperty(result, "fontBoundingBoxDescent", m.Descent);
            return result;
        });
        engine.SetFunction("__page_paintText", (ref JsCallContext c) =>
        {
            int id = Id(ref c);
            if (c.ArgumentCount is not (4 or 5)) throw c.TypeError("Invalid text arguments.");
            Span<float> args = stackalloc float[c.ArgumentCount - 2];
            for (int i = 0; i < args.Length; i++)
                if (!float.IsFinite(args[i] = (float)c.GetNumber(i+2))) return default;
            canvas.Execute(id, c.GetBoolean(0) ? CanvasAction.StrokeText : CanvasAction.FillText, args, c.GetString(1));
            return default;
        });
        engine.SetFunction("__page_getLineDash", (ref JsCallContext c) =>
        {
            var dash = canvas.Dash(Id(ref c));
            var values = new JsValue[dash.Length];
            for (int i = 0; i < dash.Length; i++) values[i] = dash[i];
            return c.CreateArray(values);
        });
        engine.SetFunction("__page_setDash", (ref JsCallContext c) =>
        {
            if (c.ArgumentCount > 128) throw c.TypeError("Dash budget exceeded.");
            Span<float> args = stackalloc float[c.ArgumentCount];
            for (int i = 0; i < args.Length; i++) args[i] = Coordinate(ref c, i);
            canvas.Execute(Id(ref c), CanvasAction.SetLineDash, args);
            return default;
        });
        engine.SetFunction("__page_readPixels", (ref JsCallContext c) =>
        {
            byte[]? rgba = canvas.Read(Id(ref c), c.GetInt32(0), c.GetInt32(1), c.GetInt32(2), c.GetInt32(3));
            if (rgba == null) return default;
            if (c.GetBoolean(4)) ConvertCanvasGamut(rgba, true);
            return Convert.ToBase64String(rgba);
        });
        engine.SetFunction("__page_putPixels", (ref JsCallContext c) =>
        {
            int id = Id(ref c), w = c.GetInt32(2), h = c.GetInt32(3);
            if (w <= 0 || h <= 0 || (long)w*h > PageCanvas.MaxPixelsPerCall) throw c.TypeError("Invalid pixel buffer.");
            string input = c.GetString(8)!;
            if (input.Length != (w * h * 4 + 2) / 3 * 4) throw c.TypeError("Invalid pixel data.");
            var data = Convert.FromBase64String(input);
            if (data.Length != w * h * 4) throw c.TypeError("Invalid pixel data.");
            if (c.GetBoolean(9)) ConvertCanvasGamut(data, false);
            canvas.Put(id, c.GetInt32(0), c.GetInt32(1), w, h, data, new PixelRect(c.GetInt32(4), c.GetInt32(5), c.GetInt32(6), c.GetInt32(7)));
            return default;
        });
    }

    private const string CanvasBindings = """
          host.canvasNumber(value=>+value);
          function radius(r) {
            r=+r;
            if (r < 0 && Number.isFinite(r)) throw new DOMException('Negative radius','IndexSizeError');
            return r;
          }
          function winding(rule) {
            if (rule===undefined || rule==='nonzero') return false;
            if (rule==='evenodd') return true;
            throw new TypeError('Expected a winding rule');
          }
          function cornerRadii(r){
            const values=Array.isArray(r)?r:[r];
            if(values.length<1||values.length>4)throw new RangeError('Expected one to four radii');
            const a=+values[0],b=values.length>=2?+values[1]:a;
            const c=values.length>=3?+values[2]:a,d=values.length>=4?+values[3]:b;
            if(a<0||b<0||c<0||d<0)throw new RangeError('Negative radius');
            return [a,b,c,d];
          }
          class Path2D {
            constructor(path=''){
              host.pathNew(this,path instanceof Path2D?path:String(path));
            }
            addPath(path,m={}){
              if(m!=null&&typeof m!=='object')throw new TypeError('Expected a transform matrix');
              m=m??{};
              host.pathAdd.call(this,path,+(m.a??m.m11??1),+(m.b??m.m12??0),+(m.c??m.m21??0),
                +(m.d??m.m22??1),+(m.e??m.m41??0),+(m.f??m.m42??0));
            }
            arc(x,y,r,start,end,ccw){host.path_arc.call(this,x,y,radius(r),start,end,+!!ccw)}
            arcTo(x1,y1,x2,y2,r){host.path_arcTo.call(this,x1,y1,x2,y2,radius(r))}
            ellipse(x,y,rx,ry,a,start,end,ccw){host.path_ellipse.call(this,x,y,radius(rx),radius(ry),a,start,end,+!!ccw)}
            roundRect(x,y,w,h,r=0){host.path_roundRect.call(this,x,y,w,h,...cornerRadii(r))}
          }
          for(const method of ['closePath','moveTo','lineTo','quadraticCurveTo','bezierCurveTo','rect'])
            Path2D.prototype[method]=host['path_'+method];
          class CanvasGradient {
            addColorStop(offset,color) {
              offset=+offset;
              if (!(offset>=0 && offset<=1)) throw new DOMException('Invalid offset','IndexSizeError');
              if (!host.stop.call(this,offset,String(color))) throw new DOMException('Invalid color','SyntaxError');
            }
          }
          class CanvasPattern {
            setTransform(transform={}) {
              if(transform===null||typeof transform!=='object')throw new TypeError('Expected a transform matrix');
              const number=(key,alias,fallback)=>{
                let value=transform[key];
                if(value===undefined)value=transform[alias];
                if(value===undefined)return fallback;
                const result=Number(value);
                if(!Number.isFinite(result))throw new TypeError('CanvasPattern transform must be finite');
                return result;
              };
              host.patternTransform.call(this,
                number('a','m11',1),number('b','m12',0),number('c','m21',0),
                number('d','m22',1),number('e','m41',0),number('f','m42',0));
            }
          }
          function pixelSize(w,h,maxPixels=1048576) {
            if (!w || !h) throw new DOMException('Empty image','IndexSizeError');
            if (w>2048 || h>2048 || w*h>maxPixels) throw new RangeError('Canvas pixel budget exceeded');
          }
          const pixelBuffers=new WeakSet(),livePixels=[];
          let pixelBytes=0;
          function chargePixels(data){
            const buffer=data.buffer;
            if(pixelBuffers.has(buffer))return;
            const size=buffer.byteLength;
            if(livePixels.length>=4096||pixelBytes+size>33554432){
              let keep=0;
              for(const entry of livePixels){
                if(entry.ref.deref()===undefined)pixelBytes-=entry.size;
                else livePixels[keep++]=entry;
              }
              livePixels.length=keep;
              if(keep>=4096||pixelBytes+size>33554432)throw new RangeError('Page pixel budget exceeded');
            }
            livePixels.push({ref:new WeakRef(buffer),size});
            pixelBuffers.add(buffer);pixelBytes+=size;
          }
          function canvasGamut(options,fallback='srgb'){
            const value=options?.colorSpace??fallback;
            if(value!=='srgb'&&value!=='display-p3')throw new TypeError('Unsupported canvas color space');
            return value;
          }
          class ImageData {
            constructor(w,h,rows,options) {
              let data;
              if(w instanceof Uint8ClampedArray){
                data=w; w=h>>>0;
                if(typeof rows==='object'){options=rows;rows=undefined}
                if(!data.length || data.length%4) throw new DOMException('Invalid length','InvalidStateError');
                h=rows===undefined ? data.length/(4*w) : rows>>>0;
                if(!Number.isInteger(h) || w*h*4!==data.length) throw new DOMException('Invalid size','IndexSizeError');
              } else { w=w>>>0; h=h>>>0; options=rows; }
              pixelSize(w,h);
              data??=new Uint8ClampedArray(w*h*4);
              chargePixels(data);
              Object.defineProperties(this,{width:{value:w},height:{value:h},colorSpace:{value:canvasGamut(options)},data:{value:data}});
            }
          }
          const readHints=new WeakMap();
          class CanvasRenderingContext2D {
            constructor(canvas,options) {
              Object.defineProperty(this, 'canvas', { value: canvas });
              readHints.set(this,{colorSpace:canvasGamut(options),willReadFrequently:!!options?.willReadFrequently});
            }
            getContextAttributes(){
              return {alpha:true,desynchronized:false,...readHints.get(this)};
            }
            setLineDash(values) { host.setDash.call(this,...values); }
            setTransform(a,b,c,d,e,f) {
              if (arguments.length<=1) {
                if (a!=null && typeof a!=='object') throw new TypeError('Expected a transform matrix');
                const m=a??{};
                host.canvas_setTransform.call(this,m.a??m.m11??1,m.b??m.m12??0,m.c??m.m21??0,
                  m.d??m.m22??1,m.e??m.m41??0,m.f??m.m42??0);
              } else {
                if (arguments.length<6) throw new TypeError('Expected six transform coordinates');
                host.canvas_setTransform.call(this,a,b,c,d,e,f);
              }
            }
            fill(path,rule) {
              if(path instanceof Path2D)host.usePath.call(this,path,'fill',winding(rule),0,0);
              else host.canvas_fill.call(this,+winding(path));
            }
            clip(path,rule) {
              if(path instanceof Path2D)host.usePath.call(this,path,'clip',winding(rule),0,0);
              else host.canvas_clip.call(this,+winding(path));
            }
            stroke(path) {
              if(path===undefined)host.canvas_stroke.call(this);
              else host.usePath.call(this,path,'stroke',false,0,0);
            }
            isPointInPath(x,y,rule,fillRule) {
              if(x instanceof Path2D)return host.usePath.call(this,x,'hit',winding(fillRule),+y,+rule);
              return host.contains.call(this,+x,+y,winding(rule));
            }
            isPointInStroke(x,y,last) {
              if(x instanceof Path2D)return host.usePath.call(this,x,'edge',false,+y,+last);
              return host.containsStroke.call(this,+x,+y);
            }
            arc(x,y,r,start,end,ccw) { host.canvas_arc.call(this,x,y,radius(r),start,end,+!!ccw); }
            arcTo(x1,y1,x2,y2,r) { host.canvas_arcTo.call(this,x1,y1,x2,y2,radius(r)); }
            ellipse(x,y,rx,ry,a,start,end,ccw) { host.canvas_ellipse.call(this,x,y,radius(rx),radius(ry),a,start,end,+!!ccw); }
            roundRect(x,y,w,h,r=0) { host.canvas_roundRect.call(this,x,y,w,h,...cornerRadii(r)); }
            createLinearGradient(x,y,x1,y1) { return host.gradient.call(this,new CanvasGradient(),+x,+y,+x1,+y1); }
            createRadialGradient(x,y,r,x1,y1,r1) { return host.gradient.call(this,new CanvasGradient(),+x,+y,radius(r),+x1,+y1,radius(r1)); }
            createPattern(image,repetition='repeat') {
              const modes={repeat:0,'repeat-x':1,'repeat-y':2,'no-repeat':3};
              if (!(image instanceof HTMLImageElement||image instanceof HTMLCanvasElement||image instanceof OffscreenCanvas||
                   image instanceof ImageBitmap||image instanceof VideoFrame)) throw new TypeError('Expected an image or canvas');
              repetition=String(repetition??'')||'repeat';
              if (!Object.hasOwn(modes,repetition)) throw new DOMException('Invalid pattern repetition','SyntaxError');
              if(image instanceof HTMLCanvasElement)host.prepareCanvas(idOf(image));
              return host.pattern.call(this,image,modes[repetition],new CanvasPattern())??null;
            }
            createConicGradient(startAngle,x,y) { return host.gradient.call(this,new CanvasGradient(),+startAngle,+x,+y); }
            measureText(text) { return host.measure.call(this,String(text)); }
            fillText(text,x,y,w) {
              if(w===undefined) host.paintText.call(this,false,String(text),+x,+y);
              else host.paintText.call(this,false,String(text),+x,+y,+w);
            }
            strokeText(text,x,y,w) {
              if(w===undefined) host.paintText.call(this,true,String(text),+x,+y);
              else host.paintText.call(this,true,String(text),+x,+y,+w);
            }
            createImageData(w,h,options) {
              return w instanceof ImageData ? new ImageData(w.width,w.height,w) :
                new ImageData(Math.abs(w|0),Math.abs(h|0),{colorSpace:canvasGamut(options,readHints.get(this).colorSpace)});
            }
            getImageData(x,y,w,h,options) {
              x|=0; y|=0; w|=0; h|=0;
              if(w<0){x+=w;w=-w;} if(h<0){y+=h;h=-h;}
              pixelSize(w,h,1048576);
              const result=new ImageData(w,h,{colorSpace:canvasGamut(options,readHints.get(this).colorSpace)});
              const bytesPerRow=w*4,rowsPerChunk=Math.max(1,Math.floor(6291456/bytesPerRow));
              for(let row=0;row<h;row+=rowsPerChunk){
                const rows=Math.min(rowsPerChunk,h-row),encoded=host.readPixels.call(this,x,y+row,w,rows,result.colorSpace==='display-p3');
                if (!encoded) throw new DOMException('Unsupported canvas readback operation or budget exceeded','NotSupportedError');
                result.data.set(Uint8Array.fromBase64(encoded),row*bytesPerRow);
              }
              return result;
            }
            putImageData(image,x,y,sx,sy,w,h) {
              if (!(image instanceof ImageData)) throw new TypeError('Expected ImageData');
              if (arguments.length===3) {sx=sy=0;w=image.width;h=image.height;}
              else if (arguments.length<7) throw new TypeError('Missing image coordinates');
              sx|=0; sy|=0; w|=0; h|=0;
              if(w<0){sx+=w;w=-w;} if(h<0){sy+=h;h=-h;}
              const right=Math.min(image.width,sx+w), bottom=Math.min(image.height,sy+h);
              sx=Math.max(0,sx); sy=Math.max(0,sy);
              if (right>sx && bottom>sy) host.putPixels.call(this,x|0,y|0,image.width,image.height,sx,sy,right-sx,bottom-sy,
                byteView(image.data).toBase64(),image.colorSpace==='display-p3');
            }
          }
          for (const method of ['save','restore','reset','translate','scale','rotate','transform','resetTransform','beginPath',
            'closePath','moveTo','lineTo','quadraticCurveTo','bezierCurveTo','rect','strokeRect'])
            CanvasRenderingContext2D.prototype[method]=host['canvas_'+method];
          Object.assign(CanvasRenderingContext2D.prototype, {
            fillRect:host.fillRect, clearRect:host.clearRect, drawImage:host.image,
            getTransform:host.getTransform, getLineDash:host.getLineDash
          });
          Object.defineProperty(CanvasRenderingContext2D.prototype,'globalAlpha',{
            enumerable:true,configurable:true,
            get(){return host.canvasStyle.call(this,'globalAlpha');},
            set:host.setGlobalAlpha
          });
          for (const key of ['fillStyle','strokeStyle','lineWidth','lineCap','lineJoin','miterLimit','lineDashOffset',
            'globalCompositeOperation','font','textAlign','textBaseline','letterSpacing','wordSpacing','fontKerning',
            'imageSmoothingEnabled','filter','shadowBlur','shadowColor','shadowOffsetX','shadowOffsetY']) {
            Object.defineProperty(CanvasRenderingContext2D.prototype,key,{
              enumerable:true,configurable:true,
              get(){return host.canvasStyle.call(this,key);},
              set(value){
                if (key==='lineWidth'||key==='miterLimit'||key==='lineDashOffset'||
                    key==='shadowBlur'||key==='shadowOffsetX'||key==='shadowOffsetY') value=+value;
                else if (key==='imageSmoothingEnabled') value=!!value;
                else if (!((key==='fillStyle'||key==='strokeStyle') && (value instanceof CanvasGradient || value instanceof CanvasPattern))) value=String(value);
                host.canvasStyle.call(this,key,value);
              }
            });
          }
        """ + BitmapBindings;
}
