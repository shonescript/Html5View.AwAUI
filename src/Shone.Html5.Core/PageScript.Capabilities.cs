namespace Shone.Html5;

internal sealed partial class PageScript
{
    // URL handles refer only to this page's bounded Blob registry.
    private const string URLBlobBindings = """
          const capabilityBudget = { bytes: 0, blobs: 0, formEntries: 0, objectUrls: 0 };
          const MAX_PART_BYTES = 1024 * 1024, MAX_REALM_BYTES = 16 * 1024 * 1024;
          function byteLength(value) {
            let bytes = 0;
            for (let i = 0; i < value.length; i++) {
              const c = value.charCodeAt(i);
              if (c < 0x80) bytes++;
              else if (c < 0x800) bytes += 2;
              else if (c >= 0xd800 && c <= 0xdbff && i + 1 < value.length && value.charCodeAt(i + 1) >= 0xdc00 && value.charCodeAt(i + 1) <= 0xdfff) { bytes += 4; i++; }
              else bytes += 3;
              if (bytes > MAX_PART_BYTES) throw new RangeError('Capability input exceeds 1 MiB');
            }
            return bytes;
          }
          function reserveBytes(bytes) {
            if (capabilityBudget.bytes + bytes > MAX_REALM_BYTES) throw new RangeError('Page capability byte budget exceeded');
            capabilityBudget.bytes += bytes;
          }
          const blobData = new WeakMap(), blobPrefix = host.blobPrefix(), blobOrigin = host.environment('origin') || 'null';
          function asBlob(value) {
            const data = blobData.get(value);
            if (!data) throw new TypeError('Expected a Blob from this page realm');
            return data;
          }
          class Blob {
            constructor(parts = [], options = {}) {
              if (arguments.length && !Array.isArray(parts)) throw new TypeError('Blob parts must be an Array');
              if (parts.length > 128 || capabilityBudget.blobs >= 256) throw new RangeError('Blob part or object limit exceeded');
              const chunks=[];
              let size = 0;
              for (const part of parts) {
                let piece;
                if (blobData.has(part)) piece = asBlob(part).bytes;
                else if (part instanceof ArrayBuffer || ArrayBuffer.isView(part)) piece = byteView(part);
                else {
                  const text = semanticString(part);
                  if (text.length > MAX_PART_BYTES - size) throw new RangeError('Blob exceeds 1 MiB');
                  piece = new TextEncoder().encode(text);
                }
                size += piece.length;
                if (size > MAX_PART_BYTES) throw new RangeError('Blob exceeds 1 MiB');
                chunks.push(piece);
              }
              let type = semanticString(options?.type ?? '');
              if (type.length > 128) throw new RangeError('Blob type limit exceeded');
              type = /^[\x20-\x7e]*$/.test(type) ? type.toLowerCase() : '';
              reserveBytes(size);
              blobData.set(this, { bytes:joinBytes(chunks), size, type, key:++capabilityBudget.blobs });
            }
            get size() { return asBlob(this).size; }
            get type() { return asBlob(this).type; }
            slice(start = 0, end, type = '') {
              return new Blob([asBlob(this).bytes.subarray(start,end)], { type });
            }
            async text() { return new TextDecoder().decode(asBlob(this).bytes); }
            async arrayBuffer() { return asBlob(this).bytes.slice().buffer; }
            async bytes() { return asBlob(this).bytes.slice(); }
            stream() {
              const data=asBlob(this);
              return new ReadableStream({start(c){if(data.size)c.enqueue(data.bytes.slice());c.close()}});
            }
            get [Symbol.toStringTag]() { return 'Blob'; }
          }
          const fileMetadata=new WeakMap();
          class File extends Blob {
            constructor(fileBits,fileName,options={}){
              if(arguments.length<2)throw new TypeError('File requires file bits and a name');
              const parts=[];
              const iteratorMethod=fileBits?.[Symbol.iterator];
              if(typeof iteratorMethod!=='function')throw new TypeError('File bits must be iterable');
              const iterator=iteratorMethod.call(fileBits);
              if(!iterator||typeof iterator.next!=='function')throw new TypeError('Invalid File bits iterator');
              for(const part of {[Symbol.iterator](){return iterator}}){
                if(parts.length>=128)throw new RangeError('File part limit exceeded');
                parts.push(part);
              }
              const modified=options?.lastModified===undefined?Date.now():Number(options.lastModified);
              if(!Number.isSafeInteger(Math.trunc(modified)))
                throw new TypeError('Invalid lastModified value');
              const name=semanticString(fileName);
              if(name.length>8192)throw new RangeError('File name limit exceeded');
              super(parts,options);
              fileMetadata.set(this,{name,lastModified:Math.trunc(modified)});
            }
            get name(){const info=fileMetadata.get(this);if(!info)throw new TypeError('Illegal File receiver');return info.name}
            get webkitRelativePath(){const info=fileMetadata.get(this);if(!info)throw new TypeError('Illegal File receiver');return info.relativePath??''}
            get lastModified(){const info=fileMetadata.get(this);if(!info)throw new TypeError('Illegal File receiver');return info.lastModified}
            get lastModifiedDate(){return new Date(this.lastModified)}
            get [Symbol.toStringTag](){return 'File'}
          }
          const fileReaderState=new WeakMap();
          function finishFileReader(reader,state,token){
            if(state.version!==token)return;
            state.task=0;
            const data=asBlob(state.blob);
            reader.dispatchEvent(new Event('loadstart'));
            if(state.version!==token||state.readyState!==1)return;
            try{
              let value;
              if(state.kind==='arraybuffer'){
                reserveBytes(data.size);
                value=data.bytes.slice().buffer;
              }else if(state.kind==='text'){
                let decoder;
                try{decoder=new TextDecoder(state.encoding)}catch{decoder=new TextDecoder('utf-8')}
                value=decoder.decode(data.bytes);
                reserveBytes(value.length*2);
              }else if(state.kind==='dataurl'){
                value='data:'+data.type+';base64,'+data.bytes.toBase64();
                reserveBytes(value.length*2);
              }else{
                const chunks=[];
                for(let at=0;at<data.size;at+=8192)
                  chunks.push(String.fromCharCode(...data.bytes.subarray(at,Math.min(data.size,at+8192))));
                value=chunks.join('');
                reserveBytes(value.length*2);
              }
              state.result=value;
              reader.dispatchEvent(new ProgressEvent('progress',{
                lengthComputable:true,loaded:data.size,total:data.size
              }));
              if(state.version!==token||state.readyState!==1)return;
              state.readyState=2;
              reader.dispatchEvent(new ProgressEvent('load',{
                lengthComputable:true,loaded:data.size,total:data.size
              }));
              reader.dispatchEvent(new Event('loadend'));
              if(state.version===token&&state.readyState===2)state.blob=null;
            }catch{
              if(state.version!==token||state.readyState!==1)return;
              state.result=null;
              state.error=new DOMException('The Blob could not be read','NotReadableError');
              state.readyState=2;
              reader.dispatchEvent(new ProgressEvent('error',{lengthComputable:false,loaded:0,total:0}));
              reader.dispatchEvent(new Event('loadend'));
              if(state.version===token&&state.readyState===2)state.blob=null;
            }
          }
          function startFileReader(reader,blob,kind,encoding='utf-8'){
            const state=fileReaderState.get(reader);
            if(!state)throw new TypeError('Illegal FileReader receiver');
            if(state.readyState===1)throw new DOMException('A read is already in progress','InvalidStateError');
            asBlob(blob);
            state.version++;
            state.readyState=1;state.result=null;state.error=null;state.blob=blob;state.kind=kind;state.encoding=encoding;
            const token=state.version;
            state.task=host.internalTask(()=>finishFileReader(reader,state,token),0);
            if(!state.task){state.readyState=0;state.blob=null;throw new RangeError('Page task queue limit exceeded')}
          }
          class FileReader extends EventTarget {
            constructor(){
              super();
              fileReaderState.set(this,{readyState:0,result:null,error:null,task:0,version:0,blob:null,kind:'',encoding:'utf-8'});
            }
            get readyState(){const state=fileReaderState.get(this);if(!state)throw new TypeError('Illegal FileReader receiver');return state.readyState}
            get result(){const state=fileReaderState.get(this);if(!state)throw new TypeError('Illegal FileReader receiver');return state.result}
            get error(){const state=fileReaderState.get(this);if(!state)throw new TypeError('Illegal FileReader receiver');return state.error}
            readAsArrayBuffer(blob){startFileReader(this,blob,'arraybuffer')}
            readAsText(blob,encoding='utf-8'){startFileReader(this,blob,'text',String(encoding))}
            readAsDataURL(blob){startFileReader(this,blob,'dataurl')}
            readAsBinaryString(blob){startFileReader(this,blob,'binary')}
            abort(){
              const state=fileReaderState.get(this);
              if(!state)throw new TypeError('Illegal FileReader receiver');
              if(state.readyState===1){
                if(state.task)host.clearInternalTask(state.task);
                state.task=0;state.version++;state.readyState=2;state.result=null;state.error=null;state.blob=null;
                this.dispatchEvent(new ProgressEvent('abort',{lengthComputable:false,loaded:0,total:0}));
                this.dispatchEvent(new Event('loadend'));
              }else if(state.readyState===2){state.readyState=0;state.result=null;state.error=null;state.blob=null}
            }
            get [Symbol.toStringTag](){return 'FileReader'}
          }
          Object.assign(FileReader,{EMPTY:0,LOADING:1,DONE:2});
          Object.assign(FileReader.prototype,{EMPTY:0,LOADING:1,DONE:2});
          class URL {
            static parse(input,base) {
              if(!arguments.length)throw new TypeError('Missing URL');
              const value=semanticString(input), origin=base===undefined?undefined:semanticString(base);
              try{return new URL(value,origin)}catch{return null}
            }
            static canParse(...args){return URL.parse(...args)!==null}
            constructor(input, base) {
              if (!arguments.length) throw new TypeError('URL requires an input');
              const raw = semanticString(input).trim();
              const baseText=base===undefined?undefined:semanticString(base).trim();
              if (raw.length > 8192) throw new RangeError('URL input exceeds 8192 characters');
              let value = raw.replace(/[\t\n\r]/g,'');
              if (value.startsWith('#') && (baseText?.startsWith(blobPrefix)||/^data:/i.test(baseText))) {
                value=baseText.split('#')[0]+value;
                if(value.length>8192)throw new RangeError('URL input exceeds 8192 characters');
              }
              // Bundlers resolve embedded resources against document.baseURI. A
              // data URL has an opaque path, not a hierarchy of HTTP segments.
              if (/^data:/i.test(value)) {
                const parts=value.match(/^data:([^?#]*)(\?[^#]*)?(#[\s\S]*)?$/i);
                this.protocol='data:';
                this.username=this.password=this.host=this.hostname=this.port='';
                this._pathname=parts[1].replace(/[^\x20-\x7e]+/g,part=>encodeURIComponent(part));
                this.search=parts[2]||'';this.hash=parts[3]||'';
                this.origin='null';
                return;
              }
              if (value.startsWith(blobPrefix)) {
                const parts=value.match(/^blob:([^?#]*)(\?[^#]*)?(#.*)?$/);
                if (!parts) throw new TypeError('Invalid blob URL');
                this.protocol='blob:';
                this.username=this.password=this.host=this.hostname=this.port='';
                this._pathname=parts[1];this.search=parts[2]||'';this.hash=parts[3]||'';
                this.origin=blobOrigin;
                return;
              }
              if (base !== undefined && !/^[a-zA-Z][a-zA-Z0-9+.-]*:/.test(value)) {
                const b = baseText;
                if (b.length > 8192 || !/^https?:\/\//i.test(b)) throw new TypeError('Only HTTP(S) URL bases are supported');
                const origin = b.match(/^(https?:\/\/[^/?#]+)/i)[1];
                if (!value) value=b.replace(/#.*$/, '');
                else if (value.startsWith('#')) value=b.replace(/#.*$/, '')+value;
                else if (value.startsWith('//')) value = b.slice(0, b.indexOf(':') + 1) + value;
                else if (value.startsWith('/')) value = origin + value;
                else if (value.startsWith('?')) value = b.replace(/[?#].*$/, '') + value;
                else {
                  const path=b.slice(origin.length).replace(/[?#].*$/, '')||'/';
                  value=origin+path.replace(/[^/]*$/, '')+value;
                }
              }
              const match = value.match(/^(https?):\/\/([^/?#]+)([^?#]*)(\?[^#]*)?(#.*)?$/i);
              if (!match) throw new TypeError('Invalid or unsupported URL');
              this.protocol = match[1].toLowerCase() + ':';
              const authority = match[2].toLowerCase();
              if (!/^(?:[a-z0-9.-]+|\[[0-9a-f:.]+\])(?::[0-9]{1,5})?$/.test(authority)) throw new TypeError('Invalid URL authority');
              this.hostname = authority.replace(/:\d+$/, '');
              if (!this.hostname || this.hostname.startsWith('.') || this.hostname.endsWith('.')) throw new TypeError('Invalid URL hostname');
              const portText=authority.match(/:(\d+)$/)?.[1];
              const port=portText===undefined?'':String(Number(portText));
              if (port && (Number(port) < 1 || Number(port) > 65535)) throw new TypeError('Invalid URL port');
              this.port = port === (this.protocol === 'https:' ? '443' : '80') ? '' : port;
              this.host = this.hostname + (this.port ? ':' + this.port : '');
              this.username = this.password = '';
              this.pathname=match[3]||'/';
              this.search=match[4]||'';this.hash=match[5]||'';
              this.origin = this.protocol + '//' + this.host;
            }
            get pathname(){return this._pathname}
            set pathname(value){
              if(this.protocol==='blob:'||this.protocol==='data:')return;
              let path=semanticString(value);
              if(path.length>8192)throw new RangeError('URL path limit exceeded');
              // HTTP(S) path assignment replaces the path, even when the
              // caller supplies no leading slash. Never extend the authority.
              if(/[\t\n\r\\]/.test(path))path=path.replace(/[\t\n\r]/g,'').replace(/\\/g,'/');
              if(!path.startsWith('/'))path='/'+path;
              if(/[^\x21-\x7e]|["#<>?^{}\x60]/.test(path))
                path=path.replace(/[^\x21-\x7e]+|["#<>?^{}\x60]/g,part=>encodeURIComponent(part));
              const segments=[];
              for(const segment of path.slice(1).split('/')){
                const normalized=segment.replace(/%2e/ig,'.');
                if(normalized==='..')segments.pop();
                else if(normalized!=='.')segments.push(segment);
              }
              if(/\/(?:\.|%2e){1,2}$/i.test(path))segments.push('');
              this._pathname='/'+segments.join('/');
            }
            get href() { return (this.protocol==='blob:'||this.protocol==='data:'?this.protocol:this.origin) + this.pathname + this.search + this.hash; }
            set href(value) {
              const next=new URL(value);
              Object.assign(this,next);
              if(this._params)this._params._pairs=new URLSearchParams(this.search)._pairs;
            }
            get search(){return this._search}
            set search(value){
              value=semanticString(value);
              if(value.length>8192)throw new RangeError('URL query limit exceeded');
              this._search=value&&value[0]!=='?'?'?'+value:value;
              if(this._params)this._params._pairs=new URLSearchParams(this.search)._pairs;
            }
            get searchParams() {
              if(!this._params){
                this._params=new URLSearchParams(this.search);
                queryOwners.set(this._params,this);
              }
              return this._params;
            }
            toString() { return this.href; }
            toJSON() { return this.href; }
            static createObjectURL(value) {
              const data = asBlob(value);
              if (capabilityBudget.objectUrls >= 256) throw new RangeError('Blob URL limit exceeded');
              const chunks=host.hasObjectUrl(data.key)?null:binaryChunks(data.bytes);
              const url=host.createObjectUrl(data.key,data.type,chunks);
              capabilityBudget.objectUrls++;
              return url;
            }
            static revokeObjectURL(value) {
              if(host.revokeObjectUrl(semanticString(value).split('#')[0]))capabilityBudget.objectUrls--;
            }
          }
          class FormData {
            #entries = [];
            constructor(form,submitter=null) {
              if(form===undefined)return;
              if(!(form instanceof HTMLFormElement))throw new TypeError('Expected a form');
              if(submitter!==null){
                if(!(submitter instanceof Element)||!['input','button'].includes(submitter.localName)||controlType(submitter)!=='submit')
                  throw new TypeError('Expected submit button');
                if(ownerForm(submitter)!==form)throw new DOMException('Wrong form','NotFoundError');
              }
              for(const [name,value] of formEntries(form,submitter))this.append(name,value);
            }
            #store(name,value,filename,replace) {
              if (filename !== undefined&&!blobData.has(value)) throw new TypeError('Expected a Blob');
              name=semanticString(name);
              const stored=blobData.has(value)?
                (value instanceof File&&filename===undefined?value:new File([value],filename===undefined?'blob':filename,{type:value.type})):
                semanticString(value);
              const first=replace?this.#entries.findIndex(e=>e[0]===name):-1;
              if (first<0&&this.#entries.length >= 128 || capabilityBudget.formEntries >= 4096) throw new RangeError('FormData entry limit exceeded');
              reserveBytes(byteLength(name) + (typeof stored === 'string' ? byteLength(stored) : asBlob(stored).size));
              if(first<0)this.#entries.push([name,stored]);
              else {
                this.#entries[first]=[name,stored];
                for(let i=this.#entries.length-1;i>first;i--)if(this.#entries[i][0]===name)this.#entries.splice(i,1);
              }
              capabilityBudget.formEntries++;
            }
            append(name, value, filename) {
              if (arguments.length < 2) throw new TypeError('FormData.append requires name and value');
              this.#store(name,value,filename,false);
            }
            set(name, value, filename) {
              if (arguments.length < 2) throw new TypeError('FormData.set requires name and value');
              this.#store(name,value,filename,true);
            }
            delete(name) { name = String(name); this.#entries = this.#entries.filter(e => e[0] !== name); }
            get(name) { return this.#entries.find(e => e[0] === String(name))?.[1] ?? null; }
            getAll(name) { return this.#entries.filter(e => e[0] === String(name)).map(e => e[1]); }
            has(name) { return this.#entries.some(e => e[0] === String(name)); }
            *entries() { for (const e of this.#entries) yield e.slice(); }
            *keys() { for (const e of this.#entries) yield e[0]; }
            *values() { for (const e of this.#entries) yield e[1]; }
            forEach(callback, thisArg) { if (typeof callback !== 'function') throw new TypeError('Expected a callback'); for (const [name, value] of this.#entries.slice()) callback.call(thisArg, value, name, this); }
            [Symbol.iterator]() { return this.entries(); }
          }
          Object.assign(globalThis, { URL, Blob, File, FileReader, FormData });
        """;
}
