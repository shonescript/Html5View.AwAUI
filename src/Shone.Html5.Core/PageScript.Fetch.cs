using System.Diagnostics;
using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    private sealed record FetchSettlement(JsFunction Resolve, JsFunction Reject, HtmlHostRequestToken Token);
    private readonly Dictionary<long, FetchSettlement> _fetches = [];
    private readonly Queue<(FetchSettlement State, HtmlHostResponse? Response, Exception? Error)> _fetchCompletions = [];
    private readonly Func<string, string, string, HtmlHostHeader[], Action<HtmlHostResponse?, Exception?>, HtmlHostRequestToken?>? _startFetch;
    private HtmlHostHeader[] _responseHeaders = [];

    private long QueueFetchRequest(string method, string target, string body, HtmlHostHeader[] headers, JsFunction resolve, JsFunction reject)
    {
        if (_fetches.Count >= 64) throw new InvalidOperationException("Fetch request limit exceeded.");
        FetchSettlement? state = null;
        HtmlHostRequestToken? token = _startFetch?.Invoke(method, target, body, headers, (response, error) =>
        {
            if (state == null || _engine == null || !_fetches.ContainsKey(state.Token.Request.Generation)) return;
            _fetchCompletions.Enqueue((state, response, error));
            _requestFrame?.Invoke();
        });
        if (token == null) throw new InvalidOperationException("No explicit fetch request handler is configured.");
        state = new(resolve, reject, token);
        _fetches.Add(token.Request.Generation, state);
        // The provider may cancel synchronously before returning the token.
        if (token.Cancellation.IsCancellationRequested)
        {
            _fetchCompletions.Enqueue((state, null, new OperationCanceledException()));
            _requestFrame?.Invoke();
        }
        return token.Request.Generation;
    }

    internal void DeliverFetchCompletions()
    {
        if (_fetchCompletions.Count == 0 || _engine == null) return;
        int count = _fetchCompletions.Count;
        _start = Stopwatch.GetTimestamp();
        _work = 0;
        while (count-- > 0 && _fetchCompletions.TryDequeue(out var item))
        {
            var (state, response, error) = item;
            var engine = _engine;
            if (engine == null) return;
            if (!_fetches.TryGetValue(state.Token.Request.Generation, out var current) || current != state) continue;
            _fetches.Remove(state.Token.Request.Generation);
            if (error != null) engine.Invoke(state.Reject, error.Message, error is OperationCanceledException);
            else
            {
                _responseBytes = response!.Body;
                _responseHeaders = response.Headers.ToArray();
                try { engine.Invoke(state.Resolve, response.StatusCode, _responseBytes.Length); }
                finally { _responseBytes = default; _responseHeaders = []; }
            }
            Checkpoint(engine);
        }
        ReportErrors();
    }

    private const string FetchBindings = """
          const signals=new WeakMap(), controllers=new WeakMap();
          class AbortSignal extends EventTarget {
            constructor(key){
              super();
              if(key!==signals)throw new TypeError('Illegal constructor');
              signals.set(this,{aborted:false,reason:undefined,actions:new Set()});
            }
            get aborted(){return signals.get(this).aborted}
            get reason(){return signals.get(this).reason}
            throwIfAborted(){if(this.aborted)throw this.reason}
            static abort(reason){const c=new AbortController();c.abort(reason);return c.signal}
            static any(input){
              const sources=new Set();
              for(const signal of input){
                if(!signals.has(signal))throw new TypeError('Expected AbortSignal');
                if(sources.size>=16384)throw new RangeError('Signal limit exceeded');
                sources.add(signals.get(signal));
              }
              const controller=new AbortController();
              for(const source of sources)if(source.aborted){
                controller.abort(source.reason);
                return controller.signal;
              }
              const hooks=new Map();
              for(const source of sources){
                const abort=()=>{
                  for(const [state,hook] of hooks)state.actions.delete(hook);
                  hooks.clear();
                  controller.abort(source.reason);
                };
                hooks.set(source,abort);
                source.actions.add(abort);
              }
              return controller.signal;
            }
            static timeout(milliseconds){
              const ms=Number(milliseconds);
              if(!Number.isFinite(ms)||ms<0||ms>2147483647)throw new RangeError('Invalid timeout');
              const c=new AbortController();
              setTimeout(()=>c.abort(new DOMException('Request timed out','TimeoutError')),ms);
              return c.signal;
            }
          }
          class AbortController {
            constructor(){controllers.set(this,new AbortSignal(signals))}
            get signal(){return controllers.get(this)}
            abort(reason=new DOMException('Request aborted','AbortError')){
              const signal=this.signal,s=signals.get(signal);
              if(s.aborted)return;
              s.aborted=true;s.reason=reason;
              for(const cancel of s.actions)cancel();
              s.actions.clear();
              signal.dispatchEvent(new Event('abort'));
            }
          }
          class Response {
            constructor(body=null,init={}){
              this.status=init.status??200;
              if(this.status<200||this.status>599)throw new RangeError('Invalid status');
              if(body!=null&&[204,205,304].includes(this.status))throw new TypeError('Body forbidden');
              this.ok=this.status>=200&&this.status<300;
              this.headers=new Headers(init.headers);
              this.bodyUsed=false;
              this._bytes=body==null?null:typeof body==='string'?new TextEncoder().encode(body):byteView(body).slice();
              this.body=this._bytes===null?null:new ReadableStream({
                pull:controller=>{
                  if(this.bodyUsed)throw new TypeError('Body already consumed');
                  this.bodyUsed=true;controller.enqueue(this._bytes.slice());controller.close();
                }
              });
            }
            async arrayBuffer(){
              if(this.bodyUsed||this.body?.locked)throw new TypeError('Body already consumed');
              if(!this._bytes)return new ArrayBuffer(0);
              this.bodyUsed=true;
              return this._bytes.slice().buffer;
            }
            async text(){return new TextDecoder().decode(await this.arrayBuffer())}
            async json(){return JSON.parse(await this.text())}
            clone(){
              if(this.bodyUsed||this.body?.locked)throw new TypeError('Body already consumed');
              return new Response(this._bytes,this);
            }
          }
          function fetch(input, init={}) {
            let url;
            try { url=input instanceof URL?input.href:new URL(String(input),host.environment('href')).href; }
            catch(error) { return Promise.reject(error); }
            const method=String(init.method??'GET').toUpperCase();
            if(!/^[A-Z][A-Z0-9!#$%&'*+.^_`|~-]{0,31}$/.test(method))return Promise.reject(new TypeError('Invalid fetch method'));
            const signal=init.signal,s=signal==null?null:signals.get(signal);
            if(signal!=null&&!s)return Promise.reject(new TypeError('Expected AbortSignal'));
            if(s?.aborted)return Promise.reject(s.reason);
            let body='';
            if(init.body!==undefined&&init.body!==null){if(typeof init.body==='string')body=init.body;else if(blobData.has(init.body))body=asBlob(init.body).text;else return Promise.reject(new TypeError('Fetch body supports strings and same-realm Blob only'));}
            let headers;
            try{headers=Array.from(new Headers(init.headers))}catch(error){return Promise.reject(error)}
            if((method==='GET'||method==='HEAD')&&body.length)return Promise.reject(new TypeError('GET and HEAD requests cannot have a body'));
            return new Promise((resolve,reject)=>{
              let generation;
              const cancel=()=>{host.abortFetch(generation);reject(s.reason)};
              const ok=(status,size)=>{
                s?.actions.delete(cancel);
                try{
                  const bytes=method==='HEAD'||[204,205,304].includes(status)?null:new Uint8Array(size);
                  if(bytes)for(let i=0;i<size;i+=196608)bytes.set(Uint8Array.fromBase64(host.bodyChunk(i)),i);
                  resolve(new Response(bytes,{status,headers:host.responseHeaders()}));
                }catch(error){reject(error)}
              };
              const fail=(message,aborted)=>{
                s?.actions.delete(cancel);
                reject(aborted?new DOMException(message,'AbortError'):new TypeError(String(message)));
              };
              if(s?.aborted){reject(s.reason);return}
              try { generation=host.fetch(method,url,body,headers,ok,fail);s?.actions.add(cancel); }
              catch(error) { fail(error?.message??error); }
            });
          }
          class XMLHttpRequest extends EventTarget {
            constructor(){super();this.readyState=0;this.status=0;this.responseText='';this.response=null;this._responseType='';this._method='';this._url='';this._sent=false;}
            get responseType(){return this._responseType}
            set responseType(value){value=String(value);if(value!==''&&value!=='text')throw new TypeError('Only text XHR responses are supported');this._responseType=value}
            get timeout(){return this._timeout??0}
            set timeout(value){
              const ms=Number(value);
              if(!Number.isFinite(ms)||ms<0||ms>2147483647)throw new RangeError('Invalid timeout');
              this._timeout=Math.floor(ms);
              if(this._sent)this._armTimeout();
            }
            _armTimeout(){
              clearTimeout(this._timer);
              const c=this._controller;
              if(this.timeout)this._timer=setTimeout(()=>{
                if(c!==this._controller||!this._sent)return;
                c.abort();this._finish(c,'timeout');
              },Math.max(0,this.timeout-(host.now()-this._started)));
            }
            get withCredentials(){return false}
            set withCredentials(value){if(Boolean(value))throw new TypeError('XHR credentials are unsupported')}
            open(method,url,async=true){
              if(async===false)throw new TypeError('Synchronous XHR is unsupported');
              const target=new URL(String(url),host.environment('href')).href;
              clearTimeout(this._timer);
              if(this._sent)this._controller.abort();
              this._controller=null;this._sent=false;this.status=0;this.responseText='';this.response=null;this._headers=new Headers();this._responseHeaders=new Headers();
              this._method=String(method).toUpperCase();this._url=target;this.readyState=1;
              this.dispatchEvent(new Event('readystatechange'));
            }
            setRequestHeader(name,value){if(this.readyState!==1||this._sent)throw new DOMException('XHR is not opened','InvalidStateError');this._headers.append(name,value)}
            getResponseHeader(name){return this._responseHeaders?.get(name)??null}
            getAllResponseHeaders(){return Array.from(this._responseHeaders??[],([name,value])=>name+': '+value+'\r\n').join('')}
            send(body){if(this.readyState!==1||this._sent)throw new TypeError('XHR is not opened or already sent');this._sent=true;
              const c=this._controller=new AbortController();
              this._started=host.now();this._armTimeout();
              fetch(this._url,{method:this._method,body,headers:this._headers,signal:c.signal}).then(
                response=>response.text().then(text=>this._finish(c,'load',{status:response.status,text,headers:response.headers})),
                error=>this._finish(c,error?.name==='AbortError'?'abort':'error'));
            }
            _finish(c,type,response){
              if(this._controller!==c||!this._sent)return;
              clearTimeout(this._timer);
              this._sent=false;this.status=response?.status??0;
              this.responseText=response?.text??'';this.response=this.responseText;this._responseHeaders=response?.headers??new Headers();
              this.readyState=4;
              for(const name of ['readystatechange',type,'loadend']){
                if(this._controller!==c)return;
                this.dispatchEvent(new Event(name));
              }
            }
            abort(){
              const c=this._controller;
              if(this._sent){c.abort();this._finish(c,'abort')}
              if(this._controller===c){this.readyState=0;this.status=0;this.responseText='';this.response=null}
            }
          }
          Object.assign(globalThis,{fetch,Response,XMLHttpRequest,AbortController,AbortSignal});
        """;
}
