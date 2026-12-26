using System.Runtime.InteropServices;
using Jaunt;

namespace Shone.Html5;

internal sealed partial class DomTree
{
    // Keep tree traversal and matching in the DOM. Returning every descendant
    // to the VM made even a single-class lookup pay for thousands of callbacks.
    internal JsValue CollectElements(ref JsCallContext context)
    {
        int root = context.GetInt32(0);
        string kind = context.GetString(1)!;
        string name = context.GetString(2)!;
        string? ns = context.GetString(3);
        string lower = kind == "tag" ? name.ToLowerInvariant() : name;
        const string spaces = " \t\r\n\f";
        Dictionary<string, int>? classes = null;
        if (kind == "class")
        {
            if (name.Length > 65536) throw context.TypeError("Class query limit exceeded");
            classes = new(StringComparer.Ordinal);
            foreach (var range in name.AsSpan().SplitAny(spaces))
                if (range.Start.Value < range.End.Value) classes.TryAdd(name[range], -1);
            if (classes.Count == 0) return context.CreateArray([]);
        }
        List<JsValue> result = [];
        for (int id = FirstChild(root); id >= 0; id = NextWithin(root, id))
        {
            if (!IsElement(id)) continue;
            bool matches = kind switch
            {
                "tag" => name == "*" || (ExactCase(id) ? QualifiedTag(id) == name : Tag(id) == lower),
                "ns" => (ns == "*" || NamespaceOf(id) == ns) && (name == "*" ||
                    (_qualified.TryGetValue(id, out var item)
                        ? item.Name.AsSpan(item.Name.IndexOf(':') + 1).SequenceEqual(name) : Tag(id) == name)),
                "class" => HasClasses(id, classes!),
                "name" => NamespaceOf(id) == "http://www.w3.org/1999/xhtml" && Attribute(id, "name") == name,
                "links" => Tag(id) is "a" or "area" && !IsSvg(id) && Attribute(id, "href") != null,
                "anchors" => Tag(id) == "a" && !IsSvg(id) && Attribute(id, "name") != null,
                _ => false
            };
            if (matches) result.Add(id);
        }
        return context.CreateArray(CollectionsMarshal.AsSpan(result));

        bool HasClasses(int id, Dictionary<string, int> wanted)
        {
            if (Attribute(id, "class") is not { Length: > 0 } value) return false;
            int remaining = wanted.Count;
            var lookup = wanted.GetAlternateLookup<ReadOnlySpan<char>>();
            foreach (var range in value.AsSpan().SplitAny(spaces))
            {
                var word = value.AsSpan(range);
                if (!lookup.TryGetValue(word, out var seen) || seen == id) continue;
                lookup[word] = id;
                if (--remaining == 0) return true;
            }
            return false;
        }
    }
}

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
          function elementList(parent,kind,name='',ns=null){
            const root=idOf(parent);
            return liveQuery(()=>host.collectElements(root,kind,name,ns),kind==='name');
          }
          for(const type of [Document,Element])Object.assign(type.prototype,{
            getElementsByTagName(value){
              return elementList(this,'tag',semanticString(value));
            },
            getElementsByTagNameNS(ns,value){
              return elementList(this,'ns',semanticString(value),ns==null?null:semanticString(ns)||null);
            },
            getElementsByClassName(value){
              return elementList(this,'class',semanticString(value));
            }
          });
          Document.prototype.getElementsByName=function(name){
            return elementList(this,'name',semanticString(name));
          };
          for(const [prop,tag] of [['forms','form'],['images','img'],['scripts','script'],['embeds','embed'],['links'],['anchors']]){
            const cache=new WeakMap();
            Object.defineProperty(Document.prototype,prop,{get(){
              if(!cache.has(this))cache.set(this,tag?elementList(this,'tag',tag):elementList(this,prop));
              return cache.get(this);
            }});
          }
          Object.defineProperty(Document.prototype,'plugins',{get(){return this.embeds}});
        """;
}
