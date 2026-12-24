namespace Shone.Html5;

internal sealed partial class PageScript
{
    internal void QueueHashChange(string oldHash, string newHash)
    {
        if (oldHash == newHash) return;
        if (!_hashChangePending) _hashOld = oldHash;
        _hashNew = newHash;
        _hashChangePending = true;
        _requestFrame?.Invoke();
    }

    private void DeliverHashChange(Jaunt.JsEngine engine)
    {
        if (!_hashChangePending) return;
        _hashChangePending = false;
        try { DispatchEvent(engine, "hashchange", -1); }
        finally { _hashOld = _hashNew = ""; }
    }

    private const string NavigationBindings = """
          class Location {
            get href(){return host.environment('href')}
            get origin(){return host.environment('origin')}
            get hostname(){return host.environment('domain')}
            set href(value){this.assign(value)}
            assign(value){
              const url=String(value);
              if(url.startsWith('#'))this.hash=url;
              else host.navigate(url,'GET','',false);
            }
            replace(value){host.navigate(String(value),'GET','',true)}
            get hash() { return host.locationHash(); }
            set hash(value) { host.navigateFragment(String(value)); }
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
          Object.assign(globalThis,{location:new Location(),history:new History()});
        """;
}
