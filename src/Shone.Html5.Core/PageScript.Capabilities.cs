namespace Shone.Html5;

internal sealed partial class PageScript
{
    // Pure-realm, bounded data helpers only. These constructors never delegate to the host.
    private const string URLBlobBindings = """
          const capabilityBudget = { bytes: 0, blobs: 0, formEntries: 0, objectUrls: 0, nextUrl: 0 };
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
          const blobData = new WeakMap(), blobUrls = new Map(), blobPrefix = 'blob:shone-html5/'+host.blobRealm()+'/';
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
                if (typeof part === 'string') piece = new TextEncoder().encode(part);
                else if (blobData.has(part)) piece = asBlob(part).bytes;
                else piece = byteView(part);
                size += piece.length;
                if (size > MAX_PART_BYTES) throw new RangeError('Blob exceeds 1 MiB');
                chunks.push(piece);
              }
              const type = String(options?.type ?? '').toLowerCase();
              if (type && (type.length > 128 || !/^[\x20-\x7e]*$/.test(type))) throw new TypeError('Invalid Blob type');
              reserveBytes(size);
              blobData.set(this, { bytes:joinBytes(chunks), size, type });
              capabilityBudget.blobs++;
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
              let value = raw;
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
              if (!match) throw new TypeError('Only absolute HTTP(S) URLs are supported');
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
              const segments=[];
              for(const segment of (match[3]||'/').slice(1).split('/')){
                const normalized=segment.replace(/%2e/ig,'.');
                if(normalized==='..')segments.pop();
                else if(normalized!=='.')segments.push(segment);
              }
              if(/\/(?:\.|%2e){1,2}$/i.test(match[3]))segments.push('');
              this.pathname='/'+segments.join('/');
              this.search=match[4]||'';this.hash=match[5]||'';
              this.origin = this.protocol + '//' + this.host;
            }
            get href() { return this.origin + this.pathname + this.search + this.hash; }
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
              const id = ++capabilityBudget.nextUrl;
              const url = blobPrefix + id;
              blobUrls.set(url, data); capabilityBudget.objectUrls++; return url;
            }
            static revokeObjectURL(value) {
              if(blobUrls.delete(semanticString(value).split('#')[0]))capabilityBudget.objectUrls--;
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
              if (filename !== undefined) throw new TypeError('File names are not supported');
              name=semanticString(name);
              const stored=blobData.has(value)?value:semanticString(value);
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
          Object.assign(globalThis, { URL, Blob, FormData });
        """;
}
