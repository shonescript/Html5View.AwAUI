namespace Shone.Html5;

internal sealed partial class PageScript
{
    private const string SafeMarkupBindings = """
          // Parse off-tree, then transfer sanitized nodes without reparsing serialized markup.
          const markupElements=new Set(('a abbr address article aside b bdi bdo blockquote br caption cite code col colgroup '+
            'data dd del details dfn div dl dt em figcaption figure footer h1 h2 h3 h4 h5 h6 header hgroup hr i img ins kbd '+
            'li main mark menu nav ol p pre q rp rt ruby s samp search section small span strong sub summary sup table tbody '+
            'td tfoot th thead time tr u ul var wbr').split(' '));
          const markupAttributes=new Set(('alt class colspan datetime dir height hidden href id lang loading open rel rowspan '+
            'scope src start title type value width').split(' '));
          class Sanitizer {
            constructor(config={}){
              if(config==='default')config={};
              this._config={};
              for(const key of ['elements','attributes','removeElements','removeAttributes']){
                if(config[key])this._config[key]=Array.from(config[key],e=>semanticString(e?.name??e).toLowerCase());
              }
              this._config.comments=!!config.comments;
              this._config.dataAttributes=!!config.dataAttributes;
            }
            get(){return structuredClone(this._config)}
            removeElement(name){(this._config.removeElements??=[]).push(semanticString(name).toLowerCase())}
            removeAttribute(name){(this._config.removeAttributes??=[]).push(semanticString(name).toLowerCase())}
          }
          function setSafeMarkup(content,options={}){
            if(!arguments.length)throw new TypeError('Expected HTML');
            const policy=options?.sanitizer;
            const config=(policy instanceof Sanitizer?policy:new Sanitizer(policy??{})).get();
            const fragment=doc.createElement('template');
            fragment.innerHTML=semanticString(content);
            const pending=[fragment.content];
            while(pending.length){
              const parent=pending.pop();
              for(let n=parent.firstChild,next;n;n=next){
                next=n.nextSibling;
                if(n.nodeType!==1){if(n.nodeType!==3&&!config.comments)n.remove();continue}
                const tag=n.localName;
                if(n.namespaceURI!=='http://www.w3.org/1999/xhtml'||!markupElements.has(tag)||
                    config.elements&&!config.elements.includes(tag)||config.removeElements?.includes(tag)){
                  n.remove();continue;
                }
                for(let i=n.attributes.length-1;i>=0;i--){
                  const attr=n.attributes.item(i),name=attr.name.toLowerCase();
                  const url=name==='href'||name==='src';
                  if(!markupAttributes.has(name)&&!name.startsWith('aria-')&&!(config.dataAttributes&&name.startsWith('data-'))||
                     config.attributes&&!config.attributes.includes(name)||config.removeAttributes?.includes(name)||
                     url&&/^(?!https?:|mailto:|tel:)[a-z][a-z0-9+.-]*:/i.test(attr.value.replace(/[\x00-\x20]/g,'')))
                    n.removeAttribute(attr.name);
                }
                pending.push(n);
              }
            }
            (this instanceof HTMLTemplateElement?this.content:this).replaceChildren(fragment.content);
          }
          Element.prototype.setHTML=setSafeMarkup;
          ShadowRoot.prototype.setHTML=setSafeMarkup;
          ShadowRoot.prototype.getHTML=Element.prototype.getHTML;
          Object.assign(globalThis,{Sanitizer});
        """;
}
