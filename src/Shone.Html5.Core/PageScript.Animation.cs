namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    private readonly Dictionary<int,(float Alpha,float X,float Y)> _webEffects = [];

    internal void WebEffect(int id, float alpha, float x, float y)
    {
        if (!_dom.IsElement(id)) return;
        if (float.IsNaN(alpha) && float.IsNaN(x))
        {
            if (!_webEffects.Remove(id)) return;
        }
        else
        {
            if (_webEffects.Count >= 1024 && !_webEffects.ContainsKey(id)) throw new InvalidOperationException("Animation budget exceeded.");
            if (_webEffects.TryGetValue(id,out var old) && old.Equals((alpha,x,y))) return;
            _webEffects[id] = (alpha,x,y);
        }
        if (_dom.ComposedConnected(id)) _style.Add(id);
    }

    private BoxStyle ApplyWebEffect(int id, BoxStyle style)
    {
        if (_webEffects.Count==0 || !_webEffects.TryGetValue(id,out var value)) return style;
        return style with
        {
            Opacity = float.IsFinite(value.Alpha) ? Math.Clamp(value.Alpha,0,1) : style.Opacity,
            TranslateX = float.IsFinite(value.X) ? Math.Clamp(value.X,-1000000,1000000) : style.TranslateX,
            TranslateY = float.IsFinite(value.Y) ? Math.Clamp(value.Y,-1000000,1000000) : style.TranslateY
        };
    }
}

