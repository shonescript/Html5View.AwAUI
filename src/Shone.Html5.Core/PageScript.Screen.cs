namespace Shone.Html5;

internal sealed partial class PageScript
{
    private int _pictureWindowClosed = -1;

    internal void QueuePictureWindowClosed(int root)
    {
        _pictureWindowClosed = root;
        _requestFrame?.Invoke();
    }

    private const string ScreenBindings = """
          class ScreenOrientation extends EventTarget {
            get type(){return display.width>=display.height?'landscape-primary':'portrait-primary'}
            get angle(){return this.type===screenNaturalOrientation?0:90}
            async lock(value){
              value=semanticString(value);
              if(!/^(?:natural|any|(?:landscape|portrait)(?:-primary|-secondary)?)$/.test(value))throw new TypeError('Invalid orientation');
              if(!doc.fullscreenElement)throw new DOMException('Fullscreen required','SecurityError');
              if(!host.environment('display:'+value))throw new DOMException('Orientation lock unavailable','NotSupportedError');
            }
            unlock(){host.environment('display:unlock')}
          }
          const screenNaturalOrientation=display.width>=display.height?'landscape-primary':'portrait-primary';
          Object.defineProperty(display,'orientation',{value:new ScreenOrientation(),enumerable:true});
          let fullElement=null,fullStyle=null,activeVideoWindow=null,videoWindow=null;
          Object.defineProperties(Document.prototype,{
            fullscreenEnabled:{get(){return this===doc&&!!host.environment('display:fullscreen-supported')}},
            fullscreenElement:{get(){return this===doc?fullElement:null}},
            fullscreen:{get(){return !!this.fullscreenElement}},
            pictureInPictureEnabled:{get(){return this===doc&&host.videoWindows()}},
            pictureInPictureElement:{get(){return this===doc?activeVideoWindow:null}}
          });
          function fullscreenEvent(target,type){
            postTask(0,()=>(target.isConnected?target:doc).dispatchEvent(new Event(type,{bubbles:true,composed:true})));
          }
          function restoreFullscreenStyle(){
            if(!fullElement||!fullStyle)return;
            for(const [key,value,priority] of fullStyle){
              if(value)fullElement.style.setProperty(key,value,priority);
              else fullElement.style.removeProperty(key);
            }
            fullStyle=null;
          }
          Element.prototype.requestFullscreen=async function(){
            if(!trustedActivation||!this.isConnected||this.ownerDocument!==doc||!doc.fullscreenEnabled||
                !host.environment('display:fullscreen')){
              fullscreenEvent(this,'fullscreenerror');throw new TypeError('Fullscreen request denied');
            }
            if(fullElement===this)return;
            restoreFullscreenStyle();fullElement=this;
            host.selectorState(idOf(this),'fullscreen',true);
            if(this!==doc.documentElement){
              fullStyle=[];
              for(const [name,value] of Object.entries({position:'fixed',top:'0',left:'0',width:'100vw',height:'100vh',
                    'z-index':'2147483647',margin:'0','box-sizing':'border-box'})){
                fullStyle.push([name,this.style.getPropertyValue(name),this.style.getPropertyPriority(name)]);
                this.style.setProperty(name,value,'important');
              }
            }
            fullscreenEvent(this,'fullscreenchange');
          };
          Document.prototype.exitFullscreen=async function(){
            if(!this.fullscreenElement||!host.environment('display:exit'))throw new TypeError('Not fullscreen');
            const old=fullElement;display.orientation.unlock();restoreFullscreenStyle();fullElement=null;
            host.selectorState(idOf(old),'fullscreen',false);
            fullscreenEvent(old,'fullscreenchange');
          };
          let displayPending=false;
          async function requestDisplay(command,signal){
            if(!globalThis.isSecureContext||!trustedActivation)throw new DOMException('User activation required','NotAllowedError');
            if(displayPending)throw new DOMException('Display request already in progress','InvalidStateError');
            if(signal?.aborted)throw signal.reason;
            if(signal?.actions.size>=16384)throw new RangeError('Signal listener limit exceeded');
            trustedActivation=false;
            displayPending=true;
            try{
              const id=host.environment('display:'+command);
              if(!id.startsWith('pending-'))return id;
              return await new Promise((resolve,reject)=>{
                let handle=0;
                function clear(){
                  signal?.actions.delete(cancel);
                  if(handle)host.clearInternalTask(handle);
                }
                function cancel(){
                  clear();host.environment('display:cancel-'+id);
                  reject(signal?.reason??new DOMException('Request canceled','AbortError'));
                }
                function poll(){
                  handle=0;
                  try{
                    const value=host.environment('display:poll-'+id);
                    if(value!==id){clear();resolve(value);return}
                    handle=timer(host.internalTask,poll,50,[]);
                  }catch(error){clear();host.environment('display:cancel-'+id);reject(error)}
                }
                signal?.actions.add(cancel);
                poll();
              });
            }finally{displayPending=false}
          }
          class EyeDropper {
            async open(options={}){
              const signal=options?.signal;
              if(signal!=null&&!signals.has(signal))throw new TypeError('Expected AbortSignal');
              const sRGBHex=await requestDisplay('pick',signals.get(signal));
              if(!sRGBHex)throw new DOMException('Color selection canceled','AbortError');
              return {sRGBHex};
            }
          }
          if(globalThis.isSecureContext&&host.environment('display:picker-supported'))globalThis.EyeDropper=EyeDropper;
          class PictureInPictureWindow extends EventTarget {}
          class PictureInPictureEvent extends Event {
            constructor(type,options={}){super(type,options);this.pictureInPictureWindow=options.pictureInPictureWindow}
          }
          function endVideoWindow(){
            const video=activeVideoWindow,oldWindow=videoWindow;
            activeVideoWindow=videoWindow=null;
            if(video)host.selectorState(idOf(video),'picture-in-picture',false);
            if(video)video.dispatchEvent(new PictureInPictureEvent('leavepictureinpicture',{pictureInPictureWindow:oldWindow}));
          }
          Object.defineProperty(HTMLVideoElement.prototype,'disablePictureInPicture',{
            get(){return this.hasAttribute('disablepictureinpicture')},
            set(v){this.toggleAttribute('disablepictureinpicture',!!v)}
          });
          HTMLVideoElement.prototype.requestPictureInPicture=async function(){
            if(!doc.pictureInPictureEnabled)throw new DOMException('No video window backend','NotSupportedError');
            if(!this._id||!this.readyState||this.disablePictureInPicture)throw new DOMException('No active video','InvalidStateError');
            if(this===activeVideoWindow)return videoWindow;
            if(!trustedActivation)throw new DOMException('User activation required','NotAllowedError');
            if(activeVideoWindow){host.videoWindow(activeVideoWindow._id,false);endVideoWindow()}
            const size=host.videoWindow(this._id,true);
            if(!size)throw new DOMException('Video window unavailable','NotSupportedError');
            activeVideoWindow=this;
            host.selectorState(idOf(this),'picture-in-picture',true);
            videoWindow=Object.assign(new PictureInPictureWindow(),{width:size[0],height:size[1]});
            this.dispatchEvent(new PictureInPictureEvent('enterpictureinpicture',{pictureInPictureWindow:videoWindow}));
            return videoWindow;
          };
          Document.prototype.exitPictureInPicture=async function(){
            if(!this.pictureInPictureElement)throw new DOMException('No active video window','InvalidStateError');
            host.videoWindow(activeVideoWindow._id,false);endVideoWindow();
          };
          Object.assign(globalThis,{ScreenOrientation,PictureInPictureWindow,PictureInPictureEvent});
          let documentWindow=null;
          function retireDocumentWindow(id){
            const view=documentWindow;
            if(!view||idOf(view.document)!==id)return;
            documentWindow=null;
            view.dispatchEvent(new Event('pagehide'));
            delete view.document.defaultView;
          }
          class DocumentPictureInPictureEvent extends Event {
            constructor(type,options={}){super(type,options);this.window=options.window}
          }
          class DocumentPictureInPicture extends EventTarget {
            get window(){return documentWindow}
            async requestWindow(options={}){
              if(!trustedActivation)throw new DOMException('User activation required','NotAllowedError');
              const {width=0,height=0}=options;
              if(!!width!==!!height||!Number.isFinite(+width)||!Number.isFinite(+height)||width<0||height<0)
                throw new RangeError('Expected paired window dimensions');
              const w=Math.min(2048,Math.max(120,Math.round(width)||400));
              const h=Math.min(2048,Math.max(90,Math.round(height)||240));
              if(documentWindow)documentWindow.close();
              const document=doc.implementation.createHTMLDocument();
              const root=idOf(document);
              if(!host.documentWindow(root,w,h))throw new DOMException('Host rejected window','NotAllowedError');
              const view=new EventTarget();
              Object.assign(view,{document,window:view,self:view,parent:view,top:view,opener:globalThis,
                innerWidth:w,innerHeight:h,getComputedStyle:globalThis.getComputedStyle,
                requestAnimationFrame:globalThis.requestAnimationFrame,cancelAnimationFrame:globalThis.cancelAnimationFrame,
                close(){
                  if(documentWindow!==view)return;
                  host.documentWindow(0,0,0);retireDocumentWindow(root);
                }});
              Object.defineProperty(view,'closed',{get:()=>view!==documentWindow});
              Object.defineProperty(document,'defaultView',{value:view,configurable:true});
              documentWindow=view;
              postTask(0,()=>{
                if(view===documentWindow)this.dispatchEvent(new DocumentPictureInPictureEvent('enter',{window:view}));
              });
              return view;
            }
          }
          if(globalThis.isSecureContext&&host.environment('display:document-window')){
            Object.assign(globalThis,{DocumentPictureInPicture,DocumentPictureInPictureEvent,
              documentPictureInPicture:new DocumentPictureInPicture()});
          }
        """ + InlineXrBindings;
}
