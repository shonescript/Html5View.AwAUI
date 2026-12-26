namespace Shone.Html5;

internal sealed partial class PageScript
{
    private readonly Queue<(string Old, string New, bool Traverse)> _hashChanges = [];
    private int _fragmentTarget = -1;

    internal void QueueFragmentReveal(int id)
    {
        _fragmentTarget = id;
        if (id > 0) _requestFrame?.Invoke();
    }

    internal void QueueHashChange(string oldHash, string newHash, bool traverse = false)
    {
        if (oldHash == newHash && !traverse) return;
        if (_hashChanges.Count >= 128)
        {
            var first = _hashChanges.Peek();
            _hashChanges.Clear();
            oldHash = first.Old;
        }
        _hashChanges.Enqueue((oldHash, newHash, traverse));
        if (_hashChanges.Count == 1) _requestFrame?.Invoke();
    }

    private void DeliverHashChange(Jaunt.JsEngine engine)
    {
        if (_fragmentTarget > 0)
        {
            int target = _fragmentTarget;
            _fragmentTarget = -1;
            DispatchEvent(engine, "@reveal", target);
        }
        if (_hashChanges.Count == 0) return;
        int count = _hashChanges.Count;
        try
        {
            while (count-- > 0 && _hashChanges.TryDequeue(out var pair))
            {
                (_hashOld, _hashNew) = (pair.Old, pair.New);
                if (pair.Traverse) DispatchEvent(engine, "popstate", -1);
                if (!Fragment(pair.Old).SequenceEqual(Fragment(pair.New))) DispatchEvent(engine, "hashchange", -1);
            }
        }
        finally { _hashOld = _hashNew = ""; }

        static ReadOnlySpan<char> Fragment(string url)
        {
            int i = url.IndexOf('#');
            return i >= 0 ? url.AsSpan(i) : default;
        }
    }