internal sealed partial class PageScript
{
    private const string WebAnimationBindings = """
          const animations=new Set(),timeline=Object.freeze({get currentTime(){return host.now()}});
          Object.defineProperty(doc,'timeline',{value:timeline});
          doc.getAnimations=()=>Array.from(animations);
          Element.prototype.getAnimations=function(){return doc.getAnimations().filter(a=>a.effect.target===this)};
          function keyPosition(text){
            if(text===undefined)return [NaN,NaN];
            if(text==='none')return [0,0];
            const m=/^translate([XY]?)\(\s*(-?[\d.]+)(?:px)?(?:\s*,\s*(-?[\d.]+)(?:px)?)?\s*\)$/i.exec(String(text));
            if(!m||!Number.isFinite(+m[2])||!Number.isFinite(+(m[3]??0)))throw new TypeError('Expected a translation');
            return m[1].toLowerCase()==='y'?[0,+m[2]]:[+m[2],+(m[3]??0)];
          }
          class KeyframeEffect {
            constructor(target,frames,options={}){
              if(!(target instanceof Element))throw new TypeError('Expected an element');
              if(typeof options==='number')options={duration:options};
              const {duration=0,delay=0,iterations=1,direction='normal',fill='none',easing='linear'}=options;
              if(!Number.isFinite(+duration)||+duration<0||!Number.isFinite(+delay)||!(+iterations>=0)||
                 !['normal','reverse','alternate','alternate-reverse'].includes(direction)||
                 !['none','auto','forwards','backwards','both'].includes(fill)||!['linear','ease','ease-in','ease-out','ease-in-out','step-start','step-end'].includes(easing))
                throw new TypeError('Invalid timing');
              this.target=target;
              this._timing=Object.freeze({duration:+duration,delay:+delay,iterations:+iterations,direction,fill,easing});
              if(!Array.isArray(frames)){
                const a=frames.opacity??[],b=frames.transform??[];
                const n=Math.max(a.length,b.length);
                if(n>128)throw new RangeError('Too many frames');
                frames=Array.from({length:n},(_,i)=>({opacity:a[i],transform:b[i]}));
              }
              if(frames.length<2||frames.length>128)throw new TypeError('Expected 2 to 128 keyframes');
              let previous=0;
              this._frames=frames.map((f,i)=>{
                const t=+(f.offset??i/(frames.length-1));
                if(!(t>=previous&&t<=1)||f.opacity!==undefined&&!Number.isFinite(+f.opacity))throw new TypeError('Invalid keyframe');
                previous=t;
                return [t,+f.opacity,...keyPosition(f.transform)];
              });
            this._animation=null;
            }
            getTiming(){return {...this._timing}}
            getKeyframes(){
              return this._frames.map(f=>{
                const frame={offset:f[0],composite:'auto',easing:'linear'};
                if(Number.isFinite(f[1]))frame.opacity=f[1];
                if(Number.isFinite(f[2])||Number.isFinite(f[3]))
                  frame.transform=`translate(${Number.isFinite(f[2])?f[2]:0}px, ${Number.isFinite(f[3])?f[3]:0}px)`;
                return frame;
              });
            }
            getComputedTiming(){
              const timing=this._timing, localTime=this._animation?.currentTime??null;
              const activeDuration=timing.duration*timing.iterations;
              const endTime=Math.max(0,timing.delay+activeDuration);
              let progress=null,currentIteration=null;
              if(localTime!==null){
                const activeTime=Math.max(0,Math.min(activeDuration,localTime-timing.delay));
                if(timing.duration===0){progress=localTime<timing.delay?0:1;currentIteration=0}
                else if(activeTime<activeDuration||activeDuration===Infinity){
                  const overall=activeTime/timing.duration;
                  currentIteration=Math.floor(overall);progress=overall-currentIteration;
                  if(activeTime===activeDuration){currentIteration=Math.max(0,currentIteration-1);progress=1}
                }else{currentIteration=Math.max(0,timing.iterations-1);progress=1}
                if((timing.direction==='reverse'||timing.direction==='alternate'&&currentIteration%2===1||
                    timing.direction==='alternate-reverse'&&currentIteration%2===0)&&progress!==null)progress=1-progress;
              }
              return {...timing,activeDuration,endTime,localTime,progress,currentIteration};
            }
            _sample(ms,output){
              const {duration,delay,iterations,direction,fill,easing}=this._timing;
              const end=duration===0?0:duration*iterations;
              if(ms===null||ms<delay&&!['both','backwards'].includes(fill)||ms>=delay+end&&!['both','forwards'].includes(fill))return null;
              const cycle=duration?Math.max(0,Math.min(iterations,(ms-delay)/duration)):1;
              let i=Math.floor(cycle),t=cycle-i;
              if(ms>=delay+end&&t===0){i--;t=1}
              if((direction==='reverse'||direction==='alternate-reverse')!== (direction.startsWith('alternate')&&i%2===1))t=1-t;
              if(easing!=='linear')t=host.ease(easing,t);
              const frames=this._frames;
              let j=1;
              while(j<frames.length-1&&frames[j][0]<t)j++;
              const a=frames[j-1],b=frames[j],p=b[0]===a[0]?1:Math.min(1,Math.max(0,(t-a[0])/(b[0]-a[0])));
              for(let k=0;k<3;k++)output[k]=a[k+1]+(b[k+1]-a[k+1])*p;
              return output;
            }
          }
          function composite(target){
            let alpha=NaN,x=NaN,y=NaN;
            for(const a of animations)if(a.effect.target===target&&a._sample){
              if(Number.isFinite(a._sample[0]))alpha=a._sample[0];
              if(Number.isFinite(a._sample[1])){x=a._sample[1];y=a._sample[2]}
            }
            host.webEffect(idOf(target),alpha,x,y);
          }
          class Animation extends EventTarget {
            constructor(effect,clock=timeline){
              super();
              if(!(effect instanceof KeyframeEffect)||clock!==timeline)throw new TypeError('Unsupported animation');
              this.effect=effect;effect._animation=this;this.timeline=clock;this.playState='idle';this._time=null;this._rate=1;
              this._values=[NaN,NaN,NaN];
              this._tick=()=>{this._frame=null;this._update()};
              this._promise();
            }
            _promise(){
              this.finished=new Promise((resolve,reject)=>{this._resolve=resolve;this._reject=reject});
              this.finished.catch(()=>{});
            }
            get _end(){const o=this.effect._timing;return Math.max(0,o.delay+(o.duration?o.duration*o.iterations:0))}
            get currentTime(){return this.playState==='running'?this._time+(host.now()-this._origin)*this._rate:this._time}
            set currentTime(v){
              if(!Number.isFinite(+v))throw new TypeError('Invalid time');
              this._time=+v;this._origin=host.now();
              if(this.playState!=='running')this.playState='paused';
              this._update();
            }
            get playbackRate(){return this._rate}
            set playbackRate(v){
              if(!Number.isFinite(+v))throw new TypeError('Invalid rate');
              this._time=this.currentTime;this._origin=host.now();this._rate=+v;
              if(this.playState==='running')this._update();
            }
            updatePlaybackRate(v){this.playbackRate=v}
            _update(){
              if(!animations.has(this)&&animations.size>=256)throw new RangeError('Animation limit');
              animations.add(this);
              const time=this.currentTime;
              if(this.playState==='running'&&((this._rate>0&&time>=this._end)||(this._rate<0&&time<=0))){this.finish();return}
              this._sample=this.effect._sample(time,this._values);
              composite(this.effect.target);
              if(this.playState==='running'&&this._rate&&this._frame==null)this._frame=requestAnimationFrame(this._tick);
            }
            play(){
              if(this.playState==='running')return;
              if(this.playState==='finished')this._promise();
              if(this._time==null||this._rate>0&&this._time>=this._end||this._rate<0&&this._time<=0)
                this._time=this._rate<0?this._end:0;
              this.playState='running';this._origin=host.now();this._update();
            }
            pause(){
              this._time=this.currentTime??0;this.playState='paused';
              if(this._frame!=null)cancelAnimationFrame(this._frame);
              this._frame=null;this._update();
            }
            reverse(){this.playbackRate=-this._rate;this.play()}
            finish(){
              if(!this._rate||this._rate>0&&!Number.isFinite(this._end))throw new DOMException('Cannot finish','InvalidStateError');
              if(this.playState==='finished')return;
              this._time=this._rate<0?0:this._end;this.playState='finished';
              if(this._frame!=null)cancelAnimationFrame(this._frame);
              this._frame=null;this._update();
              if(!this._sample)animations.delete(this);
              this._resolve(this);this.dispatchEvent(new Event('finish'));
            }
            cancel(){
              if(this.playState==='idle')return;
              if(this._frame!=null)cancelAnimationFrame(this._frame);
              this._frame=null;this._time=null;this.playState='idle';this._sample=null;
              animations.delete(this);composite(this.effect.target);
              this._reject(new DOMException('Animation canceled','AbortError'));this._promise();
              this.dispatchEvent(new Event('cancel'));
            }
          }
          Element.prototype.animate=function(frames,options){
            const a=new Animation(new KeyframeEffect(this,frames,options));a.play();return a;
          };
          Object.assign(globalThis,{Animation,KeyframeEffect});
        """;
}
