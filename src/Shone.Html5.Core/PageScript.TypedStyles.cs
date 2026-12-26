using AwAUI;
using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    private void BindTypedStyles(JsEngine engine, DomTree dom, LayoutTree layout)
    {
        engine.SetFunction("__page_registerCSS", (ref JsCallContext c) =>
        {
            var name = c.GetString(0)!;
            var syntax = c.GetString(1)!;
            var value = c.GetString(2)!;
            var inherits = c.GetBoolean(3);
            int result = dom.RegisterProperty(name, syntax, value, inherits);
            if (result == 0) _requestFrame?.Invoke();
            return result;
        });
        engine.SetFunction("__page_highlight", (ref JsCallContext c) =>
        {
            int range = c.GetInt32(0);
            layout.CustomHighlight(c.GetString(1)!, range < 0 ? null : dom.RangeAt(range), range < 0 ? "" : c.GetString(2)!);
            _requestFrame?.Invoke();
            return default;
        });
    }

    private const string TypedStyleBindings = """
          const typedUnits=new Map(),typedMaps=new WeakMap();
          class CSSStyleValue {
            constructor(text){this._css=String(text)}
            toString(){return this._css}
            static parse(property,value){
              const key=String(property),text=String(value).trim();
              if(!key.startsWith('--')&&!CSS.supports(key,text))throw new TypeError('Invalid CSS value');
              return typedValue(text);
            }
            static parseAll(property,value){return [this.parse(property,value)]}
          }
          class CSSKeywordValue extends CSSStyleValue {
            constructor(value){super(value);this.value=String(value)}
            toString(){return this.value}
          }
          class CSSNumericValue extends CSSStyleValue {
            static parse(text){
              const value=typedValue(String(text).trim());
              if(!(value instanceof CSSNumericValue))throw new DOMException('Invalid numeric value','SyntaxError');
              return value;
            }
            equals(...values){return values.every(v=>{try{return this.value===asNumeric(v).to(this.unit).value}catch{return false}})}
            add(...values){return values.reduce((a,b)=>new CSSUnitValue(a.value+asNumeric(b).to(a.unit).value,a.unit),this)}
            sub(...values){return values.reduce((a,b)=>new CSSUnitValue(a.value-asNumeric(b).to(a.unit).value,a.unit),this)}
            mul(...values){return values.reduce((a,b)=>new CSSUnitValue(a.value*asNumeric(b).to('number').value,a.unit),this)}
            div(...values){return values.reduce((a,b)=>new CSSUnitValue(a.value/asNumeric(b).to('number').value,a.unit),this)}
          }
          function asNumeric(v){return v instanceof CSSNumericValue?v:new CSSUnitValue(v,'number')}
          class CSSUnitValue extends CSSNumericValue {
            constructor(value,unit){
              super('');
              const name=String(unit).toLowerCase();
              if(!typedUnits.has(name))throw new TypeError('Unknown CSS unit');
              Object.defineProperty(this,'unit',{value:name,enumerable:true});this.value=value;
            }
            get value(){return this._value}
            set value(n){n=Number(n);if(!Number.isFinite(n))throw new TypeError('Expected finite number');this._value=n}
            to(unit){
              const key=String(unit).toLowerCase(),a=typedUnits.get(this.unit),b=typedUnits.get(key);
              if(!b||a[0]!==b[0])throw new TypeError('Incompatible units');
              return new CSSUnitValue(this.value*a[1]/b[1],key);
            }
            toString(){return String(this.value)+(this.unit==='percent'?'%':this.unit==='number'?'':this.unit)}
          }
          for(const [category,units] of Object.entries({
              length:{px:1,cm:96/2.54,mm:96/25.4,q:96/101.6,in:96,pt:96/72,pc:16},
              angle:{deg:1,grad:.9,turn:360,rad:180/Math.PI},time:{s:1,ms:.001},
              frequency:{hz:1,khz:1000},resolution:{dppx:1,dpi:1/96,dpcm:2.54/96}
          }))for(const [unit,scale] of Object.entries(units))typedUnits.set(unit,[category,scale]);
          for(const unit of 'number percent em rem ex ch cap ic lh rlh vw vh vi vb vmin vmax dvh dvw lvh lvw svh svw cqw cqh cqi cqb fr'.split(' '))
            typedUnits.set(unit,[unit,1]);
          for(const unit of typedUnits.keys())CSS[unit]=n=>new CSSUnitValue(n,unit);
          function typedValue(text){
            if(!text)return undefined;
            const number=text.match(/^([+-]?(?:\d+(?:\.\d+)?|\.\d+)(?:e[+-]?\d+)?)([a-z]+|%)?$/i);
            if(number){
              const unit=number[2]==='%'?'percent':(number[2]||'number').toLowerCase();
              if(typedUnits.has(unit))return new CSSUnitValue(+number[1],unit);
            }
            return /^[a-z_-][a-z_\d-]*$/i.test(text)?new CSSKeywordValue(text):new CSSStyleValue(text);
          }
          class StylePropertyMapReadOnly {
            constructor(style){this._style=style}
            get size(){return this._style.length}
            get(key){return typedValue(this._style.getPropertyValue(String(key)))}
            getAll(key){const v=this.get(key);return v===undefined?[]:[v]}
            has(key){return !!this._style.getPropertyValue(String(key))}
            *keys(){for(let i=0;i<this.size;i++)yield this._style.item(i)}
            *entries(){for(const key of this.keys())yield [key,this.getAll(key)]}
            *values(){for(const key of this.keys())yield this.getAll(key)}
            [Symbol.iterator](){return this.entries()}
            forEach(callback,arg){for(const [k,v] of this)callback.call(arg,v,k,this)}
          }
          class StylePropertyMap extends StylePropertyMapReadOnly {
            set(key,...values){
              if(!values.length)throw new TypeError('Expected a value');
              const text=values.join(', ');
              CSSStyleValue.parse(key,text);
              this._style.setProperty(key,text);
            }
            append(key,...values){
              const original=this._style.getPropertyValue(key);
              if(original)values.unshift(original);
              this.set(key,...values);
            }
            delete(key){this._style.removeProperty(key)}
            clear(){this._style.cssText=''}
          }
          Object.defineProperty(Element.prototype,'attributeStyleMap',{get(){
            if(!typedMaps.has(this))typedMaps.set(this,new StylePropertyMap(this.style));
            return typedMaps.get(this);
          }});
          Element.prototype.computedStyleMap=function(){return new StylePropertyMapReadOnly(getComputedStyle(this))};
          CSS.registerProperty=function(options){
            if(!options||options.name===undefined||options.inherits===undefined)throw new TypeError('Missing property descriptor');
            const result=host.registerCSS(String(options.name),String(options.syntax??'*'),String(options.initialValue??''),!!options.inherits);
            if(result===1)throw new DOMException('Invalid property descriptor','SyntaxError');
            if(result===2)throw new DOMException('Property already registered','InvalidModificationError');
            if(result!==0)throw new RangeError('CSS registration limit');
          };
          const customHighlights=new Map();
          function refreshHighlights(){
            host.highlight(-1,'');
            let count=0;
            const list=Array.from(customHighlights).sort((a,b)=>a[1].priority-b[1].priority);
            for(const [name,highlight] of list)for(const range of highlight){
              if(++count>256)throw new RangeError('Highlight range limit');
              host.highlight(rangeId(range),name,highlight.type);
            }
          }
          class Highlight extends Set {
            constructor(...ranges){super();this._type='highlight';this._priority=0;for(const range of ranges)this.add(range)}
            get type(){return this._type}
            set type(v){
              v=String(v);
              if(!['highlight','spelling-error','grammar-error'].includes(v))return;
              this._type=v;if(customHighlights.size)refreshHighlights();
            }
            get priority(){return this._priority}
            set priority(v){this._priority=v|0;refreshHighlights()}
            add(range){
              if(!(range instanceof Range))throw new TypeError('Expected a live range');
              if(this.size>=256&&!this.has(range))throw new RangeError('Highlight range limit');
              super.add(range);if(customHighlights.size)refreshHighlights();return this;
            }
            delete(range){const ok=super.delete(range);if(ok)refreshHighlights();return ok}
            clear(){super.clear();refreshHighlights()}
          }
          class HighlightRegistry {
            set(key,highlight){
              key=String(key);
              if(!(highlight instanceof Highlight))throw new TypeError('Expected a Highlight');
              if(key.length>128||!customHighlights.has(key)&&customHighlights.size>=64)throw new RangeError('Highlight limit');
              customHighlights.set(key,highlight);refreshHighlights();return this;
            }
            get(key){return customHighlights.get(String(key))}
            has(key){return customHighlights.has(String(key))}
            delete(key){const ok=customHighlights.delete(String(key));if(ok)refreshHighlights();return ok}
            clear(){customHighlights.clear();refreshHighlights()}
            get size(){return customHighlights.size}
            keys(){return customHighlights.keys()}
            values(){return customHighlights.values()}
            entries(){return customHighlights.entries()}
            [Symbol.iterator](){return this.entries()}
            forEach(callback,arg){for(const [k,v] of this)callback.call(arg,v,k,this)}
          }
          CSS.highlights=new HighlightRegistry();
          Object.assign(globalThis,{CSSStyleValue,CSSKeywordValue,CSSNumericValue,CSSUnitValue,StylePropertyMap,
            StylePropertyMapReadOnly,Highlight,HighlightRegistry});
        """;
}
