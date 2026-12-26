using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    private LayoutTree? _transitionTree;
    private void BindViewTransitions(JsEngine engine, LayoutTree tree)
    {
        _transitionTree = tree;
        engine.SetFunction<int>("__page_beginView", () =>
        {
            int serial = tree.BeginViewTransition();
            if (serial > 0) _requestFrame?.Invoke();
            return serial;
        });
        engine.SetFunction<int, bool>("__page_updateView", tree.RequestUpdatedView);
        engine.SetFunction<int, int>("__page_sampleView", serial => tree.AdvanceViewTransition(serial, _now));
        engine.SetFunction<int>("__page_endView", serial =>
        {
            tree.EndViewTransition(serial);
            _requestFrame?.Invoke();
        });
    }

    private const string WindowApiBindings = """
          class VisualViewport extends EventTarget {
            get width(){return host.mediaWidth()}
            get height(){return host.mediaHeight()}
            get pageLeft(){return host.scrollX()}
            get pageTop(){return host.scrollY()}
            get scale(){return 1}
            get offsetLeft(){return 0}
            get offsetTop(){return 0}
          }
          class ScreenDetails extends EventTarget {
            get currentScreen(){return display}
            get screens(){return Object.freeze([display])}
          }
          const screenDetails=new ScreenDetails(),viewportAPI=new VisualViewport();
          let screenWidth=display.width,screenHeight=display.height;
          function updateVisualViewport(type){
            viewportAPI.dispatchEvent(new Event(type));
            if(type==='resize'&&(screenWidth!==display.width||screenHeight!==display.height)){
              const flipped=(screenWidth>=screenHeight)!==(display.width>=display.height);
              screenWidth=display.width;screenHeight=display.height;
              if(flipped)display.orientation.dispatchEvent(new Event('change'));
              screenDetails.dispatchEvent(new Event('currentscreenchange'));
            }
          }
          Object.defineProperty(globalThis,'crossOriginIsolated',{value:false,configurable:true});
          Object.assign(globalThis,{VisualViewport,ScreenDetails,visualViewport:viewportAPI,async getScreenDetails(){
            if(!globalThis.isSecureContext)throw new DOMException('Secure context required','NotAllowedError');
            return screenDetails;
          }});
          const reports=[],reportObservers=new Set();
          class ReportingObserver {
            constructor(callback,options={}){
              if(typeof callback!=='function')throw new TypeError('Expected callback');
              this._callback=callback;this._pending=[];this._buffered=!!options.buffered;
              this._types=options.types?new Set(options.types):null;
            }
            observe(){
              if(!reportObservers.has(this)&&reportObservers.size>=128)throw new RangeError('Observer limit exceeded');
              reportObservers.add(this);
              if(this._buffered){
                this._buffered=false;
                for(const report of reports)this._queue(report);
              }
            }
            disconnect(){reportObservers.delete(this);this._pending.length=0}
            takeRecords(){return this._pending.splice(0)}
            _queue(report){
              if(this._types?.size&&!this._types.has(report.type))return;
              if(!this._pending.length)postTask(0,()=>{
                if(this._pending.length)this._callback(this.takeRecords(),this);
              });
              if(this._pending.length===100)this._pending.shift();
              this._pending.push(report);
            }
          }
          function publishReport(type,id,message){
            if(reports.length===100)reports.shift();
            const report=Object.freeze({type,url:doc.URL,body:Object.freeze({id,message})});
            reports.push(report);for(const observer of reportObservers)observer._queue(report);
          }
          class TextUpdateEvent extends Event {
            constructor(type,init={}){
              super(type,init);this.text=String(init.text??'');
              for(const key of ['updateRangeStart','updateRangeEnd','selectionStart','selectionEnd'])this[key]=init[key]>>>0;
            }
          }
          const editHosts=new WeakMap();
          class EditContext extends EventTarget {
            constructor(options={}){
              super();this._elements=[];this._bounds=[];this._start=0;
              this._text=String(options.text??'');
              this.updateSelection(options.selectionStart,options.selectionEnd);
            }
            get text(){return this._text}
            get selectionStart(){return this._a}
            get selectionEnd(){return this._b}
            updateSelection(a,b){
              this._a=Math.min(a>>>0,this._text.length);
              this._b=Math.min(b>>>0,this._text.length);
            }
            updateText(a,b,text){
              a=Math.min(a>>>0,this._text.length);b=Math.min(b>>>0,this._text.length);
              if(a>b)[a,b]=[b,a];
              this._text=this._text.slice(0,a)+semanticString(text)+this._text.slice(b);
              this.updateSelection(this._a,this._b);
            }
            updateControlBounds(rect){this._control=DOMRect.fromRect(rect)}
            updateSelectionBounds(rect){this._selection=DOMRect.fromRect(rect)}
            updateCharacterBounds(start,rects){
              if(rects.length>65536)throw new RangeError('Too many character bounds');
              this._start=start>>>0;this._bounds=Array.from(rects,r=>DOMRect.fromRect(r));
            }
            get characterBoundsRangeStart(){return this._start}
            characterBounds(){return this._bounds.slice()}
            attachedElements(){return this._elements.slice()}
          }
          Object.defineProperty(HTMLElement.prototype,'editContext',{
            get(){return editHosts.get(this)??null},
            set(context){
              if(context===this.editContext)return;
              if(context!=null&&!(context instanceof EditContext))throw new TypeError('Expected EditContext');
              if(context?._elements.length)throw new DOMException('Already attached','NotSupportedError');
              const previous=this.editContext;
              if(previous)previous._elements.length=0;
              editHosts.delete(this);
              if(context){editHosts.set(this,context);context._elements.push(this)}
            }
          });
          function handleEditInput(target,inputType,text){
            const context=editHosts.get(target);
            if(!context||!inputType)return false;
            let a=Math.min(context._a,context._b),b=Math.max(context._a,context._b);
            if(inputType.startsWith('delete')){
              text='';
              if(a===b){
                if(inputType.endsWith('Backward'))a=Math.max(0,a-1);
                else b=Math.min(context.text.length,b+1);
              }
            }else if(!inputType.startsWith('insert'))return false;
            text=text??'';context.updateText(a,b,text);context.updateSelection(a+text.length,a+text.length);
            context.dispatchEvent(new TextUpdateEvent('textupdate',{updateRangeStart:a,updateRangeEnd:b,text,
              selectionStart:context.selectionStart,selectionEnd:context.selectionEnd}));
            return true;
          }
          const documentTransitions=new WeakMap(),viewStates=new WeakMap();
          class ViewTransition {
            constructor(){throw new TypeError('Illegal constructor')}
            skipTransition(){
              const state=viewStates.get(this);
              if(!state)throw new TypeError('Expected a ViewTransition');
              state.stop(new DOMException('Transition skipped','AbortError'));
            }
          }
          Object.defineProperty(Document.prototype,'activeViewTransition',{get(){return documentTransitions.get(this)??null}});
          Document.prototype.startViewTransition=function(options){
            const callback=typeof options==='function'?options:options?.update;
            if(callback!=null&&typeof callback!=='function')throw new TypeError('Expected update callback');
            const transition=Object.create(ViewTransition.prototype);
            transition.types=new Set(options?.types??[]);
            this.activeViewTransition?.skipTransition();
            const serial=this===doc?host.beginView():0;
            documentTransitions.set(this,transition);
            let ready,rejectReady,finish,frame=0,timeout=0,stopped=false;
            transition.ready=new Promise((resolve,reject)=>{ready=resolve;rejectReady=reject});
            const stop=error=>{
              if(stopped)return;
              stopped=true;
              if(error)rejectReady(error);
              if(frame)host.cancel(frame);
              if(timeout)host.clearInternalTask(timeout);
              if(serial>0)host.endView(serial);
              if(this.activeViewTransition===transition)documentTransitions.delete(this);
              finish?.();
            };
            viewStates.set(transition,{stop});
            const invalid=()=>stop(new DOMException('View capture unavailable or duplicate transition names','InvalidStateError'));
            if(serial>0){
              try{timeout=timer(host.internalTask,()=>stop(new DOMException('View update timed out','TimeoutError')),4000,[])}
              catch(error){stop(error)}
            }
            transition.updateCallbackDone=Promise.resolve().then(()=>callback?.());
            transition.finished=transition.updateCallbackDone.then(()=>{
              if(stopped)return;
              if(!serial){ready();stop();return}
              if(serial<0||!host.updateView(serial)){invalid();return}
              return new Promise(resolve=>{
                finish=resolve;
                const sample=()=>{
                  frame=0;
                  if(stopped)return;
                  const state=host.sampleView(serial);
                  if(state<0){invalid();return}
                  if(state>0)ready();
                  if(state===2){stop();return}
                  try{frame=host.request(sample)}catch(error){stop(error)}
                };
                try{frame=host.request(sample)}catch(error){stop(error)}
              });
            },error=>{stop(error);rejectReady(error);throw error});
            return transition;
          };
          Object.assign(globalThis,{ReportingObserver,EditContext,TextUpdateEvent,ViewTransition});
        """;
}
