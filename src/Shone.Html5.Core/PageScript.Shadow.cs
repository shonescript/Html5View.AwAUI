namespace Shone.Html5;

internal sealed partial class PageScript
{
    private const string ShadowBindings = """
          const shadowRoots=new WeakMap(),shadowInfo=new WeakMap();
          let hasShadow=false;
          function watchSlots(owner,root){
            let previous=new Map();
            const observer=new MutationObserver(()=>{
              const next=new Map();
              for(const slot of root.querySelectorAll('slot')){
                const assigned=slot.assignedNodes(),old=previous.get(slot)??[];
                previous.delete(slot);
                next.set(slot,assigned);
                if(old.length!==assigned.length||old.some((n,i)=>n!==assigned[i]))
                  slot.dispatchEvent(new Event('slotchange',{bubbles:true}));
              }
              for(const [slot,old] of previous)if(old.length)slot.dispatchEvent(new Event('slotchange',{bubbles:true}));
              previous=next;
            });
            observer.observe(owner,{subtree:true,childList:true,attributeFilter:['slot']});
            observer.observe(root,{subtree:true,childList:true,attributeFilter:['name']});
          }
          class ShadowRoot extends DocumentFragment {
            constructor(){throw new TypeError('Illegal constructor')}
            get mode(){return shadowInfo.get(this).mode}
            get host(){return shadowInfo.get(this).host}
            get innerHTML(){return host.html(idOf(this))}
            set innerHTML(value){host.setHtml(idOf(this),String(value??''))}
          }
          Element.prototype.attachShadow=function(options){
            const mode=options?.mode;
            if(mode!=='open'&&mode!=='closed')throw new TypeError('Invalid shadow mode');
            if(shadowRoots.has(this)||!(this instanceof HTMLElement)||!this.localName.includes('-')&&
              !['article','aside','blockquote','body','div','footer','h1','h2','h3','h4','h5','h6','header','main','nav','p','section','span'].includes(this.localName))
              throw new DOMException('Unsupported shadow host','NotSupportedError');
            const root=node(host.attachShadow(idOf(this)));
            Object.setPrototypeOf(root,ShadowRoot.prototype);
            shadowInfo.set(root,{host:this,mode});shadowRoots.set(this,root);
            hasShadow=true;
            watchSlots(this,root);
            return root;
          };
          Object.defineProperty(Element.prototype,'shadowRoot',{get(){
            const root=shadowRoots.get(this);return root?.mode==='open'?root:null;
          }});
          Object.defineProperty(Node.prototype,'assignedSlot',{get(){
            const slot=node(host.assignedSlot(idOf(this)));
            return slot?.getRootNode().mode==='open'?slot:null;
          }});
          semanticStringAttribute(HTMLElement,'slot');
          class HTMLSlotElement extends HTMLElement {
            assignedNodes(options={}){
              const root=this.getRootNode();
              if(!(root instanceof ShadowRoot))return [];
              let result=Array.from(root.host.childNodes).filter(n=>host.assignedSlot(idOf(n))===idOf(this));
              if(!options.flatten)return result;
              if(!result.length)result=Array.from(this.childNodes);
              return result.flatMap(n=>n instanceof HTMLSlotElement?n.assignedNodes(options):[n]);
            }
            assignedElements(options){return this.assignedNodes(options).filter(n=>n instanceof Element)}
          }
          semanticTypes.slot=HTMLSlotElement;
          semanticStringAttribute(HTMLSlotElement,'name');
          Object.assign(globalThis,{ShadowRoot,HTMLSlotElement});
        """;
}
