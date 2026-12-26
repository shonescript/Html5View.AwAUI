using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    private const int ChunkSize = 192 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private ReadOnlyMemory<byte> _responseBytes;

    private void BindBinary(JsEngine engine)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        engine.SetFunction<string, bool, JsValue>("__page_base64", Base64String);
        engine.SetFunction<string, string, bool, string?>("__page_decodeText", DecodeText);
        engine.SetFunction("__page_encodeUtf8", (ref JsCallContext c) =>
        {
            string value = c.GetString(0)!;
            int capacity = Math.Clamp(c.GetInt32(1), 0, value.Length * 3);
            int size = Math.Min(ChunkSize, capacity);
            byte[] rented = System.Buffers.ArrayPool<byte>.Shared.Rent(size);
            try
            {
                var parts = new List<JsValue>(2 + capacity / ChunkSize) { 0, 0 };
                int read = 0, written = 0;
                while (read < value.Length && written < capacity)
                {
                    // Convert complete scalar values only. encodeInto must not
                    // split a multibyte character at the destination boundary.
                    System.Text.Unicode.Utf8.FromUtf16(value.AsSpan(read),
                        rented.AsSpan(0, Math.Min(size, capacity - written)), out int chars, out int bytes);
                    if (bytes == 0) break;
                    parts.Add(Convert.ToBase64String(rented, 0, bytes));
                    read += chars;
                    written += bytes;
                }
                parts[0] = read;
                parts[1] = written;
                return c.CreateArray(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(parts));
            }
            finally { System.Buffers.ArrayPool<byte>.Shared.Return(rented); }
        });
        // The Fetch body cap keeps this snapshot under 2.7M characters.
        // Response.text()/json() can decode it without a JS typed-array round trip.
        engine.SetFunction<string>("__page_bodyData", () =>
        {
            if (_responseBytes.Length > 2_000_000) throw new ArgumentException("Body limit exceeded.");
            return Convert.ToBase64String(_responseBytes.Span);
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

    private static string? DecodeText(string encoding, string input, bool fatal)
    {
        int codePage = encoding switch
        {
            "utf-8" => 65001,
            "utf-16le" => 1200,
            "utf-16be" => 1201,
            "windows-1252" => 1252,
            "windows-1250" => 1250,
            "windows-1251" => 1251,
            "windows-1253" => 1253,
            "windows-1254" => 1254,
            "windows-1255" => 1255,
            "windows-1256" => 1256,
            "windows-1257" => 1257,
            "windows-1258" => 1258,
            "gbk" => 936,
            "gb18030" => 54936,
            "big5" => 950,
            "shift_jis" => 932,
            "euc-jp" => 51932,
            "euc-kr" => 51949,
            "iso-8859-2" => 28592,
            "iso-8859-3" => 28593,
            "iso-8859-4" => 28594,
            "iso-8859-5" => 28595,
            "iso-8859-6" => 28596,
            "iso-8859-7" => 28597,
            "iso-8859-8" or "iso-8859-8-i" => 28598,
            "iso-8859-9" => 28599,
            "iso-8859-13" => 28603,
            "iso-8859-15" => 28605,
            "koi8-r" => 20866,
            "koi8-u" => 21866,
            "ibm866" => 866,
            "windows-874" => 874,
            "macintosh" => 10000,
            _ => 0
        };
        if (codePage == 0) return null;
        if (input.Length > 5_592_408) throw new ArgumentException("Text decoder input budget exceeded.");
        byte[] bytes = System.Buffers.ArrayPool<byte>.Shared.Rent(input.Length / 4 * 3);
        try
        {
            if (!Convert.TryFromBase64String(input, bytes, out int count) || count > 4 * 1024 * 1024)
                throw new ArgumentException("Invalid or oversized decoder input.");
            if (codePage == 65001) return (fatal ? StrictUtf8 : Encoding.UTF8).GetString(bytes, 0, count);
            var fallback = fatal ? DecoderFallback.ExceptionFallback : new DecoderReplacementFallback("\uFFFD");
            return Encoding.GetEncoding(codePage, EncoderFallback.ExceptionFallback, fallback).GetString(bytes, 0, count);
        }
        catch (DecoderFallbackException) { return null; }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(bytes); }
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
              const value=semanticString(input),parts=host.encodeUtf8(value,value.length*3);
              if(parts.length===3)return Uint8Array.fromBase64(parts[2]);
              const output=new Uint8Array(parts[1]);
              copyUtf8(parts,output);
              return output;
            }
            encodeInto(input,output){
              if(!(output instanceof Uint8Array))throw new TypeError('Expected Uint8Array');
              input=semanticString(input);
              const parts=host.encodeUtf8(input,Math.min(input.length*3,output.byteLength));
              copyUtf8(parts,output);
              return {read:parts[0],written:parts[1]};
            }
          }
          function copyUtf8(parts,output){
            for(let i=2,offset=0;i<parts.length;i++){
              offset+=output.subarray(offset).setFromBase64(parts[i]).written;
            }
          }
          const decoderAliases=Object.assign(Object.create(null),{
            'utf-8':'utf-8','utf8':'utf-8','unicode-1-1-utf-8':'utf-8',
            'utf-16':'utf-16le','utf-16le':'utf-16le','ucs-2':'utf-16le','utf-16be':'utf-16be',
            'ascii':'windows-1252','us-ascii':'windows-1252','iso-8859-1':'windows-1252','iso-ir-100':'windows-1252','latin1':'windows-1252','l1':'windows-1252','cp1252':'windows-1252','x-cp1252':'windows-1252',
            'windows-1250':'windows-1250','cp1250':'windows-1250','windows-1251':'windows-1251','cp1251':'windows-1251',
            'windows-1253':'windows-1253','cp1253':'windows-1253','windows-1254':'windows-1254','cp1254':'windows-1254',
            'windows-1255':'windows-1255','cp1255':'windows-1255','windows-1256':'windows-1256','cp1256':'windows-1256',
            'windows-1257':'windows-1257','cp1257':'windows-1257','windows-1258':'windows-1258','cp1258':'windows-1258',
            'gbk':'gbk','gb2312':'gbk','chinese':'gbk','csgb2312':'gbk','x-gbk':'gbk','gb18030':'gb18030',
            'big5':'big5','big5-hkscs':'big5','cn-big5':'big5','x-x-big5':'big5',
            'shift_jis':'shift_jis','shift-jis':'shift_jis','sjis':'shift_jis','ms_kanji':'shift_jis','csshiftjis':'shift_jis','windows-31j':'shift_jis',
            'euc-jp':'euc-jp','x-euc-jp':'euc-jp','euc-kr':'euc-kr','ks_c_5601-1987':'euc-kr','korean':'euc-kr',
            'iso-8859-2':'iso-8859-2','latin2':'iso-8859-2','iso-8859-3':'iso-8859-3','iso-8859-4':'iso-8859-4',
            'iso-8859-5':'iso-8859-5','iso-8859-6':'iso-8859-6','iso-8859-7':'iso-8859-7','iso-8859-8':'iso-8859-8','iso-8859-8-i':'iso-8859-8-i',
            'iso-8859-9':'iso-8859-9','iso-8859-13':'iso-8859-13','iso-8859-15':'iso-8859-15',
            'koi8-r':'koi8-r','koi8-u':'koi8-u','ibm866':'ibm866','cp866':'ibm866','windows-874':'windows-874','tis-620':'windows-874',
            'macintosh':'macintosh','x-mac-roman':'macintosh'
          });
          class TextDecoder {
            constructor(label='utf-8',options={}){
              label=semanticString(label).trim().toLowerCase();
              const encoding=decoderAliases[label];
              if(!encoding)throw new RangeError('Unsupported encoding');
              this._encoding=encoding;
              this._genericUtf16=label==='utf-16';
              this.fatal=!!options.fatal;this.ignoreBOM=!!options.ignoreBOM;
              this._reset();
            }
            get encoding(){return this._encoding}
            _reset(){this._tail=null;this._started=false;this._utf16Encoding=null}
            _incompletePrefix(bytes){
              const length=bytes.length,encoding=this._encoding;
              const inRange=(value,low,high)=>value>=low&&value<=high;
              let i=0;
              if(encoding==='utf-8'){
                // Only an incomplete, valid scalar prefix can span chunks.
                // Leave malformed sequences to the same decoder as a final chunk.
                let start=length-1;
                while(start>0&&length-start<4&&(bytes[start]&0xc0)===0x80)start--;
                const lead=bytes[start],count=length-start;
                if(lead<0xc2||lead>0xf4||count>=(lead<0xe0?2:lead<0xf0?3:4))return length;
                if(count>1){
                  const second=bytes[start+1];
                  if(lead===0xe0&&second<0xa0||lead===0xed&&second>=0xa0||
                    lead===0xf0&&second<0x90||lead===0xf4&&second>=0x90)return length;
                }
                return start;
              }
              if(encoding==='gb18030'){
                while(i<length){
                  const first=bytes[i];
                  if(first<0x81||first>0xfe){i++;continue}
                  if(i+1>=length)return i;
                  const second=bytes[i+1];
                  if(second>=0x30&&second<=0x39){
                    if(i+2>=length)return i;
                    const third=bytes[i+2];
                    if(third>=0x81&&third<=0xfe){
                      if(i+3>=length)return i;
                      if(bytes[i+3]>=0x30&&bytes[i+3]<=0x39){i+=4;continue}
                    }
                    i++;
                  }else if(inRange(second,0x40,0x7e)||inRange(second,0x80,0xfe))i+=2;
                  else i++;
                }
                return length;
              }
              while(i<length){
                const first=bytes[i];
                if(encoding==='euc-jp'){
                  if(first===0x8e){
                    if(i+1>=length)return i;
                    i+=bytes[i+1]>=0xa1&&bytes[i+1]<=0xdf?2:1;continue;
                  }
                  if(first===0x8f){
                    if(i+1>=length)return i;
                    if(bytes[i+1]<0xa1||bytes[i+1]>0xfe){i++;continue}
                    if(i+2>=length)return i;
                    i+=bytes[i+2]>=0xa1&&bytes[i+2]<=0xfe?3:1;continue;
                  }
                  if(first>=0xa1&&first<=0xfe){
                    if(i+1>=length)return i;
                    i+=bytes[i+1]>=0xa1&&bytes[i+1]<=0xfe?2:1;continue;
                  }
                  i++;continue;
                }
                let lead=false,trail=false;
                if(encoding==='shift_jis'){
                  lead=inRange(first,0x81,0x9f)||inRange(first,0xe0,0xfc);
                  trail=inRange(bytes[i+1],0x40,0x7e)||inRange(bytes[i+1],0x80,0xfc);
                }else if(encoding==='gbk'){
                  lead=inRange(first,0x81,0xfe);
                  trail=inRange(bytes[i+1],0x40,0x7e)||inRange(bytes[i+1],0x80,0xfe);
                }else if(encoding==='big5'){
                  lead=inRange(first,0x81,0xfe);
                  trail=inRange(bytes[i+1],0x40,0x7e)||inRange(bytes[i+1],0xa1,0xfe);
                }else if(encoding==='euc-kr'){
                  lead=inRange(first,0xa1,0xfe);
                  trail=inRange(bytes[i+1],0xa1,0xfe);
                }
                if(lead){
                  if(i+1>=length)return i;
                  i+=trail?2:1;
                }else i++;
              }
              return length;
            }
            decode(input=new Uint8Array(),options={}){
              let bytes=byteView(input);
              const stream=!!options?.stream;
              if(this._tail){bytes=joinBytes([this._tail,bytes]);this._tail=null}
              if(bytes.length>4*1024*1024)throw new RangeError('TextDecoder input limit exceeded');
              let end=bytes.length;
              if(stream&&end){
                if(this._encoding==='utf-16le'||this._encoding==='utf-16be'){
                  if(end&1)end--;
                  if(end>=2){
                    if(this._genericUtf16&&!this._utf16Encoding&&end>=2)
                      this._utf16Encoding=bytes[0]===0xfe&&bytes[1]===0xff?'utf-16be':'utf-16le';
                    const order=this._genericUtf16?(this._utf16Encoding??'utf-16le'):this._encoding;
                    const unit=order==='utf-16le'?bytes[end-2]|bytes[end-1]<<8:bytes[end-2]<<8|bytes[end-1];
                    if(unit>=0xd800&&unit<=0xdbff)end-=2;
                  }
                }else{
                  end=this._incompletePrefix(bytes);
                }
              }
              let decodeEncoding=this._encoding;
              if(this._genericUtf16){
                if(!this._utf16Encoding&&end>=2)
                  this._utf16Encoding=bytes[0]===0xfe&&bytes[1]===0xff?'utf-16be':'utf-16le';
                decodeEncoding=this._utf16Encoding??'utf-16le';
              }
              const result=host.decodeText(decodeEncoding,bytes.subarray(0,end).toBase64(),this.fatal);
              if(result===null){this._reset();throw new TypeError(this._encoding==='utf-8'?'Invalid UTF-8':'Invalid encoded data')}
              this._tail=end===bytes.length?null:bytes.slice(end);
              let output=result;
              if(!this._started&&!this.ignoreBOM&&output.charCodeAt(0)===0xfeff)output=output.slice(1);
              if(end>0)this._started=true;
              if(!stream)this._reset();
              return output;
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
          const policies=new Map(),trustedValues=new WeakMap(),policyData=new WeakMap();
          class TrustedHTML {
            constructor(){throw new TypeError('Illegal constructor')}
            toString(){return trustedString(this)}
            toJSON(){return trustedString(this)}
          }
          class TrustedScript {
            constructor(){throw new TypeError('Illegal constructor')}
            toString(){return trustedString(this)}
            toJSON(){return trustedString(this)}
          }
          class TrustedScriptURL {
            constructor(){throw new TypeError('Illegal constructor')}
            toString(){return trustedString(this)}
            toJSON(){return trustedString(this)}
          }
          function trustedString(value){
            const info=trustedValues.get(value);
            if(!info)throw new TypeError('Expected a trusted value');
            return info.text;
          }
          function trustedWrap(type,text){
            const value=Object.create(type.prototype);
            trustedValues.set(value,{type,text});
            return value;
          }
          for(const [name,type] of Object.entries({TrustedHTML,TrustedScript,TrustedScriptURL}))
            Object.defineProperty(type.prototype,Symbol.toStringTag,{value:name,configurable:true});
          function applyPolicy(policy,key,type,input,args){
            const fn=policyData.get(policy)?.[key];
            if(typeof fn!=='function')throw new TypeError('Missing policy callback');
            return trustedWrap(type,semanticString(fn(semanticString(input),...args)));
          }
          class TrustedTypePolicy {
            constructor(){throw new TypeError('Illegal constructor')}
            get name(){return policyData.get(this).name}
            createHTML(input,...args){return applyPolicy(this,'createHTML',TrustedHTML,input,args)}
            createScript(input,...args){return applyPolicy(this,'createScript',TrustedScript,input,args)}
            createScriptURL(input,...args){return applyPolicy(this,'createScriptURL',TrustedScriptURL,input,args)}
          }
          class TrustedTypePolicyFactory {
            constructor(){throw new TypeError('Illegal constructor')}
            createPolicy(name,options={}){
              name=semanticString(name);
              if(name.length>1024||policies.size>=128||policies.has(name))throw new TypeError('Policy unavailable');
              const policy=Object.create(TrustedTypePolicy.prototype),data={name};
              for(const key of ['createHTML','createScript','createScriptURL']){
                const fn=options?.[key];
                if(fn!==undefined&&typeof fn!=='function')throw new TypeError('Invalid policy callback');
                data[key]=fn;
              }
              policyData.set(policy,data);
              policies.set(name,policy);return policy;
            }
            get defaultPolicy(){return policies.get('default')??null}
            isHTML(value){return trustedValues.get(value)?.type===TrustedHTML}
            isScript(value){return trustedValues.get(value)?.type===TrustedScript}
            isScriptURL(value){return trustedValues.get(value)?.type===TrustedScriptURL}
            getAttributeType(tag,name,elementNamespace='',attrNamespace=''){
              if(attrNamespace)return null;
              tag=String(tag).toLowerCase();name=String(name).toLowerCase();
              if(/^on[a-z]+$/.test(name))return 'TrustedScript';
              if(tag==='iframe'&&name==='srcdoc')return 'TrustedHTML';
              if(tag==='script'&&(name==='src'||name==='href'&&elementNamespace==='http://www.w3.org/2000/svg'))return 'TrustedScriptURL';
              return null;
            }
            getPropertyType(tag,name){
              tag=String(tag).toLowerCase();name=String(name);
              if(name==='innerHTML'||name==='outerHTML'||tag==='iframe'&&name==='srcdoc')return 'TrustedHTML';
              if(tag==='script'&&name==='src')return 'TrustedScriptURL';
              if(tag==='script'&&['text','innerText','textContent'].includes(name))return 'TrustedScript';
              return null;
            }
            getPolicy(name){return policies.get(semanticString(name))??null}
          }
          const trustedTypes=Object.create(TrustedTypePolicyFactory.prototype);
          Object.defineProperties(trustedTypes,{
            emptyHTML:{value:trustedWrap(TrustedHTML,'')},emptyScript:{value:trustedWrap(TrustedScript,'')}
          });
          Object.assign(globalThis,{Headers,TextEncoder,TextDecoder,URLSearchParams,trustedTypes,
            TrustedHTML,TrustedScript,TrustedScriptURL,TrustedTypePolicy,TrustedTypePolicyFactory});
        """;
}
