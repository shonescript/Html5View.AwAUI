namespace Shone.Html5;

internal sealed partial class PageScript
{
    private const string CollectionBindings = """
          class NodeList {
            constructor(){throw new TypeError('Illegal constructor')}
          }
          globalThis.NodeList=NodeList;
          function liveQuery(select,nodesOnly=false) {
            let revision=-1, values;
            function read(){
              const version=host.queryRevision();
              if(version!==revision){values=select();revision=version}
              return values;
            }
            return collectionView(read,nodesOnly);
          }
          function collectionView(read,nodesOnly,resolveName){
            function namedItem(name){
              name=semanticString(name);
              if(!name)return null;
              if(resolveName){
                const entry=resolveName(name);
                return node(typeof entry==='number'?entry:entry[0]);
              }
              for(const id of read()){
                if(host.attr(id,'id')===name||(!host.svg(id)&&host.attr(id,'name')===name))return node(id);
              }
              return null;
            }
            const target={
              get length(){return read().length},
              item(index){return node(read()[index>>>0]??-1)},
              *[Symbol.iterator](){for(let i=0;i<read().length;i++)yield node(read()[i])}
            };
            if(nodesOnly){
              for(const name of ['forEach','keys','values','entries'])target[name]=Array.prototype[name];
            }
            else target.namedItem=namedItem;
            Object.setPrototypeOf(target,nodesOnly?NodeList.prototype:HTMLCollection.prototype);
            for(const key of Object.keys(target))Object.defineProperty(target,key,{enumerable:false});
            return new Proxy(target,{
              ownKeys(o){return [...read().map((_,i)=>String(i)),...Reflect.ownKeys(o)]},
              getOwnPropertyDescriptor(o,key){
                if(typeof key==='string'&&String(key>>>0)===key&&(key>>>0)<o.length)
                  return {value:o.item(key),enumerable:true,configurable:true};
                return Reflect.getOwnPropertyDescriptor(o,key);
              },
              set(o,key,value,receiver){
                if(typeof key==='string'&&String(key>>>0)===key)return false;
                return Reflect.set(o,key,value,receiver);
              },
              get(o,key,receiver){
                if(typeof key!=='string'||key in o)return Reflect.get(o,key,receiver);
                if(String(key>>>0)===key)return o.item(key)??undefined;
                if(!nodesOnly)return namedItem(key)??undefined;
              },
              has(o,key){
                if(typeof key!=='string'||key in o)return key in o;
                if(String(key>>>0)===key)return (key>>>0)<o.length;
                return !nodesOnly&&namedItem(key)!==null;
              }
            });
          }
          const formLists=new WeakMap();
          function formIndex(form){
            let index=formLists.get(form);
            if(!index){
              const id=idOf(form);
              let revision=-1,controls,names;
              function read(){
                const version=host.queryRevision();
                if(revision!==version){
                  controls=host.formControls(id);
                  revision=version;
                  names=undefined;
                }
                return controls;
              }
              function named(key){
                const items=read();
                if(!names){
                  const map=new Map();
                  function add(name,id){
                    if(!name)return;
                    const before=map.get(name);
                    if(before===undefined)map.set(name,id);
                    else if(typeof before==='number')map.set(name,[before,id]);
                    else before.push(id);
                  }
                  for(const control of items){
                    const id=host.attr(control,'id'),name=host.attr(control,'name');
                    add(id,control);
                    if(name!==id)add(name,control);
                  }
                  names=map;
                }
                return names.get(key)??-1;
              }
              formLists.set(form,index={list:collectionView(read,false,named),named});
            }
            return index;
          }
          function formList(form){return formIndex(form).list}
          function lookupName(owner,key,windowName=false){
            if(!namedPropertiesReady||typeof key!=='string'||!key||owner instanceof XMLDocument)return;
            const form=owner instanceof HTMLFormElement;
            if(form&&String(key>>>0)===key)return formList(owner).item(key)??undefined;
            const root=idOf(owner);
            const select=form?formIndex(owner).named:null;
            let values=form?select(key):host.namedNodes(root,key,windowName);
            if(typeof values==='number'){
              if(values<0)return;
              const result=node(values);
              if(!form&&typeof HTMLIFrameElement==='function'&&result instanceof HTMLIFrameElement&&(!windowName||host.attr(values,'name')===key))
                return frameView(result)??undefined;
              return result;
            }
            let revision=host.queryRevision();
            return collectionView(()=>{
              const version=host.queryRevision();
              if(version!==revision){
                values=form?select(key):host.namedNodes(root,key,windowName);
                if(typeof values==='number')values=values<0?[]:[values];
                revision=version;
              }
              return values;
            },form);
          }
          function namedWrapper(target){
            const proxy=new Proxy(target,{
              get(o,k,receiver){return k in o?Reflect.get(o,k,receiver):lookupName(proxy,k)},
              has(o,k){return k in o||lookupName(proxy,k)!==undefined},
              getOwnPropertyDescriptor(o,k){
                if(k in o)return Reflect.getOwnPropertyDescriptor(o,k);
                const value=lookupName(proxy,k);
                if(value!==undefined&&Object.isExtensible(o))return {value,writable:true,configurable:true};
              }
            });
            return proxy;
          }
          function descendants(parent,matches,nodesOnly=false){
            const root=idOf(parent);
            return liveQuery(()=>host.collect(root,'*',true).filter(matches),nodesOnly);
          }
          for(const type of [Document,Element])Object.assign(type.prototype,{
            getElementsByTagName(value){
              const name=semanticString(value),lower=name.toLowerCase();
              return descendants(this,id=>name==='*'||(host.exactCase(id)?host.qualifiedName(id)===name:host.tag(id)===lower));
            },
            getElementsByTagNameNS(ns,value){
              const name=semanticString(value);
              return descendants(this,id=>(name==='*'||node(id).localName===name)&&
                (ns==='*'||(ns||null)===host.namespaceOf(id)));
            },
            getElementsByClassName(value){
              const words=semanticString(value).split(/[ \r\n\t\f]+/).filter(Boolean);
              return descendants(this,id=>{
                if(!words.length)return false;
                const list=(host.attr(id,'class')??'').split(/[ \r\n\t\f]+/);
                return words.every(word=>list.includes(word));
              });
            }
          });
          Document.prototype.getElementsByName=function(name){
            name=semanticString(name);
            return descendants(this,id=>!host.svg(id)&&host.attr(id,'name')===name,true);
          };
          for(const [prop,tag] of [['forms','form'],['images','img'],['scripts','script']]){
            const cache=new WeakMap();
            Object.defineProperty(Document.prototype,prop,{get(){
              if(!cache.has(this))cache.set(this,this.getElementsByTagName(tag));
              return cache.get(this);
            }});
          }
        """;
}
