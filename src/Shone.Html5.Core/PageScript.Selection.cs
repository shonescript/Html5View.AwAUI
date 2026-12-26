using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    private readonly Queue<(int Old, int Next, bool EndComposition, bool Change)> _focusEvents = new();

    internal void QueueFocus(int old, int next, bool endComposition, bool change)
    {
        if (_focusEvents.Count >= 1024) throw new InvalidOperationException("Focus event limit exceeded.");
        _focusEvents.Enqueue((old, next, endComposition, change));
    }

    internal void FlushFocus()
    {
        if (!_running && _focusEvents.Count != 0) DispatchInput("@focus", 0);
    }

    private void BindInteraction(JsEngine engine, DomTree dom, LayoutTree layout, Action<int> activate)
    {
        BindPointer(engine);
        engine.SetFunction<int>("__page_showModal", layout.ShowModal);
        engine.SetFunction<int, bool>("__page_popoverOpen", dom.PopoverOpen);
        engine.SetFunction("__page_setPopover", (ref JsCallContext c) =>
        {
            dom.SetPopover(c.GetInt32(0), c.GetBoolean(1));
            return default;
        });
        engine.SetFunction<int, bool>("__page_isModal", layout.IsModal);
        engine.SetFunction<int>("__page_topDialog", () => layout.ActiveModal);
        engine.SetFunction<int>("__page_activate", activate);
        engine.SetFunction<int, int, float>("__page_scrollMetric", (id, key) => layout.ViewFor(id).ScrollMetric(id, key));
        engine.SetFunction<int, float, float, bool>("__page_scrollElement", (id, x, y) => layout.ViewFor(id).ScrollElement(id, x, y));
        engine.SetFunction<int, float, float, bool>("__page_scrollFrame", (id, x, y) =>
            layout.ViewFor(id).ScrollElement(id, x, y, snap: false));
        engine.SetFunction("__page_reveal", (ref JsCallContext c) =>
        {
            int id = c.GetInt32(0);
            var offsets = layout.ViewFor(id).RevealOffsets(id, c.GetString(1)!, c.GetString(2)!, c.GetBoolean(3));
            JsValue[] data = new JsValue[offsets.Count * 3];
            int index = 0;
            foreach (var (port, left, top) in offsets)
            {
                data[index++] = port;
                data[index++] = left;
                data[index++] = top;
            }
            return c.CreateArray(data);
        });
        engine.SetFunction<int, bool, bool>("__page_focus", layout.FocusLink);
        engine.SetFunction("__page_takeFocus", (ref JsCallContext c) =>
            _focusEvents.TryDequeue(out var e) ? c.CreateArray([e.Old, e.Next, e.EndComposition, e.Change]) : JsValue.Null);
        engine.SetFunction<int>("__page_active", () => layout.Focused);
        engine.SetFunction<string>("__page_key", () => _key);
        engine.SetFunction<string>("__page_code", () => _code);
        engine.SetFunction<int, int>("__page_length", dom.NodeLength);
        engine.SetFunction<int>("__page_range", () => dom.Register(new DomRange()));
        engine.SetFunction<int, int, int>("__page_point", (handle, field) =>
        {
            var range = handle < 0 ? dom.Selected : dom.RangeAt(handle);
            if (range == null) return (field & 1) == 0 ? -1 : 0;
            var p = handle < 0 ? (field < 2 ? dom.Anchor : dom.Focus) : (field < 2 ? range.Start : range.End);
            return (field & 1) == 0 ? p.Node : p.Offset;
        });
        engine.SetFunction("__page_setPoint", (ref JsCallContext c) =>
        {
            dom.SetBoundary(dom.RangeAt(c.GetInt32(0)), new(c.GetInt32(1), c.GetInt32(2)), c.GetBoolean(3));
            return default;
        });
        engine.SetFunction<int, string>("__page_rangeText", id => id < 0 ? layout.SelectedText() : dom.RangeText(dom.RangeAt(id)));
        engine.SetFunction<bool>("__page_hasSelection", () => dom.Selected != null);
        engine.SetFunction<int>("__page_selectedRange", () => dom.Selected is { } selected ? dom.Register(selected) : -1);
        engine.SetFunction<int>("__page_selectRange", id =>
        {
            if (id < 0) dom.SelectRange(null);
            else if (dom.Connected(dom.RangeAt(id).Start.Node)) dom.SelectRange(dom.RangeAt(id));
        });
        engine.SetFunction("__page_select", (ref JsCallContext c) =>
        {
            dom.Select(new(c.GetInt32(0), c.GetInt32(1)), new(c.GetInt32(2), c.GetInt32(3)));
            return default;
        });
    }

    private const string SelectionBindings = """
          function flushFocus(){
            for(let item; (item=host.takeFocus())!=null;){
              const [from,to,composing,changed]=item,old=node(from),next=node(to);
              if(old){
                if(composing)old.dispatchEvent(new CompositionEvent('compositionend',{bubbles:true,composed:true}));
                if(changed)old.dispatchEvent(new Event('change',{bubbles:true}));
                if(old===next)continue;
                old.dispatchEvent(new FocusEvent('blur',{relatedTarget:next,composed:true}));
                old.dispatchEvent(new FocusEvent('focusout',{relatedTarget:next,bubbles:true,composed:true}));
              }
              if(next&&host.active()===to){
                next.dispatchEvent(new FocusEvent('focus',{relatedTarget:old,composed:true}));
                if(host.active()===to)next.dispatchEvent(new FocusEvent('focusin',{relatedTarget:old,bubbles:true,composed:true}));
              }
            }
          }
          function focusElement(next,options){
            flushFocus();
            const shadow=next&&shadowRoots.get(next);
            if(shadow?.delegatesFocus){
              const selector='input,textarea,button,select,dialog,a[href],audio[controls],video[controls],[tabindex],[contenteditable],summary';
              const focusable=shadow.querySelectorAll(selector),autofocus=shadow.querySelector('[autofocus]');
              if(autofocus&&host.focus(idOf(autofocus),!options?.preventScroll)){flushFocus();return}
              for(const control of focusable){
                if(host.focus(idOf(control),!options?.preventScroll)){flushFocus();return}
              }
            }
            if(host.focus(next?idOf(next):-1,!options?.preventScroll))flushFocus();
          }
          const rangeIds=new WeakMap(), ranges=new Map();
          function rangeId(r) {
            const id=rangeIds.get(r);
            if(id===undefined) throw new TypeError('Expected a range');
            return id;
          }
          function bindRange(r,id) { rangeIds.set(r,id); ranges.set(id,r); return r; }
          function checkPoint(n,offset) {
            const id=idOf(n);
            if(n.nodeType===10) throw new DOMException('Invalid container','InvalidNodeTypeError');
            if(offset>host.length(id)) throw new DOMException('Invalid offset','IndexSizeError');
            return id;
          }
          function slot(n) {
            if(!n.parentNode) throw new DOMException('Missing parent','InvalidNodeTypeError');
            let i=0; while(n=n.previousSibling) i++; return i;
          }
          class Range {
            constructor() { bindRange(this,host.range()); }
            get startContainer(){return node(host.point(rangeId(this),0));}
            get startOffset(){return host.point(rangeId(this),1);}
            get endContainer(){return node(host.point(rangeId(this),2));}
            get endOffset(){return host.point(rangeId(this),3);}
            get collapsed(){return this.startContainer===this.endContainer && this.startOffset===this.endOffset;}
            get commonAncestorContainer(){let a=this.startContainer; while(a && !a.contains(this.endContainer)) a=a.parentNode; return a;}
            setStart(n,offset){offset>>>=0;host.setPoint(rangeId(this),checkPoint(n,offset),offset,false);}
            setEnd(n,offset){offset>>>=0;host.setPoint(rangeId(this),checkPoint(n,offset),offset,true);}
            setStartBefore(n){this.setStart(n.parentNode,slot(n));}
            setStartAfter(n){this.setStart(n.parentNode,slot(n)+1);}
            setEndBefore(n){this.setEnd(n.parentNode,slot(n));}
            setEndAfter(n){this.setEnd(n.parentNode,slot(n)+1);}
            selectNode(n){this.setStartBefore(n); this.setEndAfter(n);}
            selectNodeContents(n){this.setStart(n,0); this.setEnd(n,host.length(idOf(n)));}
            collapse(start=false){if(start)this.setEnd(this.startContainer,this.startOffset);else this.setStart(this.endContainer,this.endOffset);}
            cloneRange(){const r=new Range();r.setStart(this.startContainer,this.startOffset);r.setEnd(this.endContainer,this.endOffset);return r;}
            toString(){return host.rangeText(rangeId(this));}
          }
          class Selection {
            constructor(){throw new TypeError('Illegal constructor');}
            get rangeCount(){return host.hasSelection()?1:0;}
            get anchorNode(){return node(host.point(-1,0));}
            get anchorOffset(){return host.point(-1,1);}
            get focusNode(){return node(host.point(-1,2));}
            get focusOffset(){return host.point(-1,3);}
            get isCollapsed(){return this.anchorNode===this.focusNode && this.anchorOffset===this.focusOffset;}
            get type(){return !this.rangeCount?'None':this.isCollapsed?'Caret':'Range';}
            getRangeAt(i){
              if((i>>>0)!==0 || !this.rangeCount) throw new DOMException('Missing range','IndexSizeError');
              const id=host.selectedRange(); return ranges.get(id) || bindRange(Object.create(Range.prototype),id);
            }
            addRange(r){const id=rangeId(r); if(!this.rangeCount && r.startContainer.isConnected)host.selectRange(id);}
            removeAllRanges(){host.selectRange(-1);}
            empty(){this.removeAllRanges();}
            removeRange(r){if(rangeId(r)!==host.selectedRange())throw new DOMException('Missing range','NotFoundError');this.empty();}
            setBaseAndExtent(a,x,b,y){x>>>=0;y>>>=0;host.select(checkPoint(a,x),x,checkPoint(b,y),y);}
            collapse(n,offset=0){if(n===null)this.empty();else this.setBaseAndExtent(n,offset,n,offset);}
            setPosition(n,offset=0){this.collapse(n,offset);}
            collapseToStart(){const r=this.getRangeAt(0);this.collapse(r.startContainer,r.startOffset);}
            collapseToEnd(){const r=this.getRangeAt(0);this.collapse(r.endContainer,r.endOffset);}
            extend(n,offset=0){if(!this.rangeCount)throw new DOMException('Empty selection','InvalidStateError');this.setBaseAndExtent(this.anchorNode,this.anchorOffset,n,offset);}
            selectAllChildren(n){this.setBaseAndExtent(n,0,n,host.length(idOf(n)));}
            toString(){return host.rangeText(-1);}
          }
          const selection=Object.create(Selection.prototype);
          Document.prototype.getSelection=()=>selection;
          Document.prototype.createRange=()=>new Range();
          function textCommandTarget(document){
            const el=document.activeElement;
            return el instanceof HTMLTextAreaElement||
              el instanceof HTMLInputElement&&['text','search','url','tel','password'].includes(controlType(el))?el:null;
          }
          // Only advertise commands backed by the document selection or a
          // writable text control. Clipboard access remains unavailable.
          function commandEnabled(document,name,field){
            if(document!==doc)return false;
            if(name==='selectall')return !!(field||document.body||document.documentElement);
            return name==='inserttext'&&!!field&&!field.readOnly&&!field.disabled;
          }
          let editingCommand=false;
          Object.assign(Document.prototype,{
            queryCommandSupported(command){return ['selectall','inserttext'].includes(semanticString(command).toLowerCase())},
            queryCommandEnabled(command){return commandEnabled(this,semanticString(command).toLowerCase(),textCommandTarget(this))},
            queryCommandIndeterm(){return false},
            queryCommandState(){return false},
            queryCommandValue(){return ''},
            execCommand(command,showUI=false,value=''){
              if(editingCommand)return false;
              const name=semanticString(command).toLowerCase(),field=textCommandTarget(this);
              if(!commandEnabled(this,name,field))return false;
              editingCommand=true;
              try{
                if(name==='selectall'){
                  if(field)field.select();else selection.selectAllChildren(this.body||this.documentElement);
                }else{
                  const data=semanticString(value);
                  field.setRangeText(data,field.selectionStart,field.selectionEnd,'end');
                  field.dispatchEvent(new InputEvent('input',{bubbles:true,composed:true,inputType:'insertText',data}));
                }
                return true;
              }finally{editingCommand=false}
            }
          });
          Object.assign(globalThis,{Range,Selection,getSelection:()=>selection});
          Object.defineProperty(Document.prototype,'activeElement',{get(){
            // The active element is scoped to the document being queried.  A
            // detached/XML document has no browsing context, while an HTML
            // document falls back to its body/root when focus is on the
            // viewport rather than a descendant element.
            if(this!==doc && this instanceof XMLDocument)return null;
            const active=this===doc?hitTarget(this,host.active()):null;
            return active??this.body??this.documentElement??null;
          }});
        """;
}
