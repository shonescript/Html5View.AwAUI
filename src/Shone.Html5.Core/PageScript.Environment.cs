namespace Shone.Html5;

internal sealed partial class PageScript
{
    private const string EnvironmentBindings = """
          const integerViews=[Int8Array,Uint8Array,Uint8ClampedArray,Int16Array,Uint16Array,Int32Array,Uint32Array,
            BigInt64Array,BigUint64Array];
          globalThis.crypto={
            subtle:{async digest(algorithm,input){
              if(String(algorithm?.name??algorithm).toUpperCase()!=='SHA-256')
                throw new DOMException('Unsupported hash','NotSupportedError');
              const bytes=byteView(input);
              if(bytes.length>8388608)throw new RangeError('Digest input budget exceeded');
              return Uint8Array.fromBase64(host.binary('sha256',...binaryChunks(bytes))).buffer;
            }},
            getRandomValues(view){
              if(!ArrayBuffer.isView(view)||!integerViews.some(type=>view instanceof type))
                throw new DOMException('Expected an integer typed array','TypeMismatchError');
              if(view.byteLength>65536)throw new DOMException('Random value quota exceeded','QuotaExceededError');
              new Uint8Array(view.buffer,view.byteOffset,view.byteLength).set(host.random(view.byteLength));
              return view;
            }
          };
          // These targets are page-local. No cross-document transport or storage is opened.
          const localChannels=new Map();
          class BroadcastChannel extends EventTarget {
            constructor(name){
              super();
              if(!arguments.length)throw new TypeError('Expected channel name');
              Object.defineProperty(this,'name',{value:semanticString(name),enumerable:true});
              if(!localChannels.has(this.name))localChannels.set(this.name,new Set());
              localChannels.get(this.name).add(this);
            }
            close(){
              const group=localChannels.get(this.name);
              group?.delete(this);if(group&&!group.size)localChannels.delete(this.name);
              this._closed=true;
            }
            postMessage(data){
              if(this._closed)throw new DOMException('Channel closed','InvalidStateError');
              const packet=clonePacket(data);
              for(const target of localChannels.get(this.name))if(target!==this){
                const copy=clonePacket(packet.value);
                postTask(copy.size,()=>{
                  if(!target._closed)target.dispatchEvent(new MessageEvent('message',{data:copy.value,origin:host.environment('origin')}));
                });
              }
            }
          }
          Object.assign(globalThis,{BroadcastChannel,navigation:new EventTarget(),visualViewport:new EventTarget()});
          // Storage is disabled. Publish the failure asynchronously through the
          // same queue as other page tasks, without opening a database or files.
          const databaseRequests=new WeakMap();
          class IDBRequest extends EventTarget {
            constructor(){super();throw new TypeError('Illegal constructor')}
            get readyState(){return databaseRequests.get(this).readyState}
            get error(){
              const state=databaseRequests.get(this);
              if(state.readyState==='pending')throw new DOMException('Request pending','InvalidStateError');
              return state.error;
            }
            get result(){void this.error;return undefined}
            get source(){return null}
            get transaction(){return null}
          }
          class IDBOpenDBRequest extends IDBRequest {}
          class IDBFactory {
            constructor(){throw new TypeError('Illegal constructor')}
            open(name,version){
              if(this!==indexedDB||!arguments.length)throw new TypeError('Expected database name');
              semanticString(name);
              if(version!==undefined&&(!Number.isSafeInteger(version=Number(version))||version<1))
                throw new TypeError('Invalid database version');
              const request=Object.create(IDBOpenDBRequest.prototype),state={readyState:'pending'};
              databaseRequests.set(request,state);
              timer(host.internalTask,()=>{
                state.readyState='done';
                state.error=new DOMException('Storage is unavailable','UnknownError');
                request.dispatchEvent(new Event('error',{bubbles:true,cancelable:true}));
              },0,[]);
              return request;
            }
            deleteDatabase(name){
              if(!arguments.length)throw new TypeError('Expected database name');
              return this.open(name);
            }
            async databases(){throw new DOMException('Storage is unavailable','SecurityError')}
          }
          const indexedDB=Object.create(IDBFactory.prototype);
          Object.assign(globalThis,{IDBFactory,IDBRequest,IDBOpenDBRequest,indexedDB});
          let windowName='';
          Object.defineProperty(globalThis,'name',{
            configurable:true, enumerable:true,get(){return windowName},set(value){windowName=semanticString(value)}
          });
          const display = {
            get width(){return +host.environment('width')},
            get height(){return +host.environment('height')},
            get availWidth(){return this.width},
            get availHeight(){return this.height}
          };
          Element.prototype.scroll=Element.prototype.scrollTo;
          function moveViewport(x,y,relative,element){
            const options = x===null || typeof x==='object';
            const left = options ? x?.left : x, top = options ? x?.top : y;
            function coordinate(value,current) {
              if(value===undefined)return current;
              const n=Number(value);
              return (relative?current:0)+(Number.isFinite(n)?n:0);
            }
            if(element)host.scrollElement(idOf(element),coordinate(left,element.scrollLeft),coordinate(top,element.scrollTop));
            else host.scroll(coordinate(left,host.scrollX()),coordinate(top,host.scrollY()));
          }
          const scrollWindow=(x,y)=>moveViewport(x,y,false);
          Object.assign(globalThis,{
            self:globalThis,top:globalThis,parent:globalThis,frames:globalThis,
            length:0,frameElement:null,opener:null,closed:false,screen:display,
            scroll:scrollWindow,scrollTo:scrollWindow,scrollBy:(x,y)=>moveViewport(x,y,true)
          });
          if (typeof globalThis.console==='undefined') globalThis.console={};
          for(const method of ['log','warn','error','info','debug','trace','dir','table','assert','clear','time','timeEnd'])
            if(typeof globalThis.console[method]!=='function')globalThis.console[method]=()=>{};
          Object.defineProperties(globalThis,{
            origin:{get:()=>host.environment('origin')},
            scrollX:{get:host.scrollX},pageXOffset:{get:host.scrollX},
            scrollY:{get:host.scrollY},pageYOffset:{get:host.scrollY}
          });
          Object.defineProperties(Document.prototype,{
            defaultView:{get(){return this===doc?globalThis:node(host.frameOwner(idOf(this)))?.contentWindow??null}},
            visibilityState:{value:'visible'},hidden:{value:false},
            cookie:{get(){return host.environment('cookie')},set(value){host.environment('cookie-write:'+semanticString(value))}},
            referrer:{get(){return host.environment('referrer')}},
            compatMode:{get(){return this.doctype?'CSS1Compat':'BackCompat'}},
            characterSet:{value:'UTF-8'},charset:{value:'UTF-8'},inputEncoding:{value:'UTF-8'},
            contentType:{get(){return host.docType(idOf(this))}},
            URL:{get(){return this===doc?host.environment('href'):'about:blank'}},
            documentURI:{get(){return this.URL}},
            domain:{get(){return host.environment('domain')},set(value){}},
            location:{get(){return this===doc?globalThis.location:null},set(value){if(this===doc)currentLocation.assign(value)}}
          });
        """;
}
