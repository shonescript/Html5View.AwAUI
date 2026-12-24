using Jaunt;
using AwAUI;

namespace Shone.Html5;

internal sealed partial class CssCascade
{
    internal static JsValue SplitRules(ref JsCallContext c)
    {
        string source = c.GetString(0)!;
        Require(source.Length <= 2097152);
        ReadOnlySpan<char> rest = WithoutComments(source);
        List<JsValue> rules = [];
        while (!(rest = rest.TrimStart()).IsEmpty)
        {
            int open = FindTopLevel(rest, "{;");
            if (open == rest.Length) break;
            if (rest[open] == ';') { rest = rest[(open + 1)..]; continue; }
            int length = MatchingBrace(rest[(open + 1)..]);
            if (length < 0) break;
            int end = open + length + 2;
            var header = rest[..open].Trim();
            if (!header.IsEmpty)
            {
                Require(rules.Count < 16384);
                rules.Add(c.CreateArray([rest[..end].ToString(), header.ToString(), rest.Slice(open + 1, length).Trim().ToString()]));
            }
            rest = rest[end..];
        }
        return c.CreateArray(rules.ToArray());
    }
}

internal sealed partial class PageScript
{
    private void BindStyles(JsEngine engine, DomTree dom, LayoutTree layout)
    {
        engine.SetFunction<int, string, int, string>("__page_computed", layout.ComputedValue);
        engine.SetFunction<int, int, int>("__page_offset", layout.OffsetMetric);
        engine.SetFunction<float, float, int>("__page_hit", (x, y) =>
        {
            if (!float.IsFinite(x) || !float.IsFinite(y)) return -1;
            int id = layout.HitTest(new Point(x, y));
            return id == 0 ? dom.DocumentElement : id;
        });
        engine.SetFunction("__page_hits", (ref JsCallContext c) =>
        {
            float x = (float)c.GetNumber(0), y = (float)c.GetNumber(1);
            if (!float.IsFinite(x) || !float.IsFinite(y)) return c.CreateArray([]);
            var hits = layout.ElementsAt(new Point(x, y));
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
        engine.SetFunction("__page_cssAnimations", layout.AnimationList);
        engine.SetFunction("__page_rules", CssCascade.SplitRules);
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
        engine.SetFunction<int, string>("__page_sheetText", dom.SheetText);
        engine.SetFunction("__page_publishSheet", (ref JsCallContext c) =>
        {
            dom.PublishSheet(c.GetInt32(0), c.GetString(1)!, c.GetBoolean(2));
            _requestFrame?.Invoke();
            return default;
        });
        engine.SetFunction<string, string, string>("__page_ruleValue", (css, key) => CssCascade.GetProperty(css, key) ?? "");
        engine.SetFunction<string, string, string>("__page_rulePriority", (css, key) =>
        {
            CssCascade.GetProperty(css, key, out bool important);
            return important ? "important" : "";
        });
        engine.SetFunction<string, string, string?, string>("__page_ruleWrite", CssCascade.SetProperty);
        engine.SetFunction<string, string>("__page_ruleNames", css => string.Join('\n', CssCascade.InlineNames(css)));
    }

    private const string StyleBindings = """
          function computedStyle(element,pseudo){
            if(!(element instanceof Element))throw new TypeError('Expected an element');
            const id=idOf(element);
            pseudo=String(pseudo??'').trim().toLowerCase();
            const which=!pseudo?0:/^::?before$/.test(pseudo)?1:/^::?after$/.test(pseudo)?2:-1;
            const custom=which<0?'':host.computed(id,'--',which);
            const names=Object.keys(CSSStyleDeclaration.prototype).filter(k=>!/[A-Z]/.test(k)&&!k.startsWith('-'));
            if(custom)names.push(...custom.split('\n'));
            function read(key){
              key=cssName(key);
              if(!key.startsWith('--'))key=key.toLowerCase();
              if(['padding','margin','border-width'].includes(key)){
                const [t,r,b,l]=['top','right','bottom','left'].map(side=>read(key==='border-width'?'border-'+side+'-width':key+'-'+side));
                return l!==r?[t,r,b,l].join(' '):t!==b?[t,r,b].join(' '):t!==r?t+' '+r:t;
              }
              return which<0?'':host.computed(id,key,which);
            }
            const result=Object.create(CSSStyleDeclaration.prototype);
            const deny=()=>{throw new DOMException('Read-only style','NoModificationAllowedError')};
            Object.defineProperties(result,{
              length:{value:names.length},cssText:{get:()=>'',set:deny},getPropertyValue:{value:read},
              item:{value:i=>names[i>>>0]??''},getPropertyPriority:{value:()=>''},
              setProperty:{value:deny},removeProperty:{value:deny},[Symbol.iterator]:{value:()=>names.values()}
            });
            for(let i=0;i<names.length;i++){
              const key=names[i];
              Object.defineProperty(result,i,{value:key,enumerable:true});
              if(key.startsWith('--'))Object.defineProperty(result,key,{get:()=>read(key),enumerable:true});
            }
            return result;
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
            constructor(x=0,y=0,width=0,height=0){
              for(const [name,value] of Object.entries({x,y,width,height}))
                Object.defineProperty(this,name,{value:+value,writable:this instanceof DOMRect,enumerable:true});
            }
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
          function hitTarget(scope,id){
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
              if(this instanceof Document&&this!==doc)return null;
              return hitTarget(this,host.hit(+x,+y));
            };
            type.prototype.elementsFromPoint=function(x,y){
              if(this instanceof Document&&this!==doc)return [];
              const list=new Set();
              for(const id of host.hits(+x,+y)){
                const element=hitTarget(this,id);
                if(element)list.add(element);
              }
              return Array.from(list);
            };
          }
          globalThis.CSS={
            supports(condition,value){
              condition=String(condition).trim();
              if(arguments.length>1)condition='('+condition+':'+String(value)+')';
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
        """ + SheetBindings;
}
