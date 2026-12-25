namespace Shone.Html5;

internal sealed partial class PageScript
{
    private const string TimingBindings = """
          // Keep insertion order internally. A named timestamp uses the last added
          // mark, while public entry lists sort by startTime and preserve ties.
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
          function recordTime(name,entryType,startTime,duration,detail){
            if(timings.length>=4096||name.length>4096)throw new RangeError('Performance entry limit exceeded');
            const entry=Object.freeze({name,entryType,startTime,duration,detail:detail??null});
            timings.push(entry);return entry;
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
          Object.assign(globalThis,{Performance,performance:pagePerformance});
        """;
}
