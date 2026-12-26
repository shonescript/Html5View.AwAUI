using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    private JsFunction? _resizeStep, _sampleIntersections, _intersectionTask, _sampleProgress;
    private LayoutTree? _sampling;
    private const int MaxResizeDeliveriesPerFrame = 16;
    private bool _resizePending;
    private long _resizedAt = -1, _intersectedAt = -1;

    private void BindLayoutObservers(JsEngine engine)
    {
        engine.SetFunction<JsValue>("__page_watchProgress", callback =>
        {
            _sampleProgress = callback.IsFunction ? JsFunction.FromValue(engine, callback) : null;
        });
        engine.SetFunction<JsValue, JsValue, JsValue>("__page_watchLayout", (resize, intersection) =>
        {
            _resizedAt = _intersectedAt = -1;
            _resizeStep = resize.IsFunction ? JsFunction.FromValue(engine, resize) : null;
            if (_resizeStep == null) _resizePending = false;
            _sampleIntersections = intersection.IsFunction ? JsFunction.FromValue(engine, intersection) : null;
            if (_resizeStep != null || _sampleIntersections != null) _requestFrame?.Invoke();
            return default;
        });
        engine.SetFunction<JsValue>("__page_intersectionTask", callback =>
        {
            _intersectionTask = JsFunction.FromValue(engine, callback);
            _requestFrame?.Invoke();
        });
        engine.SetFunction("__page_resizeSample", (ref JsCallContext c) =>
        {
            var r = _sampling!.ResizeContent(c.GetInt32(0), out var border);
            // Avoid allocating an array and iterator for each unchanged card.
            int kind = c.GetInt32(1);
            double width = kind == 1 ? border.Width : kind == 2 ? Math.Floor((double)r.Width * _mediaViewport.Dpr + .5) : r.Width;
            double height = kind == 1 ? border.Height : kind == 2 ? Math.Floor((double)r.Height * _mediaViewport.Dpr + .5) : r.Height;
            if (c.GetNumber(2) == width && c.GetNumber(3) == height) return default;
            return c.CreateArray([r.X, r.Y, r.Width, r.Height, border.Width, border.Height]);
        });
        engine.SetFunction("__page_intersectionSample", (ref JsCallContext c) =>
        {
            Span<float> margins = stackalloc float[16];
            if (c.ArgumentCount == 5) margins.Clear();
            else for (int i = 0; i < margins.Length; i++) margins[i] = (float)c.GetNumber(i + 5);
            bool intersects = _sampling!.Intersection(c.GetInt32(0), c.GetInt32(1), margins, out var t, out var b, out var v);
            // Threshold intervals are left-closed. An edge contact also
            // changes isIntersecting, even when both ratios are zero.
            if (c.GetInt32(2) == (intersects ? 1 : 0))
            {
                double area = (double)t.Width * t.Height;
                double ratio = area > 0 ? Math.Min(1, (double)v.Width * v.Height / area) : intersects ? 1 : 0;
                if (ratio >= c.GetNumber(3) && ratio < c.GetNumber(4)) return default;
            }
            return c.CreateArray([intersects, t.X, t.Y, t.Width, t.Height, b.X, b.Y, b.Width, b.Height, v.X, v.Y, v.Width, v.Height]);
        });
    }

    internal void AfterLayout(LayoutTree tree)
    {
        _resizePending = false;
        // A running timer or paint-only frame does not by itself change an
        // observation. Registrations always invalidate the saved revisions.
        if ((_resizeStep == null || _resizedAt == tree.VisibilityRevision) &&
            (_sampleIntersections == null || _intersectedAt == tree.VisibilityRevision) &&
            _sampleProgress == null &&
            (_painters.Count == 0 || tree.BackgroundOwners.Count == 0 && _paintCache == null)) return;
        var engine = Enter();
        _sampling = tree;
        try
        {
            for (int pass = 0; _resizeStep != null && _resizedAt != tree.VisibilityRevision; pass++)
            {
                // Each batch gets a real Jaunt checkpoint before the next layout.
                // The final probe detects overflow without running another callback.
                _operation = "ResizeObserver";
                _operationId = pass;
                _resizedAt = tree.VisibilityRevision;
                bool probe = pass == MaxResizeDeliveriesPerFrame;
                bool changed = engine.Invoke(_resizeStep, probe).AsBoolean();
                Checkpoint(engine);
                if (!changed) break;
                if (probe)
                {
                    // A frame requested during layout is normally coalesced
                    // into the current commit. Keep overflow work observable
                    // until the next layout pass or the last disconnect.
                    _resizePending = true;
                    _resizedAt = -1;
                    _requestFrame?.Invoke();
                    OnError?.Invoke("ResizeObserver", new InvalidOperationException("ResizeObserver loop completed with undelivered notifications."));
                    break;
                }
                tree.Ensure();
            }
            if (_sampleProgress != null)
            {
                engine.Invoke(_sampleProgress);
                Checkpoint(engine);
                tree.Ensure();
            }
            if (_sampleIntersections != null && _intersectedAt != tree.VisibilityRevision)
            {
                _operation = "IntersectionObserver";
                _operationId = 0;
                _intersectedAt = tree.VisibilityRevision;
                engine.Invoke(_sampleIntersections, _now);
                Checkpoint(engine);
            }
            if (_painters.Count != 0) UpdatePaintTiles(engine, tree);
            ReportErrors();
        }
        finally { _sampling = null; Exit(engine); }
    }

    private void DeliverIntersections(JsEngine engine)
    {
        if (_intersectionTask == null) return;
        var deliver = _intersectionTask;
        _intersectionTask = null;
        engine.Invoke(deliver);
        Checkpoint(engine);
    }

    private const string LayoutObserverBindings = """
          const resizeObservers=new Set(), intersectionObservers=new Set(), layoutState=new WeakMap();
          let layoutTargets=0, pendingIntersections=new Set();
          function newObserver(observer,callback){
            if(typeof callback!=='function')throw new TypeError('Expected an observer callback');
            const state={observer,callback,targets:new Map(),entries:[]};
            layoutState.set(observer,state);
            return state;
          }
          function watchLayout(){
            host.watchLayout(resizeObservers.size?resizeStep:null,intersectionObservers.size?sampleIntersections:null);
          }
          function observeBox(group,observer,target,box){
            if(!(target instanceof Element))throw new TypeError('Expected an element');
            const state=layoutState.get(observer), old=state.targets.get(target);
            if(old && old.box===box)return;
            if(!old && layoutTargets>=2048)throw new RangeError('Layout observer target limit exceeded');
            const kind=box==='border-box'?1:box==='device-pixel-content-box'?2:0;
            state.targets.set(target,{id:idOf(target),box,kind,width:0,height:0,hit:-1,low:0,high:2});
            if(!old)layoutTargets++;
            group.add(state);
            watchLayout();
          }
          function unobserveBox(group,observer,target){
            const state=layoutState.get(observer);
            if(arguments.length===2){layoutTargets-=state.targets.size;state.targets.clear()}
            else if(!(target instanceof Element))throw new TypeError('Expected an element');
            else if(state.targets.delete(target))layoutTargets--;
            if(!state.targets.size && group.delete(state))watchLayout();
          }
          function observerRect(x,y,width,height){return {x,y,width,height,left:x,top:y,right:x+width,bottom:y+height}}
          function callObserver(state,entries){
            try{state.callback.call(state.observer,entries,state.observer)}catch(error){host.report(error)}
          }
          class ResizeObserver {
            constructor(callback){newObserver(this,callback)}
            observe(target,{box='content-box'}={}){
              if(box!=='content-box'&&box!=='border-box'&&box!=='device-pixel-content-box')throw new TypeError('Invalid observed box');
              observeBox(resizeObservers,this,target,box);
            }
            unobserve(target){unobserveBox(resizeObservers,this,target)}
            disconnect(){unobserveBox(resizeObservers,this)}
          }
          function resizeStep(probe){
            const changed=[], dpr=host.mediaDpr();
            for(const state of resizeObservers){
              const entries=[];
              for(const [target,t] of state.targets){
                const sample=host.resizeSample(t.id,t.kind,t.width,t.height);
                if(!sample)continue;
                const [x,y,w,h,bw,bh]=sample;
                const dw=Math.round(w*dpr),dh=Math.round(h*dpr);
                const width=t.box==='border-box'?bw:t.box==='content-box'?w:dw;
                const height=t.box==='border-box'?bh:t.box==='content-box'?h:dh;
                if(width===t.width && height===t.height)continue;
                if(probe)return true;
                t.width=width;t.height=height;
                entries.push({target,contentRect:observerRect(x,y,w,h),contentBoxSize:[{inlineSize:w,blockSize:h}],
                  borderBoxSize:[{inlineSize:bw,blockSize:bh}],devicePixelContentBoxSize:[{inlineSize:dw,blockSize:dh}]});
              }
              if(entries.length)changed.push({state,entries});
            }
            for(const {state,entries} of changed){
              const active=entries.filter(e=>state.targets.has(e.target));
              if(active.length)callObserver(state,active);
            }
            return changed.length!==0;
          }
          function parseRootMargin(value){
            const text=String(value);
            if(text.length>256)throw new SyntaxError('Invalid rootMargin');
            const parts=text.trim().split(/\s+/);
            if(parts.length>4)throw new SyntaxError('Invalid rootMargin');
            const sides=[parts[0],parts[1]??parts[0],parts[2]??parts[0],parts[3]??parts[1]??parts[0]];
            const margins=[0,0,0,0,0,0,0,0];
            for(let i=0;i<4;i++){
              const m=/^([+-]?(?:\d+(?:\.\d+)?|\.\d+))(px|%)$/i.exec(sides[i]);
              if(!m||Math.abs(+m[1])>1000000)throw new SyntaxError('Expected a rootMargin in px or %');
              margins[m[2]==='%'?i+4:i]=+m[1];
            }
            return {margins,value:sides.join(' ')};
          }
          class IntersectionObserver {
            constructor(callback,{root=null,threshold=0,rootMargin='0px',scrollMargin='0px'}={}){
              if(root!==null&&root!==doc&&!(root instanceof Element))throw new TypeError('Invalid intersection root');
              const state=newObserver(this,callback), thresholds=[];
              const sequence=threshold!=null&&typeof threshold==='object'&&threshold[Symbol.iterator]?threshold:[threshold];
              for(const value of sequence){
                const n=+value;
                if(!(n>=0&&n<=1)||thresholds.length>=128)throw new RangeError('Invalid threshold');
                thresholds.push(n);
              }
              if(!thresholds.length)thresholds.push(0);
              thresholds.sort((a,b)=>a-b);
              const parsed=parseRootMargin(rootMargin),scroll=parseRootMargin(scrollMargin);
              const margins=parsed.margins.concat(scroll.margins);
              state.thresholds=Object.freeze(thresholds);state.margins=margins.some(n=>n!==0)?margins:null;state.root=root===null?0:idOf(root);
              Object.defineProperty(this,'scrollMargin',{value:scroll.value});
              Object.defineProperties(this,{root:{value:root},thresholds:{value:thresholds},rootMargin:{value:parsed.value}});
            }
            observe(target){observeBox(intersectionObservers,this,target)}
            unobserve(target){unobserveBox(intersectionObservers,this,target)}
            disconnect(){
              unobserveBox(intersectionObservers,this);
              this.takeRecords();
            }
            takeRecords(){
              const state=layoutState.get(this), records=state.entries;
              state.entries=[];pendingIntersections.delete(state);
              return records;
            }
          }
          function deliverIntersections(){
            const pending=pendingIntersections;
            pendingIntersections=new Set();
            for(const state of pending){
              const entries=state.entries;state.entries=[];
              if(entries.length)callObserver(state,entries);
            }
          }
          function sampleIntersections(time){
            for(const state of intersectionObservers){
              for(const [target,t] of state.targets){
                const sample=state.margins?host.intersectionSample(t.id,state.root,t.hit,t.low,t.high,...state.margins)
                  :host.intersectionSample(t.id,state.root,t.hit,t.low,t.high);
                if(!sample)continue;
                const [hit,x,y,w,h,rx,ry,rw,rh,ix,iy,iw,ih]=sample;
                const ratio=w*h>0?Math.min(1,iw*ih/(w*h)):hit?1:0;
                let bucket=0;
                while(bucket<state.thresholds.length&&ratio>=state.thresholds[bucket])bucket++;
                t.low=state.thresholds[bucket-1]??0;
                t.high=state.thresholds[bucket]??2;
                t.hit=hit?1:0;
                state.entries.push({target,time,isIntersecting:hit,intersectionRatio:ratio,boundingClientRect:observerRect(x,y,w,h),
                  rootBounds:observerRect(rx,ry,rw,rh),intersectionRect:observerRect(ix,iy,iw,ih)});
                pendingIntersections.add(state);
              }
            }
            if(pendingIntersections.size)host.intersectionTask(deliverIntersections);
          }
          Object.assign(globalThis,{ResizeObserver,IntersectionObserver});
        """;
}
