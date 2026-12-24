namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    private readonly Dictionary<int,(float Alpha,float Underlying,CssTransform? From,CssTransform? To,float Amount)> _webEffects = [];
    private readonly Dictionary<string,CssTransform> _webMatrices = new(StringComparer.Ordinal);

    internal bool ValidTransform(string text)
    {
        if (text.Length is 0 or > 512) return false;
        if (_webMatrices.ContainsKey(text)) return true;
        if (!CssCascade.ParseTransform(text.Trim().ToLowerInvariant(), out var transform)) return false;
        if (_webMatrices.Count >= 1024) _webMatrices.Clear();
        _webMatrices[text] = transform;
        return true;
    }

    internal void WebEffect(int id, float alpha, string from, string to, float amount, float underlying)
    {
        if (!_dom.IsElement(id)) return;
        if (float.IsNaN(alpha) && from.Length == 0 && to.Length == 0)
        {
            if (!_webEffects.Remove(id)) return;
        }
        else
        {
            if (_webEffects.Count >= 1024 && !_webEffects.ContainsKey(id)) throw new InvalidOperationException("Animation budget exceeded.");
            CssTransform? start = ValidTransform(from) ? _webMatrices[from] : null;
            CssTransform? end = ValidTransform(to) ? _webMatrices[to] : null;
            if (!float.IsFinite(amount) || !float.IsFinite(underlying)) return;
            if (_webEffects.TryGetValue(id,out var old) && old.Equals((alpha,underlying,start,end,amount))) return;
            _webEffects[id] = (alpha,underlying,start,end,amount);
        }
        if (_dom.ComposedConnected(id)) _style.Add(id);
    }

    private BoxStyle ApplyWebEffect(int id, BoxStyle style)
    {
        if (_webEffects.Count==0 || !_webEffects.TryGetValue(id,out var value)) return style;
        bool transform = !style.ImportantTransform && (value.From.HasValue || value.To.HasValue);
        return style with
        {
            Opacity = !style.ImportantOpacity && float.IsFinite(value.Alpha) ?
                Math.Clamp(value.Alpha + value.Underlying * style.Opacity,0,1) : style.Opacity,
            HasTransform = style.HasTransform || transform,
            Transform = transform ? CssTransform.Interpolate(value.From ?? style.Transform, value.To ?? style.Transform, value.Amount) : style.Transform
        };
    }
}

