namespace Shone.Html5;

internal sealed partial class PageScript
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
          class MouseEvent extends Event {
            constructor(type,init={}) {
              super(type,init);
              this.view=init.view??null;this.relatedTarget=init.relatedTarget??null;
              this.detail=init.detail|0;
              for(const key of ['clientX','clientY','screenX','screenY'])this[key]=Number(init[key]??0);
              for(const key of ['altKey','ctrlKey','shiftKey','metaKey'])this[key]=!!init[key];
              this.button=init.button<<16>>16;this.buttons=init.buttons&65535;
            }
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
              trustedEvents.delete(this);
            }
          }
          Document.prototype.createEvent=function(name){
            switch(semanticString(name).toLowerCase()){
              case 'mouseevent':case 'mouseevents':return new MouseEvent('');
              case 'event':case 'events':case 'htmlevents':return new Event('');
              default:throw new DOMException('Unsupported event interface','NotSupportedError');
            }
          };
          Object.assign(globalThis,{ErrorEvent,MouseEvent});
        """;
}
