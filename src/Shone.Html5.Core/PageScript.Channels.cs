using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    private PageChannels? _channels;
    private JsFunction? _channelEvent;
    private void BindChannels(JsEngine engine, PageChannels? channels)
    {
        _channels=channels;
        engine.SetFunction<JsValue>("__page_channelEvents",value=>_channelEvent=JsFunction.FromValue(engine,value));
        engine.SetFunction<int,string,int>("__page_channelStart",(id,source)=>channels?.Start(id,source)??0);
        engine.SetFunction("__page_channelCommand",(ref JsCallContext c)=>
            channels?.Command(c.GetInt32(0),c.GetString(1)!,c.GetString(2)!,c.GetNumber(3))==true);
    }
    private void DeliverChannel(int id,string type,string data,double value)
    {
        var engine=_engine!;
        engine.InvokeWithThis(_channelEvent!,_window,[id,type,data,value]);
        Checkpoint(engine);
    }

    private const string ChannelBindings = """
          const channels=new Map();
          host.channelEvents((id,type,data,value)=>{
            const channel=channels.get(id);
            if(!channel)return;
            if(type==='close'||type==='error')channels.delete(id);
            channel._event(type,data,value);
          });
          function emit(target,type,properties={}){
            target.dispatchEvent(Object.assign(new Event(type),properties));
          }
          class WebSocket extends EventTarget {
            constructor(url,protocols=[]){
              super();
              url=String(url);
              if(!/^wss?:\/\/[^\/?#@\s]+(?:[\/?][^#\s]*)?$/i.test(url)||protocols.length)
                throw new DOMException('Invalid WebSocket URL or unsupported protocol','SyntaxError');
              this.url=url;this.protocol='';this.extensions='';this._state=0;this._buffered=0;
              this._id=host.channelStart(-1,url);
              if(!this._id)throw new DOMException('WebSocket denied','SecurityError');
              channels.set(this._id,this);
            }
            get readyState(){return this._state}
            get bufferedAmount(){return this._buffered}
            send(data){
              if(!this.readyState)throw new DOMException('Connecting','InvalidStateError');
              if(this.readyState!==1)return;
              if(typeof data!=='string')throw new TypeError('Expected text');
              if(!host.channelCommand(this._id,'send',data,0))throw new DOMException('Socket buffer full','QuotaExceededError');
              this._buffered+=byteLength(data);
            }
            close(code=1000,reason=''){
              reason=String(reason);code=Number(code);
              if(code!==1000&&(!Number.isInteger(code)||code<3000||code>4999))throw new DOMException('Invalid close code','InvalidAccessError');
              if(byteLength(reason)>123)throw new DOMException('Reason too long','SyntaxError');
              if(this.readyState>=2)return;
              this._state=2;host.channelCommand(this._id,'close',reason,code);
            }
            _event(type,text,n){
              if(type==='open'){if(this.readyState===0){this._state=1;emit(this,'open')}}
              else if(type==='drain')this._buffered=Math.max(0,this._buffered-n);
              else if(type==='message'){if(this.readyState===1)emit(this,type,{data:text})}
              else{
                this._state=3;
                if(type==='error')emit(this,'error');
                emit(this,'close',{code:type==='error'?1006:n,reason:text,wasClean:type==='close'&&n===1000});
              }
            }
          }
          for(const obj of [WebSocket,WebSocket.prototype])Object.assign(obj,{CONNECTING:0,OPEN:1,CLOSING:2,CLOSED:3});
          class HTMLMediaElement extends HTMLElement {
            get src(){return this.getAttribute('src')??''}
            set src(value){this.setAttribute('src',String(value));this.load()}
            get currentSrc(){return this._source??''}
            get paused(){return this._paused!==false}
            get ended(){return !!this._ended}
            get duration(){return this._duration??NaN}
            get readyState(){return this._ready??0}
            get currentTime(){return this._time??0}
            set currentTime(seconds){
              seconds=Number(seconds);
              if(!Number.isFinite(seconds))throw new TypeError('Invalid seek');
              if(!this._id)this.load();
              seconds=Math.min(Math.max(0,seconds),Number.isFinite(this.duration)?this.duration:Infinity);
              if(this._id&&host.channelCommand(this._id,'seek','',seconds)){
                this._seeking=true;this._time=seconds;this._ended=false;emit(this,'seeking');
              }
            }
            get seeking(){return !!this._seeking}
            _reject(error){
              if(this._pending){this._pending.reject(error);this._pending=null}
            }
            load(){
              if(this._id){
                channels.delete(this._id);host.channelCommand(this._id,'release','',0);
                this._reject(new DOMException('Source changed','AbortError'));
              }
              this._paused=true;this._ready=0;this._time=0;this._ended=false;this._seeking=false;this._duration=NaN;
              this._source=this.src||this.querySelector('source')?.getAttribute('src')||'';
              this._id=host.channelStart(idOf(this),this._source);
              if(this._id){channels.set(this._id,this);emit(this,'loadstart')}
              else emit(this,'error');
            }
            play(){
              if(!this._id||this.src&&this.currentSrc!==this.src)this.load();
              if(!this._id)return Promise.reject(new DOMException('Media denied','NotAllowedError'));
              if(this._pending)return this._pending.promise;
              if(!this.paused)return Promise.resolve();
              if(!host.channelCommand(this._id,'play','',0))return Promise.reject(new DOMException('Playback unavailable','NotSupportedError'));
              this._ended=false;this._paused=false;
              const pending=this._pending={};
              pending.promise=new Promise((resolve,reject)=>{pending.resolve=resolve;pending.reject=reject});
              emit(this,'play');return pending.promise;
            }
            pause(){
              const id=idOf(this);
              if(host.svg(id)||!['audio','video'].includes(host.tag(id)))throw new TypeError('Illegal invocation');
              if(this.paused)return;
              host.channelCommand(this._id,'pause','',0);this._paused=true;
              this._reject(new DOMException('Paused','AbortError'));emit(this,'pause');
            }
            _event(type,text,n){
              if(type==='loadedmetadata'){this._duration=n;this._ready=1}
              if(type==='playing'){
                if(this.paused)return;
                this._ready=4;this._pending?.resolve();this._pending=null;
              }
              if(type==='timeupdate'){
                this._time=n;
                if(this._seeking){this._seeking=false;emit(this,'seeked')}
              }
              if(type==='ended'){this._ended=true;this._paused=true;this._reject(new DOMException('Ended','AbortError'))}
              if(type==='error'){this._id=0;this._paused=true;this._ready=0;this._reject(new DOMException('Playback failed','NotSupportedError'))}
              emit(this,type);
            }
          }
          class HTMLAudioElement extends HTMLMediaElement {}
          function Audio(source){
            const element=doc.createElement('audio');
            element.preload='auto';
            if(source!==undefined)element.setAttribute('src',String(source));
            return element;
          }
          Audio.prototype=HTMLAudioElement.prototype;
          globalThis.Audio=Audio;
          for(const name of ['preload','autoplay','loop','controls','muted']){
            Object.defineProperty(HTMLMediaElement.prototype,name,{
              configurable:true,enumerable:true,
              get(){return name==='preload'?this.getAttribute(name)??'':this.hasAttribute(name)},
              set(value){if(name==='preload')this.setAttribute(name,value);else this.toggleAttribute(name,!!value)}
            });
          }
          for(const target of [HTMLMediaElement,HTMLMediaElement.prototype])
            Object.assign(target,{HAVE_NOTHING:0,HAVE_METADATA:1,HAVE_CURRENT_DATA:2,HAVE_FUTURE_DATA:3,HAVE_ENOUGH_DATA:4});
          class HTMLVideoElement extends HTMLMediaElement {}
          class HTMLIFrameElement extends HTMLElement {}
          Object.assign(semanticTypes,{audio:HTMLAudioElement,video:HTMLVideoElement,iframe:HTMLIFrameElement});
          for(const key of ['src','srcdoc','name','width','height'])semanticStringAttribute(HTMLIFrameElement,key);
          Object.assign(globalThis,{WebSocket,HTMLMediaElement,HTMLAudioElement,HTMLVideoElement,HTMLIFrameElement});
        """;
}
