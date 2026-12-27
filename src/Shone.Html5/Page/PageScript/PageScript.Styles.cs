using Jaunt;
using AwAUI;

namespace Shone.Html5;

public sealed partial class CssCascade
{
    public static JsValue SplitRules(ref JsCallContext c)
    {
        string source = c.GetString(0)!;
        // A UTF-16 code unit needs at most three UTF-8 bytes. Only large
        // strings need the extra scan before CSSOM tokenization.
        if (source.Length > MaxSheetLength ||
            source.Length > MaxSheetLength / 3 && System.Text.Encoding.UTF8.GetByteCount(source) > MaxSheetLength)
            return JsValue.Null;
        bool mixed = c.ArgumentCount > 1 && c.GetBoolean(1);
        ReadOnlySpan<char> rest = WithoutComments(source);
        List<JsValue> rules = [];
        System.Text.StringBuilder? declarations = null;
        while (!(rest = rest.TrimStart()).IsEmpty)
        {
            int open = FindTopLevel(rest, "{;");
            if (open == rest.Length || rest[open] == ';')
            {
                var statement = rest[..open].Trim();
                if (statement.StartsWith("@layer", StringComparison.OrdinalIgnoreCase) && statement.Length > 7 &&
                    char.IsWhiteSpace(statement[6]))
                {
                    FlushDeclarations(ref c, declarations, rules);
                    Require(rules.Count < 16384);
                    string statementText = statement.ToString();
                    rules.Add(c.CreateArray([statementText + ";", statementText, JsValue.Null]));
                }
                else if (mixed && !statement.IsEmpty && statement[0] != '@')
                    (declarations ??= new()).Append(statement).Append(';');
                if (open == rest.Length) break;
                rest = rest[(open + 1)..];
                continue;
            }
            int length = MatchingBrace(rest[(open + 1)..]);
            if (length < 0) break;
            int end = open + length + 2;
            var header = rest[..open].Trim();
            if (!header.IsEmpty)
            {
                FlushDeclarations(ref c, declarations, rules);
                Require(rules.Count < 16384);
                var body = rest.Slice(open + 1, length).Trim();
                if (!header.StartsWith("@property ", StringComparison.OrdinalIgnoreCase) ||
                    ValidPropertyRule(header[10..].Trim().ToString(), body))
                    rules.Add(c.CreateArray([rest[..end].ToString(), header.ToString(), body.ToString()]));
            }
            rest = rest[end..];
        }
        FlushDeclarations(ref c, declarations, rules);
        return c.CreateArray(rules.ToArray());
    }

    private static void FlushDeclarations(ref JsCallContext context, System.Text.StringBuilder? declarations, List<JsValue> rules)
    {
        if (declarations is not { Length: > 0 }) return;
        Require(rules.Count < 16384);
        string css = declarations.ToString();
        declarations.Clear();
        rules.Add(context.CreateArray([css, "", css]));
    }

    private static bool ValidPropertyRule(string name, ReadOnlySpan<char> body)
    {
        if (body.Length > 2048) return false;
        string css = body.ToString();
        var syntax = GetProperty(css, "syntax")?.Trim();
        return syntax is { Length: >= 2 } && syntax[0] is '\'' or '"' && syntax[^1] == syntax[0] &&
            bool.TryParse(GetProperty(css, "inherits"), out _) &&
            Registration.Valid(name, syntax[1..^1], GetProperty(css, "initial-value")?.Trim() ?? "");
    }

    public static JsValue ScopeLimits(ref JsCallContext context)
    {
        ReadOnlySpan<char> value = context.GetString(0).AsSpan().Trim();
        JsValue start = JsValue.Null, end = JsValue.Null;
        if (value.StartsWith("("))
        {
            int close = FindTopLevel(value[1..], ")");
            if (close >= value.Length - 1) return context.CreateArray([start, end]);
            start = value.Slice(1, close).Trim().ToString();
            value = value[(close + 2)..].Trim();
        }
        if (value.StartsWith("to", StringComparison.OrdinalIgnoreCase))
        {
            value = value[2..].Trim();
            if (value.StartsWith("(") && value.EndsWith(")")) end = value[1..^1].Trim().ToString();
        }
        return context.CreateArray([start, end]);
    }
}

