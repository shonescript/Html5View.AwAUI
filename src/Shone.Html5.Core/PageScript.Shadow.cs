namespace Shone.Html5;

internal sealed partial class PageScript
{
    private const string ShadowBindings = """
          const shadowRoots=new WeakMap(),shadowInfo=new WeakMap();
          let hasShadow=false;
          function watchSlots(owner,root){
            const ownerId=idOf(owner);
            let previous=new Map(),version=0;
            const observer=new MutationObserver(()=>{
              // Descendant writes also reach this observer. Only changes to
              // slot names or the host's direct light children can redistribute.
              const current=host.slotVersion(ownerId);
              if(current===version)return;
              version=current;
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
            slotObservers.add(observer);
            observer.observe(owner,{subtree:true,childList:true,attributeFilter:['slot']});
            observer.observe(root,{subtree:true,childList:true,attributeFilter:['name']});
          }
          class ShadowRoot extends DocumentFragment {
            constructor(){throw new TypeError('Illegal constructor')}
            get mode(){return shadowInfo.get(this).mode}
            get delegatesFocus(){return !!(shadowInfo.get(this).flags&2)}
            get clonable(){return !!(shadowInfo.get(this).flags&4)}
            get serializable(){return !!(shadowInfo.get(this).flags&8)}
            get activeElement(){return hitTarget(this,host.active())}
            get host(){return shadowInfo.get(this).host}
            get innerHTML(){return host.html(idOf(this))}
            set innerHTML(value){host.setHtml(idOf(this),String(value??''))}
          }
          function registerRoot(owner,id,mode,declarative){
            const root=node(id);
            Object.setPrototypeOf(root,ShadowRoot.prototype);
            shadowInfo.set(root,{host:owner,mode,declarative,flags:host.shadowFlags(id)});shadowRoots.set(owner,root);
            hasShadow=true;
            watchSlots(owner,root);
            observeComponents(root);
            return root;
          }
          host.receiveRoot((owner,id,mode)=>registerRoot(node(owner),id,mode,true));
          function cloneInto(owner,input,deep){
            const result=host.clone(idOf(input),!!deep);
            const single=typeof result==='number';
            const copy=ownedNode(owner,single?result:result[0]);
            if(!single)for(let i=1;i<result.length;i+=2){
              const root=result[i+1];
              registerRoot(node(result[i]),root,host.shadowFlags(root)&1?'closed':'open',false);
            }
            // Upgrade before the caller binds properties to a detached clone.
            // Waiting for insertion would invoke inherited HTML setters instead
            // of the custom element's accessors. Connection still waits for DOM insertion.
            if(owner===doc&&definitions.size&&(copy instanceof Element||copy instanceof DocumentFragment))
              visitComponents(copy);
            return copy;
          }
          Element.prototype.attachShadow=function(options){
            const mode=options?.mode;
            if(mode!=='open'&&mode!=='closed')throw new TypeError('Invalid shadow mode');
            const existing=shadowRoots.get(this);
            if(existing&&existing.mode===mode&&shadowInfo.get(existing).declarative){
              shadowInfo.get(existing).declarative=false;
              existing.replaceChildren();return existing;
            }
            if(existing||!host.canHostShadow(idOf(this)))throw new DOMException('Unsupported shadow host','NotSupportedError');
            const flags=(mode==='closed'?1:0)|(options.delegatesFocus?2:0)|(options.clonable?4:0)|(options.serializable?8:0);
            return registerRoot(this,host.attachShadow(idOf(this),flags),mode,false);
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
              let result=host.assignedNodes(idOf(this)).map(node);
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
