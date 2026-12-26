using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    private static readonly TimeSpan TaskSlice = TimeSpan.FromMilliseconds(8);

    private int ScheduleTimer(JsValue callback, int delay, bool repeat, bool internalTask = false, int priority = 0)
    {
        if (!callback.IsFunction) throw new ArgumentException("Expected a timer callback.");
        double? previous = _tasks.NextDue;
        int handle = _tasks.Schedule(_now, delay, repeat, JsFunction.FromValue(_engine!, callback), internalTask, priority);
        if (previous != _tasks.NextDue) RequestTaskWake();
        return handle;
    }

    private void ClearTimer(int handle, bool internalTask = false)
    {
        double? previous = _tasks.NextDue;
        if (_tasks.Cancel(handle, internalTask) && previous != _tasks.NextDue) RequestTaskWake();
    }

    // Queue a Jaunt job, not a second host microtask loop. Ignore the callback's return
    // value (especially thenables) and report thrown errors like event listener errors.
    private const string TimerBindings = """
          // Keep species lookup on a private receiver even when a site replaces
          // Promise.resolve, Promise.prototype.then or Promise[Symbol.species].
          const queueRoot = Promise.resolve();
          Object.defineProperty(queueRoot, 'constructor', {value:undefined});
          const enqueue = Promise.prototype.then.bind(queueRoot);
          // String handlers run as global code at firing time, under the same
          // Jaunt execution limits as callbacks. Never expose the binding scope.
          const evaluateTimerSource=globalThis.eval;
          function timer(schedule, callback, delay, args) {
            if (typeof callback !== 'function') {
              const source=semanticString(callback);
              callback=()=>{evaluateTimerSource(source)};
            }
            const handle = schedule(args.length ? callback.bind(globalThis,...args) : callback, delay | 0);
            if (handle < 0) throw new TypeError('Configured timer quota exhausted');
            if (!handle) throw new RangeError('Page timer queue limit exceeded');
            return handle;
          }
          Object.assign(globalThis, {
            queueMicrotask(callback) {
              if (typeof callback !== 'function') throw new TypeError('Expected a microtask callback');
              enqueue(() => { try { callback(); } catch (error) { host.reportJob(error); } });
            },
            setTimeout(callback, delay, ...args) {
              if(!arguments.length)throw new TypeError('Missing timer handler');
              return timer(host.timeout, callback, delay, args);
            },
            clearTimeout(handle) { host.clearTimer(handle | 0); },
            setInterval(callback, delay, ...args) {
              if(!arguments.length)throw new TypeError('Missing timer handler');
              return timer(host.interval, callback, delay, args);
            },
            clearInterval(handle) { host.clearTimer(handle | 0); }
          });

          let idleHandle=0;
          const idleCallbacks=new Map();
          function idleDeadline(didTimeout,start){
            return Object.freeze({didTimeout,timeRemaining:()=>Math.max(0,8-(host.elapsed()-start))});
          }
          function invokeIdle(handle,didTimeout){
            const task=idleCallbacks.get(handle);
            if(!task)return;
            idleCallbacks.delete(handle);
            if(task.timeoutHandle)host.clearInternalTask(task.timeoutHandle);
            try{task.callback(idleDeadline(didTimeout,host.elapsed()))}catch(error){host.report(error)}
          }
          Object.assign(globalThis,{
            requestIdleCallback(callback,options={}){
              if(typeof callback!=='function')throw new TypeError('Expected an idle callback');
              const timeout=options?.timeout===undefined?0:Number(options.timeout);
              if(!Number.isFinite(timeout)||timeout<0||timeout>2147483647)throw new RangeError('Invalid idle callback timeout');
              do{idleHandle=idleHandle>=2147483647?1:idleHandle+1}while(idleCallbacks.has(idleHandle));
              const handle=idleHandle;
              const task={callback,timeoutHandle:0};
              idleCallbacks.set(handle,task);
              task.idleHandle=host.internalTask(()=>invokeIdle(handle,false),0);
              if(!task.idleHandle){idleCallbacks.delete(handle);throw new RangeError('Page task queue limit exceeded')}
              if(timeout>0){
                task.timeoutHandle=host.internalTask(()=>invokeIdle(handle,true),timeout|0);
                if(!task.timeoutHandle){host.clearInternalTask(task.idleHandle);idleCallbacks.delete(handle);throw new RangeError('Page task queue limit exceeded')}
              }
              return handle;
            },
            cancelIdleCallback(handle){
              const id=Number(handle)|0,task=idleCallbacks.get(id);
              if(!task)return;
              idleCallbacks.delete(id);
              host.clearInternalTask(task.idleHandle);
              if(task.timeoutHandle)host.clearInternalTask(task.timeoutHandle);
            }
          });

          const scheduler={
            postTask(callback,options={}){
              if(typeof callback!=='function')return Promise.reject(new TypeError('Expected a task callback'));
              const signal=options?.signal,state=signal==null?null:signals.get(signal);
              if(signal!=null&&!state)throw new TypeError('Expected AbortSignal');
              if(state?.aborted)return Promise.reject(state.reason);
              const delay=options?.delay===undefined?0:Number(options.delay);
              if(!Number.isFinite(delay)||delay<0||delay>2147483647)throw new RangeError('Invalid task delay');
              const priorities={'background':0,'user-visible':1,'user-blocking':2};
              const priority=options?.priority??'user-visible';
              if(!Object.prototype.hasOwnProperty.call(priorities,priority))throw new TypeError('Invalid task priority');
              return new Promise((resolve,reject)=>{
                let handle=0,settled=false;
                const cleanup=()=>state?.actions.delete(abort);
                const finish=(fn,value)=>{if(settled)return;settled=true;cleanup();fn(value)};
                const abort=()=>{if(handle)host.clearInternalTask(handle);finish(reject,state.reason)};
                if(state)state.actions.add(abort);
                handle=host.schedulerTask(()=>{
                  if(settled)return;
                  cleanup();
                  try{const result=callback();finish(resolve,result)}catch(error){finish(reject,error)}
                },delay|0,priorities[priority]);
                if(!handle){finish(reject,new RangeError('Page task queue limit exceeded'));return}
                if(state?.aborted)abort();
              });
            },
            yield(){return scheduler.postTask(()=>undefined)}
          };
          Object.defineProperty(globalThis,'scheduler',{value:scheduler,configurable:true});
        """;

    private void RequestTaskWake() => _requestTask?.Invoke(_tasks.NextDue);
}