    private const string NavigationBindings = """
          function revealMatchedNode(target,options){
            const block=String(options===false?'end':options?.block??'start');
            const inline=String(options?.inline??'nearest');
            const behavior=String(options?.behavior??'auto');
            const container=String(options?.container??'all');
            const alignment=['start','end','center','nearest'];
            if(!alignment.includes(block)||!alignment.includes(inline)||!['auto','smooth','instant'].includes(behavior)||
                !['all','nearest'].includes(container))throw new TypeError('Invalid scroll options');
            const hidden=[];
            for(let el=target;el;el=el.parentElement){
              if(el.getAttribute('hidden')?.toLowerCase()==='until-found')hidden.push(el);
              if(el!==target&&el.localName==='details'&&!el.open&&!el.querySelector('summary')?.contains(target))hidden.push(el);
            }
            for(const el of hidden){
              if(!el.contains(target))return;
              if(el.getAttribute('hidden')?.toLowerCase()==='until-found'){
                el.dispatchEvent(new Event('beforematch',{bubbles:true}));
                if(!el.contains(target)||el.getAttribute('hidden')?.toLowerCase()!=='until-found')return;
                el.removeAttribute('hidden');
              }else if(el.localName==='details')el.open=true;
            }
            if(!target.isConnected)return;
            const offsets=host.reveal(idOf(target),block,inline,container==='nearest');
            for(let i=0;i<offsets.length;i+=3){
              const port=node(offsets[i]);
              if(port instanceof Element)moveViewport({left:offsets[i+1],top:offsets[i+2],behavior},0,false,port);
            }
          }
          function applyAutofocus(){
            if(host.active()>0||host.locationHash())return;
            for(const el of doc.querySelectorAll('[autofocus]')){
              if(typeof el.focus!=='function'||el.closest('[inert],[hidden],dialog:not([open])'))continue;
              focusElement(el);
              if(host.active()>0)break;
            }
          }
          class HashChangeEvent extends Event {
            constructor(type,options={}){
              super(type,options);
              this.oldURL=semanticString(options.oldURL??'');
              this.newURL=semanticString(options.newURL??'');
            }
          }
          class DOMStringList {
            constructor(){throw new TypeError('Illegal constructor')}
            item(index){const i=index>>>0;return i<this.length?this[i]:null}
            contains(value){return Array.prototype.includes.call(this,semanticString(value))}
            [Symbol.iterator](){return Array.prototype.values.call(this)}
            get [Symbol.toStringTag](){return 'DOMStringList'}
          }
          const ancestorOrigins=Object.create(DOMStringList.prototype);
          {
            const raw=host.environment('ancestor-origins'),origins=raw?raw.split('\n'):[];
            Object.defineProperty(ancestorOrigins,'length',{value:origins.length});
            for(let i=0;i<origins.length;i++)Object.defineProperty(ancestorOrigins,i,{value:origins[i],enumerable:true});
          }
          class Location {
            get ancestorOrigins(){return ancestorOrigins}
            get href(){return host.environment('href')}
            get origin(){return host.environment('origin')}
            get hostname(){return host.environment('domain')}
            get host(){return URL.parse(this.href)?.host??''}
            get protocol(){return URL.parse(this.href)?.protocol??'about:'}
            get port(){return URL.parse(this.href)?.port??''}
            get pathname(){return URL.parse(this.href)?.pathname??'blank'}
            get search(){return URL.parse(this.href)?.search??''}
            set href(value){this.assign(value)}
            assign(value){
              const url=semanticString(value);
              if(url.startsWith('#'))this.hash=url;
              else host.navigate(url,'GET','',false);
            }
            replace(value){host.navigate(semanticString(value),'GET','',true)}
            reload(){host.navigate(this.href.split('#')[0],'GET','',true)}
            get hash() { return host.locationHash(); }
            set hash(value) { host.navigateFragment(semanticString(value)); }
            toString() { return this.href; }
          }
          class PopStateEvent extends Event {
            constructor(type,options={}){super(type,options);this.state=options.state??null}
          }
          const historyStates=new Map(),historyKeys=new Map();
          function historyIndex(){return +host.environment('history-index')}
          function historyKey(){return host.environment('history-key')}
          function historyValue(key){return historyStates.get(key)?.value??null}
          function historyEntryAt(index){
            const raw=host.environment('history-entry:'+index);
            if(!raw)return null;
            const space=raw.indexOf(' '),key=raw.slice(0,space);
            let entry=historyKeys.get(key);
            if(!entry){
              if(historyKeys.size>=256)historyKeys.delete(historyKeys.keys().next().value);
              entry=new NavigationHistoryEntry();historyKeys.set(key,entry);
            }
            return Object.assign(entry,{index,key,id:key,url:raw.slice(space+1),sameDocument:true});
          }
          function writeState(data,url,replace){
            const packet=clonePacket(data),from=historyEntryAt(historyIndex());
            let size=packet.size;
            for(const [key,entry] of historyStates)if(!replace||key!==from?.key)size+=entry.size;
            if(size>8388608)throw new DOMException('History state quota exceeded','QuotaExceededError');
            if(!host.writeHistory(url==null?'':semanticString(url),replace))
              throw new DOMException('Cannot rewrite document URL','SecurityError');
            historyStates.set(historyKey(),packet);
            if(historyStates.size>128){
              const keys=new Set(pageNavigationApi.entries().map(entry=>entry.key));
              for(const key of historyStates.keys())if(!keys.has(key))historyStates.delete(key);
            }
            notifyEntryChange(from,replace?'replace':'push');
          }
          class History {
            get length() { return host.historyLength(); }
            get state(){return historyValue(historyKey())}
            back() { host.historyBack(); }
            forward() { host.historyForward(); }
            go(delta=0) {
              delta=Number(delta);
              if(!Number.isInteger(delta)||Math.abs(delta)>128)return;
              if(delta===0)currentLocation.reload();else host.traverseHistory(delta);
            }
            pushState(data,unused,url){writeState(data,url,false)}
            replaceState(data,unused,url){writeState(data,url,true)}
          }
          class NavigationHistoryEntry extends EventTarget {
            getState(){return structuredClone(historyValue(this.key))}
          }
          let previousEntry=null;
          function notifyEntryChange(from,navigationType){
            previousEntry=pageNavigationApi.currentEntry;
            pageNavigationApi.dispatchEvent(Object.assign(new Event('currententrychange'),{from,navigationType}));
          }
          function navigationTraversal(){notifyEntryChange(previousEntry,'traverse')}
          class Navigation extends EventTarget {
            get currentEntry(){return historyEntryAt(historyIndex())}
            entries(){
              const result=[];
              for(let i=0;i<host.historyLength();i++){
                const entry=historyEntryAt(i);if(entry)result.push(entry);
              }
              return result;
            }
            get canGoBack(){return historyIndex()>0}
            get canGoForward(){return historyIndex()+1<host.historyLength()}
            updateCurrentEntry(options){writeState(options.state,null,true)}
            _perform(action){
              const committed=Promise.resolve().then(()=>{action();return this.currentEntry});
              const finished=committed.then(entry=>{this.dispatchEvent(new Event('navigatesuccess'));return entry},
                error=>{this.dispatchEvent(new ErrorEvent('navigateerror',{error}));throw error});
              return {committed,finished};
            }
            traverseTo(key){
              return this._perform(()=>{
                const entry=this.entries().find(e=>e.key===String(key));
                if(!entry)throw new DOMException('Unknown entry','InvalidStateError');
                const delta=entry.index-historyIndex();if(delta)host.traverseHistory(delta);
              });
            }
            back(){return this.traverseTo(historyEntryAt(historyIndex()-1)?.key)}
            forward(){return this.traverseTo(historyEntryAt(historyIndex()+1)?.key)}
            navigate(url,options={}){
              url=semanticString(url);
              return this._perform(()=>{
                const next=new URL(url,currentLocation.href);
                const same=next.href.split('#')[0]===currentLocation.href.split('#')[0];
                const replace=options.history==='replace';
                const event=Object.assign(new Event('navigate',{cancelable:true}),{
                  navigationType:replace?'replace':'push',destination:{url:next.href,sameDocument:same},
                  canIntercept:next.origin===currentLocation.origin,info:options.info});
                if(!this.dispatchEvent(event))throw new DOMException('Navigation canceled','AbortError');
                if(same){
                  const old=currentLocation.href;
                  writeState(options.state,next.href,replace);
                  if(old!==currentLocation.href){
                    const nextUrl=currentLocation.href;
                    postTask(0,()=>globalThis.dispatchEvent(new HashChangeEvent('hashchange',{oldURL:old,newURL:nextUrl})));
                  }
                }else host.navigate(next.href,'GET','',replace);
              });
            }
            reload(){return this._perform(()=>currentLocation.reload())}
          }
          const pageNavigationApi=new Navigation();
          previousEntry=pageNavigationApi.currentEntry;
          Object.assign(globalThis,{PopStateEvent,Navigation,NavigationHistoryEntry,navigation:pageNavigationApi});
          const currentLocation=new Location();
          Object.defineProperty(globalThis,'location',{enumerable:true,get(){return currentLocation},
            set(value){currentLocation.assign(value)}});
          Object.assign(globalThis,{HashChangeEvent,Location,DOMStringList,History,history:new History(),
            open(url='',target='_blank'){
              url=semanticString(url);target=semanticString(target);
              const context=target.toLowerCase();
              if(['_self','_top','_parent'].includes(context)||(target&&context!=='_blank'&&target===globalThis.name)){
                if(url)currentLocation.assign(url);
                return globalThis;
              }
              // Host windows are isolated browsing contexts. Do not expose a
              // window proxy or allow a script to open a chain of popups.
              if(url&&trustedActivation&&host.openWindow(url,context==='_blank'?'':target))trustedActivation=false;
              return null;
            },
            close(){host.closeWindow()}
          });
        """;
}
