using System.Diagnostics;
using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    private sealed record FetchSettlement(JsFunction Resolve, JsFunction Reject, HtmlHostRequestToken Token);
    private readonly Dictionary<long, FetchSettlement> _fetches = [];
    private readonly Queue<(FetchSettlement State, HtmlHostResponse? Response, Exception? Error)> _fetchCompletions = [];
    private readonly Func<string, string, string, Action<HtmlHostResponse?, Exception?>, HtmlHostRequestToken?>? _startFetch;

    private void QueueFetchRequest(string method, string target, string body, JsFunction resolve, JsFunction reject)
    {
        if (_fetches.Count >= 64) throw new InvalidOperationException("Fetch request limit exceeded.");
        var state = new FetchSettlement(resolve, reject, null!);
        HtmlHostRequestToken? token = _startFetch?.Invoke(method, target, body, (response, error) =>
        {
            var pending = _fetches.FirstOrDefault(pair => ReferenceEquals(pair.Value, state));
            if (pending.Value == null || _engine == null) return;
            _fetchCompletions.Enqueue((state, response, error));
            _requestFrame?.Invoke();
        });
        if (token == null) throw new InvalidOperationException("No explicit fetch request handler is configured.");
        state = state with { Token = token };
        _fetches.Add(token.Request.Generation, state);
    }

    internal void DeliverFetchCompletions()
    {
        if (_fetchCompletions.Count == 0 || _engine == null) return;
        var batch = _fetchCompletions.ToArray();
        _fetchCompletions.Clear();
        _start = Stopwatch.GetTimestamp();
        _work = 0;
        foreach (var (state, response, error) in batch)
        {
            var engine = _engine;
            if (engine == null) return;
            if (!_fetches.TryGetValue(state.Token.Request.Generation, out var current) || current != state) continue;
            _fetches.Remove(state.Token.Request.Generation);
            if (error != null) engine.Invoke(state.Reject, error.Message);
            else engine.Invoke(state.Resolve, response!.StatusCode, System.Text.Encoding.UTF8.GetString(response.Body.Span));
            Checkpoint(engine);
        }
        ReportErrors();
    }

    private const string FetchBindings = """
          class Response {
            constructor(text, status) { this._text=String(text); this.status=status|0; this.ok=this.status>=200&&this.status<300; this.headers=Object.freeze({get(){return null},has(){return false},entries(){return [][Symbol.iterator]()}}); this.bodyUsed=false; }
            text(){if(this.bodyUsed)return Promise.reject(new TypeError('Body already consumed'));this.bodyUsed=true;return Promise.resolve(this._text)}
            json(){return this.text().then(text=>JSON.parse(text))}
            clone(){if(this.bodyUsed)throw new TypeError('Body already consumed');return new Response(this._text,this.status)}
          }
          function fetch(input, init={}) {
            let url;
            try { url=input instanceof URL?input.href:new URL(String(input)).href; }
            catch(error) { return Promise.reject(error); }
            const method=String(init.method??'GET').toUpperCase();
            if(!/^[A-Z][A-Z0-9!#$%&'*+.^_`|~-]{0,31}$/.test(method))return Promise.reject(new TypeError('Invalid fetch method'));
            if(init.signal!==undefined)return Promise.reject(new TypeError('AbortSignal-backed fetch is not supported in this slice'));
            let body='';
            if(init.body!==undefined&&init.body!==null){if(typeof init.body==='string')body=init.body;else if(blobData.has(init.body))body=asBlob(init.body).text;else return Promise.reject(new TypeError('Fetch body supports strings and same-realm Blob only'));}
            if(init.headers!==undefined&&init.headers!==null)return Promise.reject(new TypeError('Request headers are unsupported in this slice'));
            if((method==='GET'||method==='HEAD')&&body.length)return Promise.reject(new TypeError('GET and HEAD requests cannot have a body'));
            return new Promise((resolve,reject)=>{
              let settled=false;
              const ok=(status,text)=>{if(!settled){settled=true;resolve(new Response(text,status))}};
              const fail=message=>{if(!settled){settled=true;reject(new TypeError(String(message)))}};
              try { host.fetch(method,url,body,ok,fail); } catch(error) { fail(error?.message??error); }
            });
          }
          class XMLHttpRequest extends EventTarget {
            constructor(){super();this.readyState=0;this.status=0;this.responseText='';this.response=null;this._responseType='';this._method='';this._url='';this._sent=false;}
            get responseType(){return this._responseType}
            set responseType(value){value=String(value);if(value!==''&&value!=='text')throw new TypeError('Only text XHR responses are supported');this._responseType=value}
            get timeout(){return 0}
            set timeout(value){if(Number(value)!==0)throw new TypeError('XHR timeout is unsupported')}
            get withCredentials(){return false}
            set withCredentials(value){if(Boolean(value))throw new TypeError('XHR credentials are unsupported')}
            open(method,url,async=true){if(async===false)throw new TypeError('Synchronous XHR is unsupported');if(this._sent)throw new TypeError('XHR instance already sent');this._method=String(method).toUpperCase();this._url=new URL(String(url)).href;this.readyState=1;this.dispatchEvent(new Event('readystatechange'));}
            setRequestHeader(){throw new TypeError('XHR request headers are unsupported in this slice')}
            getResponseHeader(){return null}
            getAllResponseHeaders(){return ''}
            send(body){if(this.readyState!==1||this._sent)throw new TypeError('XHR is not opened or already sent');this._sent=true;
              fetch(this._url,{method:this._method,body}).then(response=>response.text().then(text=>{this.status=response.status;this.responseText=text;this.response=text;this.readyState=4;this.dispatchEvent(new Event('readystatechange'));this.dispatchEvent(new Event('load'));this.dispatchEvent(new Event('loadend'));}))
                .catch(error=>{this.readyState=4;this.dispatchEvent(new Event('readystatechange'));this.dispatchEvent(new Event('error'));this.dispatchEvent(new Event('loadend'));});
            }
            abort(){throw new TypeError('XHR cancellation is unsupported in this slice')}
          }
          Object.assign(globalThis,{fetch,Response,XMLHttpRequest});
        """;
}
