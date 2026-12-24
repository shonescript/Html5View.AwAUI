namespace Shone.Html5;

internal sealed partial class PageScript
{
    private readonly Queue<(string Old, string New)> _hashChanges = [];

    internal void QueueHashChange(string oldHash, string newHash)
    {
        if (oldHash == newHash) return;
        if (_hashChanges.Count >= 128)
        {
            var first = _hashChanges.Peek();
            _hashChanges.Clear();
            oldHash = first.Old;
        }
        _hashChanges.Enqueue((oldHash, newHash));
        if (_hashChanges.Count == 1) _requestFrame?.Invoke();
    }

    private void DeliverHashChange(Jaunt.JsEngine engine)
    {
        if (_hashChanges.Count == 0) return;
        int count = _hashChanges.Count;
        try
        {
            while (count-- > 0 && _hashChanges.TryDequeue(out var pair))
            {
                (_hashOld, _hashNew) = pair;
                DispatchEvent(engine, "hashchange", -1);
            }
        }
        finally { _hashOld = _hashNew = ""; }
    }

    private const string NavigationBindings = """
          class HashChangeEvent extends Event {
            constructor(type,options={}){
              super(type,options);
              this.oldURL=semanticString(options.oldURL??'');
              this.newURL=semanticString(options.newURL??'');
            }
          }
          class Location {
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
          class History {
            get length() { return host.historyLength(); }
            back() { host.historyBack(); }
            forward() { host.historyForward(); }
            go(delta=0) {
              delta=Number(delta);
              if (!Number.isInteger(delta) || delta < -1 || delta > 1) throw new RangeError('Only adjacent same-document history steps are supported');
              if (delta < 0) host.historyBack(); else if (delta > 0) host.historyForward();
            }
            pushState() { throw new TypeError('pushState is not supported'); }
            replaceState() { throw new TypeError('replaceState is not supported'); }
          }
          const currentLocation=new Location();
          Object.defineProperty(globalThis,'location',{enumerable:true,get(){return currentLocation},
            set(value){currentLocation.assign(value)}});
          Object.assign(globalThis,{HashChangeEvent,Location,History,history:new History(),
            open(url='',target='_blank'){
              url=semanticString(url);target=semanticString(target);
              if(!['_self','_top','_parent'].includes(target.toLowerCase())&&(!target||target!==globalThis.name))return null;
              if(url)currentLocation.assign(url);
              return globalThis;
            }
          });
        """;
}
