namespace Shone.Html5;

internal sealed partial class PageScript
{
    private const string WorkerBindings = """
          // Non-DOM handlers share normal listener quotas and removal rules.
          function installTargetHandler(proto,type){
            Object.defineProperty(proto,'on'+type,{
              configurable:true,enumerable:true,
              get(){return listeners.get(this)?.find(r=>r.type===type&&r.handler)?.callback??null},
              set(callback){
                const list=listeners.get(this),r=list?.find(r=>r.type===type&&r.handler);
                if(typeof callback!=='function')drop(list,r);
                else if(r)r.callback=callback;
                else add(this,callback,type,false,false,true);
              }
            });
          }
          // A worker must never execute against Window. This single-realm
          // host reports a startup error without fetching worker resources.
          const workerTasks=new WeakMap();
          if(host.environment('secure')==='true'){
            // This host has no persistent worker registrations. A secure
            // page can query its actual controller and select a fallback.
            class ServiceWorkerContainer extends EventTarget {
              constructor(){throw new TypeError('Illegal constructor')}
              get controller(){return null}
              get ready(){return pendingRegistration}
              async getRegistration(){return undefined}
              async getRegistrations(){return []}
              async register(){
                throw new DOMException('Service worker registration is unavailable','NotSupportedError');
              }
              startMessages(){}
              get [Symbol.toStringTag](){return 'ServiceWorkerContainer'}
            }
            const pendingRegistration=new Promise(()=>{});
            installTargetHandler(ServiceWorkerContainer.prototype,'controllerchange');
            const container=Object.create(ServiceWorkerContainer.prototype);
            Object.defineProperty(globalThis,'ServiceWorkerContainer',{value:ServiceWorkerContainer,configurable:true,writable:true});
            Object.defineProperty(navigator,'serviceWorker',{get:()=>container,configurable:true,enumerable:true});
          }
          let startingWorkers=0;
          class Worker extends EventTarget {
            constructor(scriptURL,options={}){
              super();
              if(!arguments.length)throw new TypeError('Expected worker URL');
              const filename=semanticString(scriptURL),type=semanticString(options?.type??'classic');
              if(type!=='classic'&&type!=='module')throw new TypeError('Invalid worker type');
              if(!filename.trim())throw new DOMException('Invalid worker URL','SyntaxError');
              if(filename.length>8192||startingWorkers>=32)throw new DOMException('Worker limit exceeded','QuotaExceededError');
              const task=timer(host.internalTask,()=>{
                workerTasks.delete(this);
                startingWorkers--;
                const error=new DOMException('Dedicated workers are unavailable in this host','NotSupportedError');
                this.dispatchEvent(new ErrorEvent('error',{message:error.message,filename,error,cancelable:true}));
              },0,[]);
              startingWorkers++;
              workerTasks.set(this,task);
            }
            postMessage(data,options){
              if(!arguments.length)throw new TypeError('Expected message');
              if(!workerTasks.has(this))return;
              const transfer=Array.isArray(options)?options:options?.transfer;
              if(transfer?.length)throw new DOMException('Worker transfer unavailable','NotSupportedError');
              clonePacket(data);
            }
            terminate(){
              const task=workerTasks.get(this);
              if(!task)return;
              host.clearInternalTask(task);
              workerTasks.delete(this);
              startingWorkers--;
            }
            get [Symbol.toStringTag](){return 'Worker'}
          }
          installTargetHandler(Worker.prototype,'messageerror');
          Object.assign(globalThis,{Worker});
        """;
}
