using System.Diagnostics;
using Jaunt;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    internal Action<bool>? ObservePaint;
    private bool _paintContent;
}

internal sealed partial class PageScript
{
    private LayoutTree? _paintTree;
    private JsFunction? _paintReceiver;
    private bool _paintPending, _paintSeen;
    private double _firstPaint = -1, _firstContentfulPaint = -1;

    private void BindPaintTiming(JsEngine engine, LayoutTree tree, long origin)
    {
        engine.SetFunction<JsValue>("__page_watchPaint", callback =>
        {
            _paintReceiver = JsFunction.FromValue(engine, callback);
            _paintTree = tree;
            tree.ObservePaint = content =>
            {
                if (_paintSeen && !content) return;
                double now = Stopwatch.GetElapsedTime(origin).TotalMilliseconds;
                if (!_paintSeen) _firstPaint = now;
                _paintSeen = true;
                if (content)
                {
                    _firstContentfulPaint = now;
                    tree.ObservePaint = null;
                }
                // A draw callback must never call back into JS or re-enter layout.
                _paintPending = true;
                _requestFrame?.Invoke();
            };
        });
    }

    private void DeliverPaintTiming(JsEngine engine)
    {
        _paintPending = false;
        if (_paintReceiver == null) return;
        engine.Invoke(_paintReceiver, _firstPaint, _firstContentfulPaint);
        _firstPaint = _firstContentfulPaint = -1;
        Checkpoint(engine);
    }

    private void UnbindPaintTiming()
    {
        if (_paintTree != null) _paintTree.ObservePaint = null;
        _paintTree = null;
        _paintPending = false;
        _paintReceiver = null;
    }

