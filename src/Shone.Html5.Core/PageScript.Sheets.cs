namespace Shone.Html5;

internal sealed partial class PageScript
{
    private const string SheetBindings = """
          const maxSheetLength=host.sheetLimit();
          const sheetState=new WeakMap(),sheetOwners=new WeakMap(),rootSheets=new WeakMap(),ruleState=new WeakMap();
          class CSSRuleList {constructor(){throw new TypeError('Illegal constructor')}}
          class StyleSheetList {constructor(){throw new TypeError('Illegal constructor')}}
          class MediaList {constructor(){throw new TypeError('Illegal constructor')}}
          function mediaList(read,write){
            function values(){return read().split(',').map(s=>s.trim()).filter(Boolean)}
            const list=indexedList(MediaList,values);
            Object.defineProperties(list,{
              mediaText:{enumerable:true,get:read,set:value=>{
                value=String(value??'').trim();
                if(value.length>4096)throw new RangeError('Media query limit exceeded');
                if(/[{};]/.test(value))value='not all';
                if(read()!==value)write(value);
              }},
              toString:{value:read},
              appendMedium:{value:value=>{
                const text=String(value).trim(),items=values();
                if(!text||text.includes(',')||items.includes(text))return;
                list.mediaText=items.concat(text).join(', ');
              }},
              deleteMedium:{value:value=>{
                const text=String(value).trim(),items=values();
                if(!items.includes(text))throw new DOMException('Unknown medium','NotFoundError');
                list.mediaText=items.filter(item=>item!==text).join(', ');
              }}
            });
            return list;
          }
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
          function parseSheet(text,parent=null){
            const outer=parent?ruleState.get(parent):null;
            const depth=outer?outer.depth+1:0;
            if(depth>32)throw new RangeError('CSS rule nesting limit');
            const mixed=parent instanceof CSSStyleRule||!!outer?.mixed;
            const rules=host.rules(String(text),mixed);
            if(rules===null)throw new RangeError('Stylesheet budget exceeded');
            return rules.map(([css,selector,body])=>{
              const keyword=/^@([a-z-]+)/i.exec(selector)?.[1]?.toLowerCase();
              const type=!selector?CSSNestedDeclarations:
                keyword==='layer'?(body===null?CSSLayerStatementRule:CSSLayerBlockRule):
                keyword==='container'?CSSContainerRule:keyword==='scope'?CSSScopeRule:
                keyword==='property'?CSSPropertyRule:keyword==='starting-style'?CSSStartingStyleRule:
                keyword==='supports'?CSSSupportsRule:keyword==='media'?CSSMediaRule:
                keyword==='font-face'?CSSFontFaceRule:selector.startsWith('@')?CSSRule:CSSStyleRule;
              const rule=Object.create(type.prototype);
              ruleState.set(rule,{css,selector,body,sheet:null,parent,depth,mixed,children:null});
              return rule;
            });
          }
          function rulePrelude(rule){return ruleState.get(rule).selector.replace(/^@[a-z-]+/i,'').trim()}
          function ruleChildren(rule){
            const state=ruleState.get(rule);
            if(state.children)return state.children;
            if(rule instanceof CSSStyleRule&&!state.body.includes('{'))return state.children=[];
            const children=parseSheet(state.body,rule);
            if(rule instanceof CSSStyleRule){
              state.body=children[0] instanceof CSSNestedDeclarations?ruleState.get(children.shift()).body:'';
            }
            return state.children=children;
          }
          function groupText(rule,rules,edited,replacement,body=ruleState.get(rule).body,selector=ruleState.get(rule).selector){
            const declarations=rule instanceof CSSStyleRule&&body?body+(body.endsWith(';')?'':';')+' ':'';
            return selector+' { '+declarations+rules.map(child=>child===edited?replacement.css:ruleState.get(child).css).join('\n')+' }';
          }
          function changeChildren(rule,rules){
            if(rules.length>16384)throw new RangeError('Rule limit exceeded');
            const previous=ruleChildren(rule);
            editRule(rule,{children:rules,css:groupText(rule,rules)});
            if(previous.length>rules.length){
              const retained=new Set(rules);
              for(const child of previous)if(!retained.has(child))ruleState.get(child).parent=null;
            }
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
          function adoptionText(sheets,current,text,disabled,media){
            const parts=[];let length=0;
            for(const sheet of sheets){
              const state=sheetState.get(sheet);
              if(sheet===current?disabled:state.disabled)continue;
              let part=sheet===current?text:state.text;
              const query=sheet===current?media:state.mediaText;
              if(query)part='@media '+query+' { '+part+' }';
              length+=part.length+1;
              if(length>maxSheetLength)throw new RangeError('Stylesheet budget exceeded');
              parts.push(part);
            }
            return parts.join('\n');
          }
          function publishSheet(sheet,rules,disabled=sheetState.get(sheet).disabled,edited=null,replacement=null,media=sheetState.get(sheet).mediaText){
            const state=sheetState.get(sheet);
            if(rules.length>16384)throw new RangeError('Rule limit exceeded');
            const text=rules.map(rule=>rule===edited?replacement.css:ruleState.get(rule).css).join('\n');
            if(text.length>maxSheetLength)throw new RangeError('Stylesheet limit exceeded');
            if(state.owner){
              if(state.generation&&state.generation!==host.sheetGeneration(idOf(state.owner)))
                throw new DOMException('Retired stylesheet','InvalidStateError');
              host.publishSheet(idOf(state.owner),text,disabled);
            }
            else{
              const updates=[];
              for(const root of state.roots){
                const css=adoptionText(rootSheets.get(root).items,sheet,text,disabled,media);
                updates.push(idOf(root),css);
              }
              if(updates.length&&!host.publishScopes(...updates))throw new RangeError('Stylesheet limit exceeded');
            }
            if(edited)Object.assign(ruleState.get(edited),replacement);
            attachRules(sheet,rules,text);
            state.disabled=disabled;state.mediaText=media;
          }
          function editRule(rule,patch){
            // Build ancestor serializations first. Commit the live descendants
            // only after the owner or every adopted scope accepts the edit.
            const pending=[];
            let state=ruleState.get(rule);
            while(state.parent){
              pending.push([state,patch]);
              const parent=state.parent;
              patch={css:groupText(parent,ruleChildren(parent),rule,patch)};
              if(patch.css.length>maxSheetLength)throw new RangeError('Stylesheet limit exceeded');
              rule=parent;state=ruleState.get(parent);
            }
            if(state.sheet)refreshSheet(state.sheet);
            if(state.sheet)publishSheet(state.sheet,sheetState.get(state.sheet).rules,undefined,rule,patch);
            else Object.assign(state,patch);
            for(const [target,change] of pending)Object.assign(target,change);
          }
          function changeDeclaration(rule,body){
            const state=ruleState.get(rule);
            if(state.body===body)return;
            const css=rule instanceof CSSNestedDeclarations?body:
              rule instanceof CSSStyleRule&&state.children?.length?groupText(rule,state.children,null,null,body):
              state.selector+' { '+body+' }';
            editRule(rule,{body,css});
          }
          function ruleDeclaration(rule){
            const state=ruleState.get(rule);
            if(rule instanceof CSSStyleRule)ruleChildren(rule);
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
            if(rule instanceof CSSFontFaceRule){
              for(const key of ['src','fontDisplay','unicodeRange','fontStretch','fontFeatureSettings','fontVariationSettings','sizeAdjust','ascentOverride','descentOverride','lineGapOverride']){
                const css=key.replace(/[A-Z]/g,c=>'-'+c.toLowerCase());
                Object.defineProperty(declaration,key,{enumerable:true,get:()=>declaration.getPropertyValue(css),set:value=>declaration.setProperty(css,value)});
              }
            }
            return new Proxy(declaration,{get(target,key,receiver){
              return typeof key==='string'&&String(key>>>0)===key?keys()[key]:Reflect.get(target,key,receiver);
            }});
          }
          class CSSRule {
            constructor(){throw new TypeError('Illegal constructor')}
            get cssText(){return ruleState.get(this).css}
            set cssText(value){
              const next=parseSheet(value);
              if(next.length!==1||Object.getPrototypeOf(next[0])!==Object.getPrototypeOf(this))return;
              const {css,selector,body}=ruleState.get(next[0]);
              const state=ruleState.get(this),previous=state.children;
              editRule(this,{css,selector,body,children:null,limits:null});
              if(previous)for(const child of previous)ruleState.get(child).parent=null;
              if(state.style&&this instanceof CSSStyleRule)ruleChildren(this);
            }
            get parentStyleSheet(){
              const state=ruleState.get(this);
              if(state.parent)return state.parent.parentStyleSheet;
              if(state.sheet)refreshSheet(state.sheet);
              return state.sheet;
            }
            get parentRule(){return ruleState.get(this).parent}
            get type(){return this instanceof CSSStyleRule?1:this instanceof CSSMediaRule?4:this instanceof CSSFontFaceRule?5:this instanceof CSSSupportsRule?12:0}
          }
          for(const [name,value] of Object.entries({STYLE_RULE:1,MEDIA_RULE:4,FONT_FACE_RULE:5,SUPPORTS_RULE:12})){
            Object.defineProperty(CSSRule,name,{value,enumerable:true});
            Object.defineProperty(CSSRule.prototype,name,{value,enumerable:true});
          }
          class CSSGroupingRule extends CSSRule {
            get cssRules(){return ruleState.get(this).list??=indexedList(CSSRuleList,()=>ruleChildren(this))}
            insertRule(text,index=0){
              index=index>>>0;
              const rules=ruleChildren(this).slice();
              if(index>rules.length)throw new DOMException('Invalid index','IndexSizeError');
              const next=parseSheet(text,this);
              if(next.length!==1||next[0] instanceof CSSNestedDeclarations)throw new DOMException('Expected one rule','SyntaxError');
              rules.splice(index,0,next[0]);changeChildren(this,rules);return index;
            }
            deleteRule(index){
              index=index>>>0;
              const rules=ruleChildren(this).slice();
              if(index>=rules.length)throw new DOMException('Invalid index','IndexSizeError');
              rules.splice(index,1);changeChildren(this,rules);
            }
          }
          class CSSConditionRule extends CSSGroupingRule {
            get conditionText(){return rulePrelude(this)}
          }
          class CSSLayerBlockRule extends CSSGroupingRule {
            get name(){return rulePrelude(this)}
          }
          class CSSLayerStatementRule extends CSSRule {
            get nameList(){return Object.freeze(rulePrelude(this).split(',').map(name=>name.trim()))}
          }
          class CSSContainerRule extends CSSConditionRule {
            get containerName(){
              const first=/^([^\s(]+)\s+/.exec(this.conditionText)?.[1];
              return first&&!/^not$/i.test(first)?first:'';
            }
            get containerQuery(){return this.conditionText.slice(this.containerName.length).trim()}
          }
          class CSSScopeRule extends CSSGroupingRule {
            get start(){return (ruleState.get(this).limits??=host.scopeLimits(rulePrelude(this)))[0]}
            get end(){return (ruleState.get(this).limits??=host.scopeLimits(rulePrelude(this)))[1]}
          }
          class CSSPropertyRule extends CSSRule {
            get name(){return rulePrelude(this)}
            get syntax(){return host.ruleValue(ruleState.get(this).body,'syntax').trim().slice(1,-1)}
            get inherits(){return host.ruleValue(ruleState.get(this).body,'inherits').trim().toLowerCase()==='true'}
            get initialValue(){return host.ruleValue(ruleState.get(this).body,'initial-value')||null}
          }
          class CSSStartingStyleRule extends CSSGroupingRule {}
          class CSSSupportsRule extends CSSConditionRule {}
          class CSSMediaRule extends CSSConditionRule {
            get media(){return ruleState.get(this).media??=mediaList(()=>this.conditionText,value=>{
              const selector='@media '+(value||'all');
              editRule(this,{selector,css:groupText(this,ruleChildren(this),null,null,'',selector)});
            })}
            set media(value){this.media.mediaText=value}
          }
          class CSSFontFaceRule extends CSSRule {
            get style(){return ruleState.get(this).style??=ruleDeclaration(this)}
            set style(value){this.style.cssText=value}
          }
          class CSSNestedDeclarations extends CSSRule {
            get style(){return ruleState.get(this).style??=ruleDeclaration(this)}
            set style(value){this.style.cssText=value}
          }
          class CSSStyleRule extends CSSGroupingRule {
            get selectorText(){return ruleState.get(this).selector}
            set selectorText(value){
              const selector=String(value).trim();
              if(!selector||/[{};]/.test(selector)||selector.startsWith('@'))return;
              const state=ruleState.get(this);
              if(selector!==state.selector){
                const css=state.children?.length?groupText(this,state.children,null,null,state.body,selector):selector+' { '+state.body+' }';
                editRule(this,{selector,css});
              }
            }
            get style(){return ruleState.get(this).style??=ruleDeclaration(this)}
            set style(value){this.style.cssText=value}
          }
          class CSSStyleSheet {
            constructor(options={}){
              sheetState.set(this,{owner:null,roots:new Set(),rules:[],text:'',disabled:!!options.disabled,mediaText:'',
                list:indexedList(CSSRuleList,()=>refreshSheet(this).rules)});
              if(options.media!=null)this.media.mediaText=options.media;
            }
            get ownerNode(){return sheetState.get(this).owner}
            get parentStyleSheet(){return null}
            get ownerRule(){return null}
            get title(){return this.ownerNode?.getAttribute('title')||null}
            get media(){
              const state=sheetState.get(this);
              return state.media??=mediaList(()=>state.owner?state.owner.getAttribute('media')??'':state.mediaText,value=>{
                if(state.owner)state.owner.setAttribute('media',value);
                else publishSheet(this,state.rules,state.disabled,null,null,value);
              });
            }
            set media(value){this.media.mediaText=value}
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
              // Repeated sheets are legal and retain their cascade positions.
              // Only the reverse list of roots is a set.
              if(next.some(s=>!sheetState.has(s)||sheetState.get(s).owner))
                throw new DOMException('Expected constructed sheets','NotAllowedError');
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
          Object.assign(globalThis,{CSSStyleSheet,CSSRule,CSSRuleList,CSSStyleRule,StyleSheetList,MediaList,
            CSSGroupingRule,CSSConditionRule,CSSLayerBlockRule,CSSLayerStatementRule,CSSContainerRule,CSSScopeRule,CSSPropertyRule,
            CSSStartingStyleRule,CSSSupportsRule,CSSMediaRule,CSSFontFaceRule,CSSNestedDeclarations});
        """;
}
