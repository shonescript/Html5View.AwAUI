using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    private static void BindDocuments(JsEngine engine, DomTree dom)
    {
        engine.SetFunction<int,string>("__page_docType", dom.ContentType);
        engine.SetFunction<int,int>("__page_documentOwner", dom.DocumentOwner);
        engine.SetFunction<int,int,int>("__page_ownNode", dom.OwnNode);
        engine.SetFunction<int,string>("__page_qualifiedName",dom.QualifiedTag);
        engine.SetFunction<int,bool>("__page_exactCase",dom.ExactCase);
        engine.SetFunction<int,string?>("__page_namespaceOf",dom.NamespaceOf);
        engine.SetFunction<int,string,string?>("__page_attrNamespace",dom.AttributeNamespace);
        engine.SetFunction<int,string,string?,JsValue>("__page_recordNamespace",(id,key,ns) =>
        {
            dom.SetNamespace(id,key,ns);
            return default;
        });
        engine.SetFunction<string,string,int>("__page_qualifiedElement",dom.QualifiedElement);
        engine.SetFunction<string,int>("__page_newDocument",dom.NewDocument);
        engine.SetFunction<string,string,string,int>("__page_newDoctype",dom.NewDoctype);
        engine.SetFunction<int,string>("__page_doctypeName", id => dom.DoctypeInfo(id).Name);
        engine.SetFunction<int,string>("__page_doctypePublic", id => dom.DoctypeInfo(id).PublicId);
        engine.SetFunction<int,string>("__page_doctypeSystem", id => dom.DoctypeInfo(id).SystemId);
        engine.SetFunction<string,string,int>("__page_parseDetached",dom.ParseDetached);
    }

    private const string DocumentBindings = """
          let globalKeys=0;
          function exposeNames(){
            const keys=host.newNames();
            if(!keys)return;
            for(const key of keys){
              if(key in globalThis||key.startsWith('__page_')||globalKeys>=4096)continue;
              Object.defineProperty(globalThis,key,{
                configurable:true,
                get(){return node(host.byId(key))??lookupName(doc,key)},
                set(value){Object.defineProperty(globalThis,key,{value,writable:true,configurable:true,enumerable:true})}
              });
              globalKeys++;
            }
          }
          host.namesHook(exposeNames);
          for(const key of ['setAttr','setHtml','setOuterHtml','markup','append','insert']){
            const original=host[key];
            host[key]=(...args)=>{
              const result=original(...args);
              if(key!=='setAttr'||args[1]==='id'||args[1]==='name')exposeNames();
              return result;
            };
          }
          class XMLDocument extends Document {}
          function ownedNode(owner,id){return node(owner===doc?id:host.ownNode(idOf(owner),id))}
          const implementations=new WeakMap(),implementationOwners=new WeakMap();
          class DOMImplementation {
            constructor(){throw new TypeError('Illegal constructor')}
            hasFeature(){return true}
            createHTMLDocument(title){
              const result=node(host.parseDetached('<!doctype html><html><head></head><body></body></html>','text/html'));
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
            if(input instanceof Document||input instanceof ShadowRoot)throw new DOMException('Cannot import root','NotSupportedError');
            return ownedNode(this,host.clone(idOf(input),!!deep));
          };
          Document.prototype.adoptNode=function(input){
            if(input instanceof Document||input instanceof ShadowRoot)throw new DOMException('Cannot adopt root','NotSupportedError');
            if(input.parentNode)input.remove();
            host.ownNode(idOf(this),idOf(input));return input;
          };
          class DOMParser {
            parseFromString(text,type){
              const mime=semanticString(type).split(';')[0].trim().toLowerCase();
              if(!['text/html','application/xml','text/xml','application/xhtml+xml','image/svg+xml'].includes(mime))
                throw new TypeError('Unknown document type');
              return node(host.parseDetached(semanticString(text),mime));
            }
          }
          Object.assign(globalThis,{DOMParser,HTMLDocument:Document,XMLDocument,DOMImplementation});
        """;
}