    private const string TimingBindings = """
          // Keep insertion order internally. A named timestamp uses the last added
          // mark, while public entry lists sort by startTime and preserve ties.
          const timingLimit=4096;
          let timings=[];
          const reservedTimes=new Set(('navigationStart unloadEventStart unloadEventEnd redirectStart redirectEnd '+
            'fetchStart domainLookupStart domainLookupEnd connectStart connectEnd secureConnectionStart requestStart '+
            'responseStart responseEnd domLoading domInteractive domContentLoadedEventStart domContentLoadedEventEnd '+
            'domComplete loadEventStart loadEventEnd').split(' '));
          function timingReceiver(receiver){
            if(receiver!==pagePerformance)throw new TypeError('Illegal invocation');
          }
          function timestamp(value) {
            const n=+value;
            if(!Number.isFinite(n)||n<0)throw new TypeError('Invalid timestamp');
            return n;
          }
          function timeOf(value) {
            if(typeof value==='number')return timestamp(value);
            const name=semanticString(value);
            if(name==='navigationStart')return 0;
            for(let i=timings.length-1;i>=0;i--){
              const item=timings[i];
              if(item.entryType==='mark'&&item.name===name)return item.startTime;
            }
            throw new DOMException('Unknown performance mark: '+name,'SyntaxError');
          }
          class PerformancePaintTiming {
            constructor(){throw new TypeError('Illegal constructor')}
            get paintTime(){return this.startTime}
            get presentationTime(){return null}
            toJSON(){return {...this,paintTime:this.paintTime,presentationTime:this.presentationTime}}
          }
          host.watchPaint((first,content)=>{
            if(first>=0&&timings.length<timingLimit)recordTime('first-paint','paint',first,0);
            if(content>=0&&timings.length<timingLimit)recordTime('first-contentful-paint','paint',content,0);
          });
          function recordTime(name,entryType,startTime,duration,detail){
            if(timings.length>=timingLimit||name.length>4096)throw new RangeError('Performance entry limit exceeded');
            const entry=Object.freeze(entryType==='paint'?
              Object.assign(Object.create(PerformancePaintTiming.prototype),{name,entryType,startTime,duration}):
              {name,entryType,startTime,duration,detail:detail??null});
            timings.push(entry);
            for(const state of timingObservers){
              if(state.types.has(entryType))queueTimingEntry(state,entry);
            }
            return entry;
          }
          // Publish only the entry types for which this realm produces actual data.
          const timingTypes=Object.freeze(['mark','measure','paint']);
          const timingObservers=new Set(), timingStates=new WeakMap(), timingLists=new WeakMap();
          let timingDelivery=false;
          function queueTimingEntry(state,entry){
            if(!timingDelivery){
              timer(host.internalTask,deliverTimings,0,[]);
              timingDelivery=true;
            }
            if(state.entries.length<timingLimit)state.entries.push(entry);
            else state.dropped++;
          }
          function takeTimings(state){
            const entries=state.entries;
            state.entries=[];
            return entries;
          }
          function deliverTimings(){
            timingDelivery=false;
            for(const state of Array.from(timingObservers)){
              if(!state.entries.length)continue;
              const list=Object.create(PerformanceObserverEntryList.prototype);
              timingLists.set(list,takeTimings(state).sort((a,b)=>a.startTime-b.startTime));
              const droppedEntriesCount=state.dropped;
              state.dropped=0;
              try{state.callback.call(state.observer,list,state.observer,{droppedEntriesCount})}
              catch(error){host.report(error)}
            }
          }
          class PerformanceObserverEntryList {
            constructor(){throw new TypeError('Illegal constructor')}
            getEntries(){return timingLists.get(this).slice()}
            getEntriesByType(type){
              if(!arguments.length)throw new TypeError('Expected an entry type');
              type=semanticString(type);
              return timingLists.get(this).filter(entry=>entry.entryType===type);
            }
            getEntriesByName(name,type){
              if(!arguments.length)throw new TypeError('Expected an entry name');
              name=semanticString(name);
              if(type!==undefined)type=semanticString(type);
              return timingLists.get(this).filter(entry=>entry.name===name&&(type===undefined||entry.entryType===type));
            }
          }
          class PerformanceObserver {
            static get supportedEntryTypes(){return timingTypes}
            constructor(callback){
              if(typeof callback!=='function')throw new TypeError('Expected an observer callback');
              timingStates.set(this,{observer:this,callback,mode:null,types:new Set(),entries:[],dropped:0});
            }
            observe(options){
              const state=timingStates.get(this), {type,entryTypes,buffered}=options;
              if((type===undefined)===(entryTypes===undefined))throw new TypeError('Specify either type or entryTypes');
              const mode=type===undefined?'multiple':'single';
              if(state.mode!==null&&state.mode!==mode)
                throw new DOMException('Cannot change observation mode','InvalidModificationError');
              let types,bufferType;
              if(mode==='multiple'){
                if(entryTypes===null||typeof entryTypes!=='object')throw new TypeError('Expected a sequence of entry types');
                types=new Set();
                for(const value of entryTypes){
                  const name=semanticString(value);
                  if(timingTypes.includes(name))types.add(name);
                }
                if(!types.size)return;
              }else{
                const name=semanticString(type);
                if(!timingTypes.includes(name))return;
                types=new Set(state.types);
                types.add(name);
                if(buffered)bufferType=name;
              }
              if(!timingObservers.has(state)&&timingObservers.size>=256)throw new RangeError('Performance observer limit exceeded');
              if(bufferType)for(const entry of timings){
                if(entry.entryType===bufferType)queueTimingEntry(state,entry);
              }
              state.mode=mode;
              state.types=types;
              timingObservers.add(state);
            }
            disconnect(){
              const state=timingStates.get(this);
              timingObservers.delete(state);
              state.types.clear();state.entries=[];state.dropped=0;
            }
            takeRecords(){return takeTimings(timingStates.get(this))}
          }
          function timingList(receiver,name,type){
            timingReceiver(receiver);
            return timings.filter(t=>(name===undefined||name===t.name)&&(type===undefined||type===t.entryType))
              .sort((a,b)=>a.startTime-b.startTime);
          }
          function clearTime(receiver,name,type){
            timingReceiver(receiver);
            if(name!==undefined)name=semanticString(name);
            timings=timings.filter(t=>t.entryType!==type||name!==undefined&&t.name!==name);
          }
          class Performance extends EventTarget {
            get timeOrigin(){timingReceiver(this);return performanceOrigin}
            get navigationStart(){timingReceiver(this);return performanceOrigin}
            get timing(){timingReceiver(this);return pageTiming}
            get navigation(){timingReceiver(this);return pageNavigation}
            now(){timingReceiver(this);return host.elapsed()}
            mark(name,options={}){
              timingReceiver(this);
              if(!arguments.length||options!=null&&typeof options!=='object')throw new TypeError('Invalid mark');
              name=semanticString(name);
              if(reservedTimes.has(name))throw new DOMException('Reserved timing name','SyntaxError');
              const t=options?.startTime;
              return recordTime(name,'mark',t===undefined?host.elapsed():timestamp(t),0,options?.detail);
            }
            measure(name,start,end){
              timingReceiver(this);
              if(!arguments.length)throw new TypeError('Missing measure name');
              name=semanticString(name);
              let duration,detail;
              if(start!==null&&typeof start==='object'){
                if(end!==undefined)throw new TypeError('Unexpected end mark');
                ({start,end,duration,detail}=start);
                if(duration!==undefined){
                  if((start===undefined)===(end===undefined))throw new TypeError('Expected one endpoint');
                  duration=timestamp(duration);
                }
              }
              let a=start===undefined?0:timeOf(start), b=end===undefined?host.elapsed():timeOf(end);
              if(duration!==undefined){
                if(start===undefined)a=b-duration;
                else b=a+duration;
              }
              return recordTime(name,'measure',a,b-a,detail);
            }
            getEntries(){return timingList(this)}
            getEntriesByName(name,type){return timingList(this,semanticString(name),type)}
            getEntriesByType(type){return timingList(this,undefined,semanticString(type))}
            clearMarks(name){clearTime(this,name,'mark')}
            clearMeasures(name){clearTime(this,name,'measure')}
          }
          const performanceOrigin=Date.now()-host.elapsed();
          const pageTiming=Object.freeze({
            navigationStart:performanceOrigin,fetchStart:performanceOrigin,
            unloadEventStart:0,unloadEventEnd:0,redirectStart:0,redirectEnd:0,
            domainLookupStart:0,domainLookupEnd:0,connectStart:0,connectEnd:0,secureConnectionStart:0,
            requestStart:0,responseStart:0,responseEnd:0,domLoading:0,domInteractive:0,
            domContentLoadedEventStart:0,domContentLoadedEventEnd:0,domComplete:0,loadEventStart:0,loadEventEnd:0
          });
          const pageNavigation=Object.freeze({type:0,redirectCount:0});
          const pagePerformance=new Performance();
          Object.assign(globalThis,{Performance,PerformancePaintTiming,PerformanceObserver,PerformanceObserverEntryList,performance:pagePerformance});
        """;
}
