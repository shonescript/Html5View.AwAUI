namespace Shone.Html5;

internal sealed partial class PageScript
{
    private const string DomCompatibilityBindings = """
          class ToggleEvent extends Event {
            constructor(type,init={}){
              super(type,init);
              this.oldState=String(init.oldState??'');
              this.newState=String(init.newState??'');
              this.source=init.source??null;
            }
          }
          class StaticRange {
            constructor(init){
              const {startContainer,endContainer}=init;
              const startOffset=init.startOffset>>>0,endOffset=init.endOffset>>>0;
              if(startContainer instanceof Attr||endContainer instanceof Attr)throw new DOMException('Invalid range','InvalidNodeTypeError');
              checkPoint(startContainer,startOffset);checkPoint(endContainer,endOffset);
              Object.defineProperties(this,{startContainer:{value:startContainer},endContainer:{value:endContainer},
                startOffset:{value:startOffset},endOffset:{value:endOffset}});
            }
            get collapsed(){return this.startContainer===this.endContainer&&this.startOffset===this.endOffset}
          }
          Selection.prototype.getComposedRanges=function(options={}){
            if(!this.rangeCount)return [];
            const allowed=new Set();
            for(const outer of options?.shadowRoots??[]){
              if(!(outer instanceof ShadowRoot))throw new TypeError('Expected a ShadowRoot');
              for(let root=outer;root instanceof ShadowRoot;root=root.host.getRootNode())allowed.add(root);
            }
            function rescope(n,offset,after){
              for(let root=n.getRootNode();root instanceof ShadowRoot&&!allowed.has(root);root=n.getRootNode()){
                offset=slot(root.host)+after;
                n=root.host.parentNode;
              }
              return [n,offset];
            }
            const range=this.getRangeAt(0);
            const [startContainer,startOffset]=rescope(range.startContainer,range.startOffset,0);
            const [endContainer,endOffset]=rescope(range.endContainer,range.endOffset,1);
            return [new StaticRange({startContainer,startOffset,endContainer,endOffset})];
          };
          const closeWatchers=[];
          class CloseWatcher extends EventTarget {
            constructor(options={}){
              super();
              if(options?.signal!=null&&!signals.has(options.signal))throw new TypeError('Expected AbortSignal');
              if(options?.signal?.aborted)return;
              if(closeWatchers.length>=128)throw new DOMException('Too many watchers','QuotaExceededError');
              this._signal=options?.signal;
              this._abort=()=>this.destroy();
              this._signal?.addEventListener('abort',this._abort,{once:true});
              closeWatchers.push(this);
            }
            destroy(){
              const i=closeWatchers.indexOf(this);if(i<0)return;
              closeWatchers.splice(i,1);this._signal?.removeEventListener('abort',this._abort);
            }
            close(){
              if(!closeWatchers.includes(this))return;
              this.destroy();this.dispatchEvent(new Event('close'));
            }
            requestClose(){
              if(this._asking||!closeWatchers.includes(this))return;
              this._asking=true;
              try{if(this.dispatchEvent(new Event('cancel',{cancelable:true})))this.close()}
              finally{this._asking=false}
            }
          }
          let lockElement=null;
          function closeTopWatcher(){
            if(lockElement){doc.exitPointerLock();return true}
            if(!closeWatchers.length)return false;
            closeWatchers.at(-1).requestClose();return true;
          }
          function changeCapture(id,target){
            const old=node(host.capture(id));
            if(old===target)return;
            if(!host.setCapture(id,target?idOf(target):-1))throw new DOMException('No active pointer','NotFoundError');
            const init={pointerId:id,bubbles:true,composed:true,pointerType:host.pointer()[3]??''};
            if(old)(old.isConnected?old:doc).dispatchEvent(new PointerEvent('lostpointercapture',init));
            if(target&&host.capture(id)===idOf(target))target.dispatchEvent(new PointerEvent('gotpointercapture',init));
          }
          function endCapturedPointer(){changeCapture(host.pointer()[2],null)}
          Element.prototype.hasPointerCapture=function(id){return host.capture(id|0)===idOf(this)};
          Element.prototype.setPointerCapture=function(id){
            if(!this.isConnected||lockElement)throw new DOMException('Pointer capture unavailable','InvalidStateError');
            changeCapture(id|0,this);
          };
          Element.prototype.releasePointerCapture=function(id){if(this.hasPointerCapture(id))changeCapture(id|0,null)};
          Element.prototype.requestPointerLock=async function(options={}){
            if(!this.isConnected||this.ownerDocument!==doc||!trustedActivation||options.unadjustedMovement){
              postTask(0,()=>doc.dispatchEvent(new Event('pointerlockerror')));
              throw new DOMException('Pointer lock unavailable',options.unadjustedMovement?'NotSupportedError':'NotAllowedError');
            }
            lockElement=this;host.lock(idOf(this));
            postTask(0,()=>doc.dispatchEvent(new Event('pointerlockchange')));
          };
          Object.defineProperty(Document.prototype,'pointerLockElement',{get(){return lockElement?.ownerDocument===this?lockElement:null}});
          Document.prototype.exitPointerLock=function(){
            if(!this.pointerLockElement)return;
            lockElement=null;host.lock(-1);postTask(0,()=>doc.dispatchEvent(new Event('pointerlockchange')));
          };
          const fileLists=new WeakMap(),inputFiles=new WeakMap();
          class FileList {
            constructor(){throw new TypeError('Illegal constructor')}
            get length(){return fileLists.get(this).length}
            item(index){return fileLists.get(this)[index>>>0]??null}
            [Symbol.iterator](){return fileLists.get(this)[Symbol.iterator]()}
            get [Symbol.toStringTag](){return 'FileList'}
          }
          function fileListView(files){
            const list=new Proxy(Object.create(FileList.prototype),{
              get(target,key,receiver){
                if(typeof key==='string'&&String(key>>>0)===key)return files[key];
                return Reflect.get(target,key,receiver);
              }
            });
            fileLists.set(list,files);return list;
          }
          class DataTransfer {
            constructor(){
              const files=[],items=[],data=new Map();
              this.files=fileListView(files);
              this.items={
                get length(){return items.length},
                add(value,type){
                  if(items.length>=128)throw new DOMException('Item limit','QuotaExceededError');
                  const file=value instanceof File;
                  if(file)files.push(value);
                  else {
                    type=semanticString(type).toLowerCase();
                    if(data.has(type))throw new DOMException('Duplicate type','NotSupportedError');
                    value=semanticString(value);data.set(type,value);
                  }
                  const item={kind:file?'file':'string',type:file?value.type:type,getAsFile:()=>file?value:null,
                    getAsString(callback){if(!file&&typeof callback==='function')postTask(value.length*2,()=>callback(value))}};
                  this[items.length]=item;items.push(item);return item;
                },
                remove(index){
                  const item=items.splice(index>>>0,1)[0];if(!item)return;
                  if(item.kind==='file')files.splice(files.indexOf(item.getAsFile()),1);else data.delete(item.type);
                  delete this[items.length];for(let i=index>>>0;i<items.length;i++)this[i]=items[i];
                },
                clear(){while(items.length)this.remove(items.length-1)},
                [Symbol.iterator](){return items[Symbol.iterator]()}
              };
              Object.defineProperty(this,'types',{get:()=>Object.freeze([...data.keys(),...(files.length?['Files']:[])])});
              this.getData=type=>data.get(String(type).toLowerCase())??'';
              this.clearData=type=>{
                for(let i=items.length-1;i>=0;i--)
                  if(items[i].kind==='string'&&(type===undefined||items[i].type===String(type).toLowerCase()))this.items.remove(i);
              };
              this.setData=(type,value)=>{this.clearData(type);this.items.add(semanticString(value),type)};
            }
          }
          function setFileSelection(el,files){
            const id=idOf(el),first=files[0];
            const name=first?fileMetadata.get(first).name.split(/[\\/]/).pop():'';
            host.setFormValue(id,first?'C:\\fakepath\\'+name:'');
            inputFiles.set(el,{revision:host.inputRevision(id),list:fileListView(files)});
          }
          Object.defineProperty(HTMLInputElement.prototype,'files',{
            get(){
              const id=semanticReceiver(this,HTMLInputElement);
              if(host.inputType(id)!=='file')return null;
              const revision=host.inputRevision(id);
              if(inputFiles.get(this)?.revision!==revision)inputFiles.set(this,{revision,list:fileListView([])});
              return inputFiles.get(this).list;
            },
            set(value){
              const id=semanticReceiver(this,HTMLInputElement);
              if(value==null||host.inputType(id)!=='file')return;
              if(!fileLists.has(value))throw new TypeError('Expected FileList');
              setFileSelection(this,fileLists.get(value).slice());
            }
          });
          Object.assign(globalThis,{ToggleEvent,StaticRange,CloseWatcher,FileList,DataTransfer});
        """ + SafeMarkupBindings + WindowApiBindings + URLPatternBindings + ScreenBindings;
}
