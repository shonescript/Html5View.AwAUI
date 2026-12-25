using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    private const int ChunkSize = 192 * 1024;
    private ReadOnlyMemory<byte> _responseBytes;

    private void BindBinary(JsEngine engine)
    {
        engine.SetFunction<string, bool, JsValue>("__page_base64", Base64String);
        // Keep bridge strings below Jaunt's per-string cap, even for a multi-MiB response.
        engine.SetFunction<int, string>("__page_bodyChunk", index =>
        {
            if ((uint)index >= (uint)_responseBytes.Length) return "";
            return Convert.ToBase64String(_responseBytes.Span.Slice(index, Math.Min(ChunkSize, _responseBytes.Length-index)));
        });
        engine.SetFunction("__page_binary", (ref JsCallContext c) =>
        {
            string op = c.GetString(0)!;
            bool hash = op == "sha256";
            int limit = hash ? 8 << 20 : 4 << 20;
            if (c.ArgumentCount > 1 + (limit + ChunkSize-1)/ChunkSize) throw c.TypeError("Binary input limit exceeded");
            using var input = new MemoryStream();
            for (int i = 1; i < c.ArgumentCount; i++)
            {
                string chunk = c.GetString(i)!;
                if (chunk.Length > ChunkSize*4/3) throw c.TypeError("Binary chunk limit exceeded");
                byte[] part = Convert.FromBase64String(chunk);
                if (part.Length > limit-input.Length) throw c.TypeError("Binary input limit exceeded");
                input.Write(part);
            }
            if (hash) return Convert.ToBase64String(SHA256.HashData(input.GetBuffer().AsSpan(0,(int)input.Length)));
            using var output = new MemoryStream();
            input.Position = 0;
            try
            {
                if (op == "gzip")
                {
                    using var gzip = new GZipStream(output, CompressionLevel.Fastest, true);
                    input.CopyTo(gzip);
                }
                else if (op == "gunzip")
                {
                    using var gzip = new GZipStream(input, CompressionMode.Decompress);
                    byte[] buffer = new byte[16384];
                    int n;
                    while ((n = gzip.Read(buffer)) != 0)
                    {
                        if (n > limit-output.Length) throw c.TypeError("Decompressed output limit exceeded");
                        output.Write(buffer,0,n);
                    }
                }
                else throw c.TypeError("Unsupported transform");
            }
            catch (InvalidDataException) { throw c.TypeError("Invalid gzip data"); }
            int length = (int)output.Length;
            var chunks = new JsValue[(length+ChunkSize-1)/ChunkSize];
            for (int i=0; i<chunks.Length; i++)
                chunks[i] = Convert.ToBase64String(output.GetBuffer(),i*ChunkSize,Math.Min(ChunkSize,length-i*ChunkSize));
            return c.CreateArray(chunks);
        });
    }

    // The page realm permits 8 Mi UTF-16 code units per string. Check expansion before
    // allocating bridge buffers. Undefined signals a budget limit, null a malformed input.
    private static JsValue Base64String(string input, bool encode)
    {
        const int maxLength = 8 * 1024 * 1024;
        if (input.Length > (encode ? maxLength / 4 * 3 : maxLength)) return default;
        if (encode)
        {
            foreach (char c in input)
                if (c > byte.MaxValue) return JsValue.Null;
            return Convert.ToBase64String(Encoding.Latin1.GetBytes(input));
        }

        // Forgiving Base64 permits ASCII whitespace and omitted padding, but a supplied
        // '=' must be part of a correctly padded, complete final quartet.
        var chars = new char[input.Length + 2];
        int count = 0;
        foreach (char c in input)
            if (c is not ('\t' or '\n' or '\f' or '\r' or ' ')) chars[count++] = c;
        if (count % 4 != 0)
        {
            if (count % 4 == 1 || chars[count - 1] == '=') return JsValue.Null;
            while (count % 4 != 0) chars[count++] = '=';
        }
        var bytes = new byte[count / 4 * 3];
        if (!Convert.TryFromBase64Chars(chars.AsSpan(0, count), bytes, out int length)) return JsValue.Null;
        return Encoding.Latin1.GetString(bytes, 0, length);
    }

    private const string DataBindings = """
          function convertBase64(input,encode,count){
            if(!count)throw new TypeError('Expected a string');
            const value=host.base64(semanticString(input),encode);
            if(value===undefined)throw new RangeError('Base64 string limit exceeded');
            if(value===null)throw new DOMException('Invalid character in Base64 operation','InvalidCharacterError');
            return value;
          }
          Object.assign(globalThis,{
            btoa(value){return convertBase64(value,true,arguments.length)},
            atob(value){return convertBase64(value,false,arguments.length)}
          });
          function byteView(input){
            if(input instanceof ArrayBuffer)return new Uint8Array(input);
            if(ArrayBuffer.isView(input))return new Uint8Array(input.buffer,input.byteOffset,input.byteLength);
            throw new TypeError('BufferSource expected');
          }
          function binaryChunks(bytes){
            const parts=[];
            for(let i=0;i<bytes.length;i+=196608)parts.push(bytes.subarray(i,i+196608).toBase64());
            return parts;
          }
          function joinBytes(parts){
            const size=parts.reduce((n,part)=>n+part.length,0), result=new Uint8Array(size);
            let offset=0;
            for(const part of parts){result.set(part,offset);offset+=part.length}
            return result;
          }
          class TextEncoder {
            get encoding(){return 'utf-8'}
            encode(input=''){
              const value=semanticString(input), bytes=new Uint8Array(value.length*3);
              return bytes.slice(0,this.encodeInto(value,bytes).written);
            }
            encodeInto(input,output){
              if(!(output instanceof Uint8Array))throw new TypeError('Expected Uint8Array');
              input=semanticString(input);
              let read=0,written=0;
              for(let symbol of input){
                let n=symbol.codePointAt(0);
                if(n>=0xd800&&n<=0xdfff)n=0xfffd;
                const width=n<128?1:n<2048?2:n<65536?3:4;
                if(written+width>output.length)break;
                read+=symbol.length;
                if(width===1)output[written++]=n;
                else{
                  output[written++]=[0,0,192,224,240][width]|(n>>(6*(width-1)));
                  for(let i=width-2;i>=0;i--)output[written++]=128|((n>>(i*6))&63);
                }
              }
              return {read,written};
            }
          }
          class TextDecoder {
            constructor(label='utf-8',options={}){
              if(!['utf-8','utf8','unicode-1-1-utf-8'].includes(semanticString(label).trim().toLowerCase()))
                throw new RangeError('Unsupported encoding');
              this.fatal=!!options.fatal;this.ignoreBOM=!!options.ignoreBOM;
              this._reset();
            }
            get encoding(){return 'utf-8'}
            _reset(){this._tail=null;this._started=false}
            decode(input=new Uint8Array(),options={}){
              let bytes=byteView(input);
              if(this._tail){bytes=joinBytes([this._tail,bytes]);this._tail=null}
              let result='';
              const error=()=>{
                if(this.fatal){this._reset();throw new TypeError('Invalid UTF-8')}
                this._started=true;result+='\ufffd';
              };
              next:for(let i=0;i<bytes.length;){
                const start=i,lead=bytes[i++];
                if(lead<128){result+=String.fromCharCode(lead);this._started=true;continue}
                if(lead<194||lead>244){error();continue}
                const need=lead<224?1:lead<240?2:3;
                let point=lead&(127>>(need+1));
                for(let j=0;j<need;j++){
                  if(i===bytes.length){
                    if(options.stream)this._tail=bytes.slice(start);
                    else error();
                    break next;
                  }
                  const b=bytes[i];
                  if(b<128||b>191||j===0&&(lead===224&&b<160||lead===237&&b>=160||
                    lead===240&&b<144||lead===244&&b>=144)){error();continue next}
                  point=(point<<6)|(b&63);i++;
                }
                if(this._started||this.ignoreBOM||point!==0xfeff)result+=String.fromCodePoint(point);
                this._started=true;
              }
              if(!options.stream)this._reset();
              return result;
            }
          }
          function headerName(key){
            key=semanticString(key).toLowerCase();
            if(!/^[a-z0-9!#$%&'*+.^_`|~-]+$/.test(key))throw new TypeError('Invalid header name');
            return key;
          }
          const headerLists=new WeakMap(),frozenHeaders=new WeakSet();
          function headerList(self,write=false){
            const list=headerLists.get(self);
            if(!list)throw new TypeError('Expected Headers');
            if(write&&frozenHeaders.has(self))throw new TypeError('Headers are immutable');
            return list;
          }
          class Headers {
            constructor(init={}){
              headerLists.set(this,new Map());
              const entries=init[Symbol.iterator]?init:Object.entries(init);
              for(const pair of entries){
                const fields=[];
                for(const field of pair){
                  if(fields.length===2)throw new TypeError('Invalid header pair');
                  fields.push(field);
                }
                if(fields.length!==2)throw new TypeError('Invalid header pair');
                this.append(...fields);
              }
            }
            set(key,value){
              if(arguments.length<2)throw new TypeError('Expected header name and value');
              key=headerName(key);value=semanticString(value).replace(/^[ \t\r\n]+|[ \t\r\n]+$/g,'');
              if(/[\r\n\0]/.test(value))throw new TypeError('Invalid header value');
              const list=headerList(this,true);
              if(value.length>65536||key.length>256||!list.has(key)&&list.size>=256)
                throw new RangeError('Header budget exceeded');
              list.set(key,value);
            }
            append(key,value){
              if(arguments.length<2)throw new TypeError('Expected header name and value');
              key=headerName(key);
              const before=this.get(key);
              this.set(key,before===null?value:before+', '+semanticString(value).trim());
            }
            delete(key){
              if(!arguments.length)throw new TypeError('Expected header name');
              headerList(this,true).delete(headerName(key));
            }
            has(key){
              if(!arguments.length)throw new TypeError('Expected header name');
              return headerList(this).has(headerName(key));
            }
            get(key){
              if(!arguments.length)throw new TypeError('Expected header name');
              return headerList(this).get(headerName(key))??null;
            }
            *keys(){yield* Array.from(headerList(this).keys()).sort()}
            *values(){for(const key of this.keys())yield this.get(key)}
            *entries(){for(const key of this.keys())yield [key,this.get(key)]}
            [Symbol.iterator](){return this.entries()}
            forEach(fn,self){
              if(typeof fn!=='function')throw new TypeError('Expected a callback');
              for(const [k,v] of this)fn.call(self,v,k,this);
            }
          }
          const queryOwners=new WeakMap();
          function queryChanged(params){
            const owner=queryOwners.get(params);
            if(owner){
              const text=params.toString();
              owner._search=text?'?'+text:'';
            }
          }
          class URLSearchParams {
            constructor(input=''){
              this._pairs=[];
              if(typeof input==='string'){
                const decode=value=>{value=value.replace(/\+/g,' ');try{return decodeURIComponent(value)}catch{return value}};
                for(const entry of input.replace(/^\?/,'').split('&')){
                  if(!entry)continue;
                  const i=entry.indexOf('=');
                  this.append(decode(i<0?entry:entry.slice(0,i)),decode(i<0?'':entry.slice(i+1)));
                }
              }else if(input!=null)for(const pair of input[Symbol.iterator]?input:Object.entries(input)){
                const fields=[];
                for(const field of pair){
                  if(fields.length===2)throw new TypeError('Invalid query pair');
                  fields.push(field);
                }
                if(fields.length!==2)throw new TypeError('Invalid query pair');
                this.append(...fields);
              }
            }
            get size(){return this._pairs.length}
            append(key,value){
              if(arguments.length<2)throw new TypeError('Expected key and value');
              if(this._pairs.length>=16384)throw new RangeError('Query size limit exceeded');
              this._pairs.push([semanticString(key),semanticString(value)]);
              queryChanged(this);
            }
            getAll(key){key=semanticString(key);return this._pairs.filter(pair=>pair[0]===key).map(pair=>pair[1])}
            get(key){return this.getAll(key)[0]??null}
            has(key,value){
              key=semanticString(key);if(value!==undefined)value=semanticString(value);
              return this._pairs.some(pair=>pair[0]===key&&(value===undefined||pair[1]===value));
            }
            delete(key,value){
              key=semanticString(key);if(value!==undefined)value=semanticString(value);
              this._pairs=this._pairs.filter(pair=>pair[0]!==key||value!==undefined&&pair[1]!==value);
              queryChanged(this);
            }
            set(key,value){
              if(arguments.length<2)throw new TypeError('Expected key and value');
              key=semanticString(key);value=semanticString(value);
              const i=this._pairs.findIndex(pair=>pair[0]===key);
              if(i<0)return this.append(key,value);
              this._pairs=this._pairs.filter(pair=>pair[0]!==key);
              this._pairs.splice(i,0,[key,value]);queryChanged(this);
            }
            sort(){this._pairs.sort((a,b)=>a[0]<b[0]?-1:a[0]>b[0]?1:0);queryChanged(this)}
            *entries(){for(let i=0;i<this._pairs.length;i++)yield this._pairs[i].slice()}
            *keys(){for(let i=0;i<this._pairs.length;i++)yield this._pairs[i][0]}
            *values(){for(let i=0;i<this._pairs.length;i++)yield this._pairs[i][1]}
            [Symbol.iterator](){return this.entries()}
            forEach(fn,self){
              if(typeof fn!=='function')throw new TypeError('Expected a callback');
              for(const [k,v] of this)fn.call(self,v,k,this);
            }
            toString(){
              const encode=value=>encodeURIComponent(value).replace(/%20/g,'+').replace(/[!'()~]/g,
                ch=>'%'+ch.charCodeAt(0).toString(16).toUpperCase());
              return this._pairs.map(([k,v])=>encode(k)+'='+encode(v)).join('&');
            }
          }
          const policies=new Map();
          const trustedTypes={
            createPolicy(name,options={}){
              name=semanticString(name);
              if(policies.size>=128||policies.has(name))throw new TypeError('Policy unavailable');
              const policy={name};
              for(const key of ['createHTML','createScript','createScriptURL']){
                const fn=options[key];
                policy[key]=(value,...args)=>{
                  if(typeof fn!=='function')throw new TypeError('Missing policy callback');
                  return semanticString(fn(semanticString(value),...args));
                };
              }
              policies.set(name,policy);return policy;
            },
            getPolicy(name){return policies.get(semanticString(name))??null}
          };
          Object.assign(globalThis,{Headers,TextEncoder,TextDecoder,URLSearchParams,trustedTypes});
        """;
}