public sealed partial class PageScript
{
    private void BindStyles(JsEngine engine, DomTree dom, LayoutTree layout)
    {
        BindTypedStyles(engine, dom, layout);
        BindFontFaces(engine, layout);
        engine.SetFunction<int, string, int, string>("__page_computed", (id,key,pseudo) => layout.ViewFor(id).ComputedValue(id,key,pseudo));
        engine.SetFunction<int, string, string, string>("__page_pseudoComputed", (id,key,pseudo) => layout.ViewFor(id).ComputedPseudoValue(id,key,pseudo));
        engine.SetFunction<int, int, int>("__page_offset", (id,key) => layout.ViewFor(id).OffsetMetric(id,key));
        LayoutTree? View(int root) => root == 0 ? layout : layout.FrameLayout?.Invoke(root);
        engine.SetFunction<int, float, float, int>("__page_hit", (root, x, y) =>
        {
            if (!float.IsFinite(x) || !float.IsFinite(y) || View(root) is not { } view) return -1;
            int id = view.HitTest(new Point(x, y));
            return id == root ? dom.ChildWithTag(root, "html") : id;
        });
        engine.SetFunction("__page_hits", (ref JsCallContext c) =>
        {
            int root = c.GetInt32(0);
            float x = (float)c.GetNumber(1), y = (float)c.GetNumber(2);
            if (!float.IsFinite(x) || !float.IsFinite(y) || View(root) is not { } view) return c.CreateArray([]);
            var hits = view.ElementsAt(new Point(x, y));
            hits.Remove(root);
            return c.CreateArray(hits.ConvertAll(static id => (JsValue)id).ToArray());
        });
        engine.SetFunction("__page_rects", (ref JsCallContext c) =>
        {
            var rects = layout.ClientRects(c.GetInt32(0));
            var values = new JsValue[rects.Count];
            for (int i = 0; i < values.Length; i++)
            {
                var r = rects[i];
                values[i] = c.CreateArray([r.X, r.Y, r.Width, r.Height]);
            }
            return c.CreateArray(values);
        });
        engine.SetFunction<string, bool>("__page_cssSupports", CssCascade.SupportedCondition);
        engine.SetFunction<string, string, bool>("__page_cssSupportsProperty", CssCascade.SupportedProperty);
        engine.SetFunction("__page_cssAnimations", layout.AnimationList);
        engine.SetFunction<int>("__page_sheetLimit", static () => DomTree.MaxStyleSheetBytes);
        engine.SetFunction("__page_rules", CssCascade.SplitRules);
        engine.SetFunction("__page_scopeLimits", CssCascade.ScopeLimits);
        engine.SetFunction("__page_publishScopes", (ref JsCallContext c) =>
        {
            if ((c.ArgumentCount & 1) != 0 || c.ArgumentCount > 8192) return false;
            var updates = new Dictionary<int, string>(c.ArgumentCount / 2);
            for (int i = 0; i < c.ArgumentCount; i += 2)
                if (!updates.TryAdd(c.GetInt32(i), c.GetString(i + 1)!)) return false;
            if (!dom.PublishScopes(updates)) return false;
            _requestFrame?.Invoke();
            return true;
        });
        engine.SetFunction<int, bool>("__page_sheetOpaque", dom.SheetOpaque);
        engine.SetFunction<int, string>("__page_sheetText", id => dom.SheetOpaque(id) ? "" : dom.SheetText(id));
        engine.SetFunction<int, int>("__page_sheetGeneration", dom.SheetGeneration);
        engine.SetFunction<int, string>("__page_sheetAddress", id => dom.SheetAddress(id) ?? "");
        engine.SetFunction("__page_publishSheet", (ref JsCallContext c) =>
        {
            int owner = c.GetInt32(0);
            dom.PublishSheet(owner, dom.SheetOpaque(owner) ? dom.SheetText(owner) : c.GetString(1)!, c.GetBoolean(2));
            _requestFrame?.Invoke();
            return default;
        });
        engine.SetFunction<string, string, string>("__page_ruleValue", (css, key) =>
            CssCascade.GetProperty(css, key, out _, DomTree.MaxStyleSheetBytes) ?? "");
        engine.SetFunction<string, string, string>("__page_rulePriority", (css, key) =>
        {
            CssCascade.GetProperty(css, key, out bool important, DomTree.MaxStyleSheetBytes);
            return important ? "important" : "";
        });
        engine.SetFunction<string, string, string?, string>("__page_ruleWrite", (css, key, value) =>
            CssCascade.SetProperty(css, key, value, DomTree.MaxStyleSheetBytes));
        engine.SetFunction<string, string>("__page_ruleNames", css =>
            string.Join('\n', CssCascade.DeclarationNames(css, DomTree.MaxStyleSheetBytes)));
    }

