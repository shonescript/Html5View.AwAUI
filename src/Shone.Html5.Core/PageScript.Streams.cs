namespace Shone.Html5;

internal sealed partial class PageScript
{
    private const string StreamBindings = """
          class ReadableStream {
            constructor(source={}){
              this._source=source;
              this._queue=[];this._pending=[];this._closed=false;this._failed=false;
              this._controller={
                enqueue:value=>{
                  if(this._closed)throw new TypeError('Closed stream');
                  const next=this._pending.shift();
                  if(next)next.resolve({done:false,value});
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
              Promise.resolve(source.start?.(this._controller)).then(()=>{
                this._ready=true;this._pull();
              },this._controller.error);
            }
            get locked(){return !!this._reader}
            _pull(){
              if(!this._ready||this._pulling||this._closed||!this._pending.length||!this._source.pull)return;
              this._pulling=true;
              Promise.resolve().then(()=>this._source.pull(this._controller)).then(()=>{
                this._pulling=false;this._pull();
              },this._controller.error);
            }
            _read(){
              if(this._failed)return Promise.reject(this._error);
              if(this._queue.length)return Promise.resolve({value:this._queue.shift(),done:false});
              if(this._closed)return Promise.resolve({done:true,value:undefined});
              return new Promise((resolve,reject)=>{
                if(this._pending.length>=4096)throw new RangeError('Reader queue limit exceeded');
                this._pending.push({resolve,reject});this._pull();
              });
            }
            async _cancel(reason){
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
            getReader(){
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
            async pipeTo(destination,options={}){
              if(destination.locked)throw new TypeError('Destination locked');
              const reader=this.getReader(),writer=destination.getWriter();
              try{
                for(;;){
                  const item=await reader.read();if(item.done)break;
                  await writer.write(item.value);
                }
                if(!options.preventClose)await writer.close();
              }catch(error){
                if(!options.preventCancel)await reader.cancel(error).catch(()=>{});
                if(!options.preventAbort)await writer.abort(error).catch(()=>{});
                throw error;
              }finally{reader.releaseLock();writer.releaseLock()}
            }
            pipeThrough(pair,options){this.pipeTo(pair.writable,options).catch(()=>{});return pair.readable}
          }
          class WritableStream {
            constructor(sink={}){
              this._sink=sink;this._tail=Promise.resolve(sink.start?.());this._closed=false;
            }
            get locked(){return !!this._writer}
            getWriter(){
              if(this.locked)throw new TypeError('Writer attached');
              const queue=(method,value)=>{
                if(this._writer!==writer||this._closed)return Promise.reject(new TypeError('Writer unavailable'));
                if(method!=='write')this._closed=true;
                return this._tail=this._tail.then(()=>this._sink[method]?.(value)).then(()=>undefined);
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
              let control;
              this.readable=new ReadableStream({start(c){control=c;return transformer.start?.(c)}});
              this.writable=new WritableStream({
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
            }
          }
          function zipTransform(format,operation){
            if(format!=='gzip')throw new TypeError('Unsupported compression format');
            let chunks=[],size=0;
            return {
              transform(value){
                const bytes=byteView(value);
                if(bytes.length>4194304-size)throw new TypeError('Compression input limit exceeded');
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
          Object.assign(globalThis,{ReadableStream,WritableStream,TransformStream,TextDecoderStream,CompressionStream,DecompressionStream});
        """;
}
