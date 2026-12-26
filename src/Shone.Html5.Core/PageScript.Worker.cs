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
            // No registration backend. Keep 'serviceWorker' out of capability
            // checks, but allow legacy callers to read the empty controller
            // and registration state without testing for the API first.
            class ServiceWorkerContainer extends EventTarget {
              constructor(){throw new TypeError('Illegal constructor')}
              get controller(){return null}
              get ready(){return pendingRegistration}
              async getRegistration(){return undefined}
              async getRegistrations(){return []}
              startMessages(){}
              get [Symbol.toStringTag](){return 'ServiceWorkerContainer'}
            }
            const pendingRegistration=new Promise(()=>{});
            installTargetHandler(ServiceWorkerContainer.prototype,'controllerchange');
            const container=Object.create(ServiceWorkerContainer.prototype);
            Object.defineProperty(globalThis,'navigator',{configurable:true,value:new Proxy(navigator,{
              get(target,key,receiver){
                if(key==='serviceWorker'&&!(key in target))return container;
                return Reflect.get(target,key,receiver);
              }
            })});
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
              // Serialization and transfer happen synchronously even if
              // startup later fails and the message cannot be delivered.
              clonePacket(data,Array.isArray(options)?options:options?.transfer);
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