    private const string StyleBindings = """
          // Enumerating every property and allocating hundreds of descriptors
          // on a one-property getComputedStyle read exhausted the realm budget.
          const computedNames=Object.keys(CSSStyleDeclaration.prototype).filter(k=>!/[A-Z]/.test(k)&&!k.startsWith('-'));
          const computedState=new WeakMap();
          function propertyNames(target){
            const state=computedState.get(target);
            if(state.names)return state.names;
            const custom=typeof state.which==='string'?host.pseudoComputed(state.id,'--',state.which):host.computed(state.id,'--',state.which);
            return state.names=custom?computedNames.concat([...new Set(custom.split('\n').filter(k=>k.startsWith('--')))]):computedNames;
          }
          function computedIndex(target,key){
            if(typeof key!=='string')return false;
            if(key.startsWith('--'))return propertyNames(target).includes(key,computedNames.length);
            return key.length>0&&key.charCodeAt(0)<=57&&String(key>>>0)===key&&(key>>>0)<propertyNames(target).length;
          }
          const computedProperties={
            get(target,key,receiver){
              if(computedIndex(target,key))return key.startsWith('--')?target.getPropertyValue(key):propertyNames(target)[key];
              return Reflect.get(target,key,receiver);
            },
            has(target,key){return key in target||computedIndex(target,key)},
            set(target,key,value,receiver){
              if(computedIndex(target,key))return false;
              return Reflect.set(target,key,value,receiver);
            },
            defineProperty(target,key,descriptor){
              if(computedIndex(target,key))return false;
              return Reflect.defineProperty(target,key,descriptor);
            },
            preventExtensions(){return false},
            ownKeys(target){
              const names=propertyNames(target);
              return [...names.map((_,i)=>String(i)),...names.slice(computedNames.length),...Reflect.ownKeys(target)];
            },
            getOwnPropertyDescriptor(target,key){
              if(!computedIndex(target,key))return Reflect.getOwnPropertyDescriptor(target,key);
              return {value:this.get(target,key,target),configurable:true,enumerable:true};
            }
          };
          function computedStyle(element,pseudo){
            if(!(element instanceof Element))throw new TypeError('Expected an element');
            const id=idOf(element);
            pseudo=String(pseudo??'').trim();
            if(/^::(?:part|slotted)\(/i.test(pseudo))throw new TypeError('Expected a pseudo-element with a single originating element');
            const which=!pseudo?0:/^::?before$/i.test(pseudo)?1:/^::?after$/i.test(pseudo)?2:pseudo;
            function read(key){
              key=cssName(key);
              if(!key.startsWith('--'))key=key.toLowerCase();
              if(['padding','margin','border-width','border-color','border-style'].includes(key)){
                const [t,r,b,l]=['top','right','bottom','left'].map(side=>read(key.startsWith('border-')?'border-'+side+key.slice(6):key+'-'+side));
                return l!==r?[t,r,b,l].join(' '):t!==b?[t,r,b].join(' '):t!==r?t+' '+r:t;
              }
              if(/^border-(?:top|right|bottom|left)$/.test(key))
                return ['width','style','color'].map(part=>read(key+'-'+part)).join(' ');
              if(key==='border'){
                const sides=['top','right','bottom','left'].map(side=>read('border-'+side));
                return sides.every(side=>side===sides[0])?sides[0]:'';
              }
              return typeof which==='string'?host.pseudoComputed(id,key,which):host.computed(id,key,which);
            }
            const result=Object.create(CSSStyleDeclaration.prototype);
            computedState.set(result,{id,which,names:null});
            const deny=()=>{throw new DOMException('Read-only style','NoModificationAllowedError')};
            Object.defineProperties(result,{
              length:{get:()=>propertyNames(result).length},cssText:{get:()=>'',set:deny},getPropertyValue:{value:read},
              item:{value:i=>propertyNames(result)[i>>>0]??''},getPropertyPriority:{value:()=>''},
              setProperty:{value:deny},removeProperty:{value:deny},[Symbol.iterator]:{value:()=>propertyNames(result).values()}
            });
            return new Proxy(result,computedProperties);
          }
          globalThis.getComputedStyle=computedStyle;
          Object.defineProperties(Element.prototype,{
            offsetParent:{get(){return node(host.offset(idOf(this),0))}},
            offsetLeft:{get(){return host.offset(idOf(this),1)}},
            offsetTop:{get(){return host.offset(idOf(this),2)}},
            clientLeft:{get(){return host.offset(idOf(this),3)}},
            clientTop:{get(){return host.offset(idOf(this),4)}}
          });
          class DOMRectReadOnly {
            #x; #y; #width; #height;
            constructor(x=0,y=0,width=0,height=0){
              this.#x=+x;this.#y=+y;this.#width=+width;this.#height=+height;
            }
            get x(){return this.#x}
            get y(){return this.#y}
            get width(){return this.#width}
            get height(){return this.#height}
            get top(){return Math.min(this.y,this.y+this.height)}
            get bottom(){return Math.max(this.y,this.y+this.height)}
            get left(){return Math.min(this.x,this.x+this.width)}
            get right(){return Math.max(this.x,this.x+this.width)}
            toJSON(){
              const {x,y,width,height,left,top,right,bottom}=this;
              return {x,y,width,height,left,top,right,bottom};
            }
            static fromRect(r={}){return new this(r.x,r.y,r.width,r.height)}
          }
          class DOMRect extends DOMRectReadOnly {}
          class DOMRectList extends Array {
            item(i){return this[i>>>0]??null}
          }
          Object.assign(globalThis,{DOMRectReadOnly,DOMRect,DOMRectList});
          Element.prototype.getClientRects=function(){
            return DOMRectList.from(host.rects(idOf(this)),r=>new DOMRect(...r));
          };
          Element.prototype.checkVisibility=function(options={}){
            if(!this.isConnected||this.getClientRects().length===0)return false;
            const checkOpacity=!!(options?.checkOpacity||options?.opacityProperty);
            const checkCSS=!!(options?.checkVisibilityCSS||options?.visibilityProperty);
            if(checkCSS&&['hidden','collapse'].includes(host.computed(idOf(this),'visibility',0)))return false;
            for(let element=this;element instanceof Element;element=element.parentElement||element.getRootNode()?.host){
              const id=idOf(element);
              if(host.computed(id,'display',0)==='none')return false;
              if(checkOpacity&&Number(host.computed(id,'opacity',0))===0)return false;
              if(element===this)continue;
              const visibility=host.computed(id,'content-visibility',0);
              if(visibility==='hidden')return false;
              if(visibility==='auto'&&options?.contentVisibilityAuto){
                const r=element.getBoundingClientRect();
                if(r.right<0||r.bottom<0||r.left>innerWidth||r.top>innerHeight)return false;
              }
            }
            return true;
          };
          function hitTarget(scope,id){
            if(id<0)return null;
            let element=node(id);
            while(element){
              const root=element.getRootNode();
              if(root===scope)return element;
              if(!(root instanceof ShadowRoot))break;
              element=root.host;
            }
            return null;
          }
          for(const type of [Document,ShadowRoot]){
            type.prototype.elementFromPoint=function(x,y){
              const root=this instanceof Document?this:this.ownerDocument;
              return hitTarget(this,host.hit(idOf(root),+x,+y));
            };
            type.prototype.elementsFromPoint=function(x,y){
              const root=this instanceof Document?this:this.ownerDocument;
              const list=new Set();
              for(const id of host.hits(idOf(root),+x,+y)){
                const element=hitTarget(this,id);
                if(element)list.add(element);
              }
              return Array.from(list);
            };
          }
          globalThis.CSS={
            supports(condition,value){
              condition=String(condition).trim();
              if(arguments.length>1)return host.cssSupportsProperty(condition,String(value));
              return host.cssSupports(condition);
            },
            escape(value){
              const input=String(value);
              let result='';
              for(let i=0;i<input.length;i++){
                const c=input[i],n=input.charCodeAt(i);
                if(!n)result+='\uFFFD';
                else if(n<32||n===127||(i===0||i===1&&input[0]==='-')&&n>=48&&n<=57)result+='\\'+n.toString(16)+' ';
                else if(c==='-'&&input.length===1)result+='\\-';
                else if(n>=128||/[\w-]/.test(c))result+=c;
                else result+='\\'+c;
              }
              return result;
            }
          };
        """ + SheetBindings + TypedStyleBindings + FontBindings;
}
