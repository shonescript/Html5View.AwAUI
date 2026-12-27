namespace Shone.Html5;

public sealed partial class PageScript
{
    private const string InputEventBindings = """
          class ErrorEvent extends Event {
            constructor(type,init={}) {
              super(type,init);
              Object.defineProperties(this,{
                message:{value:semanticString(init.message??'')},filename:{value:semanticString(init.filename??'')},
                lineno:{value:init.lineno>>>0},colno:{value:init.colno>>>0},error:{value:init.error??null}
              });
            }
          }
          for(const [name,value] of Object.entries({NONE:0,CAPTURING_PHASE:1,AT_TARGET:2,BUBBLING_PHASE:3})){
            Object.defineProperty(Event,name,{value,enumerable:true});
            Object.defineProperty(Event.prototype,name,{value,enumerable:true});
          }
          class UIEvent extends Event {
            constructor(type,init={}){super(type,init);this.view=init.view??null;this.detail=init.detail|0}
          }
          class FocusEvent extends UIEvent {
            constructor(type,init={}){super(type,init);this.relatedTarget=init.relatedTarget??null}
          }
          class KeyboardEvent extends UIEvent {
            constructor(type,init={}){
              super(type,init);this.key=String(init.key??'');this.code=String(init.code??'');this.location=init.location>>>0;
              for(const k of ['repeat','isComposing','altKey','ctrlKey','shiftKey','metaKey'])this[k]=!!init[k];
            }
            getModifierState(key){return MouseEvent.prototype.getModifierState.call(this,key)}
          }
          class CompositionEvent extends UIEvent {
            constructor(type,init={}){super(type,init);this.data=String(init.data??'')}
          }
          class InputEvent extends UIEvent {
            constructor(type,init={}){
              super(type,init);this.inputType=String(init.inputType??'');this.data=init.data==null?null:String(init.data);
              this.isComposing=!!init.isComposing;this.dataTransfer=init.dataTransfer??null;
            }
          }
          class MouseEvent extends UIEvent {
            constructor(type,init={}) {
              super(type,init);
              this.view=init.view??null;this.relatedTarget=init.relatedTarget??null;
              this.detail=init.detail|0;
              for(const key of ['clientX','clientY','screenX','screenY'])this[key]=Number(init[key]??0);
              for(const key of ['altKey','ctrlKey','shiftKey','metaKey'])this[key]=!!init[key];
              this.button=init.button<<16>>16;this.buttons=init.buttons&65535;
            }
            get pageX(){return this.clientX+host.scrollX()}
            get pageY(){return this.clientY+host.scrollY()}
            get offsetX(){return this.clientX-(this.target instanceof Element?this.target.getBoundingClientRect().left:0)}
            get offsetY(){return this.clientY-(this.target instanceof Element?this.target.getBoundingClientRect().top:0)}
            get x(){return this.clientX}
            get y(){return this.clientY}
            getModifierState(key){
              switch(String(key)){
                case 'Alt':return this.altKey;
                case 'Control':return this.ctrlKey;
                case 'Shift':return this.shiftKey;
                case 'Meta':return this.metaKey;
                default:return false;
              }
            }
            initMouseEvent(type,bubbles,cancelable,view,detail,screenX,screenY,clientX,clientY,
              ctrlKey,altKey,shiftKey,metaKey,button,relatedTarget){
              if(this._path)return;
              Object.assign(this,new MouseEvent(type,{bubbles,cancelable,view,detail,screenX,screenY,
                clientX,clientY,ctrlKey,altKey,shiftKey,metaKey,button,relatedTarget}));
              // Object.assign cannot reset the target and cancellation state held in eventStates.
              super.initEvent(this.type,this.bubbles,this.cancelable);
            }
          }
          class WheelEvent extends MouseEvent {
            constructor(type,init={}){
              super(type,init);this.deltaMode=init.deltaMode>>>0;
              for(const k of ['deltaX','deltaY','deltaZ'])this[k]=Number(init[k]??0);
            }
          }
          for(const [key,value] of Object.entries({DOM_DELTA_PIXEL:0,DOM_DELTA_LINE:1,DOM_DELTA_PAGE:2})){
            Object.defineProperty(WheelEvent,key,{value});
            Object.defineProperty(WheelEvent.prototype,key,{value});
          }
          class PointerEvent extends MouseEvent {
            constructor(type,init={}){
              super(type,init);this.pointerId=init.pointerId|0;this.pointerType=String(init.pointerType??'');
              this.isPrimary=!!init.isPrimary;this.pressure=Number(init.pressure??0);
              this.width=Number(init.width??1);this.height=Number(init.height??1);
            }
          }
          Document.prototype.createEvent=function(name){
            switch(semanticString(name).toLowerCase()){
              case 'uievents':case 'uievent':return new UIEvent('');
              case 'keyboardevent':return new KeyboardEvent('');
              case 'focusevent':return new FocusEvent('');
              case 'customevent':return new CustomEvent('');
              case 'errorevent':return new ErrorEvent('');
              case 'messageevent':return new MessageEvent('');
              case 'mouseevent':case 'mouseevents':return new MouseEvent('');
              case 'event':case 'events':case 'htmlevents':return new Event('');
              default:throw new DOMException('Unsupported event interface','NotSupportedError');
            }
          };
          Object.assign(globalThis,{ErrorEvent,MouseEvent,UIEvent,FocusEvent,KeyboardEvent,CompositionEvent,InputEvent,WheelEvent,PointerEvent});
        """;
}
