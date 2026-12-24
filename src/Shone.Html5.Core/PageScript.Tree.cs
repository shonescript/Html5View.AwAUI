using System.Runtime.InteropServices;
using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    private static void BindTree(JsEngine engine, DomTree dom)
    {
        engine.SetFunction<int, string>("__page_expose", dom.Expose);
        engine.SetFunction<int, int>("__page_attributeCount", dom.AttributeCount);
        engine.SetFunction<int, int, string>("__page_attributeName", dom.AttributeName);
        engine.SetFunction<int>("__page_fragment", dom.CreateFragment);
        engine.SetFunction<string, int>("__page_comment", dom.CreateComment);
        engine.SetFunction<int, int>("__page_content", dom.TemplateContent);
        engine.SetFunction<int, int>("__page_last", dom.LastChild);
        engine.SetFunction<int>("__page_root", () => dom.DocumentElement);
        engine.SetFunction<int>("__page_body", () => dom.Body);
        engine.SetFunction<int>("__page_head", () => dom.Head);
        engine.SetFunction<int>("__page_doctype", () => dom.Doctype);
        engine.SetFunction<int, bool, int>("__page_clone", dom.Clone);
        engine.SetFunction<int, int, bool>("__page_equal", dom.EqualNode);
        engine.SetFunction<int, int, string, JsValue>("__page_markup", (parent, before, html) => { dom.InsertMarkup(parent, before, html); return default; });
        engine.SetFunction<int, string, int>("__page_query", dom.QueryWithin);
        engine.SetFunction<int, string, int>("__page_scopedId", dom.ScopedId);
        engine.SetFunction<int, string, bool>("__page_matches", dom.Matches);
        engine.SetFunction<int, string>("__page_html", dom.InnerHtml);
        engine.SetFunction<int, string>("__page_outerHtml", dom.OuterHtml);
        engine.SetFunction<int, string, JsValue>("__page_setOuterHtml", (id, html) => { dom.SetOuterHtml(id, html); return default; });
        engine.SetFunction<int, string, JsValue>("__page_setHtml", (id, html) => { dom.SetInnerHtml(id, html); return default; });
        engine.SetFunction<int, double>("__page_version", dom.ChildVersion);
        engine.SetFunction<double>("__page_queryRevision", () => dom.QueryRevision);
        engine.SetFunction<int>("__page_prepareCanvas", dom.PrepareCanvas);
        engine.SetFunction<int,int>("__page_formOwner",dom.FormOwner);
        engine.SetFunction("__page_formControls", (ref JsCallContext c) =>
        {
            List<JsValue> controls=[];
            foreach(int id in dom.FormControls(c.GetInt32(0))) controls.Add(id);
            return c.CreateArray(CollectionsMarshal.AsSpan(controls));
        });
        engine.SetFunction("__page_collect", (ref JsCallContext c) =>
        {
            int parent = c.GetInt32(0);
            List<JsValue> result = [];
            if (c.GetString(1) is { } selector) dom.Select(parent, selector, result);
            else
            {
                bool elements = c.GetBoolean(2);
                for (int i = dom.FirstChild(parent); i >= 0; i = dom.NextSibling(i))
                    if (!elements || dom.IsElement(i)) result.Add(i);
            }
            return c.CreateArray(CollectionsMarshal.AsSpan(result));
        });
    }

    private const string TreeBindings = """
          class Text extends Node {
            get data() { return this.textContent; }
            set data(v) { this.textContent = v; }
            get length() { return this.data.length; }
          }
          class Comment extends Node {
            get data() { return this.textContent; }
            set data(v) { this.textContent = v; }
            get length() { return this.data.length; }
          }
          class DocumentType extends Node {
            get name() { return 'html'; }
            get textContent() { return null; }
            set textContent(value) {}
          }
          class DocumentFragment extends Node {
            getElementById(id) { return node(host.scopedId(idOf(this), String(id))); }
          }
          function characterOffset(text, index) {
            index = index >>> 0;
            if(index > text.length) throw new DOMException('Invalid offset','IndexSizeError');
            return index;
          }
          for(const type of [Text,Comment]) Object.assign(type.prototype,{
            substringData(start,count) {
              const i=characterOffset(this,start);
              return this.data.slice(i,i+(count>>>0));
            },
            replaceData(start,count,value) {
              const i=characterOffset(this,start), old=this.data;
              this.data=old.slice(0,i)+String(value)+old.slice(i+(count>>>0));
            },
            deleteData(start,count) { this.replaceData(start,count,''); },
            insertData(start,value) { this.replaceData(start,0,value); },
            appendData(value) { this.data+=String(value); }
          });
          Text.prototype.splitText=function(index) {
            const i=characterOffset(this,index), rest=doc.createTextNode(this.data.slice(i));
            if(this.parentNode)this.parentNode.insertBefore(rest,this.nextSibling);
            this.data=this.data.slice(0,i);
            return rest;
          };
          Object.defineProperty(Text.prototype,'wholeText',{get(){
            let current=this, result='';
            while(current.previousSibling instanceof Text)current=current.previousSibling;
            for(;current instanceof Text;current=current.nextSibling)result+=current.data;
            return result;
          }});
          Object.assign(Node.prototype,{
            isSameNode(other){return other===this},
            isEqualNode(other){return other!=null && host.equal(idOf(this),idOf(other))},
            normalize(){
              for(let child=this.firstChild;child;){
                if(child instanceof Text) {
                  if(child.length===0){const next=child.nextSibling;child.remove();child=next;continue;}
                  let value=child.data;
                  while(child.nextSibling instanceof Text) {
                    const next=child.nextSibling;value+=next.data;next.remove();
                  }
                  if(value!==child.data)child.data=value;
                } else if(child.firstChild)child.normalize();
                child=child.nextSibling;
              }
            }
          });
          function adjacent(el,position,value,kind) {
            let parent, before;
            switch(String(position).toLowerCase()){
              case 'beforebegin':parent=el.parentNode;before=el;break;
              case 'afterend':parent=el.parentNode;before=el.nextSibling;break;
              case 'afterbegin':parent=el;before=el.firstChild;break;
              case 'beforeend':parent=el;before=null;break;
              default:throw new DOMException('Invalid insertion position','SyntaxError');
            }
            if(kind==='html'){
              if(!parent || parent.nodeType===9)throw new DOMException('Invalid context','NoModificationAllowedError');
              host.markup(idOf(parent),before?idOf(before):-1,String(value));
              return;
            }
            if(!parent)return kind==='element'?null:undefined;
            if(parent.nodeType===9)throw new DOMException('Document insertion','HierarchyRequestError');
            if(kind==='element')return parent.insertBefore(value,before);
            parent.insertBefore(doc.createTextNode(String(value)),before);
          }
          const xlink='http://www.w3.org/1999/xlink';
          Object.assign(Element.prototype,{
            insertAdjacentHTML(position,html){
              if(arguments.length<2)throw new TypeError('Missing markup');
              adjacent(this,position,html,'html');
            },
            insertAdjacentText(position,text){
              if(arguments.length<2)throw new TypeError('Missing text');
              adjacent(this,position,text,'text');
            },
            insertAdjacentElement(position,element){
              if(!(element instanceof Element))throw new TypeError('Expected an element');
              return adjacent(this,position,element,'element');
            },
          });
          class HTMLTemplateElement extends HTMLElement {
            get content() { return node(host.content(idOf(this))); }
          }
          class HTMLTitleElement extends HTMLElement {
            get text() { return this.textContent; }
            set text(value) { this.textContent = String(value); }
          }
          semanticTypes.title = HTMLTitleElement;
          class Document extends Node {
            get readyState() { return readyState; }
            getElementById(id) { return node(host.byId(String(id))); }
            createElement(tag) { return node(host.element(String(tag).toLowerCase())); }
            createElementNS(ns, tag) {
              if (ns === 'http://www.w3.org/2000/svg') return node(host.svgElement(String(tag)));
              if (ns === 'http://www.w3.org/1999/xhtml') return this.createElement(tag);
              throw new DOMException('Unsupported namespace','NotSupportedError');
            }
            createTextNode(text) { return node(host.textNode(String(text))); }
            createComment(text) { return node(host.comment(String(text))); }
            createDocumentFragment() { return node(host.fragment()); }
            get body() { return node(host.body()); }
            get head() { return node(host.head()); }
            get documentElement() { return node(host.root()); }
            get doctype() { return node(host.doctype()); }
            get textContent() { return null; }
            set textContent(value) {}
            get title() {
              const title = this.querySelector('title');
              return title ? title.textContent.replace(/[\t\n\r\f ]+/g, ' ').replace(/^ | $/g, '') : '';
            }
            set title(value) {
              let title = this.querySelector('title');
              if (!title && this.head) title = this.head.appendChild(this.createElement('title'));
              if (title) title.textContent = String(value);
            }
          }
          for (const [name, value] of Object.entries({ELEMENT_NODE:1, TEXT_NODE:3, COMMENT_NODE:8,
              DOCUMENT_NODE:9, DOCUMENT_TYPE_NODE:10, DOCUMENT_FRAGMENT_NODE:11})) {
            Object.defineProperty(Node, name, {value, enumerable:true});
            Object.defineProperty(Node.prototype, name, {value, enumerable:true});
          }
          // Cache handles, not wrappers. Live lists refresh lazily after a structural change;
          // querySelectorAll always captures a static tree-order snapshot.
          const classes = new WeakMap(), dataMaps = new WeakMap();
          function tokenList(el) {
            const read = () => [...new Set(el.className.split(/[ \r\n\t\f]+/).filter(Boolean))];
            function checked(tokens) {
              const names = tokens.map(String);
              for(const name of names) {
                if (!name) throw new DOMException('Empty token','SyntaxError');
                if (/[ \r\n\t\f]/.test(name)) throw new DOMException('Whitespace','InvalidCharacterError');
              }
              return names;
            }
            return new Proxy({
              get length(){return read().length},
              get value(){return el.className},
              set value(v){el.className=v},
              toString(){return el.className},
              item(i){return read()[i>>>0]??null},
              contains(name){return read().includes(String(name))},
              add(...tokens){el.className=[...new Set([...read(),...checked(tokens)])].join(' ')},
              remove(...tokens){const drop=checked(tokens);el.className=read().filter(n=>!drop.includes(n)).join(' ')},
              toggle(token,force) {
                const [key]=checked([token]), has=this.contains(key);
                const next=force===undefined?!has:!!force;
                if (has!==next) next?this.add(key):this.remove(key);
                return next;
              },
              [Symbol.iterator](){return read()[Symbol.iterator]()}
            },{get(target,key,receiver){
              return typeof key==='string' && String(key>>>0)===key ? read()[key] : Reflect.get(target,key,receiver);
            }});
          }
          function dataAttributes(el) {
            const name = key => 'data-'+key.replace(/[A-Z]/g, x=>'-'+x.toLowerCase());
            return new Proxy(Object.create(null),{
              get(_,key){if(typeof key==='string')return el.getAttribute(name(key))??undefined},
              set(_,key,v){
                if(typeof key!=='string')return false;
                if(/-[a-z]/.test(key))throw new DOMException('Invalid key','SyntaxError');
                el.setAttribute(name(key),String(v));return true;
              },
              has(_,key){return typeof key==='string'&&el.hasAttribute(name(key))},
              deleteProperty(_,key){if(typeof key==='string')el.removeAttribute(name(key));return true}
            });
          }
          Object.defineProperties(Element.prototype,{
            classList:{get(){if(!classes.has(this))classes.set(this,tokenList(this));return classes.get(this)}},
            dataset:{get(){if(!dataMaps.has(this))dataMaps.set(this,dataAttributes(this));return dataMaps.get(this)}}
          });
          const childLists = new WeakMap(), elementLists = new WeakMap();
          function collection(parent, elements, selector, snapshot) {
            const root = idOf(parent);
            let version = -1, data = snapshot ?? (selector === null ? null : host.collect(root, selector, true));
            function read() {
              if (selector === null) {
                const current = host.version(root);
                if (current !== version) { data = host.collect(root, null, elements); version = current; }
              }
              return data;
            }
            return new Proxy({
              get length() { return read().length; },
              item(index) { const id = read()[index >>> 0]; return id === undefined ? null : node(id); },
              *[Symbol.iterator]() { for (let i = 0; i < read().length; ++i) yield node(read()[i]); },
              forEach(callback, self) { let i = 0; for (const entry of this) callback.call(self, entry, i++, this); }
            }, {get(target, key, receiver) {
              if (typeof key === 'string' && String(key >>> 0) === key) {
                const id = read()[key]; return id === undefined ? undefined : node(id);
              }
              return Reflect.get(target, key, receiver);
            }});
          }
          function childrenOf(parent, elements) {
            const lists = elements ? elementLists : childLists;
            let list = lists.get(parent);
            if (!list) lists.set(parent, list = collection(parent, elements, null));
            return list;
          }
          function firstElement(id, next) {
            while (id >= 0 && host.tag(id)[0] === '#') id = next(id);
            return node(id);
          }
          function insertSequence(parent, before, values, remove, replace=false) {
            const incoming = values.map(x => x instanceof Node ? x : doc.createTextNode(String(x)));
            for (const child of incoming) {
              if (child.nodeType === 9 || child.contains(parent)) throw new TypeError('Invalid insertion');
            }
            if(parent.nodeType===9){
              let elements=replace?0:parent.childElementCount;
              for(const child of new Set(incoming)){
                if(child.nodeType===3 || (child.nodeType===1 && (replace||child.parentNode!==parent) && ++elements>1))
                  throw new DOMException('Invalid document children','HierarchyRequestError');
              }
            }
            const moving = new Set(incoming);
            while (before && moving.has(before)) before = before.nextSibling;
            const fragment = doc.createDocumentFragment();
            for (const child of incoming) fragment.appendChild(child);
            if(replace)while(parent.firstChild)parent.removeChild(parent.firstChild);
            if (remove && remove.parentNode === parent) parent.removeChild(remove);
            parent.insertBefore(fragment, before);
          }
          for (const type of [Element, Text, Comment, DocumentType]) Object.assign(type.prototype, {
            before(...values) {
              if (this.parentNode) insertSequence(this.parentNode, this, values);
            },
            after(...values) {
              if (this.parentNode) insertSequence(this.parentNode, this.nextSibling, values);
            },
            replaceWith(...values) {
              if (this.parentNode) insertSequence(this.parentNode, this.nextSibling, values, this);
            }
          });
          for (const type of [Element, Text, Comment]) Object.defineProperties(type.prototype, {
            nextElementSibling: {get() { return firstElement(host.next(idOf(this)), host.next); }},
            previousElementSibling: {get() { return firstElement(host.previous(idOf(this)), host.previous); }}
          });
          for (const type of [Document, Element, DocumentFragment]) {
            Object.defineProperties(type.prototype, {
              children: {get() { return childrenOf(this, true); }},
              childElementCount: {get() { return this.children.length; }},
              firstElementChild: {get() { return firstElement(host.first(idOf(this)), host.next); }},
              lastElementChild: {get() { return firstElement(host.last(idOf(this)), host.previous); }}
            });
            Object.assign(type.prototype, {
              replaceChildren(...values) { insertSequence(this,null,values,null,true); },
              append(...values) { insertSequence(this, null, values); },
              prepend(...values) { insertSequence(this, this.firstChild, values); },
              querySelector(selector) { return node(host.query(idOf(this), String(selector))); },
              querySelectorAll(selector) { return collection(this, true, String(selector)); }
            });
          }
        """;
}
