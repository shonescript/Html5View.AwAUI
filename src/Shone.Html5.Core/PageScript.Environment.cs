namespace Shone.Html5;

internal sealed partial class PageScript
{
    private const string EnvironmentBindings = """
          const integerViews=[Int8Array,Uint8Array,Uint8ClampedArray,Int16Array,Uint16Array,Int32Array,Uint32Array,
            BigInt64Array,BigUint64Array];
          globalThis.crypto={
            randomUUID(){
              const bytes=host.random(16);
              bytes[6]=(bytes[6]&15)|64; bytes[8]=(bytes[8]&63)|128;
              const hex=bytes.map(value=>value.toString(16).padStart(2,'0')).join('');
              return hex.slice(0,8)+'-'+hex.slice(8,12)+'-'+hex.slice(12,16)+'-'+hex.slice(16,20)+'-'+hex.slice(20);
            },
            subtle:{async digest(algorithm,input){
              if(String(algorithm?.name??algorithm).toUpperCase()!=='SHA-256')
                throw new DOMException('Unsupported hash','NotSupportedError');
              const bytes=byteView(input);
              if(bytes.length>8388608)throw new RangeError('Digest input budget exceeded');
              return Uint8Array.fromBase64(host.binary('sha256',...binaryChunks(bytes))).buffer;
            }},
            getRandomValues(view){
              if(!ArrayBuffer.isView(view)||!integerViews.some(type=>typeof type==='function'&&view instanceof type))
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
          Object.assign(globalThis,{BroadcastChannel});
          // Storage is private to this page realm. It never opens a database or
          // file, and fixed entry/character quotas keep script writes bounded.
          const storageStates=new WeakMap(), storageKey={};
          const maxStorageEntries=4096, maxStorageChars=1048576;
          function storageState(receiver){
            const state=storageStates.get(receiver);
            if(!state)throw new TypeError('Illegal invocation');
            return state;
          }
          function storagePut(state,key,value){
            const old=state.entries.get(key);
            const next=state.characters-(old===undefined?0:key.length+old.length)+key.length+value.length;
            if(next>maxStorageChars||old===undefined&&state.entries.size>=maxStorageEntries)
              throw new DOMException('Storage quota exceeded','QuotaExceededError');
            state.characters=next;state.entries.set(key,value);
          }
          class Storage {
            constructor(key){
              if(key!==storageKey)throw new TypeError('Illegal constructor');
              storageStates.set(this,{entries:new Map(),characters:0});
            }
            get length(){return storageState(this).entries.size}
            key(index){
              const n=Number(index);
              if(!Number.isFinite(n)||n<0)return null;
              return Array.from(storageState(this).entries.keys())[Math.trunc(n)]??null;
            }
            getItem(key){return storageState(this).entries.get(String(key))??null}
            setItem(key,value){storagePut(storageState(this),String(key),String(value))}
            removeItem(key){
              const state=storageState(this),name=String(key),old=state.entries.get(name);
              if(old!==undefined){state.entries.delete(name);state.characters-=name.length+old.length}
            }
            clear(){const state=storageState(this);state.entries.clear();state.characters=0}
          }
          function createStorage(){
            const target=new Storage(storageKey),state=storageState(target);
            const store=new Proxy(target,{
              get(object,key,receiver){
                if(typeof key==='string'&&!Reflect.has(object,key))return state.entries.get(key);
                return Reflect.get(object,key,receiver);
              },
              set(object,key,value,receiver){
                if(typeof key==='string'&&!Reflect.has(object,key)){storagePut(state,key,String(value));return true}
                return Reflect.set(object,key,value,receiver);
              },
              deleteProperty(object,key){
                if(typeof key==='string'&&!Reflect.has(object,key)){
                  const old=state.entries.get(key);
                  if(old!==undefined){state.entries.delete(key);state.characters-=key.length+old.length}
                  return true;
                }
                return Reflect.deleteProperty(object,key);
              },
              has(object,key){return Reflect.has(object,key)||typeof key==='string'&&state.entries.has(key)},
              ownKeys(object){return [...Reflect.ownKeys(object),...Array.from(state.entries.keys()).filter(key=>!Reflect.has(object,key))]},
              getOwnPropertyDescriptor(object,key){
                const descriptor=Reflect.getOwnPropertyDescriptor(object,key);
                if(descriptor)return descriptor;
                if(typeof key==='string'&&state.entries.has(key))return {value:state.entries.get(key),writable:true,enumerable:true,configurable:true};
              }
            });
            storageStates.set(store,state);
            return store;
          }
          const localStorage=createStorage(),sessionStorage=createStorage();
          const storageManager=Object.freeze({
            async estimate(){
              const usage=storageState(localStorage).characters*2;
              return Object.freeze({usage,quota:2097152,usageDetails:Object.freeze({localStorage:usage})});
            },
            async persist(){return false},
            async persisted(){return false}
          });
          Object.assign(globalThis,{Storage,localStorage,sessionStorage});
          Object.defineProperty(globalThis.navigator,'storage',{value:storageManager,enumerable:true});
          // IndexedDB is intentionally unavailable. Publish a bounded async
          // failure instead of exposing a host database or filesystem.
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
          const viewportFrames=new WeakMap();
          function moveViewport(x,y,relative,element){
            const options = x===null || typeof x==='object';
            const left = options ? x?.left : x, top = options ? x?.top : y;
            function coordinate(value,current) {
              if(value===undefined)return current;
              const n=Number(value);
              return (relative?current:0)+(Number.isFinite(n)?n:0);
            }
            const target=element||doc.documentElement;
            if(!target)return;
            const behavior=String(options?x?.behavior??'auto':'auto');
            if(!['auto','smooth','instant'].includes(behavior))throw new TypeError('Invalid scroll behavior');
            const id=idOf(target), startX=target.scrollLeft, startY=target.scrollTop;
            const endX=coordinate(left,startX),endY=coordinate(top,startY);
            const frame=viewportFrames.get(target);
            if(frame!==undefined){host.cancel(frame);viewportFrames.delete(target)}
            if(startX===endX&&startY===endY)return;
            if(behavior==='instant'||behavior==='auto'&&host.computed(id,'scroll-behavior',0)!=='smooth'){
              host.scrollElement(id,endX,endY);return;
            }
            const duration=Math.min(500,120+Math.hypot(endX-startX,endY-startY)*.25);
            let started,lastX=startX,lastY=startY;
            function animateScroll(now){
              viewportFrames.delete(target);
              if(!target.isConnected||target.scrollLeft!==lastX||target.scrollTop!==lastY)return;
              if(started===undefined)started=now;
              const t=Math.max(0,Math.min(1,(now-started)/duration)),fraction=t*t*(3-2*t);
              if(t===1){host.scrollElement(id,endX,endY);return}
              host.scrollFrame(id,startX+(endX-startX)*fraction,startY+(endY-startY)*fraction);
              lastX=target.scrollLeft;lastY=target.scrollTop;
              viewportFrames.set(target,host.request(animateScroll));
            }
            viewportFrames.set(target,host.request(animateScroll));
          }
          const scrollWindow=(x,y)=>moveViewport(x,y,false);
          Object.assign(globalThis,{
            self:globalThis,top:globalThis,parent:globalThis,frames:globalThis,
            length:0,frameElement:null,opener:null,closed:false,screen:display,
            scroll:scrollWindow,scrollTo:scrollWindow,scrollBy:(x,y)=>moveViewport(x,y,true)
          });
          if (typeof globalThis.console==='undefined') globalThis.console={};
          if (typeof globalThis.alert!=='function') {
            // No native dialog surface: script dialogs are inert notifications.
            Object.assign(globalThis,{alert(){},confirm(){return false},prompt(){return null}});
          }
          for(const method of ['log','warn','error','info','debug','trace','dir','table','assert','clear','time','timeEnd'])
            if(typeof globalThis.console[method]!=='function')globalThis.console[method]=()=>{};
          Object.defineProperties(globalThis,{
            origin:{get:()=>host.environment('origin')},
            isSecureContext:{get:()=>host.environment('secure')==='true'},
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