internal sealed partial class PageScript
{
    private const string WebAnimationBindings = """
          const animations=new Set(),timeline=Object.freeze({get currentTime(){return host.now()}});
          Object.defineProperty(doc,'timeline',{value:timeline});
          const cssPlayback=new Map();
          doc.getAnimations=()=>{
            const active=new Set(),list=[];
            for(const row of host.cssAnimations()){
              const serial=row[0];
              let item=cssPlayback.get(serial);
              if(!item){item=new CSSAnimation(row);cssPlayback.set(serial,item)}
              item._row=row;active.add(serial);list.push(item);
            }
            for(const [serial,item] of cssPlayback)if(!active.has(serial)){
              item._row[4]='finished';cssPlayback.delete(serial);
            }
            return list.concat(Array.from(animations));
          };
          Element.prototype.getAnimations=function(options={}){
            return doc.getAnimations().filter(a=>a.effect.target===this||options.subtree&&this.contains(a.effect.target));
          };
          class CSSAnimation extends EventTarget {
            constructor(row){
              super();this._row=row;
              this.animationName=row[2];this.timeline=timeline;
              this.effect={target:node(row[1]),pseudoElement:row[11]||null,getTiming:()=>this._timing(),
                getComputedTiming:()=>timingAt(this._timing(),this.currentTime)};
            }
            _timing(){
              const row=this._row;
              return {duration:row[5],delay:row[6],iterations:row[7],fill:['none','forwards','backwards','both'][row[8]],
                direction:['normal','reverse','alternate','alternate-reverse'][row[9]],easing:row[10]};
            }
            get currentTime(){doc.getAnimations();return this._row[3]}
            get playState(){doc.getAnimations();return this._row[4]}
          }
          function timingAt(timing,localTime){
            const {duration,iterations,delay,fill,direction,easing}=timing;
            const activeDuration=duration===0?0:duration*iterations;
            const endTime=Math.max(0,delay+activeDuration);
            const after=localTime>=endTime;
            let progress=null,currentIteration=null;
            if(localTime!==null&&(localTime>=delay||fill==='both'||fill==='backwards')&&(!after||fill==='both'||fill==='forwards')){
              const whole=after?iterations:duration?Math.max(0,(localTime-delay)/duration):0;
              currentIteration=Number.isFinite(whole)?Math.floor(whole):0;
              progress=Number.isFinite(whole)?whole-currentIteration:1;
              if(after&&iterations>0&&progress===0){currentIteration--;progress=1}
              if((direction==='reverse'||direction==='alternate-reverse')!==(direction.startsWith('alternate')&&currentIteration%2===1))progress=1-progress;
              if(easing!=='linear')progress=host.ease(easing,progress);
            }
            return {...timing,activeDuration,endTime,localTime,progress,currentIteration};
          }
          function keyPosition(text){
            if(text===undefined)return '';
            const value=String(text);
            if(!host.validTransform(value))throw new TypeError('Invalid transform');
            return value;
          }
          class KeyframeEffect {
            constructor(target,frames,options={}){
              if(!(target instanceof Element))throw new TypeError('Expected an element');
              if(typeof options==='number')options={duration:options};
              const {duration=0,delay=0,iterations=1,direction='normal',fill='none',easing='linear'}=options;
              if(!Number.isFinite(+duration)||+duration<0||!Number.isFinite(+delay)||!(+iterations>=0)||
                 !['normal','reverse','alternate','alternate-reverse'].includes(direction)||
                 !['none','auto','forwards','backwards','both'].includes(fill)||!host.validEase(String(easing)))
                throw new TypeError('Invalid timing');
              this.target=target;
              this._timing=Object.freeze({duration:+duration,delay:+delay,iterations:+iterations,direction,fill,easing});
              if(!Array.isArray(frames)){
                const list=value=>value===undefined?[]:Array.isArray(value)?value:[value];
                const entries=new Map();
                for(const key of ['opacity','transform']){
                  const values=list(frames[key]);
                  if(values.length>128)throw new RangeError('Too many frames');
                  values.forEach((value,i)=>{
                    const t=values.length===1?1:i/(values.length-1);
                    if(!entries.has(t))entries.set(t,{});
                    entries.get(t)[key]=value;
                  });
                }
                const offsets=list(frames.offset),easings=list(frames.easing);
                frames=Array.from(entries.keys()).sort((a,b)=>a-b).map((t,i)=>({
                  ...entries.get(t),offset:offsets.length?offsets[i]:t,easing:easings[i%easings.length]
                }));
              }
              if(frames.length>128)throw new TypeError('Expected at most 128 keyframes');
              let previous=0;
              const offsets=frames.map(f=>f.offset==null?null:+f.offset);
              if(offsets.length>1)offsets[0]??=0;
              if(offsets.length)offsets[offsets.length-1]??=1;
              for(let start=0,i=1;i<offsets.length;i++){
                if(offsets[i]===null)continue;
                for(let k=start+1;k<i;k++)offsets[k]=offsets[start]+(offsets[i]-offsets[start])*(k-start)/(i-start);
                start=i;
              }
              this._frames=frames.map((f,i)=>{
                const t=offsets[i],curve=String(f.easing??'linear');
                if(!host.validEase(curve))throw new TypeError('Invalid easing');
                if(!(t>=previous&&t<=1)||f.opacity!==undefined&&!Number.isFinite(+f.opacity))throw new TypeError('Invalid keyframe');
                previous=t;
                return [t,+f.opacity,keyPosition(f.transform),curve,f.offset??null];
              });
              this._animation=null;
            }
            getTiming(){return {...this._timing}}
            getKeyframes(){
              return this._frames.map(f=>{
                const frame={offset:f[4],computedOffset:f[0],composite:'auto',easing:f[3]};
                if(Number.isFinite(f[1]))frame.opacity=f[1];
                if(f[2])frame.transform=f[2];
                return frame;
              });
            }
            getComputedTiming(){return timingAt(this._timing,this._animation?.currentTime??null)}
            _sample(ms,output){
              const t=timingAt(this._timing,ms).progress;
              if(t===null)return null;
              for(let k=1;k<=2;k++){
                let from=null,to=null;
                for(const frame of this._frames){
                  if(k===1?!Number.isFinite(frame[k]):!frame[k])continue;
                  if(frame[0]<=t)from=frame;
                  else{to=frame;break}
                }
                const start=from?.[0]??0,end=to?.[0]??1;
                let p=end===start?0:(t-start)/(end-start);
                if(from&&from[3]!=='linear')p=host.ease(from[3],p);
                if(k===1){
                  output[0]=from||to?(from?.[1]??0)*(1-p)+(to?.[1]??0)*p:NaN;
                  output[4]=from?(to?0:p):1-p;
                }
                else{output[1]=from?.[2]??'';output[2]=to?.[2]??'';output[3]=p}
              }
              return output;
            }
          }
          function composite(target){
            let alpha=NaN,underlying=1,from='',to='',p=0;
            for(const a of animations)if(a.effect.target===target&&a._sample){
              if(Number.isFinite(a._sample[0])){
                alpha=a._sample[0]+(Number.isFinite(alpha)?alpha*a._sample[4]:0);
                underlying*=a._sample[4];
              }
              if(a._sample[1]||a._sample[2]){from=a._sample[1];to=a._sample[2];p=a._sample[3]}
            }
            host.webEffect(idOf(target),alpha,from,to,p,underlying);
          }
          class Animation extends EventTarget {
            constructor(effect,clock=timeline){
              super();
              if(!(effect instanceof KeyframeEffect)||clock!==timeline)throw new TypeError('Unsupported animation');
              this.effect=effect;effect._animation=this;this.timeline=clock;this.playState='idle';this._time=null;this._rate=1;
              this._values=[NaN,'','',0,1];
              this.ready=Promise.resolve(this);this.pending=false;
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
              if(this.playState==='finished')this._promise();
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
              if(this._rate<0&&!Number.isFinite(this._end)&&(this._time===null||this._time<=0))
                throw new DOMException('Cannot rewind an infinite animation','InvalidStateError');
              if(this.playState==='finished')this._promise();
              if(this._time==null||this._rate>0&&this._time>=this._end||this._rate<0&&this._time<=0)
                this._time=this._rate<0?this._end:0;
              this.playState='running';this._origin=host.now();this._update();
            }
            pause(){
              if(this.playState==='finished')this._promise();
              this._time=this.currentTime??0;this.playState='paused';
              if(this._frame!=null)cancelAnimationFrame(this._frame);
              this._frame=null;this._update();
            }
            reverse(){
              if(this._rate>0&&!Number.isFinite(this._end)&&(this.currentTime===null||this.currentTime<=0))
                throw new DOMException('Cannot rewind an infinite animation','InvalidStateError');
              this.playbackRate=-this._rate;this.play()
            }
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
          Object.assign(globalThis,{Animation,CSSAnimation,KeyframeEffect});
        """;
}
