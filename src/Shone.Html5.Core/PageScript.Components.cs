namespace Shone.Html5;

internal sealed partial class PageScript
{
    private const string ComponentBindings = """
          const definitions=new Map(),constructors=new Map(),componentInfo=new WeakMap(),pendingDefinitions=new Map();
          const componentRoots=new Set([doc]),constructionStack=[],internalOwners=new WeakMap();
          let componentObserver=null;
          function observeComponents(root){
            componentRoots.add(root);
            componentObserver?.observe(root,{childList:true,subtree:true});
          }
          function react(el,method,...args){
            try{if(typeof el[method]==='function')el[method](...args)}catch(error){host.report(error)}
          }
          function setupControl(el,state){
            host.registerControl(idOf(el));
            if(!('disabled' in el))Object.defineProperty(el,'disabled',{
              configurable:true,get(){return this.hasAttribute('disabled')},set(v){this.toggleAttribute('disabled',!!v)}
            });
            state.disabled=el.disabled;
            state.form=null;
          }
          function componentConnection(el,connected){
            const state=componentInfo.get(el);
            if(!state||state.failed||state.connected===connected)return;
            state.connected=connected;
            if(state.definition.form){
              const form=connected?ownerForm(el):null;
              if(state.form!==form){state.form=form;react(el,'formAssociatedCallback',form)}
            }
            react(el,connected?'connectedCallback':'disconnectedCallback');
          }
          function prepareComponent(el,definition){
            Object.setPrototypeOf(el,definition.ctor.prototype);
            const state={definition,connected:false};
            componentInfo.set(el,state);
            if(definition.form)setupControl(el,state);
            const filter=definition.form?[...definition.observed,'disabled','form']:definition.observed;
            if(filter.length)componentObserver.observe(el,{attributes:true,attributeOldValue:true,attributeFilter:filter});
            return state;
          }
          function constructElement(ctor){
            const definition=constructors.get(ctor);
            if(!definition)throw new TypeError('Illegal constructor');
            const entry=constructionStack[constructionStack.length-1];
            if(entry?.ctor===ctor&&!entry.used){entry.used=true;return entry.el}
            const el=node(host.element(definition.name));
            prepareComponent(el,definition);
            host.selectorState(idOf(el),'defined',true);
            return el;
          }
          function upgradeElement(el){
            if(!definitions.size||!(el instanceof HTMLElement)||componentInfo.has(el))return;
            const definition=definitions.get(el.localName);
            if(!definition)return;
            const initial=definition.observed.length?el.getAttributeNames().filter(k=>definition.observed.includes(k)).map(k=>[k,el.getAttribute(k)]):[];
            const state=prepareComponent(el,definition),entry={el,ctor:definition.ctor};
            constructionStack.push(entry);
            try{
              if(new definition.ctor()!==el||!entry.used)throw new TypeError('Custom constructor must initialize its element');
            }catch(error){state.failed=true;host.report(error);return}
            finally{constructionStack.pop()}
            host.selectorState(idOf(el),'defined',true);
            for(const [key,value] of initial)react(el,'attributeChangedCallback',key,null,value,null);
            componentConnection(el,el.isConnected);
          }
          function visitComponents(root,disconnect=false){
            const stack=[root];
            while(stack.length){
              const el=stack.pop();
              if(el instanceof Element){
                if(!disconnect)upgradeElement(el);
                if(componentInfo.has(el))componentConnection(el,!disconnect&&el.isConnected);
              }
              for(let child=el.lastChild;child;child=child.previousSibling)if(child instanceof Element)stack.push(child);
              const shadow=shadowRoots.get(el);
              if(shadow)stack.push(shadow);
            }
          }
          function processReactions(records){
            for(const change of records){
              if(change.type==='childList'){
                for(const old of change.removedNodes)visitComponents(old,true);
                for(const added of change.addedNodes)visitComponents(added);
                continue;
              }
              const el=change.target,key=change.attributeName,state=componentInfo.get(el);
              if(!state||state.failed)continue;
              if(state.definition.observed.includes(key))react(el,'attributeChangedCallback',key,change.oldValue,el.getAttribute(key),null);
              if(state.definition.form){
                if(key==='disabled'&&state.disabled!==el.disabled){state.disabled=el.disabled;react(el,'formDisabledCallback',el.disabled)}
                if(key==='form'&&state.form!==ownerForm(el)){state.form=ownerForm(el);react(el,'formAssociatedCallback',state.form)}
              }
            }
          }
          function validComponentName(name){
            return /^[a-z][a-z0-9._-]*-[a-z0-9._-]*$/.test(name)&&
              !['annotation-xml','color-profile','font-face','font-face-src','font-face-uri','font-face-format','font-face-name','missing-glyph'].includes(name);
          }
          class CustomElementRegistry {
            constructor(){throw new TypeError('Illegal constructor')}
            get(name){return definitions.get(String(name))?.ctor}
            getName(ctor){return constructors.get(ctor)?.name??null}
            whenDefined(name){
              name=String(name);
              if(!validComponentName(name))return Promise.reject(new DOMException('Invalid custom name','SyntaxError'));
              if(definitions.has(name))return Promise.resolve(this.get(name));
              if(!pendingDefinitions.has(name)){
                if(pendingDefinitions.size>=1024)throw new RangeError('Pending definition limit');
                const item={};item.promise=new Promise(resolve=>item.resolve=resolve);pendingDefinitions.set(name,item);
              }
              return pendingDefinitions.get(name).promise;
            }
            define(name,ctor,options={}){
              name=String(name);
              if(!validComponentName(name))throw new DOMException('Invalid custom name','SyntaxError');
              const prototype=ctor?.prototype;
              if(typeof ctor!=='function'||(prototype===null||typeof prototype!=='object')||!(prototype instanceof HTMLElement))
                throw new TypeError('Expected HTMLElement constructor');
              if(definitions.has(name)||constructors.has(ctor)||options?.extends!=null)
                throw new DOMException('Duplicate or unsupported definition','NotSupportedError');
              if(definitions.size>=256)throw new RangeError('Definition limit');
              const observed=typeof ctor.prototype.attributeChangedCallback==='function'?Array.from(ctor.observedAttributes??[],String):[];
              if(observed.length>126)throw new RangeError('Attribute limit');
              const definition={name,ctor,observed,form:!!ctor.formAssociated};
              definitions.set(name,definition);constructors.set(ctor,definition);
              if(!componentObserver){
                componentObserver=new MutationObserver(processReactions);
                for(const root of componentRoots)observeComponents(root);
              }
              for(const root of componentRoots)if(root===doc||root.isConnected)
                for(const el of root.querySelectorAll(name.includes('.')?'*':name))if(el.localName===name)upgradeElement(el);
              pendingDefinitions.get(name)?.resolve(ctor);pendingDefinitions.delete(name);
            }
            upgrade(root){idOf(root);visitComponents(root)}
          }
          class CustomStateSet extends Set {
            add(key){
              key=semanticString(key);
              if(!/^[a-zA-Z_-][\w-]*$/.test(key))throw new DOMException('Invalid state','SyntaxError');
              host.customState(idOf(internalOwners.get(this)),key,true);
              return super.add(key);
            }
            delete(key){
              key=semanticString(key);
              host.customState(idOf(internalOwners.get(this)),key,false);
              return super.delete(key);
            }
            clear(){for(const key of this)this.delete(key)}
          }
          function formComponent(internals){
            const el=internalOwners.get(internals);
            if(!componentInfo.get(el)?.definition.form)throw new DOMException('Not form associated','NotSupportedError');
            return el;
          }
          class ElementInternals {
            constructor(){throw new TypeError('Illegal constructor')}
            get form(){return ownerForm(formComponent(this))}
            get shadowRoot(){return shadowRoots.get(internalOwners.get(this))??null}
            get labels(){
              const el=formComponent(this);
              return descendants(el.getRootNode(),id=>host.tag(id)==='label'&&(host.attr(id,'for')===el.id&&!!el.id||node(id).contains(el)),true);
            }
            get willValidate(){return !formComponent(this).disabled}
            get validity(){return componentInfo.get(formComponent(this)).validity}
            get validationMessage(){return this.willValidate?componentInfo.get(formComponent(this)).message:''}
            setFormValue(value,restore=value){
              const state=componentInfo.get(formComponent(this));
              state.value=value==null||value instanceof FormData?value:String(value);state.restore=restore;
            }
            setValidity(flags={},message='',anchor=null){
              const state=componentInfo.get(formComponent(this));
              const keys=['badInput','customError','patternMismatch','rangeOverflow','rangeUnderflow','stepMismatch','tooLong','tooShort','typeMismatch','valueMissing'];
              const valid=!keys.some(k=>flags[k]);
              if(!valid&&!message)throw new TypeError('Validation message required');
              for(const key of keys)state.validity[key]=!!flags[key];
              state.validity.valid=valid;state.message=valid?'':String(message);
              host.selectorState(idOf(formComponent(this)),'customError',!valid);
            }
            checkValidity(){
              if(!this.willValidate||this.validity.valid)return true;
              formComponent(this).dispatchEvent(new Event('invalid',{cancelable:true}));return false;
            }
            reportValidity(){return this.checkValidity()}
          }
          HTMLElement.prototype.attachInternals=function(){
            const state=componentInfo.get(this);
            if(!state||state.internals)throw new DOMException('Cannot attach internals','NotSupportedError');
            const internals=state.internals=Object.create(ElementInternals.prototype);
            state.validity={valid:true};state.message='';
            Object.defineProperty(internals,'states',{value:new CustomStateSet()});
            internalOwners.set(internals,this);internalOwners.set(internals.states,this);
            return internals;
          };
          Object.assign(globalThis,{CustomElementRegistry,ElementInternals,CustomStateSet,customElements:Object.create(CustomElementRegistry.prototype)});
        """;
}
