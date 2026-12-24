namespace Shone.Html5;

internal sealed partial class PageScript
{
    private const string FormBindings = """
          const validationErrors=new WeakMap(), submitting=new WeakSet(), resetting=new WeakSet();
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
            return (el.getAttribute('type')??(el.localName==='button'?'submit':'text')).toLowerCase();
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
          for(const key of ['name','value','type'])semanticStringAttribute(HTMLButtonElement,key);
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
            for(const o of select.options)host.setChecked(idOf(o),o===option);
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
          function validity(el){
            const value=el.value,type=controlType(el);
            const customError=!!validationErrors.get(el);
            const group=type==='radio'?radioGroup(el):null;
            const valueMissing=group?group.some(x=>x.required)&&!group.some(x=>x.checked):
              el.required&&(type==='checkbox'?!el.checked:!value);
            const typeMismatch=type==='email'&&!!value&&!/^[^\s@]+@[^\s@]+$/.test(value);
            const number=type==='number'&&!!value, badInput=number&&!Number.isFinite(+value);
            const rangeUnderflow=number&&el.hasAttribute('min')&&+value<+el.getAttribute('min');
            const rangeOverflow=number&&el.hasAttribute('max')&&+value>+el.getAttribute('max');
            return {valueMissing,typeMismatch,customError,badInput,rangeUnderflow,rangeOverflow,
              valid:!(valueMissing||typeMismatch||customError||badInput||rangeUnderflow||rangeOverflow)};
          }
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
              else if(el.localName!=='button'&&!el.checkValidity())valid=false;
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
              const event=new Event('submit',{bubbles:true,cancelable:true});
              event.submitter=button;
              if(this.dispatchEvent(event))sendForm(this,button);
            }finally{submitting.delete(this)}
          };
          function activateForm(target){
            for(let el=target;el;el=el.parentElement){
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
