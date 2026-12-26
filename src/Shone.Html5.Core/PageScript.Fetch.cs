using System.Diagnostics;
using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    private sealed record FetchSettlement(JsFunction Resolve, JsFunction Reject, HtmlHostRequestToken Token);
    private readonly Dictionary<long, FetchSettlement> _fetches = [];
    private readonly Queue<(FetchSettlement State, HtmlHostResponse? Response, Exception? Error)> _fetchCompletions = [];
    private readonly Func<string, string, ReadOnlyMemory<byte>, HtmlHostHeader[], HtmlFetchOptions, Action<HtmlHostResponse?, Exception?>, HtmlHostRequestToken?>? _startFetch;
    private readonly Func<HtmlHostRequestToken, bool>? _cancelFetch;
    private HtmlHostHeader[] _responseHeaders = [];
    private int _pendingBeaconBytes;
    internal bool SynchronousRequestsEnabled { get; set; }

    private static JsValue HeaderPairs(ref JsCallContext c, HtmlHostHeader[] headers)
    {
        var pairs = new JsValue[headers.Length];
        for (int i = 0; i < pairs.Length; i++) pairs[i] = c.CreateArray([headers[i].Name, headers[i].Value]);
        return c.CreateArray(pairs);
    }

    private static HtmlHostHeader[] ReadRequestHeaders(ref JsCallContext c)
    {
        var pairs = c[3];
        var countValue = c.GetOwnDataProperty(pairs, "length");
        if (!countValue.IsNumber || countValue.AsNumber() is < 0 or > 32) throw c.TypeError("Invalid request headers.");
        var headers = new HtmlHostHeader[(int)countValue.AsNumber()];
        for (int i = 0; i < headers.Length; i++)
        {
            var pair = c.GetOwnDataProperty(pairs, i.ToString(System.Globalization.CultureInfo.InvariantCulture));
            var name = c.GetOwnDataProperty(pair, "0");
            var value = c.GetOwnDataProperty(pair, "1");
            if (!name.IsString || !value.IsString) throw c.TypeError("Invalid request header pair.");
            headers[i] = new HtmlHostHeader(name.AsString(), value.AsString());
        }
        return headers;
    }

    private static bool IsCorsResponse(HtmlHostRequest request, HtmlHostResponse response) =>
        request.FetchPolicy is { } policy &&
        (new Uri(request.Target).GetLeftPart(UriPartial.Authority) != policy.Origin ||
         response.FinalUrl is { } final && final.GetLeftPart(UriPartial.Authority) != policy.Origin);

    // Return the reply to the active JavaScript call. Invoking the engine or
    // draining pending tasks here would allow unrelated scripts to run inside send().
    private JsValue SendSynchronousXhr(ref JsCallContext c)
    {
        if (!SynchronousRequestsEnabled || _startFetch == null || c.ArgumentCount != 5)
            throw c.TypeError("Synchronous XHR is disabled.");
        var options = new HtmlFetchOptions(false, false, "", c.GetString(4)!, CorsMode: true, Synchronous: true);
        HtmlHostResponse? reply = null;
        var token = _startFetch(c.GetString(0)!, c.GetString(1)!, ReadRequestBytes(ref c), ReadRequestHeaders(ref c),
            options, (response, _) => reply = response);
        if (reply == null || token == null) throw c.TypeError("Synchronous XHR failed.");
        var request = token.Request;
        var body = request.Method == "HEAD" || reply.StatusCode is 204 or 205 or 304 ? default : reply.Body;
        if (body.Length > MaxDecodedBytes) throw c.TypeError("Body limit exceeded.");
        var headers = ExposedHeaders(reply.Headers, IsCorsResponse(request, reply));
        return c.CreateArray([reply.StatusCode, reply.StatusText, reply.FinalUrl?.AbsoluteUri ?? request.Target,
            HeaderPairs(ref c, headers), body.Length, Convert.ToBase64String(body.Span)]);
    }

    // Beacons share the host's request queue, permission checks and cancellation
    // on detach. The caller only learns whether the request was queued.
    private JsValue SendBeacon(ref JsCallContext context)
    {
        const int limit = 64 * 1024;
        if (_startFetch == null) return false;
        string target = context.GetString(0)!;
        string type = context.GetString(1)!;
        var body = ReadRequestBytes(ref context, limit);
        int reserved = body.Length;
        if (reserved > limit - _pendingBeaconBytes) return false;
        HtmlHostHeader[] headers = type.Length == 0 ? [] : [new("Content-Type", type)];
        bool cors = type.Length > 0 && !SimpleContentType(type);
        var options = new HtmlFetchOptions(false, false, "", "include", CorsMode: cors);
        _pendingBeaconBytes += reserved;
        HtmlHostRequestToken? token = null;
        try
        {
            token = _startFetch("POST", target, body, headers, options, (_, _) => Release());
            return token != null;
        }
        finally
        {
            if (token == null) Release();
        }

        void Release()
        {
            _pendingBeaconBytes -= reserved;
            reserved = 0;
        }

        static bool SimpleContentType(string value)
        {
            if (value.Length > 128 || value.AsSpan().ContainsAny("\"():<>?@[\\]{}")) return false;
            int separator = value.IndexOf(';');
            var mime = (separator < 0 ? value.AsSpan() : value.AsSpan(0, separator)).Trim();
            return mime.Equals("text/plain", StringComparison.OrdinalIgnoreCase) ||
                mime.Equals("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase) ||
                mime.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase);
        }
    }

    private static ReadOnlyMemory<byte> ReadRequestBytes(ref JsCallContext context, int limit = 2_000_000)
    {
        var chunks = context[2];
        var count = context.GetOwnDataProperty(chunks, "length");
        if (!count.IsNumber || !double.IsInteger(count.AsNumber()) ||
            count.AsNumber() < 0 || count.AsNumber() > (limit + ChunkSize - 1) / ChunkSize)
            throw context.TypeError("Invalid request body.");
        int length = (int)count.AsNumber();
        if (length == 0) return default;
        // binaryChunks emits full blocks except the last one. Size from the
        // tail so large Blobs and request bodies need one exact allocation.
        var last = context.GetOwnDataProperty(chunks, (length - 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (!last.IsString || last.AsString().Length > ChunkSize * 4 / 3 ||
            !System.Buffers.Text.Base64.IsValid(last.AsString(), out int finalSize))
            throw context.TypeError("Invalid request chunk.");
        int size = (length - 1) * ChunkSize + finalSize;
        if (size > limit) throw context.TypeError("Request body limit exceeded.");
        var buffer = new byte[size];
        for (int i = 0; i < length; i++)
        {
            var chunk = i == length - 1 ? last :
                context.GetOwnDataProperty(chunks, i.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (!chunk.IsString || chunk.AsString().Length > ChunkSize * 4 / 3 ||
                !Convert.TryFromBase64String(chunk.AsString(), buffer.AsSpan(i * ChunkSize), out int written) ||
                written != (i == length - 1 ? finalSize : ChunkSize))
                throw context.TypeError("Invalid request chunk.");
        }
        return buffer;
    }

    private long QueueFetchRequest(string method, string target, ReadOnlyMemory<byte> body, HtmlHostHeader[] headers,
        HtmlFetchOptions options, JsFunction resolve, JsFunction reject)
    {
        if (_fetches.Count >= 64 || _fetchCompletions.Count >= 64)
            throw new InvalidOperationException("Fetch request limit exceeded.");
        FetchSettlement? state = null;
        (HtmlHostResponse? Response, Exception? Error)? early = null;
        HtmlHostRequestToken? token = _startFetch?.Invoke(method, target, body, headers, options, (response, error) =>
        {
            if (state == null) { early = (response, error); return; }
            if (_engine == null || !_fetches.ContainsKey(state.Token.Request.Generation)) return;
            _fetchCompletions.Enqueue((state, response, error));
            _requestFrame?.Invoke();
        });
        if (token == null) throw new InvalidOperationException("No explicit fetch request handler is configured.");
        state = new(resolve, reject, token);
        _fetches.Add(token.Request.Generation, state);
        // A provider can cancel or detach synchronously before returning a token.
        if (early is { } reply)
        {
            _fetchCompletions.Enqueue((state, reply.Response, reply.Error));
            _requestFrame?.Invoke();
        }
        return token.Request.Generation;
    }

    internal void DeliverFetchCompletions()
    {
        if (_engine == null || _fetchCompletions.Count == 0 && _dynamicModuleCompletions.IsEmpty &&
            _dynamicModuleCancellations.IsEmpty) return;
        int count = _fetchCompletions.Count;
        var engine = Enter();
        try
        {
            while (count-- > 0 && _fetchCompletions.TryDequeue(out var item))
            {
                var (state, response, error) = item;
                if (!_fetches.Remove(state.Token.Request.Generation)) continue;
                _operation = error == null ? "response" : "reject";
                _operationId = state.Token.Request.Generation;
                try
                {
                    if (error != null) engine.Invoke(state.Reject, error.Message, error is OperationCanceledException);
                    else
                    {
                        _responseBytes = response!.Body;
                        var request = state.Token.Request;
                        var address = response.FinalUrl?.AbsoluteUri ?? request.Target;
                        bool cors = IsCorsResponse(request, response);
                        _responseHeaders = ExposedHeaders(response.Headers, cors);
                        engine.Invoke(state.Resolve, [response.StatusCode, _responseBytes.Length, address, address != request.Target,
                            response.StatusText, cors]);
                    }
                }
                catch (JsException exception) { _reported ??= exception; }
                catch (Exception limit) when (limit is JsLimitExceededException or TimeoutException or JsEngineFaultedException)
                {
                    var address = response?.FinalUrl ?? new Uri(state.Token.Request.Target);
                    DescribeLimit(engine);
                    LimitContext += $" ({address.GetLeftPart(UriPartial.Path)}, responseBytes={_responseBytes.Length})";
                    throw;
                }
                finally { _responseBytes = default; _responseHeaders = []; }
                Checkpoint(engine);
                if (Stopwatch.GetElapsedTime(_start) >= TaskSlice) break;
            }
            DeliverDynamicModuleCompletions(engine);
            ReportErrors("fetch");
        }
        finally
        {
            Exit(engine);
            if (_fetchCompletions.Count != 0 || !_dynamicModuleCompletions.IsEmpty || !_dynamicModuleCancellations.IsEmpty)
                _requestFrame?.Invoke();
        }
    }

    // Transport authorization belongs to the host. Limit the script-visible view
    // independently, including when a previously same-origin fetch is redirected.
    private static HtmlHostHeader[] ExposedHeaders(IReadOnlyList<HtmlHostHeader> headers, bool cors)
    {
        if (headers.Count == 0) return [];
        HashSet<string>? exposed = null;
        if (cors)
        {
            exposed = new(StringComparer.OrdinalIgnoreCase)
            {
                "cache-control", "content-language", "content-length", "content-type", "expires", "last-modified", "pragma"
            };
            foreach (var header in headers)
                if (header.Name.Equals("access-control-expose-headers", StringComparison.OrdinalIgnoreCase))
                    foreach (string value in header.Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                        exposed.Add(value);
            if (exposed.Contains("*")) exposed = null;
        }
        return headers.Where(h =>
            !h.Name.Equals("set-cookie", StringComparison.OrdinalIgnoreCase) &&
            !h.Name.Equals("set-cookie2", StringComparison.OrdinalIgnoreCase) &&
            (exposed == null || exposed.Contains(h.Name))).ToArray();
    }

    // The host may have published more replies than the current turn can run.
    // On detach invalidate even those already transferred to the realm queue.
    internal void RetireFetchReplies()
    {
        int count = _fetchCompletions.Count;
        if (count == 0) return;
        var cancelled = new OperationCanceledException("Document detached.");
        while (count-- > 0 && _fetchCompletions.TryDequeue(out var item))
            if (_fetches.ContainsKey(item.State.Token.Request.Generation))
                _fetchCompletions.Enqueue((item.State, null, cancelled));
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
              for(const source of sources)if(source.actions.size>=16384)throw new RangeError('Signal listener limit exceeded');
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
              timer(host.internalTask,()=>c.abort(new DOMException('Request timed out','TimeoutError')),ms,[]);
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
              for(const cancel of s.actions){
                try{cancel()}catch(error){host.report(error)}
              }
              s.actions.clear();
              signal.dispatchEvent(new Event('abort'));
            }
          }
          const bodyStates=new WeakMap(),requestStates=new WeakMap(),responseStates=new WeakMap();
          function bodyState(self){
            const state=bodyStates.get(self);
            if(!state)throw new TypeError('Expected a Request or Response');
            return state;
          }
          function encodeForm(form){
            const boundary='----ShoneHtml5'+host.blobRealm(),encoder=new TextEncoder(),chunks=[];
            let size=0,count=0;
            function append(chunk){
              const bytes=typeof chunk==='string'?encoder.encode(chunk):chunk;
              if(bytes.length>2000000-size)throw new RangeError('Body limit exceeded');
              chunks.push(bytes);size+=bytes.length;
            }
            const lines=text=>text.replace(/\r\n|\r|\n/g,'\r\n');
            for(const [key,value] of FormData.prototype.entries.call(form)){
              if(++count>128)throw new RangeError('Form entry limit exceeded');
              const name=lines(key).replace(/\r/g,'%0D').replace(/\n/g,'%0A').replace(/"/g,'%22');
              append('--'+boundary+'\r\nContent-Disposition: form-data; name="'+name+'"');
              if(blobData.has(value)){
                const blob=asBlob(value);
                append('; filename="blob"\r\nContent-Type: '+(blob.type||'application/octet-stream')+'\r\n\r\n');
                append(blob.bytes);
              }else{
                append('\r\n\r\n');
                append(lines(value));
              }
              append('\r\n');
            }
            append('--'+boundary+'--\r\n');
            return {data:joinBytes(chunks),type:'multipart/form-data; boundary='+boundary};
          }
          function initializeBody(self,body,headers,network=false){
            let data=null,type='';
            if(network&&body!=null){
              data=body.base64;
            }else if(body!=null){
              if(blobData.has(body)){
                const blob=asBlob(body);data=blob.bytes;type=blob.type;
              }else if(body instanceof FormData){
                ({data,type}=encodeForm(body));
              }else if(typeof body==='string'||body instanceof URLSearchParams){
                type=typeof body==='string'?'text/plain;charset=UTF-8':'application/x-www-form-urlencoded;charset=UTF-8';
                data=new TextEncoder().encode(String(body));
              }else{
                const view=byteView(body);
                if(view.length>2000000)throw new RangeError('Body limit exceeded');
                data=view.slice();
              }
              if(data.length>2000000)throw new RangeError('Body limit exceeded');
              if(type&&!headers.has('content-type'))headers.set('content-type',type);
            }
            const state={data,headers,stream:null,used:false,size:network?(body?.size??0):(data?.length??0)};
            bodyStates.set(self,state);
            if(data!==null)state.stream=makeBodyStream(state);
          }
          function makeBodyStream(state){
            return new ReadableStream({
              pull(controller){
                if(state.signal?.aborted)throw state.signal.reason;
                if(state.used)throw new TypeError('Body already consumed');
                state.used=true;
                const encoded=typeof state.data==='string',bytes=takeBodyData(state,true,false);
                if(bytes.length)controller.enqueue(encoded?bytes:bytes.slice());
                controller.close();
              }
            });
          }
          function takeBodyData(state,consume,text){
            const data=state.data;
            if(consume)state.data=null;
            if(typeof data==='string'){
              if(!text)return Uint8Array.fromBase64(data);
              const decoded=host.decodeText('utf-8',data,false);
              return decoded.charCodeAt(0)===0xfeff?decoded.slice(1):decoded;
            }
            if(text)return data===null?'':new TextDecoder().decode(data);
            return data;
          }
          function readableBody(self){
            const state=bodyState(self);
            if(state.signal?.aborted)throw state.signal.reason;
            if(state.used||state.stream?._disturbed||state.stream?.locked)throw new TypeError('Body already consumed');
            return state;
          }
          function bodyContent(self,consume,text=false){
            const state=readableBody(self);
            if(consume&&state.stream){
              state.used=true;
              state.stream._controller.close();
            }
            return takeBodyData(state,consume,text);
          }
          class FetchBody {
            get headers(){return bodyState(this).headers}
            get body(){return bodyState(this).stream}
            get bodyUsed(){const state=bodyState(this);return state.used||!!(state.stream?._disturbed)}
            async arrayBuffer(){return bodyContent(this,true)?.slice().buffer??new ArrayBuffer(0)}
            async bytes(){return bodyContent(this,true)?.slice()??new Uint8Array()}
            async text(){return bodyContent(this,true,true)}
            async json(){return JSON.parse(await this.text())}
            async blob(){
              const bytes=bodyContent(this,true);
              return new Blob(bytes?[bytes]:[],{type:this.headers.get('content-type')??''});
            }
            async formData(){
              const content=await this.text();
              if(this.headers.get('content-type')?.split(';')[0].trim().toLowerCase()!=='application/x-www-form-urlencoded')
                throw new TypeError('Expected URL-encoded body');
              const form=new FormData();
              for(const [name,value] of new URLSearchParams(content))form.append(name,value);
              return form;
            }
          }
          function requestMethod(value){
            const method=semanticString(value).toUpperCase();
            if(method.length>32||!method||/[^A-Z0-9!#$%&'*+.^_`|~-]/.test(method))
              throw new TypeError('Invalid request method');
            if(['CONNECT','TRACE','TRACK'].includes(method))throw new DOMException('Forbidden method','SecurityError');
            return method;
          }
          function requestHeaders(headers,ignoreForbidden=false){
            const result=[];
            for(const pair of headers){
              const key=pair[0];
              if(/^(proxy-|sec-)/.test(key)||['accept-charset','accept-encoding','access-control-request-headers',
                'access-control-request-method','connection','content-length','cookie','cookie2','date','dnt','expect',
                'host','keep-alive','origin','referer','set-cookie','te','trailer','transfer-encoding','upgrade','via',
                'proxy-authorization','authorization','user-agent','x-http-method','x-http-method-override','x-method-override'].includes(key)){
                if(ignoreForbidden)continue;
                throw new TypeError('Host-managed header: '+key);
              }
              result.push(pair);
            }
            return result;
          }
          class Request extends FetchBody {
            constructor(input,init={}){
              super();
              if(!arguments.length)throw new TypeError('Missing request URL');
              init??={};
              const prior=requestStates.get(input);
              const target=requestUrl(prior?.url??semanticString(input));
              const method=requestMethod(init.method??prior?.method??'GET');
              const mode=semanticString(init.mode??prior?.mode??'cors');
              const credentials=semanticString(init.credentials??prior?.credentials??'omit');
              const redirect=semanticString(init.redirect??prior?.redirect??'follow');
              const referrerPolicy=semanticString(init.referrerPolicy??prior?.referrerPolicy??'');
              if(!['cors','same-origin'].includes(mode)||!['omit','same-origin','include'].includes(credentials)||
                 !['follow','error'].includes(redirect))throw new TypeError('Unsupported request policy');
              if(!['','no-referrer','no-referrer-when-downgrade','same-origin','origin','strict-origin',
                'origin-when-cross-origin','strict-origin-when-cross-origin','unsafe-url'].includes(referrerPolicy))
                throw new TypeError('Invalid referrer policy');
              const signal=init.signal===undefined?prior?.signal:init.signal;
              if(signal!=null&&!signals.has(signal))throw new TypeError('Expected AbortSignal');
              const headers=new Headers(init.headers===undefined&&prior?input.headers:init.headers);
              const supplied=init.body,inherit=supplied==null&&prior;
              const body=inherit?bodyContent(input,false):supplied;
              if((method==='GET'||method==='HEAD')&&body!=null)throw new TypeError('GET and HEAD requests cannot have a body');
              initializeBody(this,body,headers);
              requestStates.set(this,{url:target,method,mode,credentials,redirect,referrerPolicy,
                signal:signal??new AbortController().signal});
              if(inherit&&body!=null)bodyContent(input,true);
            }
            get url(){return requestStates.get(this).url}
            get method(){return requestStates.get(this).method}
            get mode(){return requestStates.get(this).mode}
            get credentials(){return requestStates.get(this).credentials}
            get redirect(){return requestStates.get(this).redirect}
            get referrerPolicy(){return requestStates.get(this).referrerPolicy}
            get signal(){return requestStates.get(this).signal}
            clone(){return new Request(this.url,{...requestStates.get(this),headers:this.headers,body:bodyContent(this,false)})}
          }
          const networkResponse = {};
          class Response extends FetchBody {
            constructor(body=null,init={}){
              super();init??={};
              const status=Number(init.status??200),statusText=semanticString(init.statusText??'');
              if(!Number.isInteger(status)||status<200||status>599)throw new RangeError('Invalid status');
              if(/[^\t\x20-\x7e\x80-\xff]/.test(statusText))throw new TypeError('Invalid status text');
              if(body!=null&&[204,205,304].includes(status))throw new TypeError('Body forbidden');
              initializeBody(this,body,new Headers(init.headers),arguments[2]===networkResponse);
              responseStates.set(this,{status,statusText,url:'',redirected:false,type:'default'});
            }
            get status(){return responseStates.get(this).status}
            get statusText(){return responseStates.get(this).statusText}
            get url(){return responseStates.get(this).url}
            get redirected(){return responseStates.get(this).redirected}
            get type(){return responseStates.get(this).type}
            get ok(){return this.status>=200&&this.status<300}
            clone(){
              if(this.type==='error')return Response.error();
              // A network snapshot is immutable. Share its encoded contents,
              // keeping separate streams and avoiding the upload size limit.
              const state=readableBody(this);
              const copy=typeof state.data==='string'
                ?new Response({size:state.size,base64:state.data},this,networkResponse)
                :new Response(state.data,this);
              responseStates.set(copy,{...responseStates.get(this)});
              bodyState(copy).signal=state.signal;
              if(frozenHeaders.has(this.headers))frozenHeaders.add(copy.headers);
              return copy;
            }
            static error(){
              const response=new Response();
              Object.assign(responseStates.get(response),{status:0,type:'error'});
              frozenHeaders.add(response.headers);
              return response;
            }
            static json(data,init={}){
              const body=JSON.stringify(data);
              if(body===undefined)throw new TypeError('Not JSON serializable');
              const headers=new Headers(init?.headers);
              if(!headers.has('content-type'))headers.set('content-type','application/json');
              return new Response(body,{...init,headers});
            }
            static redirect(url,status=302){
              status=Number(status);
              if(![301,302,303,307,308].includes(status))throw new RangeError('Invalid redirect status');
              const location=requestUrl(semanticString(url));
              const response=new Response(null,{status,headers:{location}});
              frozenHeaders.add(response.headers);
              return response;
            }
          }
          function requestUrl(value){
            const parsed=new URL(value,host.environment('base'));
            if(!['http:','https:','blob:'].includes(parsed.protocol))throw new TypeError('Unsupported request scheme');
            return parsed.href;
          }
          Object.defineProperty(navigator,'sendBeacon',{configurable:true,enumerable:true,writable:true,
            value:function sendBeacon(url,data=null){
              if(!arguments.length)throw new TypeError('Missing beacon URL');
              const target=requestUrl(semanticString(url)).split('#')[0];
              if(!/^https?:\/\//i.test(target))throw new TypeError('Expected an HTTP(S) beacon URL');
              if(data instanceof ReadableStream)throw new TypeError('Beacon bodies cannot stream');
              if(data!=null&&!blobData.has(data)&&!(data instanceof FormData)&&!(data instanceof URLSearchParams)&&
                !(data instanceof ArrayBuffer)&&!ArrayBuffer.isView(data))data=semanticString(data);
              if(typeof data==='string'&&data.length>65536)return false;
              let request;
              try{request=new Request(target,{method:'POST',body:data,credentials:'include'})}
              catch(error){if(error instanceof RangeError)return false;throw error}
              const body=bodyContent(request,true);
              if(body?.length>65536)return false;
              try{return host.beacon(target,request.headers.get('content-type')??'',body?binaryChunks(body):[])}
              catch{return false}
            }});
          function fetch(input,init={}){
            return new Promise((resolve,reject)=>{
              if(!arguments.length)throw new TypeError('Missing request URL');
              const request=new Request(input,init),s=signals.get(request.signal);
              if(s.aborted){reject(s.reason);return}
              const url=request.url.split('#')[0],method=request.method;
              const headers=requestHeaders(request.headers);
              if(url.startsWith(blobPrefix)){
                const blob=method==='GET'&&host.readObjectUrl(url);
                if(!blob)throw new TypeError('Blob URL unavailable');
                const [size,type,base64]=blob;
                const response=new Response({size,base64},{headers:{'content-type':type,'content-length':String(size)}},networkResponse);
                bodyState(response).signal=s;
                frozenHeaders.add(response.headers);
                Object.assign(responseStates.get(response),{url,type:'basic'});
                resolve(response);
                return;
              }
              if(request.mode==='same-origin'&&new URL(url).origin!==host.environment('origin'))
                throw new TypeError('Cross-origin request denied');
              const data=bodyContent(request,true),chunks=data?binaryChunks(data):[];
              let generation;
              const cancel=()=>{try{host.abortFetch(generation)}finally{reject(s.reason)}};
              const ok=(status,size,finalUrl,redirected,statusText,cors)=>{
                s.actions.delete(cancel);
                try{
                  const empty=method==='HEAD'||[204,205,304].includes(status);
                  const body=empty?null:{size,base64:host.bodyData()};
                  if(body&&body.base64==null)throw new RangeError('Body limit exceeded');
                  const response=new Response(body,{status,statusText,headers:host.responseHeaders()},networkResponse);
                  bodyState(response).signal=s;
                  frozenHeaders.add(response.headers);
                  const address=finalUrl||url;
                  Object.assign(responseStates.get(response),{url:address,redirected,type:cors?'cors':'basic'});
                  resolve(response);
                }catch(error){reject(error)}
              };
              const fail=(message,aborted)=>{
                s.actions.delete(cancel);
                reject(aborted?new DOMException(message,'AbortError'):new TypeError(String(message)));
              };
              if(s.aborted){reject(s.reason);return}
              try{
                generation=host.fetch(method,url,chunks,headers,ok,fail,request.mode,request.redirect,request.referrerPolicy,request.credentials);
                if(s.aborted)cancel();else s.actions.add(cancel);
              }catch(error){fail(error?.message??error)}
            });
          }
          class ProgressEvent extends Event {
            constructor(type,options={}){
              super(type,options);
              this.lengthComputable=!!options.lengthComputable;
              this.loaded=Number(options.loaded??0);
              this.total=Number(options.total??0);
            }
          }
          class XMLHttpRequest extends EventTarget {
            constructor(){
              super();
              this._state=0;this._responseType='';this._sent=false;this._withCredentials=false;this._clearResponse();
            }
            get readyState(){return this._state}
            get status(){return this._status}
            get statusText(){return this._statusText}
            get responseURL(){return this._responseURL}
            get response(){
              if(!this.responseType||this.responseType==='text')return this._text;
              return this.readyState===4?this._value:null;
            }
            get responseText(){
              if(this.responseType&&this.responseType!=='text')throw new DOMException('Non-text response','InvalidStateError');
              return this._text;
            }
            get responseType(){return this._responseType}
            set responseType(value){
              if(this.readyState>=3)throw new DOMException('Response already loading','InvalidStateError');
              if(this._sync)throw new DOMException('Synchronous XHR requires text','InvalidAccessError');
              value=semanticString(value);
              if(['','text','json','arraybuffer','blob'].includes(value))this._responseType=value;
            }
            get timeout(){return this._timeout??0}
            set timeout(value){
              if(this._sync)throw new DOMException('Synchronous XHR cannot set timeout','InvalidAccessError');
              // XHR uses Web IDL unsigned long (including modulo conversion and NaN → 0).
              this._timeout=(+value)>>>0;
              if(this._sent)this._armTimeout();
            }
            _armTimeout(){
              host.clearInternalTask(this._timer|0);
              const c=this._controller;
              if(!this.timeout)return;
              // The task queue accepts signed delays. Split long deadlines without
              // restarting the timeout when the page changes it after send().
              const remaining=Math.max(0,Math.ceil(this.timeout-(host.now()-this._started)));
              this._timer=timer(host.internalTask,()=>{
                if(!this._active(c))return;
                if(host.now()-this._started<this.timeout){this._armTimeout();return}
                c.abort();this._finish(c,'timeout');
              },Math.min(2147483647,remaining),[]);
            }
            get withCredentials(){return this._withCredentials}
            set withCredentials(value){
              if(this.readyState>1||this._sent)throw new DOMException('Request already started','InvalidStateError');
              this._withCredentials=!!value;
            }
            _clearResponse(){
              this._status=0;this._statusText='';this._responseURL='';
              this._text='';this._value=null;this._responseHeaders=null;
            }
            _change(value){
              this._state=value;
              this.dispatchEvent(new Event('readystatechange'));
            }
            _active(c){return this._controller===c&&this._sent}
            open(method,url,async=true){
              if(!async&&!host.syncXhrEnabled())throw new TypeError('Synchronous XHR is unsupported');
              if(!async&&(this.timeout||this.responseType))throw new DOMException('Invalid synchronous XHR options','InvalidAccessError');
              if(arguments.length<2)throw new TypeError('Expected method and URL');
              method=requestMethod(method);
              const target=requestUrl(semanticString(url));
              host.clearInternalTask(this._timer|0);
              if(this._sent)this._controller.abort();
              this._controller=null;this._sent=false;this._clearResponse();
              this._headers=new Headers();this._method=method;this._url=target;this._sync=!async;
              if(this.readyState!==1)this._change(1);
            }
            _unsent(){
              if(this.readyState!==1||this._sent)throw new DOMException('XHR is not opened or already sent','InvalidStateError');
            }
            setRequestHeader(name,value){
              this._unsent();
              if(arguments.length<2)throw new TypeError('Expected header name and value');
              const pairs=requestHeaders(new Headers([[name,value]]),true);
              for(const [key,text] of pairs)this._headers.append(key,text);
            }
            getResponseHeader(name){return this._responseHeaders?.get(name)??null}
            getAllResponseHeaders(){return Array.from(this._responseHeaders??[],([name,value])=>name+': '+value+'\r\n').join('')}
            send(body=null){
              this._unsent();
              const c=this._controller=new AbortController();
              if(this._method==='GET'||this._method==='HEAD')body=null;
              if(this._sync){
                const request=new Request(this._url,{method:this._method,body,headers:this._headers,
                  credentials:this._withCredentials?'include':'same-origin'});
                const data=bodyContent(request,true);
                this._sent=true;
                let response;
                try{
                  const [status,statusText,url,headers,size,base64]=host.syncXhr(request.method,request.url.split('#')[0],
                    data?binaryChunks(data):[],requestHeaders(request.headers),request.credentials);
                  response=new Response(size?{size,base64}:null,{status,statusText,headers},networkResponse);
                  responseStates.get(response).url=url;
                  frozenHeaders.add(response.headers);
                }catch{
                  this._sent=false;this._state=4;this._clearResponse();
                  throw new DOMException('Synchronous request failed','NetworkError');
                }
                this._receive(c,response);
                return;
              }
              this._started=host.now();this._armTimeout();this._sent=true;
              this.dispatchEvent(new ProgressEvent('loadstart'));
              if(!this._active(c))return;
              fetch(this._url,{method:this._method,body,headers:this._headers,signal:c.signal,
                credentials:this._withCredentials?'include':'same-origin'})
                .then(response=>this._receive(c,response))
                .catch(error=>this._finish(c,error?.name==='AbortError'?'abort':'error'));
            }
            _receive(c,response){
              if(!this._active(c))return;
              this._status=response.status;this._statusText=response.statusText;this._responseURL=response.url;
              this._responseHeaders=response.headers;
              if(!this._sync)this._change(2);
              if(!this._active(c))return;
              const size=bodyState(response).size;
              const progress={lengthComputable:true,loaded:size,total:size};
              if(this.responseType==='arraybuffer'||this.responseType==='blob'){
                const bytes=bodyContent(response,true)??new Uint8Array();
                this._value=this.responseType==='arraybuffer'?bytes.slice().buffer:new Blob([bytes],{type:response.headers.get('content-type')??''});
              }else{
                const text=bodyContent(response,true,true);
                if(this.responseType==='json'){
                  try{this._value=JSON.parse(text)}catch{this._value=null}
                }else this._text=text;
              }
              if(size&&!this._sync){
                this._change(3);
                if(!this._active(c))return;
                this.dispatchEvent(new ProgressEvent('progress',progress));
              }
              this._finish(c,'load',progress);
            }
            _finish(c,type,progress={}){
              if(!this._active(c))return;
              host.clearInternalTask(this._timer|0);
              this._sent=false;
              if(type!=='load')this._clearResponse();
              this._change(4);
              for(const name of [type,'loadend']){
                if(this._controller!==c||this.readyState!==4)return;
                this.dispatchEvent(new ProgressEvent(name,progress));
              }
            }
            abort(){
              const c=this._controller;
              if(this._sent){c.abort();this._finish(c,'abort')}
              if(this._controller===c&&this.readyState===4){this._state=0;this._clearResponse()}
            }
          }
          for(const [name,value] of Object.entries({UNSENT:0,OPENED:1,HEADERS_RECEIVED:2,LOADING:3,DONE:4})){
            Object.defineProperty(XMLHttpRequest,name,{value,enumerable:true});
            Object.defineProperty(XMLHttpRequest.prototype,name,{value,enumerable:true});
          }
          Object.assign(globalThis,{fetch,Request,Response,XMLHttpRequest,ProgressEvent,AbortController,AbortSignal});
        """;
}
