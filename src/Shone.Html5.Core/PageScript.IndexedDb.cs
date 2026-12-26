using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    // Keep the database code under a separate, fixed parser budget. The
    // installer still runs in the document's sole Jaunt realm.
    private static class DatabaseScript
    {
        internal static readonly JsScript Script = JsCompiler.CompileScript(DatabaseInstaller, new JsCompileOptions
        {
            Timeout = CompileDeadline, MaxSourceLength = DatabaseInstaller.Length, MaxNodes = 32 * 1024, MaxNestingDepth = 96
        });
    }

    private static void BindIndexedDb(JsEngine engine)
    {
        var installer = engine.Evaluate(DatabaseScript.Script);
        engine.SetFunction("__page_idbInstaller", (ref JsCallContext _) => installer);
    }

    private const string IndexedDbBindings = """
          const idbEvents=host.idbInstaller()(EventTarget,Event,DOMException,clonePacket,installTargetHandler,
            callback=>timer(host.internalTask,callback,0,[]));
        """;

    // Page-local, non-persistent storage. Operations are serialized per database.
    // Writes replace immutable records in a transaction snapshot. Only completion
    // publishes the snapshot, including key generators and schema changes.
    private const string DatabaseInstaller = """
        ((EventTarget,Event,DOMException,clonePacket,handler,schedule)=>{
          'use strict';
          const databases=new Map(),states=new WeakMap(),failed=new WeakSet();
          const maxBytes=1048576,maxRows=1024,maxDatabases=8;
          let pending=0,pendingBytes=0;
          function exception(name,message=name){return new DOMException(message,name)}
          function fail(name,message){throw exception(name,message)}
          function requireQuota(ok){if(!ok)fail('QuotaExceededError','Page database limit exceeded')}
          function shortName(value){
            const name=String(value);
            requireQuota(name.length<=256);
            return name;
          }
          function state(api){
            const s=states.get(api);
            if(!s)throw new TypeError('Illegal invocation');
            return s;
          }
          function handle(type,s){
            const api=Object.create(type.prototype);
            states.set(api,s);
            return api;
          }
          function names(values){
            const list=Array.from(values).sort();
            Object.defineProperties(list,{
              contains:{value:name=>list.includes(String(name))},
              item:{value:index=>list[index>>>0]??null}
            });
            return Object.freeze(list);
          }
          function keyType(v){
            if(typeof v==='number'&&!Number.isNaN(v))return 1;
            if(v instanceof Date&&Number.isFinite(v.getTime()))return 2;
            if(typeof v==='string')return 3;
            if(v instanceof ArrayBuffer)return 4;
            if(Array.isArray(v))return 5;
            return 0;
          }
          function key(value,budget={left:4096},depth=0){
            if(depth>12||(budget.left-=16)<0)fail('DataError','Invalid or oversized key');
            if(ArrayBuffer.isView(value)){
              if(value.byteLength>budget.left)fail('DataError');
              value=value.buffer.slice(value.byteOffset,value.byteOffset+value.byteLength);
            }
            switch(keyType(value)){
              case 1:return value;
              case 2:return new Date(value.getTime());
              case 3:if((budget.left-=value.length*2)<0)fail('DataError');return value;
              case 4:if(value.detached||(budget.left-=value.byteLength)<0)fail('DataError');return value.slice(0);
              case 5:{
                if(value.length>128)fail('DataError');
                const result=[];
                for(let i=0;i<value.length;i++)result.push(key(value[i],budget,depth+1));
                return result;
              }
              default:fail('DataError','Invalid key');
            }
          }
          function compare(a,b){
            const kind=keyType(a),order=kind-keyType(b);
            if(order)return order;
            if(kind===4){a=new Uint8Array(a);b=new Uint8Array(b)}
            if(kind>=4){
              for(let i=0;i<Math.min(a.length,b.length);i++){
                const difference=kind===4?a[i]-b[i]:compare(a[i],b[i]);
                if(difference)return difference;
              }
              return a.length-b.length;
            }
            return a<b?-1:a>b?1:0;
          }
          function makeRange(lower,upper,lowerOpen,upperOpen){
            if(lower!==undefined&&upper!==undefined){
              const d=compare(lower,upper);
              if(d>0||d===0&&(lowerOpen||upperOpen))fail('DataError');
            }
            return handle(IDBKeyRange,{lower,upper,lowerOpen:!!lowerOpen,upperOpen:!!upperOpen});
          }
          function matches(r,k){
            if(!r)return true;
            if(r.lower!==undefined&&compare(k,r.lower)<(r.lowerOpen?1:0))return false;
            if(r.upper!==undefined&&compare(k,r.upper)>(r.upperOpen?-1:0))return false;
            return true;
          }
          function query(q,optional=false){
            if(q==null&&optional)return null;
            return state(q instanceof IDBKeyRange?q:IDBKeyRange.only(q));
          }
          class IDBKeyRange {
            constructor(){throw new TypeError('Illegal constructor')}
            static only(v){const k=key(v);return makeRange(k,k,false,false)}
            static lowerBound(v,open=false){return makeRange(key(v),undefined,open,true)}
            static upperBound(v,open=false){return makeRange(undefined,key(v),true,open)}
            static bound(a,b,lo=false,hi=false){return makeRange(key(a),key(b),lo,hi)}
            get lower(){const k=state(this).lower;return k===undefined?k:key(k)}
            get upper(){const k=state(this).upper;return k===undefined?k:key(k)}
            get lowerOpen(){return state(this).lowerOpen}
            get upperOpen(){return state(this).upperOpen}
            includes(v){return matches(state(this),key(v))}
          }
          function path(value){
            if(Array.isArray(value)){
              if(!value.length||value.length>16||value.some(Array.isArray))fail('SyntaxError');
              return Object.freeze(value.map(v=>path(v)));
            }
            const p=shortName(value);
            if(p!==''&&!/^[$A-Z_a-z\u0080-\uFFFF][$\w\u0080-\uFFFF]*(?:\.[$A-Z_a-z\u0080-\uFFFF][$\w\u0080-\uFFFF]*)*$/.test(p))
              fail('SyntaxError','Invalid key path');
            return p;
          }
          function extract(value,p){
            if(Array.isArray(p))return p.map(part=>extract(value,part));
            if(!p)return value;
            for(const part of p.split('.')){
              if(value==null||!Object.hasOwn(value,part))return undefined;
              value=value[part];
            }
            return value;
          }
          function inject(value,p,k){
            const parts=p.split('.');
            for(let i=0;i<parts.length;i++){
              if(!value||typeof value!=='object')fail('DataError');
              const part=parts[i],last=i===parts.length-1;
              if(last||!Object.hasOwn(value,part))
                Object.defineProperty(value,part,{value:last?k:{},configurable:true,enumerable:true,writable:true});
              value=value[part];
            }
          }
          function indexKeys(index,value){
            const v=extract(value,index.path);
            const entries=index.multi&&Array.isArray(v)?v:[v],result=[];
            requireQuota(entries.length<=64);
            for(const item of entries){
              let k;
              try{k=key(item)}catch(e){if(e.name==='DataError')continue;throw e}
              if(!result.some(other=>compare(other,k)===0))result.push(k);
            }
            return result;
          }
          class IDBVersionChangeEvent extends Event {
            constructor(type,init={}){
              super(type,init);
              this.oldVersion=init.oldVersion??0;this.newVersion=init.newVersion??null;
            }
          }
          class IDBRequest extends EventTarget {
            constructor(){super();throw new TypeError('Illegal constructor')}
            get readyState(){return state(this).readyState}
            get result(){const r=state(this);if(r.readyState==='pending')fail('InvalidStateError');return r.result}
            get error(){const r=state(this);if(r.readyState==='pending')fail('InvalidStateError');return r.error}
            get source(){return state(this).source}
            get transaction(){return state(this).transaction}
          }
          class IDBOpenDBRequest extends IDBRequest {}
          function request(source,tx){
            return handle(source?IDBRequest:IDBOpenDBRequest,
              {source,transaction:tx?.api??null,readyState:'pending',error:null,result:undefined});
          }
          function finish(req,result,error=null,event=null){
            const r=state(req);
            r.readyState='done';r.error=error;r.result=result;
            const e=event??(error?new Event('error',{bubbles:true,cancelable:true}):new Event('success'));
            const propagate=req.dispatchEvent(e);
            return failed.has(e)?exception('AbortError'):propagate?error:null;
          }
          function check(tx,write=false){
            if(tx.done||tx.aborting||tx.commit)fail('TransactionInactiveError');
            if(write&&tx.mode==='readonly')fail('ReadOnlyError');
          }
          function enqueueRequest(source,run,size=0,reuse=null){
            const tx=state(source).tx;
            check(tx);
            requireQuota(pending<256&&pendingBytes+size<=4194304);
            const req=reuse??request(source,tx);
            state(req).readyState='pending';
            tx.queue.push({run,size,req});
            pending++;pendingBytes+=size;
            return req;
          }
          function schema(db){
            const tx=state(db).upgrade;
            if(!tx)fail('InvalidStateError','Schema changes require an upgrade transaction');
            check(tx);
            return tx;
          }
          function storeFor(tx,name){
            const store=(tx.stores??tx.db.stores).get(name);
            if(!store)fail('NotFoundError');
            return store;
          }
          class IDBTransaction extends EventTarget {
            constructor(){super();throw new TypeError('Illegal constructor')}
            get db(){return state(this).connection}
            get mode(){return state(this).mode}
            get durability(){return 'default'}
            get error(){return state(this).error}
            get objectStoreNames(){return names(state(this).scope)}
            objectStore(name){
              const tx=state(this);
              check(tx);
              name=shortName(name);
              if(!tx.scope.has(name))fail('NotFoundError');
              if(!tx.handles.has(name)){
                const store=storeFor(tx,name);
                tx.handles.set(name,handle(IDBObjectStore,{tx,name,path:store.path,auto:store.auto,indexes:new Map()}));
              }
              return tx.handles.get(name);
            }
            abort(){
              const tx=state(this);
              if(tx.done||tx.aborting||tx.commit)fail('InvalidStateError');
              tx.aborting=exception('AbortError');
            }
            commit(){
              const tx=state(this);
              if(tx.done||tx.aborting||tx.commit)fail('InvalidStateError');
              tx.commit=true;
            }
          }
          function begin(connection,scope,mode,upgrade=null){
            const db=state(connection).db;
            requireQuota(db.transactions.length<64);
            const tx={db,connection,scope,mode,upgrade,queue:[],handles:new Map(),error:null};
            tx.api=handle(IDBTransaction,tx);
            db.transactions.push(tx);
            if(!upgrade)try{wake(db)}catch(e){db.transactions.pop();throw e}
            return tx;
          }
          function snapshot(tx){
            tx.stores=new Map();
            for(const [name,store] of tx.db.stores){
              const writable=tx.mode!=='readonly'&&(tx.mode==='versionchange'||tx.scope.has(name));
              tx.stores.set(name,writable?{...store,rows:store.rows.slice(),indexes:new Map(store.indexes)}:store);
            }
            tx.bytes=tx.db.bytes;tx.count=tx.db.count;
          }
          function complete(tx){
            const db=tx.db,open=tx.upgrade;
            tx.done=true;
            db.transactions.shift();
            if(open)state(tx.connection).upgrade=null;
            if(!tx.aborting){
              db.stores=tx.stores;db.bytes=tx.bytes;db.count=tx.count;
              if(open)db.version=open.version;
            }
            tx.stores=null;
            if(tx.aborting){
              for(const op of tx.queue){
                pending--;pendingBytes-=op.size;
                finish(op.req,undefined,exception('AbortError'));
              }
              tx.queue.length=0;
              if(open)tx.connection.close();
              tx.api.dispatchEvent(new Event('abort',{bubbles:true}));
            }else tx.api.dispatchEvent(new Event('complete'));
            if(open){
              state(open.req).transaction=null;
              if(tx.aborting||state(tx.connection).closed)finish(open.req,undefined,exception('AbortError'));
              else finish(open.req,tx.connection);
            }
          }
          function step(tx){
            if(!tx.stores)snapshot(tx);
            if(tx.aborting||!tx.queue.length){complete(tx);return}
            const op=tx.queue.shift();
            pending--;pendingBytes-=op.size;
            let result,error=null;
            try{result=op.run(op.req)}catch(e){error=e}
            const reason=finish(op.req,result,error);
            if(reason&&!tx.aborting)tx.aborting=tx.error=reason;
          }
          class IDBDatabase extends EventTarget {
            constructor(){super();throw new TypeError('Illegal constructor')}
            get name(){return state(this).db.name}
            get version(){return state(this).version}
            get objectStoreNames(){const c=state(this);return names((c.upgrade?.stores??c.db.stores).keys())}
            close(){
              const c=state(this);
              if(c.closed)return;
              c.closed=true;c.db.connections.delete(this);
              wake(c.db);
            }
            transaction(scope,mode='readonly',options={}){
              const c=state(this);
              if(c.closed||c.upgrade)fail('InvalidStateError');
              if(mode!=='readonly'&&mode!=='readwrite')throw new TypeError('Invalid transaction mode');
              if(options?.durability&&options.durability!=='default')fail('NotSupportedError','Page storage is volatile');
              const requested=new Set();
              for(const name of typeof scope==='string'?[scope]:scope){
                const s=shortName(name);
                if(!c.db.stores.has(s))fail('NotFoundError');
                requested.add(s);
              }
              if(!requested.size)fail('InvalidAccessError');
              return begin(this,requested,mode).api;
            }
            createObjectStore(name,options={}){
              const tx=schema(this);
              name=shortName(name);
              if(tx.stores.has(name))fail('ConstraintError');
              requireQuota(tx.stores.size<16);
              const p=options?.keyPath==null?null:path(options.keyPath),auto=!!options?.autoIncrement;
              if(auto&&(p===''||Array.isArray(p)))fail('InvalidAccessError');
              tx.stores.set(name,{path:p,auto,next:1,rows:[],indexes:new Map()});
              tx.scope.add(name);
              return tx.api.objectStore(name);
            }
            deleteObjectStore(name){
              const tx=schema(this);
              name=shortName(name);
              const store=storeFor(tx,name);
              for(const row of store.rows){tx.count--;tx.bytes-=row.size}
              tx.stores.delete(name);tx.scope.delete(name);tx.handles.delete(name);
            }
          }
          // Version changes wait for old connections to close, without polling.
          function openStep(db,job){
            const oldVersion=db.version,newVersion=job.remove?null:job.version??(db.version||1);
            const versions={oldVersion,newVersion};
            if((job.remove||newVersion>oldVersion)&&db.connections.size){
              if(!job.blocked){
                job.blocked=true;
                for(const other of Array.from(db.connections))
                  other.dispatchEvent(new IDBVersionChangeEvent('versionchange',versions));
                if(db.connections.size)job.req.dispatchEvent(new IDBVersionChangeEvent('blocked',versions));
              }
              if(db.connections.size||db.transactions.length)return;
            }
            db.opens.shift();pending--;
            if(job.remove){
              db.version=db.bytes=db.count=0;db.stores.clear();
              finish(job.req,undefined,null,new IDBVersionChangeEvent('success',versions));
              return;
            }
            if(newVersion<oldVersion){finish(job.req,undefined,exception('VersionError'));return}
            if(db.connections.size>=32){finish(job.req,undefined,exception('QuotaExceededError'));return}
            const c={db,version:newVersion},connection=handle(IDBDatabase,c);
            db.connections.add(connection);
            if(oldVersion===newVersion){finish(job.req,connection);return}
            job.version=newVersion;
            const tx=c.upgrade=begin(connection,new Set(db.stores.keys()),'versionchange',job);
            snapshot(tx);
            state(job.req).transaction=tx.api;
            const err=finish(job.req,connection,null,new IDBVersionChangeEvent('upgradeneeded',versions));
            if(err)tx.aborting=tx.error=err;
          }
          function wake(db){
            if(db.scheduled)return;
            const open=db.opens[0];
            if(!db.transactions.length){
              if(!open){
                if(!db.version&&databases.get(db.name)===db)databases.delete(db.name);
                return;
              }
              if(open.blocked&&db.connections.size)return;
            }
            db.scheduled=true;
            try{
              schedule(()=>{
                try{
                  if(db.transactions.length)step(db.transactions[0]);
                  else openStep(db,db.opens[0]);
                }finally{db.scheduled=false;wake(db)}
              });
            }catch(e){db.scheduled=false;throw e}
          }
          function start(name,version,remove){
            name=shortName(name);
            requireQuota(pending<256);
            let db=databases.get(name);
            if(!db){
              requireQuota(databases.size<maxDatabases);
              db={name,version:0,connections:new Set(),stores:new Map(),opens:[],transactions:[],count:0,bytes:0};
              databases.set(name,db);
            }
            const req=request(null,null);
            db.opens.push({req,version,remove});pending++;
            try{wake(db)}catch(e){db.opens.pop();pending--;if(!db.version&&!db.opens.length)databases.delete(name);throw e}
            return req;
          }
          class IDBFactory {
            constructor(){throw new TypeError('Illegal constructor')}
            open(name,version){
              if(!arguments.length||this!==indexedDB)throw new TypeError('Expected database name');
              if(version!==undefined&&(!Number.isSafeInteger(version=Number(version))||version<1))
                throw new TypeError('Invalid database version');
              return start(name,version,false);
            }
            deleteDatabase(name){
              if(!arguments.length||this!==indexedDB)throw new TypeError('Expected database name');
              return start(name,undefined,true);
            }
            async databases(){
              const result=[];
              for(const db of databases.values())if(db.version)result.push({name:db.name,version:db.version});
              return result;
            }
            cmp(a,b){return Math.sign(compare(key(a),key(b)))}
          }
          function sourceInfo(source,write=false,executing=false){
            const s=state(source),owner=s.store??source,meta=state(owner);
            if(!executing)check(s.tx,write);
            if(s.tx.handles.get(meta.name)!==owner)fail('InvalidStateError');
            if(s.store&&meta.indexes.get(s.name)!==source)fail('InvalidStateError');
            return {tx:s.tx,store:storeFor(s.tx,meta.name),index:s.index};
          }
          function save(source,value,given,insert,cursorKey){
            const {tx,store}=sourceInfo(source,true);
            const packet=clonePacket(value),p=store.path;
            if(p!==null&&given!==undefined)fail('DataError');
            const raw=p===null?given:extract(packet.value,p);
            const budget={left:4096};
            let k=raw===undefined?undefined:key(raw,budget);
            if(k===undefined&&!store.auto)fail('DataError');
            if(cursorKey!==undefined&&(k===undefined||compare(k,cursorKey)!==0))fail('DataError');
            const size=packet.size+4096-budget.left+32;
            return enqueueRequest(source,()=>{
              const data=sourceInfo(source,false,true).store;
              if(k===undefined){
                if(!Number.isSafeInteger(data.next))fail('ConstraintError');
                k=data.next;
                if(p!==null)inject(packet.value,p,k);
              }
              const pos=data.rows.findIndex(row=>compare(row.key,k)===0);
              if(insert&&pos>=0)fail('ConstraintError');
              const total=tx.bytes+size-(data.rows[pos]?.size??0);
              requireQuota(total<=maxBytes&&(pos>=0||tx.count<maxRows));
              for(const idx of data.indexes.values()){
                const ks=indexKeys(idx,packet.value);
                if(!idx.unique||!ks.length)continue;
                for(const row of data.rows)
                  if(compare(row.key,k)!==0&&indexKeys(idx,row.value).some(a=>ks.some(b=>compare(a,b)===0)))fail('ConstraintError');
              }
              if(data.auto&&typeof k==='number'&&k>=data.next)data.next=Math.floor(k)+1;
              const row={key:k,value:packet.value,size};
              if(pos>=0)data.rows[pos]=row;else{data.rows.push(row);tx.count++}
              tx.bytes=total;
              return key(k);
            },size);
          }
          function remove(source,q){
            const {tx}=sourceInfo(source,true);
            return enqueueRequest(source,()=>{
              const data=sourceInfo(source,false,true).store;
              data.rows=data.rows.filter(row=>{
                if(!matches(q,row.key))return true;
                tx.bytes-=row.size;tx.count--;return false;
              });
            });
          }
          // Index entries are derived from the transaction's current records,
          // so an uncommitted write is visible to subsequent indexed reads.
          function entries(source,q,direction='next'){
            const {store,index}=sourceInfo(source,false,true),rows=[];
            for(const row of store.rows){
              const keys=index?indexKeys(index,row.value):[row.key];
              for(const k of keys)if(matches(q,k)){
                requireQuota(rows.length<4096);
                rows.push({k,row});
              }
            }
            const reverse=direction.startsWith('prev'),unique=direction.endsWith('unique');
            rows.sort((a,b)=>compare(a.k,b.k)*(reverse?-1:1)||compare(a.row.key,b.row.key)*(reverse&&!unique?-1:1));
            return unique?rows.filter((entry,i)=>i===0||compare(entry.k,rows[i-1].k)!==0):rows;
          }
          function read(source,q,kind,limit){
            sourceInfo(source);
            const range=query(q,kind!=='get'&&kind!=='getKey');
            if(limit!==undefined&&(!Number.isInteger(limit=Number(limit))||limit<0||limit>4294967295))
              throw new TypeError('Invalid record count');
            return enqueueRequest(source,()=>{
              const list=entries(source,range);
              if(kind==='count')return list.length;
              if(kind==='get')return list.length?clonePacket(list[0].row.value).value:undefined;
              if(kind==='getKey')return list.length?key(list[0].row.key):undefined;
              const result=[];
              let bytes=0;
              for(const {row} of list){
                if(limit&&result.length>=limit)break;
                bytes+=row.size;
                requireQuota(bytes<=4194304);
                result.push(kind==='getAll'?clonePacket(row.value).value:key(row.key));
              }
              return result;
            });
          }
          function cursor(source,q,direction='next',keysOnly=false){
            sourceInfo(source);
            if(!['next','prev','nextunique','prevunique'].includes(direction))throw new TypeError('Invalid cursor direction');
            const c={source,direction,keysOnly,range:query(q,true),reverse:direction.startsWith('prev')};
            c.api=handle(keysOnly?IDBCursor:IDBCursorWithValue,c);
            return advance(c,1);
          }
          function advance(c,n,target){
            if(c.req){
              sourceInfo(c.source);
              if(!c.current)fail('InvalidStateError');
            }
            const sign=c.reverse?-1:1;
            if(target!==undefined){
              target=key(target);
              if(compare(target,c.k)*sign<=0)fail('DataError');
            }
            c.current=false;
            return enqueueRequest(c.source,req=>{
              c.req=req;
              const list=entries(c.source,c.range,c.direction);
              for(const {k,row} of list){
                if(target!==undefined&&compare(k,target)*sign<0)continue;
                if(c.primary!==undefined){
                  const cmp=compare(k,c.k)*sign;
                  if(cmp<0||cmp===0&&(c.direction.endsWith('unique')||compare(row.key,c.primary)*sign<=0))continue;
                }
                if(--n>0)continue;
                c.k=k;c.primary=row.key;
                if(!c.keysOnly)c.value=clonePacket(row.value).value;
                c.current=true;
                return c.api;
              }
              return null;
            },0,c.req);
          }
          class IDBCursor {
            constructor(){throw new TypeError('Illegal constructor')}
            get request(){return state(this).req}
            get source(){return state(this).source}
            get direction(){return state(this).direction}
            get key(){return key(state(this).k)}
            get primaryKey(){return key(state(this).primary)}
            continue(k){advance(state(this),1,k)}
            advance(n){
              if(!Number.isInteger(n=Number(n))||n<1||n>4294967295)throw new TypeError('Invalid advance count');
              advance(state(this),n);
            }
            update(value){
              const c=state(this);
              if(!c.current||c.keysOnly)fail('InvalidStateError');
              const store=state(c.source).store??c.source;
              return save(store,value,store.keyPath===null?c.primary:undefined,false,c.primary);
            }
            delete(){
              const c=state(this);
              if(!c.current||c.keysOnly)fail('InvalidStateError');
              return remove(state(c.source).store??c.source,query(c.primary));
            }
          }
          class IDBCursorWithValue extends IDBCursor {get value(){return state(this).value}}
          class IDBIndex {
            constructor(){throw new TypeError('Illegal constructor')}
            get objectStore(){return state(this).store}
            get name(){return state(this).name}
            get keyPath(){return state(this).index.path}
            get unique(){return state(this).index.unique}
            get multiEntry(){return state(this).index.multi}
          }
          class IDBObjectStore {
            constructor(){throw new TypeError('Illegal constructor')}
            get transaction(){return state(this).tx.api}
            get name(){return state(this).name}
            get keyPath(){return state(this).path}
            get autoIncrement(){return state(this).auto}
            get indexNames(){const s=state(this);return names(storeFor(s.tx,s.name).indexes.keys())}
            index(name){
              const s=state(this),{store}=sourceInfo(this);
              name=shortName(name);
              const index=store.indexes.get(name);
              if(!index)fail('NotFoundError');
              if(!s.indexes.has(name))s.indexes.set(name,handle(IDBIndex,{tx:s.tx,name,index,store:this}));
              return s.indexes.get(name);
            }
            createIndex(name,keyPath,options={}){
              if(arguments.length<2)throw new TypeError('Expected index name and key path');
              const {store,tx}=sourceInfo(this);
              schema(tx.connection);
              name=shortName(name);
              if(store.indexes.has(name))fail('ConstraintError');
              requireQuota(store.indexes.size<8);
              const index={path:path(keyPath),multi:!!options?.multiEntry,unique:!!options?.unique};
              if(index.multi&&Array.isArray(index.path))fail('InvalidAccessError');
              if(index.unique){
                const values=[];
                for(const row of store.rows){
                  for(const k of indexKeys(index,row.value)){
                    requireQuota(values.length<4096);
                    values.push(k);
                  }
                }
                values.sort(compare);
                if(values.some((v,i)=>i>0&&compare(v,values[i-1])===0))fail('ConstraintError');
              }
              store.indexes.set(name,index);
              return this.index(name);
            }
            deleteIndex(name){
              const {tx,store}=sourceInfo(this);
              schema(tx.connection);
              name=shortName(name);
              if(!store.indexes.delete(name))fail('NotFoundError');
              state(this).indexes.delete(name);
            }
            add(value,k){return save(this,value,k,true)}
            put(value,k){return save(this,value,k,false)}
            clear(){return remove(this,null)}
            delete(k){return remove(this,query(k))}
          }
          for(const proto of [IDBObjectStore.prototype,IDBIndex.prototype]){
            for(const kind of ['get','getKey','getAll','getAllKeys','count'])
              Object.defineProperty(proto,kind,{configurable:true,writable:true,value:function(q,limit){
                return read(this,q,kind,kind.startsWith('getAll')?limit:undefined);
              }});
            Object.defineProperties(proto,{
              openCursor:{configurable:true,writable:true,value:function(q,direction){return cursor(this,q,direction)}},
              openKeyCursor:{configurable:true,writable:true,value:function(q,direction){return cursor(this,q,direction,true)}}
            });
          }
          handler(IDBRequest.prototype,'success');
          handler(IDBOpenDBRequest.prototype,'upgradeneeded');
          handler(IDBOpenDBRequest.prototype,'blocked');
          handler(IDBTransaction.prototype,'complete');
          handler(IDBDatabase.prototype,'versionchange');
          const indexedDB=Object.create(IDBFactory.prototype);
          const constructors={IDBFactory,IDBDatabase,IDBOpenDBRequest,IDBRequest,IDBTransaction,IDBObjectStore,
            IDBIndex,IDBKeyRange,IDBCursor,IDBCursorWithValue,IDBVersionChangeEvent};
          for(const [name,type] of Object.entries(constructors))
            Object.defineProperty(type.prototype,Symbol.toStringTag,{value:name,configurable:true});
          Object.assign(globalThis,constructors,{indexedDB});
          return {
            usage(){
              let bytes=0;
              for(const db of databases.values())bytes+=db.bytes;
              return {bytes,quota:maxBytes*maxDatabases};
            },
            appendParents(path,target){
              const s=states.get(target);
              if(!s)return;
              if(s.transaction)path.push(s.transaction,state(s.transaction).connection);
              else if(s.connection)path.push(s.connection);
            },
            handlerFailed(event){if(states.has(event.target))failed.add(event)}
          };
        })
        """;
}
