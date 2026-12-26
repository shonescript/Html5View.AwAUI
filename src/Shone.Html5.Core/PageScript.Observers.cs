using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    private DomTree? _observerDom;
    private JsFunction? _flushMutations;
    private bool MutationsPending => _observerDom?.Mutations?.Pending == true;

    private static JsValue HandleArray(ref JsCallContext c, int[]? ids)
    {
        if (ids == null) return c.CreateArray([]);
        var result = new JsValue[ids.Length];
        for (int i = 0; i < ids.Length; i++) result[i] = ids[i];
        return c.CreateArray(result);
    }

    private void BindObservers(JsEngine engine, DomTree dom)
    {
        _observerDom = dom;
        BindLayoutObservers(engine);
        engine.SetFunction<JsValue>("__page_mutationFlush", callback => _flushMutations = JsFunction.FromValue(engine, callback));
        engine.SetFunction<bool>("__page_mutationPending", () => MutationsPending);
        engine.SetFunction("__page_componentCandidates", (ref JsCallContext c) =>
        {
            var handles = dom.ComponentCandidates(c.GetInt32(0), c.ArgumentCount > 1 ? c.GetString(1) : null);
            return handles.Length == 0 ? default : HandleArray(ref c, handles);
        });
        engine.SetFunction("__page_observe", (ref JsCallContext c) =>
        {
            HashSet<string>? filter = null;
            if (c.GetBoolean(3))
            {
                filter = new(StringComparer.Ordinal);
                for (int i = 4; i < c.ArgumentCount; i++) filter.Add(c.GetString(i)!);
            }
            var mutations = dom.Mutations ??= new DomMutations(dom, () => { if (!_running) _requestFrame?.Invoke(); });
            mutations.Observe(c.GetInt32(0), c.GetInt32(1), (DomMutations.Options)c.GetInt32(2), filter);
            return default;
        });
        engine.SetFunction<int>("__page_disconnect", id =>
        {
            dom.Mutations?.Disconnect(id);
            if (dom.Mutations?.Empty == true) dom.Mutations = null;
        });
        engine.SetFunction("__page_mutationBatch", (ref JsCallContext c) => HandleArray(ref c, dom.Mutations?.BeginDelivery()));
        engine.SetFunction("__page_records", (ref JsCallContext c) =>
        {
            var records = dom.Mutations?.Take(c.GetInt32(0), c.GetBoolean(1)) ?? [];
            if (records.Length == 0) return default;
            if (c.ArgumentCount > 2 && c.GetBoolean(2)) return true;
            var entries = new JsValue[records.Length];
            for (int i = 0; i < records.Length; i++)
            {
                var r = records[i];
                entries[i] = c.CreateArray([r.Type, r.Target, r.Name, r.Old, HandleArray(ref c, r.Added),
                    HandleArray(ref c, r.Removed), r.Previous, r.Next, r.Namespace]);
            }
            return c.CreateArray(entries);
        });
    }

    // Mutations made by the parser or the .NET host have no JS stack. Drain them at
    // the next turn boundary, before any new script/event and never inside a DOM edit.
    private void FlushHostMutations(JsEngine engine)
    {
        try
        {
            engine.Invoke(_flushMutations!);
            Checkpoint(engine);
            ReportErrors();
        }
        catch { Exit(engine); throw; }
    }

    private void ReleaseObservers()
    {
        if (_observerDom != null) _observerDom.Mutations = null;
        _observerDom = null;
        _flushMutations = _resizeStep = _sampleIntersections = _intersectionTask = null;
    }

    private const string ObserverBindings = """
          const mutationStates=new WeakMap(), activeMutations=new Map(), slotObservers=new WeakSet();
          let observerSerial=0, mutationQueued=false;
          function recordsFor(id,delivering){
            const batch=host.records(id,delivering);
            if(!batch)return [];
            return batch.map(r=>({
              type:r[0],target:node(r[1]),attributeName:r[2],attributeNamespace:r[8],oldValue:r[3],
              addedNodes:collection(doc,false,undefined,r[4]),removedNodes:collection(doc,false,undefined,r[5]),
              previousSibling:node(r[6]),nextSibling:node(r[7])
            }));
          }
          function drainComponentReactions(id,delivering){
            const batch=host.records(id,delivering);
            if(batch){
              try{processReactions(batch)}catch(error){host.report(error)}
            }
          }
          function notifyMutations(){
            mutationQueued=false;
            for(const id of host.mutationBatch()){
              const observer=activeMutations.get(id);
              if(!observer)continue;
              // Internal slot consumers only need a wake-up. Component reactions
              // consume stable handles directly, without materializing NodeLists.
              if(observer===componentObserver){
                drainComponentReactions(id,true);
                continue;
              }
              if(slotObservers.has(observer)){
                if(host.records(id,true,true)){
                  try{mutationStates.get(observer).callback()}catch(error){host.report(error)}
                }
                continue;
              }
              const records=recordsFor(id,true);
              if(records.length){
                try{mutationStates.get(observer).callback.call(observer,records,observer)}catch(error){host.report(error)}
              }
            }
          }
          // Only the journal decides whether a mutation occurred. At the return edge
          // of a DOM write, enqueue one job on Jaunt's existing Promise FIFO.
          function scheduleMutations(){
            if(componentObserverId)drainComponentReactions(componentObserverId,false);
            if(!mutationQueued && host.mutationPending()){
              mutationQueued=true;
              enqueue(notifyMutations);
            }
          }
          host.mutationFlush(scheduleMutations);
          const writeBindings=Object.create(null);
          function monitorWrites(enabled){
            for(const key of ['setText','setAttr','setAttrNS','setStyle','setHtml','setOuterHtml','markup','insert','append','remove','activate','tableEdit','placePart','write']){
              if(!enabled){host[key]=writeBindings[key];continue}
              const write=writeBindings[key]=host[key];
              host[key]=(...args)=>{try{return write(...args)}finally{scheduleMutations()}};
            }
          }
          class MutationObserver {
            constructor(callback){
              if(typeof callback!=='function')throw new TypeError('Expected a MutationCallback');
              mutationStates.set(this,{callback,id:++observerSerial});
            }
            observe(target,options={}){
              const key=idOf(target), {id}=mutationStates.get(this);
              let {childList,attributes,characterData,subtree,attributeOldValue,characterDataOldValue,attributeFilter}=options;
              if(attributes===undefined)attributes=attributeOldValue!==undefined||attributeFilter!==undefined;
              if(characterData===undefined)characterData=characterDataOldValue!==undefined;
              if(!(childList||attributes||characterData)||(!attributes&&(attributeOldValue||attributeFilter!==undefined))||(!characterData&&characterDataOldValue))
                throw new TypeError('Invalid MutationObserver options');
              const flags=(childList?1:0)|(attributes?2:0)|(characterData?4:0)|(subtree?8:0)|(attributeOldValue?16:0)|(characterDataOldValue?32:0);
              const filter=[];
              if(attributeFilter!==undefined){
                if(typeof attributeFilter==='string')throw new TypeError('Expected an attribute filter sequence');
                let chars=0;
                for(const entry of attributeFilter){
                  const name=String(entry);
                  chars+=name.length;
                  if(filter.length===128||chars>4096)throw new RangeError('Attribute filter limit exceeded');
                  filter.push(name);
                }
              }
              host.observe(id,key,flags,attributeFilter!==undefined,...filter);
              if(!activeMutations.size)monitorWrites(true);
              activeMutations.set(id,this);
            }
            disconnect(){
              const {id}=mutationStates.get(this);
              if(activeMutations.delete(id)){
                host.disconnect(id);
                if(!activeMutations.size)monitorWrites(false);
              }
            }
            takeRecords(){return recordsFor(mutationStates.get(this).id,false)}
          }
          Object.assign(globalThis,{MutationObserver});
        """ + LayoutObserverBindings;
}
