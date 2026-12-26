using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    private PageChannels? _channels;
    private JsFunction? _channelEvent;
    private readonly HashSet<int> _mediaLoads = [];
    internal void QueueMedia(int id)
    {
        if (_channels?.Media == null || _imageDom == null || _mediaLoads.Count >= 64) return;
        if (_imageDom.Tag(id) == "source") id = _imageDom.Parent(id);
        if (id > 0 && _imageDom.Tag(id) is "video" or "audio" && _imageDom.ComposedConnected(id) &&
            _mediaLoads.Add(id) && _mediaLoads.Count == 1) _requestFrame?.Invoke();
    }

    private void StartMedia(JsEngine engine)
    {
        if (_mediaLoads.Count == 0) return;
        var ids = _mediaLoads.ToArray();
        _mediaLoads.Clear();
        foreach (int id in ids)
            if (_imageDom?.ComposedConnected(id) == true) DispatchEvent(engine, "@media", id);
    }
    private void BindChannels(JsEngine engine, PageChannels? channels)
    {
        _channels=channels;
        engine.SetFunction<JsValue>("__page_channelEvents",value=>_channelEvent=JsFunction.FromValue(engine,value));
        engine.SetFunction<int,string,int>("__page_channelStart",(id,source)=>channels?.Start(id,source)??0);
        engine.SetFunction<int,bool>("__page_channelActive",id=>channels?.IsActive(id)==true);
        engine.SetFunction<bool>("__page_mediaBackend",()=>channels?.Media!=null);
        engine.SetFunction<bool>("__page_videoWindows",()=>channels?.Media!=null && channels.AllowPictureInPicture);
        engine.SetFunction("__page_videoWindow",(ref JsCallContext c)=>
        {
            if (channels?.PictureInPicture(c.GetInt32(0), c.GetBoolean(1)) is not { } size) return default;
            return c.CreateArray([size.Width,size.Height]);
        });
        engine.SetFunction<string,int>("__page_mediaType",type=>channels?.AcceptsType is { } accepts
            ? type.Length<=512 && accepts(type) ? 1 : 0 : -1);
        engine.SetFunction("__page_channelCommand",(ref JsCallContext c)=>
            channels?.Command(c.GetInt32(0),c.GetString(1)!,c.GetString(2)!,c.GetNumber(3))==true);
    }
    private void DeliverChannel(int id,string type,string data,double value,AwAUI.PixelSize size)
    {
        var engine=_engine!;
        engine.InvokeWithThis(_channelEvent!,_window,[id,type,data,value,size.Width,size.Height]);
        Checkpoint(engine);
    }

    private const string ChannelBindings = """
          const channels=new Map();
          host.channelEvents((id,type,data,value,width,height)=>{
            const channel=channels.get(id);
            if(!channel)return;
            if(type==='close'||type==='error'||type==='abort')channels.delete(id);
            channel._event(type,data,value,width,height);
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
          function prepareMedia(media){
            if(!(media instanceof HTMLMediaElement)||!media.isConnected)return;
            if(media._id&&host.channelActive(media._id)){
              host.channelCommand(media._id,'loop','',+media.loop);
              host.channelCommand(media._id,'volume',media.muted?'muted':'',media.volume);
              if(media.autoplay&&!media._playRequested)media.play().catch(()=>{});
              return;
            }
            if(!media.src&&!media.querySelector('source[src]'))return;
            if(media.autoplay)media.play().catch(()=>{});
            else if(media.preload!=='none'&&(media.controls||media.preload==='auto'||media.preload==='metadata'))media.load();
          }
          function activateMedia(media,event){
            if(!(media instanceof HTMLMediaElement)||!media.controls)return false;
            const rect=media.getBoundingClientRect(),x=event.clientX-rect.left;
            if(event.clientY>=rect.bottom-32&&rect.width>=96&&x>=32){
              if(x>rect.width-32)media.muted=!media.muted;
              else if(Number.isFinite(media.duration))media.currentTime=media.duration*(x-32)/(rect.width-64);
            }else if(media.paused)media.play().catch(()=>{});
            else media.pause();
            return true;
          }
          function mediaRange(end){
            function check(i){if(Number(i)!==0||!(end>0))throw new DOMException('Range unavailable','IndexSizeError')}
            return {length:end>0?1:0,start(i){check(i);return 0},end(i){check(i);return end}};
          }
          class HTMLMediaElement extends HTMLElement {
            get buffered(){return mediaRange(this.duration*(this._buffered??0))}
            get seekable(){return mediaRange(this.readyState?this.duration:0)}
            fastSeek(value){this.currentTime=value}
            get volume(){return this._volume??1}
            set volume(value){
              value=Number(value);
              if(!Number.isFinite(value))throw new TypeError('Invalid volume');
              if(value<0||value>1)throw new DOMException('Volume out of range','IndexSizeError');
              if(value===this.volume)return;
              this._volume=value;this._updateVolume();
            }
            get muted(){return this._muted??this.defaultMuted}
            set muted(value){
              const changed=this.muted!==!!value;
              this._muted=!!value;
              if(changed)this._updateVolume();
            }
            get defaultMuted(){return this.hasAttribute('muted')}
            set defaultMuted(value){
              const muted=this.muted;
              this.toggleAttribute('muted',!!value);
              if(muted!==this.muted)this._updateVolume();
            }
            _updateVolume(){
              if(this._id)host.channelCommand(this._id,'volume',this.muted?'muted':'',this.volume);
              if(this._volumeQueued)return;
              timer(host.internalTask,()=>{this._volumeQueued=false;emit(this,'volumechange')},0,[]);
              this._volumeQueued=true;
            }
            get playbackRate(){return this._rate??1}
            set playbackRate(value){
              value=Number(value);
              if(!Number.isFinite(value))throw new TypeError('Invalid playback rate');
              if(value<.0625||value>16)throw new DOMException('Playback rate unavailable','NotSupportedError');
              if(value===this.playbackRate)return;
              this._rate=value;
              if(this._id)host.channelCommand(this._id,'rate','',value);
              emit(this,'ratechange');
            }
            get error(){return this._mediaError??null}
            get networkState(){return this.error?3:this._id?(this.readyState?1:2):0}
            canPlayType(type){
              const mime=String(type).split(';')[0].trim().toLowerCase();
              if(!host.mediaBackend())return '';
              const support=host.mediaType(String(type));
              if(support>=0)return support?'maybe':'';
              return ['audio/wav','audio/x-wav','audio/mpeg','audio/mp4','audio/ogg','audio/webm','video/webm','video/mp4','video/ogg'].includes(mime)?'maybe':'';
            }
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
              seconds=Math.min(Math.max(0,seconds),Number.isFinite(this.duration)?this.duration:Infinity);
              if(!this._id){this._time=seconds;return}
              if(this._id&&host.channelCommand(this._id,'seek','',seconds)){
                this._seeking=true;this._time=seconds;this._ended=false;emit(this,'seeking');
              }
            }
            get seeking(){return !!this._seeking}
            _reject(error){
              if(this._pending){this._pending.reject(error);this._pending=null}
            }
            load(){
              const nodeId=idOf(this);
              if(host.svg(nodeId)||!['audio','video'].includes(host.tag(nodeId)))throw new TypeError('Illegal invocation');
              if(this._id){
                if(this===activeVideoWindow)endVideoWindow();
                channels.delete(this._id);host.channelCommand(this._id,'release','',0);
                this._reject(new DOMException('Source changed','AbortError'));
              }
              const generation=this._loadGeneration=(this._loadGeneration??0)+1;
              this._width=this._height=0;this._mediaError=null;this._buffered=0;this._dataLoaded=false;
              this._playRequested=false;this._waiting=false;
              this._paused=true;this._ready=0;this._time=0;this._ended=false;this._seeking=false;this._duration=NaN;
              this._id=0;this._source='';
              const choices=this.hasAttribute('src')?[this]:this.children;
              let count=0;
              for(const child of choices){
                if(child!==this&&child.localName!=='source')continue;
                if(++count>32)break;
                const source=child.getAttribute('src')?.trim();
                if(!source)continue;
                if(child!==this&&child.type&&host.mediaType(child.type)===0)continue;
                const mime=child===this?'':child.getAttribute('type')?.split(';')[0].trim().toLowerCase();
                if(mime&&['application/vnd.apple.mpegurl','application/x-mpegurl','audio/x-mpegurl','audio/mpegurl','application/dash+xml'].includes(mime))continue;
                this._id=host.channelStart(nodeId,source);
                if(!this._id)continue;
                this._source=source;channels.set(this._id,this);
                if(this._frameCallbacks?.size)host.channelCommand(this._id,'frames','',this._frameSerial);
                host.channelCommand(this._id,'volume',this.muted?'muted':'',this.volume);
                host.channelCommand(this._id,'loop','',+this.loop);
                if(this.playbackRate!==1)host.channelCommand(this._id,'rate','',this.playbackRate);
                emit(this,'loadstart');return;
              }
              this._mediaError={code:4,message:'Media source unavailable'};
              timer(host.internalTask,()=>{if(this._loadGeneration===generation)emit(this,'error')},0,[]);
            }
            play(){
              if(!this._id||!host.channelActive(this._id)||this.src&&this.currentSrc!==this.src.trim()){
                const generation=(this._loadGeneration??0)+1,seek=this._id?0:this.currentTime;
                this.load();
                if(generation!==this._loadGeneration)return Promise.reject(new DOMException('Source changed','AbortError'));
                if(seek&&this._id)this.currentTime=seek;
                else if(!this._id)this._time=seek;
                if(generation!==this._loadGeneration)return Promise.reject(new DOMException('Source changed','AbortError'));
              }
              if(!this._id)return Promise.reject(new DOMException('Media denied','NotAllowedError'));
              if(this._pending)return this._pending.promise;
              if(!this.paused)return Promise.resolve();
              if(this.ended){
                const id=this._id;
                this.currentTime=0;
                if(id!==this._id)return Promise.reject(new DOMException('Source changed','AbortError'));
                if(this._pending)return this._pending.promise;
              }
              if(!host.channelCommand(this._id,'play','',0))return Promise.reject(new DOMException('Playback unavailable','NotSupportedError'));
              this._ended=false;this._paused=false;this._playRequested=true;
              const pending=this._pending={};
              pending.promise=new Promise((resolve,reject)=>{pending.resolve=resolve;pending.reject=reject});
              emit(this,'play');return pending.promise;
            }
            pause(){
              const id=idOf(this);
              if(host.svg(id)||!['audio','video'].includes(host.tag(id)))throw new TypeError('Illegal invocation');
              this._playRequested=true;
              if(this.paused)return;
              host.channelCommand(this._id,'pause','',0);this._paused=true;
              this._reject(new DOMException('Paused','AbortError'));emit(this,'pause');
            }
            _event(type,text,n,width,height){
              if(type==='leavepictureinpicture'){if(this===activeVideoWindow)endVideoWindow();return}
              if((type==='error'||type==='abort')&&this===activeVideoWindow)endVideoWindow();
              if(type==='videoframe'){
                const pending=this._frameCallbacks;
                if(!pending?.size)return;
                const now=host.now(),id=this._id,[presented,through]=text.split(',');
                for(const [key,callback] of Array.from(pending)){
                  if(this._id!==id||key>Number(through))break;
                  if(!pending.delete(key))continue;
                  try{callback(now,{width,height,mediaTime:n,presentedFrames:Number(presented),presentationTime:now,expectedDisplayTime:now})}
                  catch(error){host.report(error)}
                }
                return;
              }
              const session=this._id,previous=this.readyState;
              if(type==='progress')this._buffered=n;
              if(type==='waiting'){
                if(this._waiting)return;
                this._waiting=true;this._ready=Math.min(previous,2);
              }
              if(type==='ready'){
                this._ready=4;
                if(this._waiting&&!this.paused)type='playing';
                this._waiting=false;
              }
              if(type==='pause'){
                if(this.paused)return;
                this._paused=true;this._reject(new DOMException('Paused','AbortError'));
              }
              const resized=width>0&&(width!==this._width||height!==this._height);
              if(resized){this._width=width;this._height=height}
              if(type==='loadedmetadata'){
                const changed=this.duration!==n;
                this._duration=n;this._ready=Math.max(this.readyState,1);
                if(changed)emit(this,'durationchange');
                if(this._id!==session)return;
                if(previous>=1){if(resized)emit(this,'resize');return}
              }
              if(type==='playing'){
                if(this.paused)return;
                this._ready=4;this._pending?.resolve();this._pending=null;
              }
              if(type==='timeupdate'){
                this._time=n;
                if(width>0)this._ready=Math.max(this.readyState,2);
                if(this._seeking){
                  const id=this._id;
                  this._seeking=false;emit(this,'seeked');
                  if(id!==this._id)return;
                }
              }
              if(type==='ended'&&this.loop&&!this.paused){
                const id=this._id;
                this.currentTime=0;
                if(id!==this._id||this.paused)return;
                if(host.channelCommand(this._id,'play','',0))return;
              }
              if(type==='ended'){this._ended=true;this._paused=true;this._reject(new DOMException('Ended','AbortError'))}
              if(!this._dataLoaded&&this.readyState>=2){
                this._dataLoaded=true;
                emit(this,'loadeddata');
                if(this._id!==session)return;
              }
              if(previous<3&&this.readyState>=3){
                emit(this,'canplay');
                if(this._id!==session)return;
              }
              if(previous<4&&this.readyState===4){
                emit(this,'canplaythrough');
                if(this._id!==session)return;
              }
              if(type==='ready')return;
              if(type==='error'||type==='abort'){
                this._id=0;this._paused=true;this._ready=0;this._seeking=false;
                this._width=this._height=0;this._duration=NaN;this._time=0;this._source='';
                if(type==='error')this._mediaError={code:3,message:'Playback failed'};
                this._reject(new DOMException('Playback interrupted',type==='abort'?'AbortError':'NotSupportedError'));
              }
              const id=this._id;
              emit(this,type);
              if(resized&&id===this._id)emit(this,'resize');
            }
          }
          class HTMLAudioElement extends HTMLMediaElement {}
          function Audio(source){
            const element=doc.createElement('audio');
            element.preload='auto';
            if(source!==undefined)element.src=String(source);
            return element;
          }
          Audio.prototype=HTMLAudioElement.prototype;
          globalThis.Audio=Audio;
          for(const name of ['preload','autoplay','loop','controls']){
            Object.defineProperty(HTMLMediaElement.prototype,name,{
              configurable:true,enumerable:true,
              get(){return name==='preload'?this.getAttribute(name)??'':this.hasAttribute(name)},
              set(value){if(name==='preload')this.setAttribute(name,value);else this.toggleAttribute(name,!!value)}
            });
          }
          for(const target of [HTMLMediaElement,HTMLMediaElement.prototype])
            Object.assign(target,{HAVE_NOTHING:0,HAVE_METADATA:1,HAVE_CURRENT_DATA:2,HAVE_FUTURE_DATA:3,HAVE_ENOUGH_DATA:4,
              NETWORK_EMPTY:0,NETWORK_IDLE:1,NETWORK_LOADING:2,NETWORK_NO_SOURCE:3});
          class HTMLVideoElement extends HTMLMediaElement {
            get width(){return Math.max(0,Number.parseInt(this.getAttribute('width'),10)||0)}
            set width(value){this.setAttribute('width',value>>>0)}
            get height(){return Math.max(0,Number.parseInt(this.getAttribute('height'),10)||0)}
            set height(value){this.setAttribute('height',value>>>0)}
            get videoWidth(){return this._width??0}
            get videoHeight(){return this._height??0}
            requestVideoFrameCallback(callback){
              if(typeof callback!=='function')throw new TypeError('Expected a callback');
              const pending=this._frameCallbacks??=new Map();
              if(pending.size>=256)throw new RangeError('Video callback limit exceeded');
              const id=this._frameSerial=(this._frameSerial??0)+1;
              pending.set(id,callback);
              if(this._id)host.channelCommand(this._id,'frames','',id);
              return id;
            }
            cancelVideoFrameCallback(id){
              if(this._frameCallbacks?.delete(Number(id))&&!this._frameCallbacks.size&&this._id)
                host.channelCommand(this._id,'frames','',0);
            }
          }
          semanticStringAttribute(HTMLVideoElement,'poster');
          Object.assign(semanticTypes,{audio:HTMLAudioElement,video:HTMLVideoElement,iframe:HTMLIFrameElement});
          for(const key of ['src','srcdoc','name','width','height'])semanticStringAttribute(HTMLIFrameElement,key);
          Object.assign(globalThis,{WebSocket,HTMLMediaElement,HTMLAudioElement,HTMLVideoElement,HTMLIFrameElement});
        """;
}
