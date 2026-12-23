using System.Runtime.InteropServices;
using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    private static void BindTree(JsEngine engine, DomTree dom)
    {
        engine.SetFunction<int, string>("__page_expose", dom.Expose);
        engine.SetFunction<int>("__page_fragment", dom.CreateFragment);
        engine.SetFunction<string, int>("__page_comment", dom.CreateComment);
        engine.SetFunction<int, int>("__page_content", dom.TemplateContent);
        engine.SetFunction<int, int>("__page_last", dom.LastChild);
        engine.SetFunction<int>("__page_root", () => dom.DocumentElement);
        engine.SetFunction<int>("__page_body", () => dom.Body);
        engine.SetFunction<int>("__page_head", () => dom.Head);
        engine.SetFunction<int>("__page_doctype", () => dom.Doctype);
        engine.SetFunction<int, bool, int>("__page_clone", dom.Clone);
        engine.SetFunction<int, string, int>("__page_query", dom.QueryWithin);
        engine.SetFunction<int, string, int>("__page_scopedId", dom.ScopedId);
        engine.SetFunction<int, string, bool>("__page_matches", dom.Matches);
        engine.SetFunction<int, string>("__page_html", dom.InnerHtml);
        engine.SetFunction<int, string, JsValue>("__page_setHtml", (id, html) => { dom.SetInnerHtml(id, html); return default; });
        engine.SetFunction<int, double>("__page_version", dom.ChildVersion);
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
              querySelector(selector) { return node(host.query(idOf(this), String(selector))); },
              querySelectorAll(selector) { return collection(this, true, String(selector)); }
            });
          }
        """;
}
