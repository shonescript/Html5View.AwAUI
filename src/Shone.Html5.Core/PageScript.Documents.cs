using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    private void BindDocuments(JsEngine engine, DomTree dom)
    {
        engine.SetFunction<int,int,int>("__page_documentPosition", dom.DocumentPosition);
        engine.SetFunction<int,string>("__page_docType", dom.ContentType);
        engine.SetFunction<int,int>("__page_documentOwner", dom.DocumentOwner);
        engine.SetFunction<int,int,int>("__page_ownNode", dom.OwnNode);
        engine.SetFunction<int,string>("__page_qualifiedName",dom.QualifiedTag);
        engine.SetFunction<int,bool>("__page_exactCase",dom.ExactCase);
        engine.SetFunction<int,string?>("__page_namespaceOf",dom.NamespaceOf);
        engine.SetFunction<int,string,string?>("__page_attrNamespace",dom.AttributeNamespace);
        engine.SetFunction("__page_setAttrNS",(ref JsCallContext c) =>
        {
            dom.SetAttribute(c.GetInt32(0), c.GetString(1)!, c.GetString(2), c.GetString(3));
            return RunInsertedScripts(ref c);
        });
        engine.SetFunction<string,string,int>("__page_qualifiedElement",dom.QualifiedElement);
        engine.SetFunction<string,int>("__page_newDocument",dom.NewDocument);
        engine.SetFunction<string,string,string,int>("__page_newDoctype",dom.NewDoctype);
        engine.SetFunction<int,string>("__page_doctypeName", id => dom.DoctypeInfo(id).Name);
        engine.SetFunction<int,string>("__page_doctypePublic", id => dom.DoctypeInfo(id).PublicId);
        engine.SetFunction<int,string>("__page_doctypeSystem", id => dom.DoctypeInfo(id).SystemId);
        engine.SetFunction<string,string,int>("__page_parseDetached",dom.ParseFromString);
        engine.SetFunction<int>("__page_htmlDocument", () => dom.ParseDetached("<!doctype html>", "text/html"));
        engine.SetFunction<int,int>("__page_frameGeneration",dom.FrameGeneration);
        engine.SetFunction<int,bool>("__page_blankFrame",dom.IsBlankFrame);
        engine.SetFunction<int>("__page_frameCount", () => dom.WindowFrameCount);
        engine.SetFunction<int,int>("__page_frameAt", dom.WindowFrameAt);
        engine.SetFunction("__page_namedNodes",(ref JsCallContext c) =>
        {
            var (single, group) = dom.NamedNodes(c.GetInt32(0), c.GetString(1)!, c.GetBoolean(2));
            return group == null ? single : HandleArray(ref c, group);
        });
        engine.SetFunction<int,int>("__page_frameRoot",dom.FrameRoot);
        engine.SetFunction<int,int>("__page_frameOwner",dom.FrameForDocument);
        engine.SetFunction<int>("__page_resetDocument",dom.ResetHtmlDocument);
        engine.SetFunction<int,bool>("__page_writingDocument",dom.WritingDocument);
        engine.SetFunction<int,string,bool,bool>("__page_writeDocument",dom.WriteDocument);
    }

    private const string DocumentBindings = """
          const frameViews=new WeakMap();
          // A same-origin initial about:blank frame shares the document's
          // realm. Keep its intrinsics available to library feature probes
          // even after a polyfill replaces a property on the top window.
          const blankIntrinsics={Promise,Array,Object,String,Number,Boolean,Error,TypeError,Map,Set,
            WeakMap,WeakSet,Symbol,RegExp,Date,JSON,Math,ArrayBuffer,Uint8Array};
          Document.prototype.hasFocus=function(){
            if(!(this instanceof Document))throw new TypeError('Illegal invocation');
            return this===doc;
          };
          Document.prototype.open=function(){
            if(this===doc||this instanceof XMLDocument)
              throw new DOMException('Cannot replace the active page or XML','InvalidStateError');
            host.resetDocument(idOf(this));
            return this;
          };
          Document.prototype.close=function(){
            if(this!==doc&&!host.writeDocument(idOf(this),'',true))
              throw new DOMException('Cannot finish document stream','InvalidStateError');
          };
          function frameView(frame){
            const id=idOf(frame),version=host.frameGeneration(id);
            if(!version)return null;
            const known=frameViews.get(frame);
            if(known?.version===version)return known.view;
            const active=()=>host.frameGeneration(id)===version;
            const view={
              postMessage(data,origin,transfer){
                if(active()&&host.blankFrame(id))windowMessage(view,data,origin,transfer,()=>active()&&host.blankFrame(id));
              },
              get closed(){return !active()},
              get document(){return active()?node(host.frameRoot(id)):null},
              get frameElement(){return active()?frame:null},
              get name(){return active()?frame.name:''},
              set name(value){if(active())frame.name=value},
              get innerWidth(){return active()?host.width(id):0},
              get innerHeight(){return active()?host.height(id):0},
              getComputedStyle:computedStyle,
              get scrollX(){return view.document?.documentElement?.scrollLeft??0},
              get scrollY(){return view.document?.documentElement?.scrollTop??0},
              get pageXOffset(){return view.scrollX},
              get pageYOffset(){return view.scrollY},
              scrollTo(x,y){const root=view.document?.documentElement;if(root)moveViewport(x,y,false,root)},
              scrollBy(x,y){const root=view.document?.documentElement;if(root)moveViewport(x,y,true,root)},
              parent:globalThis,top:globalThis,length:0
            };
            view.scroll=view.scrollTo;
            Object.setPrototypeOf(view,EventTarget.prototype);
            if(host.blankFrame(id)){
              for(const name of Object.keys(blankIntrinsics))
                Object.defineProperty(view,name,{value:blankIntrinsics[name],writable:true,configurable:true});
              // Never forward frame navigation to the top-level Location.
              const navigate=value=>{
                if(active()&&host.blankFrame(id))frame.src=semanticString(value);
              };
              const frameLocation={
                get href(){return 'about:blank'},set href(value){navigate(value)},
                get protocol(){return 'about:'},get pathname(){return 'blank'},
                get origin(){return 'null'},get host(){return ''},get hostname(){return ''},
                get port(){return ''},get hash(){return ''},get search(){return ''},
                assign:navigate,replace:navigate,reload(){navigate('about:blank')},
                toString(){return this.href}
              };
              Object.defineProperty(view,'location',{enumerable:true,get:()=>frameLocation,set:navigate});
              // Initial same-origin frames share the realm and its task quota,
              // but timer handles and the callback receiver belong to the frame.
              const handles=new Set();
              const clear=handle=>{
                handle=handle|0;
                if(handles.delete(handle))host.clearTimer(handle);
              };
              function schedule(repeat,callback,delay,args){
                if(!active()||!host.blankFrame(id))return 0;
                const code=typeof callback==='function'?null:semanticString(callback);
                const handle=timer(repeat?host.interval:host.timeout,()=>{
                  if(!active()||!host.blankFrame(id)){clear(handle);return}
                  if(!repeat)handles.delete(handle);
                  if(code===null)Reflect.apply(callback,view,args);
                  else evaluateTimerSource(code);
                },delay,[]);
                handles.add(handle);
                return handle;
              }
              Object.assign(view,{
                setTimeout(callback,delay,...args){
                  if(!arguments.length)throw new TypeError('Missing timer handler');
                  return schedule(false,callback,delay,args);
                },
                setInterval(callback,delay,...args){
                  if(!arguments.length)throw new TypeError('Missing timer handler');
                  return schedule(true,callback,delay,args);
                },
                clearTimeout:clear,clearInterval:clear
              });
              view.globalThis=view;
            }
            view.window=view.self=view.frames=view;
            frameViews.set(frame,{version,view});
            return view;
          }
          Object.defineProperties(HTMLIFrameElement.prototype,{
            contentWindow:{get(){return frameView(this)}},
            contentDocument:{get(){return frameView(this)?.document??null}}
          });
          Object.defineProperty(globalThis,'length',{configurable:true,get(){return host.frameCount()}});
          const windowAccessors=new Map(),frameAccessors=new Map();
          let indexedFrames=0;
          function removePublished(table,key){
            const installed=table.get(key);
            if(!installed)return;
            table.delete(key);
            const current=Object.getOwnPropertyDescriptor(globalThis,key);
            if(current?.configurable&&current.get===installed.get&&current.set===installed.set)
              Reflect.deleteProperty(globalThis,key);
          }
          function publishAccessor(table,key,read){
            if(key in globalThis||!Object.isExtensible(globalThis))return;
            const descriptor={configurable:true,get:read,set(value){
              Object.defineProperty(globalThis,key,{value,writable:true,configurable:true,enumerable:true});
              table.delete(key);
            }};
            Object.defineProperty(globalThis,key,descriptor);
            table.set(key,descriptor);
          }
          function exposeFrameIndexes(count){
            const length=Math.min(4096,count);
            while(indexedFrames>length)removePublished(frameAccessors,String(--indexedFrames));
            while(indexedFrames<length){
              const index=indexedFrames++;
              publishAccessor(frameAccessors,String(index),()=>node(host.frameAt(index))?.contentWindow);
            }
          }
          function exposeNames(){
            const changes=host.newNames();
            if(!changes)return;
            const [added,removed,reset,frames]=changes;
            if(frames>=0)exposeFrameIndexes(frames);
            if(reset){
              const live=new Set(added);
              for(const key of windowAccessors.keys())if(!live.has(key))removePublished(windowAccessors,key);
            }else for(const key of removed)removePublished(windowAccessors,key);
            for(const key of added){
              if(key.startsWith('__page_')||String(key>>>0)===key)continue;
              if(windowAccessors.size>=4096&&!windowAccessors.has(key))continue;
              publishAccessor(windowAccessors,key,()=>lookupName(doc,key,true));
            }
          }
          host.namesHook(exposeNames);
          for(const key of ['setAttr','setAttrNS','setText','setHtml','setOuterHtml','markup','append','insert','remove',
            'write','resetDocument','tableEdit','placePart']){
            const original=host[key];
            host[key]=(...args)=>{
              try{return original(...args)}
              finally{
                if((key!=='setAttr'&&key!=='setAttrNS')||['id','name'].includes(args[1].toLowerCase()))exposeNames();
              }
            };
          }
          class XMLDocument extends Document {}
          function ownedNode(owner,id){return node(owner===doc?id:host.ownNode(idOf(owner),id))}
          const implementations=new WeakMap(),implementationOwners=new WeakMap();
          class DOMImplementation {
            constructor(){throw new TypeError('Illegal constructor')}
            hasFeature(){return true}
            createHTMLDocument(title){
              const result=node(host.htmlDocument());
              if(!result)throw new TypeError('Document limit exceeded');
              if(title!==undefined)result.title=String(title);
              return result;
            }
            createDocumentType(name,publicId='',systemId=''){
              name=semanticString(name);
              attributeName(name,null,false);
              return ownedNode(implementationOwners.get(this),host.newDoctype(name,String(publicId),String(systemId)));
            }
            createDocument(ns,name='',doctype=null){
              if(doctype!==null&&!(doctype instanceof DocumentType))throw new TypeError('Expected DocumentType');
              const type=ns==='http://www.w3.org/2000/svg'?'image/svg+xml':ns==='http://www.w3.org/1999/xhtml'?'application/xhtml+xml':'application/xml';
              const result=node(host.newDocument(type)),root=name?result.createElementNS(ns,name):null;
              if(doctype)result.appendChild(doctype);
              if(root)result.appendChild(root);
              return result;
            }
          }
          Object.defineProperty(Document.prototype,'implementation',{get(){
            if(!implementations.has(this)){
              const impl=Object.create(DOMImplementation.prototype);
              implementations.set(this,impl);implementationOwners.set(impl,this);
            }
            return implementations.get(this);
          }});
          Document.prototype.importNode=function(input,deep=false){
            if(input instanceof Attr)return copyAttribute(input,this);
            if(input instanceof Document||input instanceof ShadowRoot)throw new DOMException('Cannot import root','NotSupportedError');
            return cloneInto(this,input,deep);
          };
          Document.prototype.adoptNode=function(input){
            if(input instanceof Attr){
              if(input.ownerElement)input.ownerElement.removeAttributeNode(input);
              attributeState.get(input).document=this;
              return input;
            }
            if(input instanceof Document||input instanceof ShadowRoot)throw new DOMException('Cannot adopt root','NotSupportedError');
            if(input.parentNode)input.remove();
            host.ownNode(idOf(this),idOf(input));return input;
          };
          class DOMParser {
            parseFromString(text,type){
              const mime=semanticString(type).split(';')[0].trim().toLowerCase();
              if(!['text/html','application/xml','text/xml','application/xhtml+xml','image/svg+xml'].includes(mime))
                throw new TypeError('Unknown document type');
              const id=host.parseDetached(semanticString(text),mime);
              if(id<0)throw new TypeError('Document limit exceeded');
              return node(id);
            }
          }
          Object.assign(globalThis,{DOMParser,HTMLDocument:Document,XMLDocument,DOMImplementation});
        """;
}
