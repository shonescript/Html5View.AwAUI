using System.Runtime.InteropServices;
using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    private void BindTree(JsEngine engine, DomTree dom)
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
        engine.SetFunction("__page_clone", (ref JsCallContext c) =>
        {
            List<(int Owner, int Root)>? roots = dom.HasShadow ? [] : null;
            int copy = dom.Clone(c.GetInt32(0), c.GetBoolean(1), roots);
            if (roots is not { Count: > 0 }) return copy;
            var ids = new JsValue[1 + 2 * roots.Count];
            ids[0] = copy;
            for (int i = 0; i < roots.Count; i++)
            {
                ids[i * 2 + 1] = roots[i].Owner;
                ids[i * 2 + 2] = roots[i].Root;
            }
            return c.CreateArray(ids);
        });
        engine.SetFunction<int, int, bool>("__page_equal", dom.EqualNode);
        engine.SetFunction<int, int, bool>("__page_insertionCycle", dom.InsertionCycle);
        engine.SetFunction<int, int, string, JsValue>("__page_markup", (parent, before, html) => { dom.InsertMarkup(parent, before, html); return default; });
        engine.SetFunction<int, string, int>("__page_query", dom.QueryWithin);
        engine.SetFunction<int, string, int>("__page_scopedId", dom.ScopedId);
        engine.SetFunction<int, string, bool>("__page_matches", dom.Matches);
        engine.SetFunction<int, string>("__page_html", dom.InnerHtml);
        engine.SetFunction("__page_shadowHtml", (ref JsCallContext c) =>
        {
            if (c.ArgumentCount > 66) throw c.TypeError("Too many shadow roots.");
            HashSet<int>? roots = c.ArgumentCount > 2 ? [] : null;
            for (int i = 2; i < c.ArgumentCount; i++) roots!.Add(c.GetInt32(i));
            return dom.Serialize(c.GetInt32(0), false, c.GetBoolean(1), roots);
        });
        engine.SetFunction<int, string>("__page_outerHtml", dom.OuterHtml);
        engine.SetFunction<int, string, JsValue>("__page_setOuterHtml", (id, html) => { dom.SetOuterHtml(id, html); return default; });
        engine.SetFunction("__page_setHtml", (ref JsCallContext c) =>
        {
            dom.SetInnerHtml(c.GetInt32(0), c.GetString(1)!);
            return RunInsertedScripts(ref c);
        });
        engine.SetFunction<int, double>("__page_version", dom.ChildVersion);
        engine.SetFunction<double>("__page_queryRevision", () => dom.QueryRevision);
        engine.SetFunction("__page_collectElements", dom.CollectElements);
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
          class CharacterData extends Node {}
          class Text extends CharacterData {
            constructor(data=''){super();return doc.createTextNode(String(data))}
            get data() { return this.textContent; }
            set data(v) { this.textContent = v; }
            get length() { return this.data.length; }
          }
          class Comment extends CharacterData {
            constructor(data=''){super();return doc.createComment(String(data))}
            get data() { return this.textContent; }
            set data(v) { this.textContent = v; }
            get length() { return this.data.length; }
          }
          class DocumentType extends Node {
            get name() { return host.doctypeName(idOf(this)); }
            get publicId() { return host.doctypePublic(idOf(this)); }
            get systemId() { return host.doctypeSystem(idOf(this)); }
            get textContent() { return null; }
            set textContent(value) {}
          }
          class DocumentFragment extends Node {
            constructor(){super();return doc.createDocumentFragment()}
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
            const i=characterOffset(this,index), rest=this.ownerDocument.createTextNode(this.data.slice(i));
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
            compareDocumentPosition(other){
              if(!(other instanceof Node))throw new TypeError('The comparison node must be a Node');
              return host.documentPosition(idOf(this),idOf(other));
            },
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
            getHTML(options={}){
              const roots=new Set();
              for(const root of options?.shadowRoots??[]){
                if(!shadowInfo.has(root))throw new TypeError('Expected a ShadowRoot');
                roots.add(idOf(root));
              }
              return host.shadowHtml(idOf(this),!!options?.serializableShadowRoots,...roots);
            },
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
            get shadowRootMode() {
              const mode=this.getAttribute('shadowrootmode')?.toLowerCase();
              return mode==='open'||mode==='closed'?mode:'';
            }
            set shadowRootMode(value){this.setAttribute('shadowrootmode',value)}
          }
          for(const prop of ['shadowRootDelegatesFocus','shadowRootClonable','shadowRootSerializable'])
            semanticProperty(HTMLTemplateElement,prop,id=>host.attr(id,prop.toLowerCase())!==null,
              (id,value)=>host.setAttr(id,prop.toLowerCase(),value?'':null));
          class HTMLTitleElement extends HTMLElement {
            get text() { return this.textContent; }
            set text(value) { this.textContent = String(value); }
          }
          semanticTypes.title = HTMLTitleElement;
          class Document extends Node {
            get readyState() { return this===doc?readyState:host.writingDocument(idOf(this))?'loading':'complete'; }
            get currentScript(){return this===doc?node(host.currentScript()):null}
            write(...values){
              const markup=values.map(semanticString).join('');
              if(this===doc)publishReport('deprecation','DocumentWrite','Prefer DOM insertion to document.write().');
              if(this===doc)host.write(markup);
              else {
                if(this instanceof XMLDocument)throw new DOMException('XML document','InvalidStateError');
                if(!host.writeDocument(idOf(this),markup,false))
                  throw new DOMException('Document stream limit or invalid context','InvalidStateError');
              }
            }
            writeln(...values){this.write(...values,'\n')}
            getElementById(id){return node(this===doc?host.byId(String(id)):host.scopedId(idOf(this),String(id)))}
            createElement(tag){
              if(this instanceof XMLDocument)return this.createElementNS(null,tag);
              const el=ownedNode(this,host.element(String(tag).toLowerCase()));
              if(this===doc)upgradeElement(el);
              return el;
            }
            createElementNS(ns,tag){
              const name=attributeName(String(tag),ns||null,true);
              if(ns==='http://www.w3.org/1999/xhtml'&&!(this instanceof XMLDocument)&&!name.prefix)return this.createElement(tag);
              return ownedNode(this,host.qualifiedElement(ns||'',name.name));
            }
            createTextNode(text){return ownedNode(this,host.textNode(String(text)))}
            createComment(text){return ownedNode(this,host.comment(String(text)))}
            createDocumentFragment(){return ownedNode(this,host.fragment())}
            get body(){return this===doc?node(host.body()):this instanceof XMLDocument?null:this.querySelector('body')}
            get head(){return this===doc?node(host.head()):this instanceof XMLDocument?null:this.querySelector('head')}
            get documentElement(){return this===doc?node(host.root()):this.firstElementChild}
            get doctype(){return this===doc?node(host.doctype()):Array.from(this.childNodes).find(n=>n.nodeType===10)??null}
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
              DOCUMENT_NODE:9, DOCUMENT_TYPE_NODE:10, DOCUMENT_FRAGMENT_NODE:11,
              DOCUMENT_POSITION_DISCONNECTED:1, DOCUMENT_POSITION_PRECEDING:2, DOCUMENT_POSITION_FOLLOWING:4,
              DOCUMENT_POSITION_CONTAINS:8, DOCUMENT_POSITION_CONTAINED_BY:16, DOCUMENT_POSITION_IMPLEMENTATION_SPECIFIC:32})) {
            Object.defineProperty(Node, name, {value, enumerable:true});
            Object.defineProperty(Node.prototype, name, {value, enumerable:true});
          }
          const traversalState = new WeakMap();
          const FILTER_ACCEPT=1, FILTER_REJECT=2, FILTER_SKIP=3;
          function nodeFilterResult(filter, whatToShow, candidate, iterator=false) {
            const bit=1 << (candidate.nodeType-1);
            if (((whatToShow>>>0)&bit)===0) return FILTER_SKIP;
            if (filter==null) return FILTER_ACCEPT;
            const callback=typeof filter==='function'?filter:filter.acceptNode;
            if (typeof callback!=='function') throw new TypeError('Node filter must be callable');
            let result=callback.call(filter,candidate)>>>0;
            if (result!==FILTER_ACCEPT&&result!==FILTER_REJECT&&result!==FILTER_SKIP) result=FILTER_REJECT;
            return iterator&&result===FILTER_REJECT?FILTER_SKIP:result;
          }
          function traversal(root, whatToShow, filter, includeRoot, iteratorMode=false) {
            const result=[];
            function visit(value) {
              const decision=nodeFilterResult(filter,whatToShow,value,iteratorMode);
              if (decision===FILTER_ACCEPT) result.push(value);
              if (decision!==FILTER_REJECT)
                for(let child=value.firstChild;child;child=child.nextSibling) visit(child);
            }
            if(includeRoot)visit(root);
            else for(let child=root.firstChild;child;child=child.nextSibling)visit(child);
            return result;
          }
          class NodeFilter {
            constructor(){throw new TypeError('Illegal constructor')}
          }
          Object.assign(NodeFilter,{FILTER_ACCEPT,FILTER_REJECT,FILTER_SKIP,
            SHOW_ALL:0xffffffff,SHOW_ELEMENT:1,SHOW_ATTRIBUTE:2,SHOW_TEXT:4,SHOW_CDATA_SECTION:8,
            SHOW_ENTITY_REFERENCE:16,SHOW_ENTITY:32,SHOW_PROCESSING_INSTRUCTION:64,SHOW_COMMENT:128,
            SHOW_DOCUMENT:256,SHOW_DOCUMENT_TYPE:512,SHOW_DOCUMENT_FRAGMENT:1024,SHOW_NOTATION:2048});
          Object.assign(NodeFilter.prototype,NodeFilter);
          class NodeIterator {
            constructor(root, whatToShow=NodeFilter.SHOW_ALL, filter=null) {
              if (!(root instanceof Node)) throw new TypeError('Expected a root Node');
              if (filter!=null&&typeof filter!=='function'&&typeof filter.acceptNode!=='function')
                throw new TypeError('Invalid NodeFilter');
              traversalState.set(this,{root,whatToShow:whatToShow>>>0,filter,referenceNode:root,
                pointerBeforeReferenceNode:true,detached:false});
            }
            get root(){return traversalState.get(this).root}
            get whatToShow(){return traversalState.get(this).whatToShow}
            get filter(){return traversalState.get(this).filter}
            get referenceNode(){return traversalState.get(this).referenceNode}
            get pointerBeforeReferenceNode(){return traversalState.get(this).pointerBeforeReferenceNode}
            nextNode(){
              const s=traversalState.get(this);if(s.detached)return null;
              const values=traversal(s.root,s.whatToShow,s.filter,true,true);
              let index=values.indexOf(s.referenceNode);
              if(index<0)index=s.pointerBeforeReferenceNode?-1:values.length-1;
              let at=s.pointerBeforeReferenceNode?index:index+1;
              if(at<0)at=0;
              for(;at<values.length;at++){
                s.referenceNode=values[at];s.pointerBeforeReferenceNode=false;return values[at];
              }
              return null;
            }
            previousNode(){
              const s=traversalState.get(this);if(s.detached)return null;
              const values=traversal(s.root,s.whatToShow,s.filter,true,true);
              let index=values.indexOf(s.referenceNode);
              if(s.referenceNode===s.root&&s.pointerBeforeReferenceNode)return null;
              if(index<0)index=s.pointerBeforeReferenceNode?0:values.length;
              let at=s.pointerBeforeReferenceNode?index-1:index;
              for(;at>=0;at--){s.referenceNode=values[at];s.pointerBeforeReferenceNode=true;return values[at]}
              return null;
            }
            detach(){}
          }
          class TreeWalker {
            constructor(root, whatToShow=NodeFilter.SHOW_ALL, filter=null) {
              if (!(root instanceof Node)) throw new TypeError('Expected a root Node');
              if (filter!=null&&typeof filter!=='function'&&typeof filter.acceptNode!=='function')
                throw new TypeError('Invalid NodeFilter');
              traversalState.set(this,{root,whatToShow:whatToShow>>>0,filter,currentNode:root});
            }
            get root(){return traversalState.get(this).root}
            get whatToShow(){return traversalState.get(this).whatToShow}
            get filter(){return traversalState.get(this).filter}
            get currentNode(){return traversalState.get(this).currentNode}
            set currentNode(value){
              if(!(value instanceof Node)||!this.root.contains(value))throw new DOMException('Node is outside the root','NotSupportedError');
              traversalState.get(this).currentNode=value;
            }
            parentNode(){
              const s=traversalState.get(this);let value=s.currentNode.parentNode;
              while(value){if(nodeFilterResult(s.filter,s.whatToShow,value)===FILTER_ACCEPT){s.currentNode=value;return value}
                if(value===s.root)break;value=value.parentNode}
              return null;
            }
            firstChild(){return this.#child(1)}
            lastChild(){return this.#child(-1)}
            #child(direction){
              const s=traversalState.get(this),origin=s.currentNode;
              let value=direction>0?origin.firstChild:origin.lastChild;
              while(value){
                const decision=nodeFilterResult(s.filter,s.whatToShow,value);
                if(decision===FILTER_ACCEPT){s.currentNode=value;return value}
                if(decision===FILTER_SKIP){const child=direction>0?value.firstChild:value.lastChild;if(child){value=child;continue}}
                value=this.#siblingAfter(value,origin,direction);
              }
              return null;
            }
            #siblingAfter(value,boundary,direction){
              const side=direction>0?'nextSibling':'previousSibling';
              while(value&&value!==boundary&&!value[side])value=value.parentNode;
              return !value||value===boundary?null:value[side];
            }
            nextSibling(){return this.#sibling(1)}
            previousSibling(){return this.#sibling(-1)}
            #sibling(direction){
              const s=traversalState.get(this),current=s.currentNode,boundary=current.parentNode;
              if(!boundary)return null;
              let value=direction>0?current.nextSibling:current.previousSibling;
              while(value){
                const decision=nodeFilterResult(s.filter,s.whatToShow,value);
                if(decision===FILTER_ACCEPT){s.currentNode=value;return value}
                if(decision===FILTER_SKIP){const child=direction>0?value.firstChild:value.lastChild;if(child){value=child;continue}}
                value=this.#siblingAfter(value,boundary,direction);
              }
              return null;
            }
            nextNode(){return this.#node(1)}
            previousNode(){return this.#node(-1)}
            #node(direction){
              const s=traversalState.get(this),values=traversal(s.root,s.whatToShow,s.filter,false,false);
              const index=values.indexOf(s.currentNode);
              if(direction<0&&s.currentNode===s.root)return null;
              const at=index<0?(direction>0?0:values.length-1):index+direction;
              if(at<0||at>=values.length)return null;
              s.currentNode=values[at];return values[at];
            }
          }
          Object.assign(Document.prototype,{
            createNodeIterator(root,whatToShow=NodeFilter.SHOW_ALL,filter=null){return new NodeIterator(root,whatToShow,filter)},
            createTreeWalker(root,whatToShow=NodeFilter.SHOW_ALL,filter=null){return new TreeWalker(root,whatToShow,filter)}
          });
          function xmlValid(value) {
            value=String(value);
            for(const character of value){const code=character.codePointAt(0);
              if(!(code===9||code===10||code===13||code>=32&&code<=0xd7ff||code>=0xe000&&code<=0xfffd||code>=0x10000&&code<=0x10ffff))
                throw new DOMException('Invalid XML character','InvalidStateError')}
            return value;
          }
          function xmlText(value) {return xmlValid(value).replace(/&/g,'&amp;').replace(/</g,'&lt;').replace(/>/g,'&gt;')}
          function xmlAttribute(value) {return xmlText(value).replace(/\"/g,'&quot;').replace(/\t/g,'&#9;').replace(/\n/g,'&#10;').replace(/\r/g,'&#13;')}
          function serializeXml(root) {
            if(!(root instanceof Node))throw new TypeError('Expected a Node');
            let generated=0,visited=0;
            function write(value,scope,depth=0){
              if(++visited>1_000_000||depth>256)throw new RangeError('XML serialization budget exceeded');
              switch(value.nodeType){
                case 9:case 11:return Array.from(value.childNodes,child=>write(child,scope,depth+1)).join('');
                case 10:{
                  const pub=value.publicId,sys=value.systemId;
                  if(pub)return '<!DOCTYPE '+value.name+' PUBLIC \"'+xmlAttribute(pub)+'\"'+(sys?' \"'+xmlAttribute(sys)+'\"':'')+'>';
                  return '<!DOCTYPE '+value.name+(sys?' SYSTEM \"'+xmlAttribute(sys)+'\"':'')+'>';
                }
                case 3:return xmlText(value.data??value.nodeValue??'');
                case 8:{const data=xmlValid(value.data??value.nodeValue??'');
                  if(data.includes('--')||data.endsWith('-'))throw new DOMException('Invalid XML comment','InvalidStateError');
                  return '<!--'+data+'-->'}
                case 1:{
                  const local=new Map(scope),declarations=[],explicitDeclarations=[],explicitByPrefix=new Map();
                  for(const attr of value.attributes){
                    if(attr.namespaceURI==='http://www.w3.org/2000/xmlns/'){
                      const prefix=attr.name==='xmlns'?'':attr.localName;
                      local.set(prefix,attr.value);explicitByPrefix.set(prefix,explicitDeclarations.length);
                      explicitDeclarations.push([attr.name,attr.value]);
                    }
                  }
                  const ensure=(prefix,ns)=>{
                    if(prefix==='xml')return;
                    if(local.get(prefix)===ns)return;
                    local.set(prefix,ns);
                    const explicit=explicitByPrefix.get(prefix);
                    if(explicit!==undefined)explicitDeclarations[explicit][1]=ns;
                    else declarations.push(prefix?['xmlns:'+prefix,ns]:['xmlns',ns]);
                  };
                  const namespace=value.namespaceURI??'',prefix=value.prefix??'';
                  if(namespace)ensure(prefix,namespace);else if(local.get(''))ensure('','');
                  const attributes=[];
                  for(const attr of value.attributes){
                    const ns=attr.namespaceURI??'';
                    if(ns==='http://www.w3.org/2000/xmlns/')continue;
                    let name=attr.name;
                    if(ns==='http://www.w3.org/XML/1998/namespace')name='xml:'+attr.localName;
                    else if(ns){
                      let chosen=attr.prefix;
                      if(!chosen||local.has(chosen)&&local.get(chosen)!==ns){
                        chosen=[...local].find(([p,n])=>p&&p!=='xml'&&n===ns)?.[0];
                        if(!chosen){do{chosen='ns'+(++generated)}while(local.has(chosen)&&local.get(chosen)!==ns)}
                      }
                      ensure(chosen,ns);name=chosen+':'+attr.localName;
                    }
                    attributes.push([name,attr.value]);
                  }
                  let output='<'+value.nodeName;
                  for(const [name,text] of explicitDeclarations)output+=' '+name+'=\"'+xmlAttribute(text)+'\"';
                  for(const [name,ns] of declarations)output+=' '+name+'=\"'+xmlAttribute(ns)+'\"';
                  for(const [name,text] of attributes)output+=' '+name+'=\"'+xmlAttribute(text)+'\"';
                  if(!value.firstChild)return output+'/>';
                  output+='>';
                  for(let child=value.firstChild;child;child=child.nextSibling)output+=write(child,local,depth+1);
                  return output+'</'+value.nodeName+'>';
                }
                default:throw new DOMException('Node type cannot be serialized as XML','InvalidStateError');
              }
            }
            const result=write(root,new Map([['xml','http://www.w3.org/XML/1998/namespace'],['','']]));
            if(result.length>16*1024*1024)throw new RangeError('XML serialization output budget exceeded');
            return result;
          }
          class XMLSerializer {
            serializeToString(root){return serializeXml(root)}
          }
          Object.assign(globalThis,{NodeFilter,NodeIterator,TreeWalker,XMLSerializer});
          // Cache handles, not wrappers. Live lists refresh lazily after a structural change;
          // querySelectorAll always captures a static tree-order snapshot.
          const classes = new WeakMap(), dataMaps = new WeakMap();
          const tokenSources=new WeakMap(),relations=new WeakMap();
          function checkedTokens(tokens){
            const names=tokens.map(semanticString);
            for(const name of names){
              if(!name)throw new DOMException('Empty token','SyntaxError');
              if(/[ \r\n\f\t]/.test(name))throw new DOMException('Whitespace','InvalidCharacterError');
            }
            return names;
          }
          function tokensOf(list){return [...new Set(list.value.split(/[ \r\n\f\t]+/).filter(Boolean))]}
          class DOMTokenList {
            constructor(){throw new TypeError('Illegal constructor')}
            get length(){return tokensOf(this).length}
            get value(){const {el,key}=tokenSources.get(this);return el.getAttribute(key)??''}
            set value(v){const {el,key}=tokenSources.get(this);el.setAttribute(key,semanticString(v))}
            toString(){return this.value}
            item(i){return tokensOf(this)[i>>>0]??null}
            contains(key){return tokensOf(this).includes(semanticString(key))}
            add(...tokens){this.value=[...new Set([...tokensOf(this),...checkedTokens(tokens)])].join(' ')}
            remove(...tokens){const removed=new Set(checkedTokens(tokens));this.value=tokensOf(this).filter(t=>!removed.has(t)).join(' ')}
            replace(oldToken,newToken){
              const [old,next]=checkedTokens([oldToken,newToken]),tokens=tokensOf(this);
              if(!tokens.includes(old))return false;
              this.value=[...new Set(tokens.map(t=>t===old?next:t))].join(' ');
              return true;
            }
            toggle(token,force){
              const [key]=checkedTokens([token]),has=this.contains(key);
              const next=force===undefined?!has:!!force;
              if(has!==next)next?this.add(key):this.remove(key);
              return next;
            }
            forEach(callback,self){Array.prototype.forEach.call(this,callback,self)}
            values(){return tokensOf(this).values()}
            keys(){return tokensOf(this).keys()}
            entries(){return tokensOf(this).entries()}
            [Symbol.iterator](){return this.values()}
          }
          function tokenList(el,key='class'){
            const list=new Proxy(Object.create(DOMTokenList.prototype),{
              get(target,name,receiver){
                if(typeof name==='string'&&String(name>>>0)===name)return tokensOf(receiver)[name];
                return Reflect.get(target,name,receiver);
              },
              has(target,name){return name in target||typeof name==='string'&&String(name>>>0)===name&&(name>>>0)<list.length}
            });
            tokenSources.set(list,{el,key});return list;
          }
          for(const type of [HTMLAnchorElement,HTMLLinkElement])Object.defineProperty(type.prototype,'relList',{get(){
            if(!relations.has(this))relations.set(this,tokenList(this,'rel'));
            return relations.get(this);
          }});
          Object.assign(globalThis,{DOMTokenList,CharacterData});
          function dataAttributes(el) {
            const name = key => 'data-'+key.replace(/[A-Z]/g, x=>'-'+x.toLowerCase());
            return new Proxy(Object.create(null),{
              get(_,key){if(typeof key==='string')return el.getAttribute(name(key))??undefined},
              set(_,key,v){
                if(typeof key!=='string')return false;
                if(/-[a-z]/.test(key))throw new DOMException('Invalid key','SyntaxError');
                el.setAttribute(name(key),String(v));return true;
              },
              ownKeys(){return el.getAttributeNames().filter(k=>k.startsWith('data-')).map(k=>k.slice(5).replace(/-([a-z])/g,(_,c)=>c.toUpperCase()))},
              getOwnPropertyDescriptor(_,key){
                if(typeof key==='string'&&el.hasAttribute(name(key)))return {value:el.getAttribute(name(key)),writable:true,enumerable:true,configurable:true};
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
          function validateInsertion(parent,child){
            if(!(parent instanceof Document||parent instanceof Element||parent instanceof DocumentFragment)||
              child instanceof Attr||child instanceof ShadowRoot||child instanceof Document||
              child instanceof DocumentType&&!(parent instanceof Document)||host.insertionCycle(idOf(parent),idOf(child)))
              throw new DOMException('Invalid insertion','HierarchyRequestError');
          }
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
            return collectionView(read,selector!==null||!elements);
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
            for (const child of incoming) validateInsertion(parent,child);
            const moving = new Set(incoming);
            while (before && moving.has(before)) before = before.nextSibling;
            if(parent.nodeType===9){
              const expanded=[];
              for(const child of incoming){
                if(child.nodeType===11){
                  for(const nested of child.childNodes)expanded.push(nested);
                } else expanded.push(child);
              }
              const finalIncoming=[],seen=new Set();
              for(let i=expanded.length-1;i>=0;i--){
                if(!seen.has(expanded[i])){seen.add(expanded[i]);finalIncoming.push(expanded[i])}
              }
              finalIncoming.reverse();
              const moving=new Set(finalIncoming);
              const remaining=replace?[]:Array.from(parent.childNodes).filter(child=>
                child!==remove&&!moving.has(child));
              let index=before?remaining.indexOf(before):remaining.length;
              if(index<0)index=remaining.length;
              const prospective=[];
              for(let i=0;i<index;i++)prospective.push(remaining[i]);
              for(const child of finalIncoming)prospective.push(child);
              for(let i=index;i<remaining.length;i++)prospective.push(remaining[i]);
              let elements=0, doctypes=0, seenElement=false;
              for(const child of prospective){
                if(child.nodeType===3 || child.nodeType===4 || child.nodeType===11)
                  throw new DOMException('Invalid document children','HierarchyRequestError');
                if(child.nodeType===10){
                  if(++doctypes>1||seenElement)
                    throw new DOMException('Invalid document children','HierarchyRequestError');
                } else if(child.nodeType===1){
                  if(++elements>1)throw new DOMException('Invalid document children','HierarchyRequestError');
                  seenElement=true;
                }
              }
              // A doctype cannot be staged in a fragment, and calling the
              // public Document.insertBefore here would repeat validation.
              if(replace)while(parent.firstChild)parent.removeChild(parent.firstChild);
              if(remove&&remove.parentNode===parent)parent.removeChild(remove);
              for(const child of finalIncoming)host.insert(idOf(parent),idOf(child),before?idOf(before):-1);
              return;
            }
            const fragment = (parent.ownerDocument??doc).createDocumentFragment();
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
