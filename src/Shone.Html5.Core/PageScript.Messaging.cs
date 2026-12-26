namespace Shone.Html5;

internal sealed partial class PageScript
{
    private const string MessagingBindings = """
          class MessageEvent extends Event {
            constructor(type,init={}){
              super(type,init);
              this.data=init.data===undefined?null:init.data;
              this.origin=String(init.origin??'');this.lastEventId=String(init.lastEventId??'');
              this.source=init.source??null;this.ports=Object.freeze(Array.from(init.ports??[]));
            }
          }
          const cloneError=()=>new DOMException('Value cannot be cloned','DataCloneError');
          const transferBuffer=ArrayBuffer.prototype.transfer;
          function clonePacket(input,transfers=[]){
            const buffers=new Set(),seen=new Map();
            let size=0,steps=0;
            function charge(bytes){
              size+=bytes;
              if(size>8388608||++steps>65536)throw new RangeError('Message exceeds page budget');
            }
            for(const item of transfers){
              if(!(item instanceof ArrayBuffer)||item.detached||buffers.has(item)||buffers.size>=256)throw cloneError();
              buffers.add(item);
            }
            function visit(value,depth){
              if(depth>96)throw cloneError();
              charge(16);
              if(typeof value==='function'||typeof value==='symbol')throw cloneError();
              if(typeof value==='string')charge(value.length*2);
              if(value===null||typeof value!=='object')return value;
              if(seen.has(value))return seen.get(value);
              if(value===globalThis||value instanceof EventTarget||value instanceof Promise||
                 value instanceof WeakMap||value instanceof WeakSet||value instanceof Event)throw cloneError();
              let result;
              if(value instanceof Date)result=new Date(value.getTime());
              else if(value instanceof RegExp)result=new RegExp(value.source,value.flags);
              else if(value instanceof ArrayBuffer){
                if(value.detached)throw cloneError();
                charge(value.byteLength);result=value.slice(0);
              }else if(ArrayBuffer.isView(value)){
                const buffer=visit(value.buffer,depth+1);
                if(value instanceof DataView)result=new DataView(buffer,value.byteOffset,value.byteLength);
                else{
              const type=[...integerViews,Float32Array,Float64Array].find(t=>typeof t==='function'&&value instanceof t);
                  if(!type)throw cloneError();
                  result=new type(buffer,value.byteOffset,value.length);
                }
              }else if(blobData.has(value)){
                const data=asBlob(value),file=fileMetadata.get(value);
                charge(data.size);
                if(file){
                  charge((file.name.length+(file.relativePath?.length??0))*2);
                  result=new File([value],file.name,{type:data.type,lastModified:file.lastModified});
                  fileMetadata.get(result).relativePath=file.relativePath;
                }else result=new Blob([value],{type:data.type});
              }else if(value instanceof Map){
                result=new Map();seen.set(value,result);
                for(const [key,entry] of value)result.set(visit(key,depth+1),visit(entry,depth+1));
              }else if(value instanceof Set){
                result=new Set();seen.set(value,result);
                for(const entry of value)result.add(visit(entry,depth+1));
              }else{
                if(Array.isArray(value)&&value.length>1048576)throw cloneError();
                result=Array.isArray(value)?new Array(value.length):{};
                seen.set(value,result);
                for(const key of Object.keys(value)){
                  charge(key.length*2);
                  Object.defineProperty(result,key,{value:visit(value[key],depth+1),enumerable:true,configurable:true,writable:true});
                }
              }
              seen.set(value,result);return result;
            }
            const value=visit(input,0);
            for(const buffer of buffers)if(buffer.detached)throw cloneError();
            for(const buffer of buffers)transferBuffer.call(buffer,0);
            return {value,size};
          }
          function structuredClone(value,options={}){
            if(!arguments.length)throw new TypeError('Missing value');
            return clonePacket(value,options?.transfer).value;
          }
          let queuedBytes=0,queuedCount=0;
          function reserveMessage(size){
            if(queuedCount>=1024||queuedBytes+size>16777216)throw new DOMException('Message queue full','QuotaExceededError');
            queuedCount++;queuedBytes+=size;
          }
          function releaseMessage(size){queuedCount--;queuedBytes-=size}
          function postTask(size,deliver){
            reserveMessage(size);
            try{timer(host.internalTask,()=>{releaseMessage(size);deliver()},0,[])}
            catch(error){releaseMessage(size);throw error}
          }
          function windowMessage(target,data,origin,transfer,valid){
            if(origin&&typeof origin==='object'){transfer=origin.transfer;origin=origin.targetOrigin}
            const expected=origin===undefined?'/':String(origin);
            const sender=host.environment('origin');
            let match=expected==='*'||expected==='/';
            if(!match){
              const parsed=URL.parse(expected);
              if(!parsed)throw new DOMException('Invalid target origin','SyntaxError');
              match=parsed.origin===sender;
            }
            const packet=clonePacket(data,transfer);
            if(match)postTask(packet.size,()=>{
              if(valid()&&(expected==='*'||sender===host.environment('origin')))
                target.dispatchEvent(new MessageEvent('message',{data:packet.value,origin:sender,source:globalThis}));
            });
          }
          const portStates=new WeakMap();
          const messageHandler=Object.getOwnPropertyDescriptor(EventTarget.prototype,'onmessage');
          function queuePort(port){
            const state=portStates.get(port);
            if(!state.active||state.pending||!state.queue.length)return;
            state.pending=true;
            try{
              state.task=timer(host.internalTask,()=>{
                state.task=0;state.pending=false;
                if(!state.active)return;
                const packet=state.queue.shift();
                releaseMessage(packet.size);
                try{port.dispatchEvent(new MessageEvent('message',{data:packet.value}))}
                finally{queuePort(port)}
              },0,[]);
            }catch(error){state.pending=false;throw error}
          }
          class MessagePort extends EventTarget {
            constructor(){super();throw new TypeError('Illegal constructor')}
            get onmessage(){return messageHandler.get.call(this)}
            set onmessage(value){messageHandler.set.call(this,value);if(typeof value==='function')this.start()}
            start(){
              const state=portStates.get(this);
              if(!state.closed){state.active=true;queuePort(this)}
            }
            close(){
              const state=portStates.get(this);
              state.closed=true;state.active=false;
              if(state.pending){
                host.clearInternalTask(state.task);
                state.task=0;state.pending=false;
              }
              if(state.peer)portStates.get(state.peer).peer=null;
              state.peer=null;
              for(const item of state.queue)releaseMessage(item.size);
              state.queue.length=0;
            }
            postMessage(data,options){
              const packet=clonePacket(data,Array.isArray(options)?options:options?.transfer);
              const peer=portStates.get(this).peer;
              if(!peer)return;
              const queue=portStates.get(peer).queue;
              reserveMessage(packet.size);queue.push(packet);
              try{queuePort(peer)}catch(error){queue.pop();releaseMessage(packet.size);throw error}
            }
          }
          class MessageChannel {
            constructor(){
              const a=Object.create(MessagePort.prototype),b=Object.create(MessagePort.prototype);
              portStates.set(a,{peer:b,queue:[]});portStates.set(b,{peer:a,queue:[]});
              Object.defineProperties(this,{port1:{value:a},port2:{value:b}});
            }
          }
          Object.assign(globalThis,{MessageChannel,MessagePort,MessageEvent,structuredClone,
            postMessage(data,origin,transfer){windowMessage(globalThis,data,origin,transfer,()=>true)}});
        """;
}
