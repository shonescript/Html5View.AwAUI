namespace Shone.Html5;

internal sealed partial class PageScript
{
    private const string FormBindings = """
          semanticKeywordAttribute(HTMLElement,'popover','popover',['auto','manual'],'auto');
          Object.defineProperty(HTMLScriptElement,'supports',{
            configurable:true,
            value(type){return ['module','importmap'].includes(String(type).toLowerCase())}
          });
          const supportedLinkRel=new Set(['alternate','author','canonical','dns-prefetch','expect','help','icon',
            'license','manifest','modulepreload','next','pingback','preconnect','prefetch','preload','prerender',
            'prev','search','stylesheet']);
          const supportedAnchorRel=new Set(['alternate','author','bookmark','external','help','license','next',
            'nofollow','noopener','noreferrer','opener','prev','search','tag']);
          DOMTokenList.prototype.supports=function(token){
            const source=tokenSources.get(this);
            if(!source||source.key!=='rel')throw new TypeError('This token list has no supported tokens');
            const value=semanticString(token).toLowerCase();
            return source.el.localName==='link'?supportedLinkRel.has(value):
              source.el.localName==='a'?supportedAnchorRel.has(value):false;
          };
          const validationErrors=new WeakMap(), submitting=new WeakSet(), resetting=new WeakSet();
          const dialogState=new WeakMap(),labelLists=new WeakMap();
          function dialogInfo(dialog){
            semanticReceiver(dialog,HTMLDialogElement);
            if(!dialogState.has(dialog))dialogState.set(dialog,{value:'',previous:null});
            return dialogState.get(dialog);
          }
          function topDialog(){return node(host.topDialog())}
          function displayDialog(dialog,modal){
            const state=dialogInfo(dialog);
            if(dialog.open){
              if(modal!==host.isModal(idOf(dialog)))throw new DOMException('Already open','InvalidStateError');
              return;
            }
            if(modal&&!dialog.isConnected)throw new DOMException('Detached dialog','InvalidStateError');
            state.previous=node(host.active());
            dialog.open=true;
            if(modal)host.showModal(idOf(dialog));
            const first=dialog.querySelector('[autofocus]')??dialog.querySelector('input,button,select,textarea,[tabindex]');
            first?.focus();
            if(host.active()<0||!dialog.contains(node(host.active())))dialog.focus();
          }
          semanticBooleanAttribute(HTMLDialogElement,'open');
          Object.defineProperty(HTMLDialogElement.prototype,'returnValue',{
            get(){return dialogInfo(this).value},set(value){dialogInfo(this).value=String(value)}
          });
          Object.assign(HTMLDialogElement.prototype,{
            show(){displayDialog(this,false)},
            showModal(){displayDialog(this,true)},
            close(value){
              const state=dialogInfo(this);
              if(!this.open)return;
              if(value!==undefined)state.value=String(value);
              const restore=topDialog()===this||this.contains(node(host.active()));
              this.open=false;
              if(restore)focusElement(state.previous?.isConnected?state.previous:null);
              state.previous=null;
              this.dispatchEvent(new Event('close'));
            },
            requestClose(value){
              if(this.open&&this.dispatchEvent(new Event('cancel',{cancelable:true})))this.close(value);
            }
          });
          semanticBooleanAttribute(HTMLOptGroupElement,'disabled');
          semanticStringAttribute(HTMLOptGroupElement,'label');
          semanticStringAttribute(HTMLLabelElement,'htmlFor','for');
          function referenced(el,attr){
            const key=el.getAttribute(attr);
            return key?node(host.scopedId(idOf(el.getRootNode()),key)):null;
          }
          function labelable(el){
            return el instanceof HTMLElement&&(el.localName==='input'?controlType(el)!=='hidden':
              ['select','button','textarea','output','progress','meter'].includes(el.localName)||componentInfo.get(el)?.definition.form);
          }
          Object.defineProperties(HTMLLabelElement.prototype,{
            control:{get(){
              if(this.hasAttribute('for')){
                const target=referenced(this,'for');
                return labelable(target)?target:null;
              }
              for(const id of host.collect(idOf(this),'*',true))if(labelable(node(id)))return node(id);
              return null;
            }},
            form:{get(){const target=this.control;return target?ownerForm(target):null}}
          });
          for(const type of [HTMLButtonElement,HTMLInputElement,HTMLSelectElement,HTMLTextAreaElement]){
            Object.defineProperty(type.prototype,'labels',{get(){
              if(!labelable(this))return null;
              if(!labelLists.has(this))labelLists.set(this,liveQuery(()=>host.collect(idOf(this.getRootNode()),'label',true)
                .filter(id=>node(id).control===this),true));
              return labelLists.get(this);
            }});
          }
          Object.defineProperty(HTMLInputElement.prototype,'list',{get(){
            if(['hidden','password','checkbox','radio','file','submit','image','reset','button'].includes(controlType(this)))return null;
            const list=referenced(this,'list');
            return list instanceof HTMLDataListElement?list:null;
          }});
          Object.defineProperty(HTMLDataListElement.prototype,'options',{get(){
            if(!allOptions.has(this))allOptions.set(this,liveQuery(()=>host.collect(idOf(this),'option',true)));
            return allOptions.get(this);
          }});
          HTMLInputElement.prototype.showPicker=function(){
            const id=semanticReceiver(this,HTMLInputElement);
            if(host.disabled(id)||this.readOnly)throw new DOMException('Not mutable','InvalidStateError');
            if(!trustedActivation)throw new DOMException('Requires user activation','NotAllowedError');
            if(!host.picker(id))throw new DOMException('Picker unavailable','NotSupportedError');
          };
          function ownerForm(el){
            return node(host.formOwner(idOf(el)));
          }
          function controlType(el){
            const value=(el.getAttribute('type')??'').toLowerCase();
            if(el.localName==='button')return ['button','reset'].includes(value)?value:'submit';
            return value||'text';
          }
          function formControls(form){
            return host.formControls(idOf(form)).map(node);
          }
          function radioGroup(el){
            if(!el.name)return [el];
            const form=ownerForm(el);
            const controls=form?formControls(form):Array.from(el.getRootNode().querySelectorAll('input'));
            return controls.filter(other=>other instanceof HTMLInputElement&&controlType(other)==='radio'&&
              other.name===el.name&&(form||!ownerForm(other)));
          }
          semanticProperty(HTMLInputElement,'checked',id=>host.checked(id),(id,value)=>{
            const el=node(id);
            if(value&&controlType(el)==='radio'){
              for(const peer of radioGroup(el))if(peer!==el&&peer.checked)host.setChecked(idOf(peer),false);
            }
            host.setChecked(id,!!value);
          });
          semanticProperty(HTMLInputElement,'defaultChecked',id=>host.attr(id,'checked')!==null,
            (id,value)=>host.setAttr(id,'checked',value?'':null));
          semanticProperty(HTMLInputElement,'type',id=>controlType(node(id)),(id,value)=>host.setAttr(id,'type',String(value)));
          for(const key of ['name','value'])semanticStringAttribute(HTMLButtonElement,key);
          semanticProperty(HTMLButtonElement,'type',id=>controlType(node(id)),(id,value)=>host.setAttr(id,'type',String(value)));
          for(const type of [HTMLInputElement,HTMLButtonElement]){
            semanticStringAttribute(type,'formAction','formaction');
            semanticStringAttribute(type,'formMethod','formmethod');
            semanticProperty(type,'formNoValidate',id=>host.attr(id,'formnovalidate')!==null,
              (id,value)=>host.setAttr(id,'formnovalidate',value?'':null));
          }
          semanticBooleanAttribute(HTMLButtonElement,'disabled');
          Object.defineProperty(HTMLButtonElement.prototype,'form',{get(){return ownerForm(this)}});
          for(const type of [HTMLInputElement,HTMLTextAreaElement]){
            semanticStringAttribute(type,'placeholder');
            semanticProperty(type,'readOnly',id=>host.attr(id,'readonly')!==null,
              (id,value)=>host.setAttr(id,'readonly',value?'':null));
            for(const key of ['minLength','maxLength'])
              semanticProperty(type,key,id=>semanticReadLong(host.attr(id,key.toLowerCase()),-1),(id,value)=>{
                value=value|0;
                if(value<0)throw new DOMException('Negative limit','IndexSizeError');
                host.setAttr(id,key.toLowerCase(),String(value));
              });
            type.prototype.select=function(){this.setSelectionRange(0,this.value.length)};
            type.prototype.setRangeText=function(text,start=this.selectionStart,end=this.selectionEnd,mode='preserve'){
              text=String(text);start=start>>>0;end=end>>>0;
              if(start>end)throw new DOMException('Inverted range','IndexSizeError');
              if(!['select','start','end','preserve'].includes(mode))throw new TypeError('Invalid selection mode');
              const value=this.value,a=this.selectionStart,b=this.selectionEnd;
              start=Math.min(start,value.length);end=Math.min(end,value.length);
              this.value=value.slice(0,start)+text+value.slice(end);
              const finish=start+text.length,delta=finish-end;
              if(mode==='preserve')this.setSelectionRange(a>end?a+delta:a>start?start:a,b>end?b+delta:b>start?finish:b);
              else this.setSelectionRange(mode==='end'?finish:start,mode==='start'?start:finish);
            };
          }
          for(const key of ['min','max','step','pattern','accept'])semanticStringAttribute(HTMLInputElement,key);
          semanticBooleanAttribute(HTMLInputElement,'multiple');
          semanticLongAttribute(HTMLInputElement,'size',20);
          semanticLongAttribute(HTMLTextAreaElement,'rows',2);
          semanticLongAttribute(HTMLTextAreaElement,'cols',20);
          semanticStringAttribute(HTMLTextAreaElement,'wrap');
          semanticBooleanAttribute(HTMLSelectElement,'multiple');
          semanticLongAttribute(HTMLSelectElement,'size',0);
          const allOptions=new WeakMap(),chosenOptions=new WeakMap();
          function Option(text='',value,defaultSelected=false,selected=false){
            const option=doc.createElement('option');
            option.textContent=String(text);
            if(value!==undefined)option.value=String(value);
            if(defaultSelected)option.defaultSelected=true;
            option.selected=!!selected;
            return option;
          }
          Option.prototype=HTMLOptionElement.prototype;
          globalThis.Option=Option;
          Object.defineProperties(HTMLOptionElement.prototype,{
            text:{get(){return this.textContent.trim().replace(/[ \t\r\n\f]+/g,' ')},set(v){this.textContent=String(v)}},
            label:{get(){return this.getAttribute('label')??this.text},set(v){this.setAttribute('label',v)}},
            index:{get(){const owner=this.closest('select');return owner?Array.from(owner.options).indexOf(this):0}},
            form:{get(){return this.closest('select')?.form??null}}
          });
          semanticBooleanAttribute(HTMLOptionElement,'disabled');
          semanticProperty(HTMLOptionElement,'defaultSelected',id=>host.attr(id,'selected')!==null,
            (id,value)=>host.setAttr(id,'selected',value?'':null));
          function optionDisabled(option){return option.disabled||!!option.closest('optgroup')?.hasAttribute('disabled')}
          function selectedOptions(select){
            const options=Array.from(select.options);
            const selected=options.filter(o=>host.checked(idOf(o)));
            if(select.multiple)return selected;
            if(selected.length)return selected.slice(-1);
            if(+select.getAttribute('size')>1||options.some(o=>host.selectionDirty(idOf(o))))return [];
            const first=options.find(o=>!optionDisabled(o));
            return first?[first]:[];
          }
          function selectOne(select,option){
            for(const o of Array.from(select.options))host.setChecked(idOf(o),o===option);
          }
          Object.defineProperties(HTMLSelectElement.prototype,{
            options:{get(){
              if(!allOptions.has(this))allOptions.set(this,liveQuery(()=>host.collect(idOf(this),'option',true)));
              return allOptions.get(this);
            }},
            selectedOptions:{get(){
              if(!chosenOptions.has(this))chosenOptions.set(this,liveQuery(()=>selectedOptions(this).map(idOf)));
              return chosenOptions.get(this);
            }},
            type:{get(){return this.multiple?'select-multiple':'select-one'}},
            length:{get(){return this.options.length},set(value){
              const n=value>>>0,list=Array.from(this.options);
              if(n>65536)throw new DOMException('Option limit','IndexSizeError');
              for(let i=list.length-1;i>=n;i--)list[i].remove();
              for(let i=list.length;i<n;i++)this.appendChild(this.ownerDocument.createElement('option'));
            }},
            selectedIndex:{get(){return Array.from(this.options).indexOf(selectedOptions(this)[0])},
              set(index){selectOne(this,this.options[Number(index)|0])}},
            value:{get(){return selectedOptions(this)[0]?.value??''},
              set(value){const text=String(value);selectOne(this,Array.from(this.options).find(o=>o.value===text))}}
          });
          Object.defineProperty(HTMLOptionElement.prototype,'selected',{
            get(){const s=this.closest('select');return s?selectedOptions(s).includes(this):host.checked(idOf(this))},
            set(value){
              const s=this.closest('select');
              if(value&&s&&!s.multiple)selectOne(s,this);
              else host.setChecked(idOf(this),!!value);
            }
          });
          HTMLSelectElement.prototype.item=function(i){return this.options.item(i)};
          HTMLSelectElement.prototype.namedItem=function(name){return this.options.namedItem(name)};
          HTMLSelectElement.prototype.add=function(item,before=null){
            if(!(item instanceof HTMLOptionElement)&&item?.localName!=='optgroup')throw new TypeError('Expected an option');
            if(typeof before==='number')before=this.options.item(before);
            if(before!==null&&!this.contains(before))throw new DOMException('Unknown reference','NotFoundError');
            (before?.parentNode??this).insertBefore(item,before);
          };
          HTMLSelectElement.prototype.remove=function(index){
            if(!arguments.length)Node.prototype.remove.call(this);
            else this.options.item(index)?.remove();
          };
          class SubmitEvent extends Event {
            constructor(type,init={}){super(type,init);this.submitter=init.submitter??null}
          }
          class ValidityState {
            constructor(){throw new TypeError('Illegal constructor')}
          }
          const validityOwners=new WeakMap(),validityStates=new WeakMap();
          function validity(el){
            if(!validityStates.has(el)){
              const result=Object.create(ValidityState.prototype);
              validityOwners.set(result,el);
              validityStates.set(el,result);
            }
            return validityStates.get(el);
          }
          function numberAttr(el,name,fallback){
            const raw=el.getAttribute(name);
            return raw?.trim()&&Number.isFinite(+raw)?+raw:fallback;
          }
          function constraints(el){
            const range=controlType(el)==='range';
            const min=numberAttr(el,'min',range?0:-Infinity),max=numberAttr(el,'max',range?100:Infinity);
            const base=numberAttr(el,'min',numberAttr(el,'value',0)),step=numberAttr(el,'step',1);
            return {min,max,base,step:el.step.toLowerCase()==='any'?0:step>0?step:1};
          }
          function validityFlags(el){
            if(!el)throw new TypeError('Illegal invocation');
            const value=el.value,type=controlType(el),input=el instanceof HTMLInputElement;
            const customError=!!validationErrors.get(el);
            const group=input&&type==='radio'?radioGroup(el):null;
            let valueMissing=group?group.some(x=>x.required)&&!group.some(x=>x.checked):
              !!el.required&&(type==='checkbox'?!el.checked:!value);
            if(el instanceof HTMLSelectElement&&el.required){
              const selected=selectedOptions(el);
              valueMissing=!selected.length||(!el.multiple&&el.size<=1&&selected[0]===el.options[0]&&
                selected[0].parentNode===el&&selected[0].value==='');
            }
            if(input&&['hidden','button','reset','submit','image','range','color'].includes(type))valueMissing=false;
            const email=input&&type==='email'&&!!value;
            const values=email&&el.multiple?value.split(',').map(s=>s.trim()):[value];
            const typeMismatch=email&&values.some(s=>!/^[^\s@]+@[^\s@]+$/.test(s))||
              input&&type==='url'&&!!value&&!URL.canParse(value);
            let patternMismatch=false;
            if(input&&value&&['text','search','tel','url','email','password'].includes(type)&&el.hasAttribute('pattern')){
              try{
                const pattern=new RegExp('^(?:'+el.pattern+')$','u');
                patternMismatch=values.some(s=>!pattern.test(s));
              }catch(error){if(!(error instanceof SyntaxError))throw error}
            }
            const numeric=input&&(type==='number'||type==='range')&&!!value;
            const badInput=numeric&&(!Number.isFinite(+value)||!value.trim());
            const {min,max,base,step}=numeric?constraints(el):{};
            const rangeUnderflow=numeric&&!badInput&&+value<min;
            const rangeOverflow=numeric&&!badInput&&+value>max;
            const units=numeric&&step?(+value-base)/step:0;
            const stepMismatch=numeric&&!badInput&&Math.abs(units-Math.round(units))>1e-8;
            const text=el instanceof HTMLTextAreaElement||input&&['text','search','url','tel','email','password'].includes(type);
            const tooLong=text&&el.maxLength>=0&&value.length>el.maxLength;
            const tooShort=text&&value.length>0&&value.length<el.minLength;
            return {valueMissing,typeMismatch,customError,badInput,rangeUnderflow,rangeOverflow,patternMismatch,stepMismatch,tooLong,tooShort,
              valid:!(valueMissing||typeMismatch||customError||badInput||rangeUnderflow||rangeOverflow||patternMismatch||stepMismatch||tooLong||tooShort)};
          }
          for(const key of ['valueMissing','typeMismatch','customError','badInput','rangeUnderflow','rangeOverflow',
            'patternMismatch','stepMismatch','tooLong','tooShort','valid'])
            Object.defineProperty(ValidityState.prototype,key,{enumerable:true,get(){return validityFlags(validityOwners.get(this))[key]}});
          Object.assign(globalThis,{SubmitEvent,ValidityState});
          Object.defineProperty(HTMLInputElement.prototype,'valueAsNumber',{
            get(){
              if(!['number','range'].includes(controlType(this))||!this.value.trim())return NaN;
              const n=Number(this.value);return Number.isFinite(n)?n:NaN;
            },
            set(value){
              if(!['number','range'].includes(controlType(this)))throw new DOMException('Not numeric','InvalidStateError');
              const n=Number(value);
              if(!Number.isFinite(n)&&!Number.isNaN(n))throw new TypeError('Expected finite number');
              this.value=Number.isNaN(n)?'':String(n);
            }
          });
          function stepControl(el,count){
            const {min,max,base,step}=constraints(el);
            if(!['number','range'].includes(controlType(el))||!step)throw new DOMException('Cannot step','InvalidStateError');
            if(min>max||count===0)return;
            const current=el.valueAsNumber||0,units=(current-base)/step;
            const low=Math.ceil((min-base)/step-1e-10),high=Math.floor((max-base)/step+1e-10);
            if(low>high)return;
            const target=(count>0?Math.floor(units+1e-10):Math.ceil(units-1e-10))+count;
            const result=base+Math.max(low,Math.min(high,target))*step;
            if(Number.isFinite(result)&&(count>0?result>=current:result<=current))el.valueAsNumber=+result.toPrecision(15);
          }
          HTMLInputElement.prototype.stepUp=function(n=1){stepControl(this,n|0)};
          HTMLInputElement.prototype.stepDown=function(n=1){stepControl(this,-(n|0))};
          for(const type of [HTMLInputElement,HTMLTextAreaElement,HTMLSelectElement]){
            for(const attr of ['required','disabled'])semanticBooleanAttribute(type,attr);
            semanticStringAttribute(type,'name');
            Object.defineProperties(type.prototype,{
              form:{get(){return ownerForm(this)}},
              willValidate:{get(){return !host.disabled(idOf(this))&&!this.hasAttribute('readonly')&&
                !['hidden','reset','button','submit'].includes(controlType(this))}},
              validity:{get(){return validity(this)}},
              validationMessage:{get(){return !this.willValidate||this.validity.valid?'':validationErrors.get(this)||'Invalid value'}}
            });
            type.prototype.setCustomValidity=function(message){validationErrors.set(this,String(message))};
            type.prototype.checkValidity=function(){
              if(!this.willValidate||this.validity.valid)return true;
              this.dispatchEvent(new Event('invalid',{cancelable:true}));
              return false;
            };
            type.prototype.reportValidity=type.prototype.checkValidity;
          }
          function encodeField(value){
            return encodeURIComponent(value.replace(/\r\n?|\n/g,'\r\n')).replace(/%20/g,'+')
              .replace(/[!'()~]/g,c=>'%'+c.charCodeAt(0).toString(16).toUpperCase());
          }
          function* formEntries(form,button){
            for(const el of formControls(form)){
              if(['fieldset','output','object'].includes(el.localName))continue;
              const name=el.getAttribute('name'),type=controlType(el);
              if(!name||host.disabled(idOf(el))||['reset','button','file','image'].includes(type))continue;
              if(componentInfo.get(el)?.definition.form){
                const entry=componentInfo.get(el).value;
                if(entry instanceof FormData)yield* entry;
                else if(entry!=null)yield [name,entry];
                continue;
              }
              if((type==='submit'||el.localName==='button')&&el!==button)continue;
              if(el instanceof HTMLSelectElement){
                for(const option of selectedOptions(el))if(!optionDisabled(option))yield [name,option.value];
                continue;
              }
              const check=type==='checkbox'||type==='radio';
              if(check&&!el.checked)continue;
              const value=check?(el.getAttribute('value')??'on'):el.localName==='button'?(el.getAttribute('value')??''):el.value;
              yield [name,value];
            }
          }
          function sendForm(form,button){
            const method=(button?.getAttribute('formmethod')??form.method).toUpperCase()||'GET';
            if(method==='DIALOG'){form.closest('dialog')?.close(button?.value);return}
            if(method!=='GET'&&method!=='POST')return;
            let url=button?.getAttribute('formaction')??form.action;
            const pairs=[];
            let length=0;
            for(const [name,value] of formEntries(form,button)){
              const pair=encodeField(name)+'='+encodeField(value);
              length+=pair.length+1;
              if(length>1048576)throw new RangeError('Form data limit exceeded');
              pairs.push(pair);
            }
            const data=pairs.join('&');
            if(method==='GET'){
              const hash=url.indexOf('#'),suffix=hash<0?'':url.slice(hash);
              url=url.split(/[?#]/)[0]+'?'+data+suffix;
            }
            host.navigate(url,method,method==='POST'?data:'',false);
          }
          semanticStringAttribute(HTMLFormElement,'name');
          semanticStringAttribute(HTMLFormElement,'action');
          semanticStringAttribute(HTMLFormElement,'method');
          semanticProperty(HTMLFormElement,'noValidate',id=>host.attr(id,'novalidate')!==null,
            (id,value)=>host.setAttr(id,'novalidate',value?'':null));
          const fp=HTMLFormElement.prototype;
          Object.defineProperties(fp,{
            elements:{get(){return formList(this)}},
            length:{get(){return formList(this).length}}
          });
          fp.checkValidity=function(){
            let valid=true;
            for(const el of formControls(this)){
              const custom=componentInfo.get(el);
              if(custom){if(custom.internals&&!custom.internals.checkValidity())valid=false}
              else if(el.localName!=='button'&&typeof el.checkValidity==='function'&&!el.checkValidity())valid=false;
            }
            return valid;
          };
          fp.reportValidity=fp.checkValidity;
          fp.submit=function(){sendForm(this,null)};
          fp.requestSubmit=function(button=null){
            if(button!==null){
              if(!(button instanceof Element)||!['button','input'].includes(button.localName)||controlType(button)!=='submit')
                throw new TypeError('Expected submit button');
              if(ownerForm(button)!==this)throw new DOMException('Wrong form','NotFoundError');
            }
            if(submitting.has(this))return;
            submitting.add(this);
            try{
              if(!this.noValidate&&!button?.hasAttribute('formnovalidate')&&!this.checkValidity())return;
              const event=new SubmitEvent('submit',{bubbles:true,cancelable:true,submitter:button});
              if(this.dispatchEvent(event))sendForm(this,button);
            }finally{submitting.delete(this)}
          };
          function implicitSubmit(control){
            const form=ownerForm(control);
            if(!form||host.disabled(idOf(control)))return;
            let fields=0;
            for(const item of formControls(form)){
              const kind=controlType(item);
              if((item instanceof HTMLButtonElement||item instanceof HTMLInputElement)&&kind==='submit'){
                if(!host.disabled(idOf(item)))item.click();
                return;
              }
              if(item instanceof HTMLInputElement&&['text','search','url','email','tel','password','number','date','time','month','week','datetime-local'].includes(kind))fields++;
            }
            if(fields<=1)form.requestSubmit();
          }
          function activateForm(target){
            for(let el=target;el;el=el.parentElement){
              if(el instanceof HTMLLabelElement){
                const control=el.control;
                if(control&&!control.contains(target)&&!host.disabled(idOf(control))){
                  control.focus();
                  control.click();
                }
                return true;
              }
              if(el.localName==='a'||el.localName==='select'||el.localName==='textarea')return false;
              if(el.localName!=='button'&&el.localName!=='input')continue;
              const form=ownerForm(el);
              if(host.disabled(idOf(el)))return true;
              if(el.localName==='input'&&['checkbox','radio'].includes(controlType(el))){
                if(controlType(el)==='radio'&&el.checked)return true;
                el.checked=!el.checked;
                el.dispatchEvent(new Event('input',{bubbles:true}));
                el.dispatchEvent(new Event('change',{bubbles:true}));
              }else if(form){
                if(controlType(el)==='submit')form.requestSubmit(el);
                else if(controlType(el)==='reset')form.reset();
              }
              return true;
            }
            return false;
          }
        """;
}
