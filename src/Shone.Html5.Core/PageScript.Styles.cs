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
        engine.SetFunction<int, string, string>("__page_computed", layout.ComputedValue);
        engine.SetFunction<int, int, int>("__page_offset", layout.OffsetMetric);
        engine.SetFunction<float, float, int>("__page_hit", (x, y) =>
        {
            if (!float.IsFinite(x) || !float.IsFinite(y)) return -1;
            int id = layout.HitTest(new Point(x, y));
            return id == 0 ? dom.DocumentElement : id;
        });
        engine.SetFunction("__page_cssAnimations", layout.AnimationList);
        engine.SetFunction("__page_rules", CssCascade.SplitRules);
        engine.SetFunction<int, string, bool>("__page_sheetFits", (root, css) =>
            System.Text.Encoding.UTF8.GetByteCount(css) <= (root == 0 ? 2097152 : 131072));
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
            const custom=host.computed(id,'--');
            const names=Object.keys(CSSStyleDeclaration.prototype).filter(k=>!/[A-Z]/.test(k)&&!k.startsWith('-'));
            if(custom)names.push(...custom.split('\n'));
            function read(key){
              key=cssName(key);
              if(!key.startsWith('--'))key=key.toLowerCase();
              if(['padding','margin','border-width'].includes(key)){
                const [t,r,b,l]=['top','right','bottom','left'].map(side=>read(key==='border-width'?'border-'+side+'-width':key+'-'+side));
                return l!==r?[t,r,b,l].join(' '):t!==b?[t,r,b].join(' '):t!==r?t+' '+r:t;
              }
              return host.computed(id,key);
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
          Element.prototype.getClientRects=function(){
            const rect=this.getBoundingClientRect(),list=rect.width||rect.height?[rect]:[];
            list.item=i=>list[i>>>0]??null;return list;
          };
          Document.prototype.elementFromPoint=function(x,y){
            let result=node(host.hit(+x,+y));
            while(result&&result.getRootNode() instanceof ShadowRoot)result=result.getRootNode().host;
            return result;
          };
          Document.prototype.elementsFromPoint=function(x,y){
            const list=[];
            for(let e=this.elementFromPoint(x,y);e;e=e.parentElement)list.push(e);
            return list;
          };
        """ + SheetBindings;
}
