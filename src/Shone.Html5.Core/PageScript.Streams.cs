namespace Shone.Html5;

internal sealed partial class PageScript
{
    private const string StreamBindings = """
          class ReadableStream {
            constructor(source={}){
              this._source=source;
              this._queue=[];this._pending=[];this._closed=false;this._failed=false;
              this._controller={
                get desiredSize(){return stream._failed?null:stream._closed?0:1-stream._queue.length},
                enqueue:value=>{
                  if(this._closed)throw new TypeError('Closed stream');
                  const next=this._pending.shift();
                  if(next){
                    next.resolve({done:false,value});
                    // Enqueue may arrive from a task after pull() already returned.
                    if(this._pending.length)this._pull();
                  }
                  else {
                    if(this._queue.length>=4096)throw new RangeError('Stream queue limit exceeded');
                    this._queue.push(value);
                  }
                },
                close:()=>{
                  if(this._closed)throw new TypeError('Closed stream');
                  this._closed=true;
                  for(const waiter of this._pending.splice(0))waiter.resolve({done:true,value:undefined});
                },
                error:reason=>{
                  if(this._closed)return;
                  this._failed=this._closed=true;this._error=reason;this._queue=[];
                  for(const waiter of this._pending.splice(0))waiter.reject(reason);
                }
              };
              const stream=this;
              Promise.resolve(source.start?.(this._controller)).then(()=>{
                this._ready=true;this._pull();
              },this._controller.error);
            }
            get locked(){return !!this._reader}
            _pull(){
              if(!this._ready||this._pulling||this._closed||!this._pending.length||!this._source.pull)return;
              this._pulling=true;
              const first=this._pending[0];
              Promise.resolve().then(()=>this._closed||!this._pending.length?undefined:this._source.pull(this._controller)).then(()=>{
                this._pulling=false;
                if(this._pending[0]!==first)this._pull();
              },this._controller.error);
            }
            _read(){
              this._disturbed=true;
              if(this._failed)return Promise.reject(this._error);
              if(this._queue.length)return Promise.resolve({value:this._queue.shift(),done:false});
              if(this._closed)return Promise.resolve({done:true,value:undefined});
              return new Promise((resolve,reject)=>{
                if(this._pending.length>=4096)throw new RangeError('Reader queue limit exceeded');
                this._pending.push({resolve,reject});this._pull();
              });
            }
            async _cancel(reason){
              this._disturbed=true;
              if(this._failed)throw this._error;
              this._queue=[];
              if(this._closed)return;
              this._controller.close();
              await this._source.cancel?.(reason);
            }
            async cancel(reason){
              if(this.locked)throw new TypeError('Reader attached');
              return this._cancel(reason);
            }
            getReader(options={}){
              if(options?.mode!==undefined)throw new TypeError('Only default readers are supported');
              if(this.locked)throw new TypeError('Reader attached');
              const check=()=>{if(this._reader!==reader)throw new TypeError('Released reader')};
              const reader={
                read:async()=>{check();return this._read()},
                cancel:async reason=>{check();return this._cancel(reason)},
                releaseLock:()=>{
                  if(this._reader!==reader)return;
                  this._reader=null;
                  for(const waiter of this._pending.splice(0))waiter.reject(new TypeError('Released reader'));
                }
              };
              return this._reader=reader;
            }
            values(options={}){
              const preventCancel=!!options?.preventCancel,reader=this.getReader();
              let done=false;
              return {
                async next(){
                  if(done)return {value:undefined,done:true};
                  try{
                    const item=await reader.read();
                    if(item.done){done=true;reader.releaseLock()}
                    return item;
                  }catch(error){done=true;reader.releaseLock();throw error}
                },
                async return(value){
                  if(!done){
                    done=true;
                    try{if(!preventCancel)await reader.cancel(value)}finally{reader.releaseLock()}
                  }
                  return {value,done:true};
                },
                [Symbol.asyncIterator](){return this}
              };
            }
            [Symbol.asyncIterator](options){return this.values(options)}
            async pipeTo(destination,options={}){
              if(!(destination instanceof WritableStream)||destination.locked)throw new TypeError('Invalid destination');
              const signal=options?.signal,state=signal==null?null:signals.get(signal);
              if(signal!=null&&!state)throw new TypeError('Expected AbortSignal');
              const preventClose=!!options?.preventClose,preventCancel=!!options?.preventCancel,preventAbort=!!options?.preventAbort;
              const reader=this.getReader();
              let writer,rejectPending;
              const abort=()=>rejectPending?.(state.reason);
              // Keep only the current read or write subscribed. Reusing a pending
              // Promise.race branch would retain a handler for every earlier chunk.
              const wait=operation=>!state?operation:new Promise((resolve,reject)=>{
                rejectPending=reject;
                Promise.resolve(operation).then(resolve,reject);
                if(state.aborted)abort();
              });
              try{
                state?.actions.add(abort);
                writer=destination.getWriter();
                if(state?.aborted)throw state.reason;
                for(;;){
                  const item=await wait(reader.read());
                  if(state?.aborted)throw state.reason;
                  if(item.done)break;
                  await wait(writer.write(item.value));
                  if(state?.aborted)throw state.reason;
                }
                if(!preventClose)await wait(writer.close());
              }catch(error){
                const cleanup=[];
                if(!preventCancel)cleanup.push(reader.cancel(error).catch(()=>{}));
                if(writer&&!preventAbort)cleanup.push(writer.abort(error).catch(()=>{}));
                await Promise.all(cleanup);
                throw error;
              }finally{state?.actions.delete(abort);reader.releaseLock();writer?.releaseLock()}
            }
            pipeThrough(pair,options){
              const {writable,readable}=pair;
              if(!(readable instanceof ReadableStream)||!(writable instanceof WritableStream)||this.locked||writable.locked)
                throw new TypeError('Invalid stream pair');
              if(options?.signal!=null&&!signals.has(options.signal))throw new TypeError('Expected AbortSignal');
              this.pipeTo(writable,options).catch(()=>{});
              return readable;
            }
          }
          class WritableStream {
            constructor(sink={}){
              this._sink=sink;this._tail=Promise.resolve(sink.start?.());this._closed=false;this._queued=0;
            }
            get locked(){return !!this._writer}
            async abort(reason){
              const writer=this.getWriter();
              try{await writer.abort(reason)}finally{writer.releaseLock()}
            }
            async close(){
              const writer=this.getWriter();
              try{await writer.close()}finally{writer.releaseLock()}
            }
            getWriter(){
              if(this.locked)throw new TypeError('Writer attached');
              const queue=(method,value)=>{
                if(this._writer!==writer||this._closed)return Promise.reject(new TypeError('Writer unavailable'));
                if(method==='write'&&this._queued>=4096)return Promise.reject(new RangeError('Writer queue limit exceeded'));
                if(method!=='write')this._closed=true;
                this._queued++;
                const next=this._tail.then(()=>this._sink[method]?.(value));
                return this._tail=next.then(()=>{this._queued--},error=>{this._queued--;throw error});
              };
              const writer={
                write:value=>queue('write',value),close:()=>queue('close'),abort:reason=>queue('abort',reason),
                releaseLock:()=>{if(this._writer===writer)this._writer=null}
              };
              return this._writer=writer;
            }
          }
          class TransformStream {
            constructor(transformer={}){
              let control,ready;
              this.readable=new ReadableStream({start(c){control=c;return ready=Promise.resolve(transformer.start?.(c))}});
              this.writable=new WritableStream({
                start:()=>ready,
                async write(value){
                  try {
                    if(transformer.transform)await transformer.transform(value,control);
                    else control.enqueue(value);
                  }catch(error){control.error(error);throw error}
                },
                async close(){
                  try{await transformer.flush?.(control);control.close()}
                  catch(error){control.error(error);throw error}
                },
                abort:reason=>control.error(reason)
              });
            }
          }
          class TextDecoderStream extends TransformStream {
            constructor(label,options){
              const decoder=new TextDecoder(label,options);
              super({
                transform(chunk,controller){
                  const text=decoder.decode(chunk,{stream:true});
                  if(text)controller.enqueue(text);
                },
                flush(controller){const text=decoder.decode();if(text)controller.enqueue(text)}
              });
              this.encoding=decoder.encoding;
              this.fatal=decoder.fatal;
              this.ignoreBOM=decoder.ignoreBOM;
            }
          }
          class TextEncoderStream extends TransformStream {
            constructor(){
              const encoder=new TextEncoder();
              let carry='';
              super({
                transform(value,controller){
                  let text=carry+semanticString(value);
                  const last=text.charCodeAt(text.length-1);
                  carry=last>=0xd800&&last<=0xdbff?text.slice(-1):'';
                  if(carry)text=text.slice(0,-1);
                  if(text)controller.enqueue(encoder.encode(text));
                },
                flush(controller){if(carry)controller.enqueue(encoder.encode(carry))}
              });
              this.encoding=encoder.encoding;
            }
          }
          function zipTransform(format,operation){
            if(format!=='gzip')throw new TypeError('Unsupported compression format');
            let chunks=[],size=0;
            return {
              transform(value){
                const bytes=byteView(value);
                if(bytes.length>4194304-size)throw new TypeError('Compression input limit exceeded');
                if(!bytes.length)return;
                if(chunks.length>=4096)throw new TypeError('Compression chunk limit exceeded');
                size+=bytes.length;chunks.push(bytes.slice());
              },
              flush(controller){
                const bytes=joinBytes(chunks);chunks=[];
                const out=host.binary(operation,...binaryChunks(bytes));
                controller.enqueue(joinBytes(out.map(part=>Uint8Array.fromBase64(part))));
              }
            };
          }
          class CompressionStream extends TransformStream {
            constructor(format){super(zipTransform(format,'gzip'))}
          }
          class DecompressionStream extends TransformStream {
            constructor(format){super(zipTransform(format,'gunzip'))}
          }
          Object.assign(globalThis,{ReadableStream,WritableStream,TransformStream,TextEncoderStream,TextDecoderStream,CompressionStream,DecompressionStream});
        """;
}
