namespace Shone.Html5;

internal sealed partial class PageScript
{
    // Attached values always come from the arena. Only detached Attr values
    // and the JS identity of previously exposed attributes live in the realm.
    private const string AttributeBindings = """
          const attributeMaps=new WeakMap(), attributeState=new WeakMap(), attributeToken={};
          const xmlNS='http://www.w3.org/XML/1998/namespace', xmlnsNS='http://www.w3.org/2000/xmlns/';
          function attributeName(name,ns,qualified) {
            if(!/^[A-Za-z_:\u0080-\uffff][A-Za-z0-9_:.\u0080-\uffff-]*$/.test(name))
              throw new DOMException('Invalid attribute name','InvalidCharacterError');
            if(!qualified)return {name:name.toLowerCase(),local:name.toLowerCase(),prefix:null,ns:null};
            const parts=name.split(':'),prefix=parts.length>1?parts[0]:null;
            if(parts.length>2||parts.includes('')||(prefix&&!ns)||(prefix==='xml'&&ns!==xmlNS)||
                ((prefix==='xmlns'||name==='xmlns')!==(ns===xmlnsNS)))
              throw new DOMException('Invalid namespace','NamespaceError');
            return {name,local:parts[parts.length-1],prefix,ns};
          }
          class Attr extends Node {
            constructor(token,s) {
              super();
              if(token!==attributeToken)throw new TypeError('Illegal constructor');
              attributeState.set(this,{...s,owner:null,value:''});
            }
            get ownerElement(){return attributeState.get(this).owner}
            get ownerDocument(){return this.ownerElement?.ownerDocument??attributeState.get(this).document??doc}
            get parentNode(){return null}
            get isConnected(){return false}
            cloneNode(){return copyAttribute(this,this.ownerDocument)}
            isEqualNode(other){return other instanceof Attr&&this.namespaceURI===other.namespaceURI&&
              this.prefix===other.prefix&&this.localName===other.localName&&this.value===other.value}
            get nodeType(){return 2}
            get specified(){return true}
            get name(){return attributeState.get(this).name}
            get nodeName(){return this.name}
            get localName(){return attributeState.get(this).local}
            get prefix(){return attributeState.get(this).prefix}
            get namespaceURI(){return attributeState.get(this).ns}
            get value(){
              const s=attributeState.get(this);
              return s.owner?s.owner.getAttribute(s.name)??'':s.value;
            }
            set value(v){
              const s=attributeState.get(this);
              if(s.owner)s.owner.setAttribute(s.name,String(v));else s.value=String(v);
            }
            get nodeValue(){return this.value}
            set nodeValue(v){this.value=v??''}
            get textContent(){return this.value}
            set textContent(v){this.value=v??''}
          }
          function copyAttribute(item,owner){
            const copy=new Attr(attributeToken,{...attributeState.get(item),document:owner});
            copy.value=item.value;
            return copy;
          }
          function detachAttribute(el,name){
            if(!host.exactCase(idOf(el)))name=name.toLowerCase();
            const map=attributeMaps.get(el), item=map?.cache.get(name);
            if(!item)return;
            const s=attributeState.get(item);
            s.value=item.value;s.document=el.ownerDocument;s.owner=null;
            map.cache.delete(name);
          }
          class NamedNodeMap {
            constructor(token,owner){
              if(token!==attributeToken)throw new TypeError('Illegal constructor');
              this.owner=owner;this.cache=new Map();
            }
            get length(){return host.attributeCount(idOf(this.owner))}
            item(index){
              index=index>>>0;
              return index<this.length?this.getNamedItem(host.attributeName(idOf(this.owner),index)):null;
            }
            *[Symbol.iterator](){for(let i=0;i<this.length;i++)yield this.item(i)}
            getNamedItem(name){
              const el=this.owner, svg=host.svg(idOf(el));
              name=String(name);
              if(!host.exactCase(idOf(el)))name=name.toLowerCase();
              if(!el.hasAttribute(name))return null;
              if(this.cache.has(name))return this.cache.get(name);
              const ns=host.attrNamespace(idOf(el),name)??(svg&&name.startsWith('xlink:')?xlink:svg&&name.startsWith('xml:')?xmlNS:
                svg&&(name==='xmlns'||name.startsWith('xmlns:'))?xmlnsNS:null);
              const item=new Attr(attributeToken,{name,ns,prefix:ns&&name.includes(':')?name.split(':')[0]:null,
                  local:ns?name.slice(name.indexOf(':')+1):name});
              attributeState.get(item).owner=el;this.cache.set(name,item);
              return item;
            }
            getNamedItemNS(ns,key){
              ns=ns||null;key=String(key);
              for(const item of this)if(item.namespaceURI===ns&&item.localName===key)return item;
              return null;
            }
            setNamedItem(item){
              const s=attributeState.get(item);
              if(!s)throw new TypeError('Expected an attribute');
              if(s.owner&&s.owner!==this.owner)throw new DOMException('Already attached','InUseAttributeError');
              const old=this.getNamedItemNS(s.ns,s.local);
              if(old===item)return old;
              if(old){
                detachAttribute(this.owner,old.name);
                if(old.name!==item.name)this.owner.removeAttribute(old.name);
              }
              if(s.ns)host.setAttrNS(idOf(this.owner),item.name,s.value,s.ns);
              else this.owner.setAttribute(item.name,s.value);
              s.owner=this.owner;this.cache.set(item.name,item);
              return old;
            }
            setNamedItemNS(item){return this.setNamedItem(item)}
            removeNamedItem(name){
              const item=this.getNamedItem(name);
              if(!item)throw new DOMException('Missing attribute','NotFoundError');
              this.owner.removeAttribute(item.name);return item;
            }
            removeNamedItemNS(ns,key){
              const item=this.getNamedItemNS(ns,key);
              if(!item)throw new DOMException('Missing attribute','NotFoundError');
              return this.removeNamedItem(item.name);
            }
          }
          Object.assign(Document.prototype,{
            createAttribute(name){
              if(!arguments.length)throw new TypeError('Missing name');
              name=semanticString(name);
              const info=attributeName(name,null,false);
              if(this instanceof XMLDocument)info.local=info.name=name;
              return new Attr(attributeToken,{...info,document:this});
            },
            createAttributeNS(ns,name){
              if(arguments.length<2)throw new TypeError('Missing name');
              return new Attr(attributeToken,{...attributeName(String(name),ns||null,true),document:this});
            }
          });
          Object.defineProperty(Element.prototype,'attributes',{get(){
            let result=attributeMaps.get(this);
            if(!result){
              // Indexed and legacy named properties are live. Built-in
              // members (notably length and item) keep their normal priority.
              const lookup=(map,key)=>typeof key!=='string'?null:
                String(key>>>0)===key?map.item(key):map.getNamedItem(key);
              result=new Proxy(new NamedNodeMap(attributeToken,this),{
                get(map,key,receiver){
                  return Reflect.has(map,key)?Reflect.get(map,key,receiver):lookup(map,key)??undefined;
                },
                has(map,key){return Reflect.has(map,key)||lookup(map,key)!==null},
                getOwnPropertyDescriptor(map,key){
                  if(Reflect.has(map,key))return Reflect.getOwnPropertyDescriptor(map,key);
                  if(!Reflect.isExtensible(map))return undefined;
                  const value=lookup(map,key);
                  if(value!==null)return {value,configurable:true,enumerable:String(key>>>0)===key};
                }
              });
              attributeMaps.set(this,result);
            }
            return result;
          }});
          Object.assign(Element.prototype,{
            hasAttributes(){return host.attributeCount(idOf(this))!==0},
            getAttributeNode(name){return this.attributes.getNamedItem(name)},
            getAttributeNodeNS(ns,key){return this.attributes.getNamedItemNS(ns,key)},
            getAttributeNames(){return Array.from(this.attributes,item=>item.name)},
            setAttributeNode(item){return this.attributes.setNamedItem(item)},
            setAttributeNodeNS(item){return this.attributes.setNamedItemNS(item)},
            removeAttributeNode(item){
              if(!attributeState.has(item))throw new TypeError('Expected an attribute');
              if(item.ownerElement!==this)throw new DOMException('Not attached','NotFoundError');
              return this.attributes.removeNamedItem(item.name);
            },
            getAttributeNS(ns,key){return this.getAttributeNodeNS(ns,key)?.value??null},
            hasAttributeNS(ns,key){return this.getAttributeNodeNS(ns,key)!==null},
            removeAttributeNS(ns,key){
              const attr=this.getAttributeNodeNS(ns,key);
              if(attr)this.removeAttributeNode(attr);
            },
            setAttributeNS(ns,name,value){
              const item=this.ownerDocument.createAttributeNS(ns,name);
              const current=this.getAttributeNodeNS(ns,item.localName);
              if(current&&current.name===item.name){current.value=value;return;}
              item.value=value;this.setAttributeNode(item);
            }
          });
        """;
}
