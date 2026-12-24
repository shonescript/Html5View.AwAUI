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
            function namedItem(name){
              name=semanticString(name);
              if(!name)return null;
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
            if(nodesOnly)target.forEach=Array.prototype.forEach;
            else target.namedItem=namedItem;
            Object.setPrototypeOf(target,nodesOnly?NodeList.prototype:HTMLCollection.prototype);
            return new Proxy(target,{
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
          function descendants(parent,matches,nodesOnly=false){
            const root=idOf(parent);
            return liveQuery(()=>host.collect(root,'*',true).filter(matches),nodesOnly);
          }
          for(const type of [Document,Element])Object.assign(type.prototype,{
            getElementsByTagName(value){
              const name=semanticString(value),lower=name.toLowerCase();
              return descendants(this,id=>name==='*'||host.tag(id)===(host.svg(id)?name:lower));
            },
            getElementsByTagNameNS(ns,value){
              const name=semanticString(value);
              return descendants(this,id=>(name==='*'||host.tag(id)===name)&&
                (ns==='*'||ns===(host.svg(id)?'http://www.w3.org/2000/svg':'http://www.w3.org/1999/xhtml')));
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
