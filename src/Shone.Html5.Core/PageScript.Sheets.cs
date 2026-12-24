namespace Shone.Html5;

internal sealed partial class PageScript
{
    private const string SheetBindings = """
          const sheetState=new WeakMap(),sheetOwners=new WeakMap(),rootSheets=new WeakMap(),ruleState=new WeakMap();
          class CSSRuleList {constructor(){throw new TypeError('Illegal constructor')}}
          class StyleSheetList {constructor(){throw new TypeError('Illegal constructor')}}
          function indexedList(type,read){
            const list=Object.create(type.prototype);
            Object.defineProperties(list,{
              length:{get:()=>read().length},item:{value:i=>read()[i>>>0]??null},
              [Symbol.iterator]:{value:()=>read().values()}
            });
            return new Proxy(list,{
              get(target,key,receiver){
                if(typeof key==='string'&&String(key>>>0)===key)return read()[key];
                return Reflect.get(target,key,receiver);
              },
              has(target,key){return key in target||typeof key==='string'&&String(key>>>0)===key&&(key>>>0)<read().length}
            });
          }
          function parseSheet(text){
            return host.rules(String(text)).map(([css,selector,body])=>{
              const rule=Object.create(selector.startsWith('@')?CSSRule.prototype:CSSStyleRule.prototype);
              ruleState.set(rule,{css,selector,body,sheet:null});
              return rule;
            });
          }
          function attachRules(sheet,rules,text){
            const state=sheetState.get(sheet);
            for(const rule of state.rules)ruleState.get(rule).sheet=null;
            for(const rule of rules)ruleState.get(rule).sheet=sheet;
            state.rules=rules;state.text=text;
          }
          function refreshSheet(sheet){
            const state=sheetState.get(sheet);
            if(state.opaque)throw new DOMException('Cross-origin stylesheet','SecurityError');
            if(state.owner&&(!state.generation||state.generation===host.sheetGeneration(idOf(state.owner)))){
              const text=host.sheetText(idOf(state.owner));
              if(text!==state.text)attachRules(sheet,parseSheet(text),text);
            }
            return state;
          }
          function adoptionText(sheets,current,text,disabled){
            const parts=[];let length=0;
            for(const sheet of sheets){
              const state=sheetState.get(sheet);
              if(sheet===current?disabled:state.disabled)continue;
              const part=sheet===current?text:state.text;
              length+=part.length+1;
              if(length>2097152)throw new RangeError('Stylesheet budget exceeded');
              parts.push(part);
            }
            return parts.join('\n');
          }
          function publishSheet(sheet,rules,disabled=sheetState.get(sheet).disabled,edited=null,replacement=null){
            const state=sheetState.get(sheet);
            if(rules.length>16384)throw new RangeError('Rule limit exceeded');
            const text=rules.map(rule=>rule===edited?replacement.css:ruleState.get(rule).css).join('\n');
            if(text.length>2097152)throw new RangeError('Stylesheet limit exceeded');
            if(state.owner){
              if(state.generation&&state.generation!==host.sheetGeneration(idOf(state.owner)))
                throw new DOMException('Retired stylesheet','InvalidStateError');
              host.publishSheet(idOf(state.owner),text,disabled);
            }
            else{
              const updates=[];
              for(const root of state.roots){
                const css=adoptionText(rootSheets.get(root).items,sheet,text,disabled);
                updates.push(idOf(root),css);
              }
              if(updates.length&&!host.publishScopes(...updates))throw new RangeError('Stylesheet limit exceeded');
            }
            if(edited)Object.assign(ruleState.get(edited),replacement);
            attachRules(sheet,rules,text);
            state.disabled=disabled;
          }
          function editRule(rule,patch){
            const state=ruleState.get(rule);
            if(state.sheet)refreshSheet(state.sheet);
            if(!state.sheet){Object.assign(state,patch);return}
            publishSheet(state.sheet,sheetState.get(state.sheet).rules,undefined,rule,patch);
          }
          function changeDeclaration(rule,body){
            const state=ruleState.get(rule);
            if(state.body===body)return;
            editRule(rule,{body,css:state.selector+' { '+body+' }'});
          }
          function ruleDeclaration(rule){
            const state=ruleState.get(rule);
            const declaration=Object.create(CSSStyleDeclaration.prototype);
            function keys(){
              const names=host.ruleNames(state.body);
              return names?names.split('\n'):[];
            }
            Object.defineProperties(declaration,{
              parentRule:{value:rule},length:{get:()=>keys().length},item:{value:i=>keys()[i>>>0]??''},
              cssText:{get:()=>state.body,set:value=>{
                const parsed=parseSheet('x{'+String(value)+'}');
                if(parsed.length===1)changeDeclaration(rule,ruleState.get(parsed[0]).body);
              }},
              getPropertyValue:{value:key=>host.ruleValue(state.body,cssName(key))},
              getPropertyPriority:{value:key=>host.rulePriority(state.body,cssName(key))},
              setProperty:{value:(key,value,priority='')=>{
                key=cssName(key);value=String(value??'').trim();priority=String(priority??'').toLowerCase();
                if(value&&priority&&priority!=='important')return;
                if(value===host.ruleValue(state.body,key)&&priority===host.rulePriority(state.body,key))return;
                changeDeclaration(rule,host.ruleWrite(state.body,key,value&&priority?value+' !important':value));
              }},
              removeProperty:{value:key=>{
                const old=declaration.getPropertyValue(key);declaration.setProperty(key,'');return old;
              }},
              [Symbol.iterator]:{value:()=>keys().values()}
            });
            return new Proxy(declaration,{get(target,key,receiver){
              return typeof key==='string'&&String(key>>>0)===key?keys()[key]:Reflect.get(target,key,receiver);
            }});
          }
          class CSSRule {
            constructor(){throw new TypeError('Illegal constructor')}
            get cssText(){return ruleState.get(this).css}
            set cssText(value){
              const next=parseSheet(value);
              if(next.length!==1||!(next[0] instanceof CSSStyleRule)||!(this instanceof CSSStyleRule))return;
              const {css,selector,body}=ruleState.get(next[0]);
              editRule(this,{css,selector,body});
            }
            get parentStyleSheet(){const state=ruleState.get(this);if(state.sheet)refreshSheet(state.sheet);return state.sheet}
            get parentRule(){return null}
            get type(){return this instanceof CSSStyleRule?1:0}
          }
          CSSRule.STYLE_RULE=1;
          class CSSStyleRule extends CSSRule {
            get selectorText(){return ruleState.get(this).selector}
            set selectorText(value){
              const selector=String(value).trim();
              if(!selector||/[{};]/.test(selector)||selector.startsWith('@'))return;
              const state=ruleState.get(this);
              if(selector!==state.selector)editRule(this,{selector,css:selector+' { '+state.body+' }'});
            }
            get style(){return ruleState.get(this).style??=ruleDeclaration(this)}
            set style(value){this.style.cssText=value}
          }
          class CSSStyleSheet {
            constructor(options={}){
              sheetState.set(this,{owner:null,roots:new Set(),rules:[],text:'',disabled:!!options.disabled,
                list:indexedList(CSSRuleList,()=>refreshSheet(this).rules)});
            }
            get ownerNode(){return sheetState.get(this).owner}
            get href(){return sheetState.get(this).address??null}
            get type(){return 'text/css'}
            get disabled(){return sheetState.get(this).disabled}
            set disabled(value){
              const state=sheetState.get(this);
              if(!state.opaque)refreshSheet(this);
              if(!!value!==state.disabled)publishSheet(this,state.rules,!!value);
            }
            get cssRules(){return refreshSheet(this).list}
            get rules(){return this.cssRules}
            insertRule(text,index=0){
              index=index>>>0;
              const rules=refreshSheet(this).rules.slice();
              if(index>rules.length)throw new DOMException('Invalid index','IndexSizeError');
              const next=parseSheet(text);
              if(next.length!==1)throw new DOMException('Expected one rule','SyntaxError');
              rules.splice(index,0,next[0]);publishSheet(this,rules);return index;
            }
            deleteRule(index){
              index=index>>>0;
              const rules=refreshSheet(this).rules.slice();
              if(index>=rules.length)throw new DOMException('Invalid index','IndexSizeError');
              rules.splice(index,1);publishSheet(this,rules);
            }
            addRule(selector,body,index=this.cssRules.length){return this.insertRule(selector+'{'+body+'}',index)}
            removeRule(index=0){this.deleteRule(index)}
            replaceSync(text){
              if(sheetState.get(this).owner)throw new DOMException('Owned stylesheet','NotAllowedError');
              publishSheet(this,parseSheet(text));
            }
            replace(text){
              text=semanticString(text);
              return Promise.resolve().then(()=>{this.replaceSync(text);return this});
            }
          }
          semanticStringAttribute(HTMLStyleElement,'type');
          Object.defineProperties(HTMLLinkElement.prototype,{
            sheet:{get(){
              const id=idOf(this),generation=host.sheetGeneration(id);
              if(!generation)return null;
              let sheet=sheetOwners.get(this);
              if(!sheet||sheetState.get(sheet).generation!==generation){
                sheet=new CSSStyleSheet();
                Object.assign(sheetState.get(sheet),{owner:this,generation,address:host.sheetAddress(id),opaque:host.sheetOpaque(id)});
                sheetOwners.set(this,sheet);
              }
              return sheet;
            }},
            disabled:{get(){return this.hasAttribute('disabled')||!!this.sheet?.disabled},set(value){
              if(value)this.setAttribute('disabled','');
              else {this.removeAttribute('disabled');if(this.sheet)this.sheet.disabled=false}
            }}
          });
          Object.defineProperties(HTMLStyleElement.prototype,{
            sheet:{get(){
              if(!this.isConnected||this.type.trim()&&this.type.trim().toLowerCase()!=='text/css')return null;
              if(!sheetOwners.has(this)){
                const sheet=new CSSStyleSheet();
                sheetState.get(sheet).owner=this;sheetOwners.set(this,sheet);
              }
              return sheetOwners.get(this);
            }},
            disabled:{get(){return this.sheet?.disabled??false},set(value){if(this.sheet)this.sheet.disabled=value}}
          });
          function sheetsFor(root){
            if(rootSheets.has(root))return rootSheets.get(root);
            const items=[];
            const list=indexedList(StyleSheetList,()=>Array.from(root.querySelectorAll('style,link'),el=>el.sheet).filter(Boolean));
            function adopt(input){
              const next=Array.from(input);
              if(next.length>256)throw new RangeError('Adoption limit exceeded');
              if(new Set(next).size!==next.length||next.some(s=>!sheetState.has(s)||sheetState.get(s).owner))
                throw new DOMException('Expected unique constructed sheets','NotAllowedError');
              if(root!==doc&&!(root instanceof ShadowRoot))throw new DOMException('Foreign document','NotAllowedError');
              host.publishSheet(idOf(root),adoptionText(next),false);
              for(const sheet of items)sheetState.get(sheet).roots.delete(root);
              for(const sheet of next)sheetState.get(sheet).roots.add(root);
              items.splice(0,items.length,...next);
            }
            const view=new Proxy(items,{
              get(target,key,receiver){
                if(['push','pop','splice','shift','unshift','reverse','sort','fill','copyWithin'].includes(key))
                  return (...args)=>{
                    const copy=items.slice(),value=Array.prototype[key].apply(copy,args);
                    adopt(copy);return value===copy?receiver:value;
                  };
                return Reflect.get(target,key,receiver);
              },
              set(target,key,value){
                if(key==='length'?value>items.length:typeof key!=='string'||String(key>>>0)!==key||+key>items.length)return false;
                const copy=items.slice();copy[key]=value;adopt(copy);return true;
              },
              deleteProperty(){return false},defineProperty(){return false},preventExtensions(){return false}
            });
            const result={items,list,adopt,view};rootSheets.set(root,result);return result;
          }
          for(const type of [Document,ShadowRoot])Object.defineProperties(type.prototype,{
            styleSheets:{get(){return sheetsFor(this).list}},
            adoptedStyleSheets:{get(){return sheetsFor(this).view},set(value){sheetsFor(this).adopt(value)}}
          });
          Object.assign(globalThis,{CSSStyleSheet,CSSRule,CSSRuleList,CSSStyleRule,StyleSheetList});
        """;
}
