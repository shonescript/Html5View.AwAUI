namespace Shone.Html5;

internal sealed partial class PageScript
{
    // HTML-namespace wrapper types and IDL reflection only. The DOM holds the attribute values;
    // this layer does not implement URL resolution, navigation or element-specific default actions.
    private const string SemanticBindings = """
          class HTMLElement extends Element {
            constructor() { super(); return constructElement(new.target); }
          }
          // Some interfaces contribute identity without new members in this slice (e.g. span,
          // headings, and quote elements). URL-valued members such as quote.cite are deferred.
          class HTMLHtmlElement extends HTMLElement {}
          class HTMLHeadElement extends HTMLElement {}
          class HTMLBodyElement extends HTMLElement {}
          class HTMLDivElement extends HTMLElement {}
          class HTMLSpanElement extends HTMLElement {}
          class HTMLParagraphElement extends HTMLElement {}
          class HTMLHeadingElement extends HTMLElement {}
          class HTMLBRElement extends HTMLElement {}
          class HTMLHRElement extends HTMLElement {}
          class HTMLPreElement extends HTMLElement {}
          class HTMLUListElement extends HTMLElement {}
          class HTMLDListElement extends HTMLElement {}
          class HTMLOListElement extends HTMLElement {}
          class HTMLLIElement extends HTMLElement {}
          class HTMLTimeElement extends HTMLElement {}
          class HTMLDataElement extends HTMLElement {}
          class HTMLQuoteElement extends HTMLElement {}
          class HTMLModElement extends HTMLElement {}
          class HTMLDetailsElement extends HTMLElement {}
          class HTMLFormElement extends HTMLElement {
            reset(){
              if(resetting.has(this))return;
              resetting.add(this);
              try{
                if(this.dispatchEvent(new Event('reset',{bubbles:true,cancelable:true}))){
                  host.resetForm(idOf(this));
                  for(const control of formControls(this)){
                    inputFiles.delete(control);
                    if(outputDefaults.has(control)){
                      control.textContent=outputDefaults.get(control);
                      outputDefaults.delete(control);
                    }
                    if(componentInfo.get(control)?.definition.form)react(control,'formResetCallback');
                  }
                }
              }finally{resetting.delete(this)}
            }
          }
          class HTMLAnchorElement extends HTMLElement {}
          class SVGElement extends Element {
            constructor(){throw new TypeError('Illegal constructor')}
            get ownerSVGElement(){
              for(let p=this.parentElement;p;p=p.parentElement)if(p instanceof SVGSVGElement)return p;
              return null;
            }
          }
          class SVGGraphicsElement extends SVGElement {
            getBBox(){
              const [x,y,width,height]=host.svgMetrics(idOf(this),0);
              return new DOMRect(x,y,width,height);
            }
          }
          class SVGGeometryElement extends SVGGraphicsElement {
            getTotalLength(){return host.svgMetrics(idOf(this),0)[4]}
            getPointAtLength(distance){
              distance=Number(distance);
              if(!Number.isFinite(distance))throw new TypeError('Invalid distance');
              const metrics=host.svgMetrics(idOf(this),Math.max(0,distance));
              return {x:metrics[5],y:metrics[6]};
            }
          }
          class SVGSVGElement extends SVGGraphicsElement {
            createSVGRect(){
              semanticReceiver(this,SVGSVGElement);
              return new DOMRect(0,0,0,0);
            }
          }
          class SVGImageElement extends SVGGraphicsElement {}
          class SVGGElement extends SVGGraphicsElement {}
          class SVGAnimateElement extends SVGElement {}
          class SVGForeignObjectElement extends SVGGraphicsElement {}
          class SVGPathElement extends SVGGeometryElement {}
          class SVGRectElement extends SVGGeometryElement {}
          class SVGLineElement extends SVGGeometryElement {}
          class SVGEllipseElement extends SVGGeometryElement {}
          class SVGCircleElement extends SVGGeometryElement {}
          class SVGPolylineElement extends SVGGeometryElement {}
          class SVGPolygonElement extends SVGGeometryElement {}
          const svgTypes=Object.assign(Object.create(null),{
            svg:SVGSVGElement,image:SVGImageElement,g:SVGGElement,path:SVGPathElement,rect:SVGRectElement,
            line:SVGLineElement,ellipse:SVGEllipseElement,circle:SVGCircleElement,polyline:SVGPolylineElement,
            polygon:SVGPolygonElement,foreignobject:SVGForeignObjectElement,animate:SVGAnimateElement,
            animatemotion:SVGAnimateElement,animatetransform:SVGAnimateElement,set:SVGAnimateElement,
            a:SVGGraphicsElement,use:SVGGraphicsElement
          });
          Object.assign(globalThis,{SVGGraphicsElement,SVGGeometryElement,SVGImageElement,SVGGElement,SVGPathElement,
            SVGRectElement,SVGLineElement,SVGEllipseElement,SVGCircleElement,SVGPolylineElement,SVGPolygonElement,
            SVGAnimateElement,SVGForeignObjectElement});
          class HTMLImageElement extends HTMLElement {
            get currentSrc() { return host.currentSrc(idOf(this)); }
            get complete() { return host.complete(idOf(this)); }
            get naturalWidth() { return host.naturalWidth(idOf(this)); }
            get naturalHeight() { return host.naturalHeight(idOf(this)); }
            decode() {
              const source=this.currentSrc,failed=()=>new DOMException('The image could not be decoded','EncodingError');
              if(!source)return Promise.reject(failed());
              if(this.complete)return this.naturalWidth>0?Promise.resolve():Promise.reject(failed());
              return new Promise((resolve,reject)=>{
                let settled=false,observer;
                const finish=success=>{
                  if(settled)return;
                  settled=true;observer?.disconnect();
                  this.removeEventListener('load',check);this.removeEventListener('error',check);
                  if(success)resolve();else reject(failed());
                };
                const check=()=>{
                  if(this.currentSrc!==source){finish(false);return;}
                  if(this.complete)finish(this.naturalWidth>0);
                };
                this.addEventListener('load',check);this.addEventListener('error',check);
                observer=new MutationObserver(check);
                observer.observe(this,{attributes:true,attributeFilter:['src','srcset','sizes']});
                check();
              });
            }
            get width() { return this.isConnected ? Math.round(host.scrollMetric(idOf(this),6)) : Number(this.getAttribute('width') ?? this.naturalWidth); }
            set width(value) { this.setAttribute('width',value >>> 0); }
            get height() { return this.isConnected ? Math.round(host.scrollMetric(idOf(this),7)) : Number(this.getAttribute('height') ?? this.naturalHeight); }
            set height(value) { this.setAttribute('height',value >>> 0); }
          }
          function Image(width,height){
            const element=doc.createElement('img');
            if(width!==undefined)element.width=width;
            if(height!==undefined)element.height=height;
            return element;
          }
          Image.prototype=HTMLImageElement.prototype;
          globalThis.Image=Image;
          class HTMLMetaElement extends HTMLElement {}
          class HTMLStyleElement extends HTMLElement {}
          class HTMLScriptElement extends HTMLElement {}
          class HTMLLinkElement extends HTMLElement {}
          class HTMLInputElement extends HTMLElement {}
          class HTMLIFrameElement extends HTMLElement {}
          class HTMLDialogElement extends HTMLElement {}
          class HTMLDataListElement extends HTMLElement {}
          class HTMLMenuElement extends HTMLElement {}
          class HTMLPictureElement extends HTMLElement {}
          class HTMLSourceElement extends HTMLElement {}
          class HTMLTrackElement extends HTMLElement {}
          class HTMLMeterElement extends HTMLElement {}
          class HTMLProgressElement extends HTMLElement {}
          class HTMLOutputElement extends HTMLElement {}
          class HTMLLabelElement extends HTMLElement {}
          class HTMLOptGroupElement extends HTMLElement {}
          class HTMLButtonElement extends HTMLElement {}
          class HTMLSelectElement extends HTMLElement {}
          class HTMLTextAreaElement extends HTMLElement {}
          class HTMLOptionElement extends HTMLElement {}

          const semanticTypes = Object.assign(Object.create(null), {
            html: HTMLHtmlElement, head: HTMLHeadElement, body: HTMLBodyElement,
            div: HTMLDivElement, span: HTMLSpanElement, p: HTMLParagraphElement,
            h1: HTMLHeadingElement, h2: HTMLHeadingElement, h3: HTMLHeadingElement,
            h4: HTMLHeadingElement, h5: HTMLHeadingElement, h6: HTMLHeadingElement,
            br: HTMLBRElement, hr: HTMLHRElement, pre: HTMLPreElement,
            ul: HTMLUListElement, dl: HTMLDListElement, ol: HTMLOListElement, li: HTMLLIElement,
            time: HTMLTimeElement, data: HTMLDataElement, q: HTMLQuoteElement, blockquote: HTMLQuoteElement,
            ins: HTMLModElement, del: HTMLModElement, details: HTMLDetailsElement, form: HTMLFormElement,
            a: HTMLAnchorElement, img: HTMLImageElement, meta: HTMLMetaElement, style: HTMLStyleElement, script: HTMLScriptElement, link: HTMLLinkElement,
            input: HTMLInputElement, iframe: HTMLIFrameElement, textarea: HTMLTextAreaElement, option: HTMLOptionElement,
            select: HTMLSelectElement, button: HTMLButtonElement, label: HTMLLabelElement,
            menu: HTMLMenuElement, meter: HTMLMeterElement, progress: HTMLProgressElement, output: HTMLOutputElement,
            picture: HTMLPictureElement, source: HTMLSourceElement, track: HTMLTrackElement,
            dialog: HTMLDialogElement, datalist: HTMLDataListElement, optgroup: HTMLOptGroupElement
          });
          function elementPrototype(tag, id) {
            if (host.exactCase(id)&&!host.svg(id)&&host.namespaceOf(id)!=='http://www.w3.org/1999/xhtml')return Element.prototype;
            if (host.svg(id)) return (svgTypes[tag]??SVGElement).prototype;
            // Other bootstrap classes may still be in their TDZ when this function is declared.
            if (tag === 'canvas') return HTMLCanvasElement.prototype;
            if (tag === 'template') return HTMLTemplateElement.prototype;
            // Form nodes also use the named-properties proxy, so preserve their interface identity explicitly.
            if (tag === 'form') return HTMLFormElement.prototype;
            const type = semanticTypes[tag];
            return type ? type.prototype : HTMLElement.prototype;
          }

          function semanticReceiver(value, type) {
            const id = idOf(value), tag = host.tag(id);
            // Check the underlying node type, not its script-mutable prototype chain.
            if (type === HTMLElement ? tag[0] === '#' || host.svg(id) : elementPrototype(tag, id) !== type.prototype)
              throw new TypeError('Illegal invocation');
            return id;
          }
          function semanticString(value) { return `${value}`; }
          function semanticProperty(type, prop, read, write) {
            Object.defineProperty(type.prototype, prop, {
              enumerable: true, configurable: true,
              get() { return read(semanticReceiver(this, type)); },
              set(value) { write(semanticReceiver(this, type), value); }
            });
          }
          function semanticStringAttribute(type, prop, attr = prop) {
            semanticProperty(type, prop, id => host.attr(id, attr) ?? '',
              (id, value) => host.setAttr(id, attr, semanticString(value)));
          }
          function semanticBooleanAttribute(type, attr) {
            semanticProperty(type, attr, id => host.attr(id, attr) !== null,
              (id, value) => host.setAttr(id, attr, value ? '' : null));
          }
          function semanticBooleanKeyword(type, prop, attr, fallback) {
            semanticProperty(type, prop, id => {
              const value = host.attr(id, attr)?.toLowerCase();
              return value === 'true' ? true : value === 'false' ? false : fallback;
            }, (id, value) => host.setAttr(id, attr, value ? 'true' : 'false'));
          }
          function semanticKeywordAttribute(type, prop, attr, keywords, fallback) {
            semanticProperty(type, prop, id => {
              const keyword = host.attr(id, attr)?.toLowerCase();
              return keywords.includes(keyword) ? keyword : fallback;
            }, (id, value) => host.setAttr(id, attr, semanticString(value)));
          }
          function semanticReadLong(value, fallback) {
            if (value === null) return fallback;
            // HTML's integer parser permits leading ASCII whitespace, a sign, and trailing junk.
            let i = 0, c;
            for (; i < value.length; i++) {
              c = value.charCodeAt(i);
              if (c !== 32 && c !== 9 && c !== 10 && c !== 12 && c !== 13) break;
            }
            const negative = value[i] === '-';
            if (negative || value[i] === '+') i++;
            const first = i, limit = negative ? 2147483648 : 2147483647;
            let result = 0;
            for (; i < value.length; i++) {
              c = value.charCodeAt(i) - 48;
              if (c < 0 || c > 9) break;
              result = 10 * result + c;
              if (result > limit) return fallback;
            }
            return i === first ? fallback : negative && result !== 0 ? -result : result;
          }
          function semanticLongAttribute(type, attr, fallback) {
            semanticProperty(type, attr, id => semanticReadLong(host.attr(id, attr), fallback),
              (id, value) => host.setAttr(id, attr, String(value | 0)));
          }

          semanticStringAttribute(HTMLElement, 'title');
          semanticStringAttribute(HTMLElement, 'lang');
          semanticStringAttribute(HTMLElement, 'accessKey', 'accesskey');
          semanticKeywordAttribute(HTMLElement, 'dir', 'dir', ['ltr', 'rtl', 'auto'], '');
          semanticProperty(HTMLElement, 'contentEditable', id => {
            const value = host.attr(id, 'contenteditable')?.toLowerCase();
            return value === '' || value === 'true' ? 'true' : value === 'false' ? 'false' :
              value === 'plaintext-only' ? 'plaintext-only' : 'inherit';
          }, (id, value) => host.setAttr(id, 'contenteditable', semanticString(value)));
          semanticBooleanAttribute(HTMLElement, 'inert');
          semanticStringAttribute(HTMLElement, 'nonce');
          semanticStringAttribute(HTMLElement, 'enterKeyHint', 'enterkeyhint');
          semanticBooleanKeyword(HTMLElement, 'draggable', 'draggable', false);
          semanticBooleanKeyword(HTMLElement, 'spellcheck', 'spellcheck', true);
          semanticProperty(HTMLElement, 'tabIndex', id => semanticReadLong(host.attr(id, 'tabindex'), -1),
            (id, value) => host.setAttr(id, 'tabindex', String(value | 0)));
          semanticProperty(HTMLElement, 'hidden', id => {
            const value = host.attr(id, 'hidden');
            return value === null ? false : value.toLowerCase() === 'until-found' ? 'until-found' : true;
          }, (id, value) => {
            const v = typeof value === 'boolean' || typeof value === 'number' ? value : semanticString(value);
            host.setAttr(id, 'hidden', v === 'until-found' ? v : v === false || v === '' || v === 0 || v !== v ? null : '');
          });
          semanticProperty(HTMLElement, 'translate', id => {
            // Translation mode inherits through parent elements; no wrapper creation is needed.
            for (let i = id; i > 0 && host.tag(i)[0] !== '#'; i = host.parent(i)) {
              const value = host.attr(i, 'translate')?.toLowerCase();
              if (value === 'no') return false;
              if (value === '' || value === 'yes') return true;
            }
            return true;
          }, (id, value) => host.setAttr(id, 'translate', value ? 'yes' : 'no'));

          semanticBooleanAttribute(HTMLOListElement, 'reversed');
          semanticLongAttribute(HTMLOListElement, 'start', 1);
          semanticStringAttribute(HTMLOListElement, 'type');
          semanticLongAttribute(HTMLLIElement, 'value', 0);
          semanticStringAttribute(HTMLTimeElement, 'dateTime', 'datetime');
          semanticBooleanAttribute(HTMLMenuElement, 'compact');
          semanticStringAttribute(HTMLModElement, 'dateTime', 'datetime');
          semanticStringAttribute(HTMLDataElement, 'value');
          semanticBooleanAttribute(HTMLDetailsElement, 'open');
          semanticStringAttribute(HTMLDetailsElement, 'name');

          const referrerPolicies = ['no-referrer', 'no-referrer-when-downgrade', 'same-origin',
            'origin', 'strict-origin', 'origin-when-cross-origin', 'strict-origin-when-cross-origin', 'unsafe-url'];
          for (const prop of ['target', 'download', 'rel', 'hreflang', 'type']) semanticStringAttribute(HTMLAnchorElement, prop);
          function anchorURL(id){
            const raw=host.attr(id,'href');
            return raw===null?null:URL.parse(raw,host.environment('base'));
          }
          semanticProperty(HTMLAnchorElement,'href',id=>anchorURL(id)?.href??host.attr(id,'href')??'',
            (id,value)=>host.setAttr(id,'href',semanticString(value)));
          HTMLAnchorElement.prototype.toString=function(){return this.href};
          Object.defineProperty(HTMLAnchorElement.prototype,'origin',{get(){
            return anchorURL(semanticReceiver(this,HTMLAnchorElement))?.origin??'';
          }});
          for(const part of ['protocol','host','hostname','port','pathname','search','hash']){
            semanticProperty(HTMLAnchorElement,part,id=>anchorURL(id)?.[part]??(part==='protocol'?':':''),
              (id,value)=>{
                const url=anchorURL(id);
                if(!url)return;
                let text=semanticString(value);
                if(part==='protocol')text=text.replace(/:$/,'')+':';
                if(part==='pathname')text=(text.startsWith('/')?'':'/')+text.replace(/\?/g,'%3F').replace(/#/g,'%23');
                if(part==='search')text=text.replace(/#/g,'%23');
                url[part]=text;
                const authority=part==='host'?text:url.hostname+(url.port?':'+url.port:'');
                if(/[/?#]/.test(authority))return;
                const next=URL.parse(url.protocol+'//'+authority+url.pathname+url.search+url.hash);
                if(next)host.setAttr(id,'href',next.href);
              });
          }
          semanticKeywordAttribute(HTMLAnchorElement, 'referrerPolicy', 'referrerpolicy', referrerPolicies, '');
          semanticProperty(HTMLAnchorElement, 'text', id => host.text(id),
            (id, value) => host.setText(id, semanticString(value)));

          // Fetch/decoding hints reflect metadata only. They do not grant resource permissions.
          for (const prop of ['alt', 'src', 'srcset', 'sizes']) semanticStringAttribute(HTMLImageElement, prop);
          for(const type of [HTMLTrackElement,HTMLSourceElement]){
            semanticProperty(type,'src',id=>{
              const raw=host.attr(id,'src');
              return raw===null?'':URL.parse(raw,host.environment('base'))?.href??raw;
            },(id,value)=>host.setAttr(id,'src',semanticString(value)));
          }
          for(const prop of ['type','srcset','sizes','media'])semanticStringAttribute(HTMLSourceElement,prop);
          for(const prop of ['width','height'])semanticProperty(HTMLSourceElement,prop,
            id=>Math.max(0,semanticReadLong(host.attr(id,prop),0)),(id,value)=>host.setAttr(id,prop,String(value>>>0)));
          for(const prop of ['label','srclang'])semanticStringAttribute(HTMLTrackElement,prop);
          semanticBooleanAttribute(HTMLTrackElement,'default');
          semanticProperty(HTMLTrackElement,'kind',id=>{
            const kind=host.attr(id,'kind')?.toLowerCase()??'subtitles';
            return ['subtitles','captions','descriptions','chapters','metadata'].includes(kind)?kind:'metadata';
          },(id,value)=>host.setAttr(id,'kind',semanticString(value)));
          semanticKeywordAttribute(HTMLImageElement, 'referrerPolicy', 'referrerpolicy', referrerPolicies, '');
          semanticKeywordAttribute(HTMLImageElement, 'decoding', 'decoding', ['sync', 'async', 'auto'], 'auto');
          semanticKeywordAttribute(HTMLImageElement, 'loading', 'loading', ['lazy', 'eager'], 'eager');
          semanticKeywordAttribute(HTMLImageElement, 'fetchPriority', 'fetchpriority', ['high', 'low', 'auto'], 'auto');
          semanticProperty(HTMLImageElement, 'crossOrigin', id => {
            const value = host.attr(id, 'crossorigin');
            return value === null ? null : value.toLowerCase() === 'use-credentials' ? 'use-credentials' : 'anonymous';
          }, (id, value) => host.setAttr(id, 'crossorigin', value == null ? null : semanticString(value)));

          for (const prop of ['name', 'content', 'media']) semanticStringAttribute(HTMLMetaElement, prop);
          semanticStringAttribute(HTMLMetaElement, 'httpEquiv', 'http-equiv');
          semanticStringAttribute(HTMLStyleElement, 'media');
          semanticProperty(HTMLScriptElement,'async',id=>host.scriptAsync(id),
            (id,value)=>host.setScriptAsync(id,!!value));
          semanticBooleanAttribute(HTMLScriptElement, 'defer');
          semanticBooleanAttribute(HTMLScriptElement, 'noModule', 'nomodule');
          for(const prop of ['type','integrity','charset'])semanticStringAttribute(HTMLScriptElement,prop);
          for(const type of [HTMLScriptElement,HTMLLinkElement])
            semanticKeywordAttribute(type,'fetchPriority','fetchpriority',['high','low','auto'],'auto');
          semanticProperty(HTMLScriptElement,'crossOrigin',id=>{
            const value=host.attr(id,'crossorigin');
            return value===null?null:value.toLowerCase()==='use-credentials'?'use-credentials':'anonymous';
          },(id,value)=>host.setAttr(id,'crossorigin',value==null?null:semanticString(value)));
          semanticKeywordAttribute(HTMLScriptElement,'referrerPolicy','referrerpolicy',referrerPolicies,'');
          semanticProperty(HTMLScriptElement,'src',id=>{
            const raw=host.attr(id,'src');
            if(raw===null)return '';
            return URL.parse(raw,host.environment('base'))?.href??raw;
          },(id,value)=>host.setAttr(id,'src',semanticString(value)));
          semanticProperty(HTMLScriptElement,'text',id=>host.text(id),
            (id,value)=>host.setText(id,semanticString(value)));
          for(const prop of ['rel','media','type','hreflang','as','integrity'])semanticStringAttribute(HTMLLinkElement,prop);
          semanticProperty(HTMLLinkElement,'crossOrigin',id=>{
            const value=host.attr(id,'crossorigin');
            return value===null?null:value.toLowerCase()==='use-credentials'?'use-credentials':'anonymous';
          },(id,value)=>host.setAttr(id,'crossorigin',value==null?null:semanticString(value)));
          semanticProperty(HTMLLinkElement,'href',id=>{
            const raw=host.attr(id,'href');
            if(raw===null)return '';
            return URL.parse(raw,host.environment('base'))?.href??raw;
          },(id,value)=>host.setAttr(id,'href',semanticString(value)));
          semanticKeywordAttribute(HTMLLinkElement,'referrerPolicy','referrerpolicy',referrerPolicies,'');
          semanticStringAttribute(HTMLAnchorElement, 'ping');
          semanticStringAttribute(HTMLInputElement, 'inputMode', 'inputmode');
          semanticStringAttribute(HTMLInputElement, 'autocomplete');
          semanticStringAttribute(HTMLInputElement, 'dirName', 'dirname');
          semanticStringAttribute(HTMLTextAreaElement, 'dirName', 'dirname');
          semanticStringAttribute(HTMLInputElement, 'capture');
          semanticBooleanAttribute(HTMLInputElement, 'autofocus');
          semanticBooleanAttribute(HTMLInputElement, 'webkitdirectory');
          semanticKeywordAttribute(HTMLIFrameElement, 'loading', 'loading', ['eager', 'lazy'], 'eager');
          semanticKeywordAttribute(HTMLIFrameElement,'referrerPolicy','referrerpolicy',referrerPolicies,'');
          semanticStringAttribute(HTMLIFrameElement,'frameBorder','frameborder');
          semanticBooleanAttribute(HTMLIFrameElement,'allowFullscreen','allowfullscreen');
          semanticStringAttribute(HTMLIFrameElement, 'allow');
          const iframeSandboxLists = new WeakMap();
          Object.defineProperty(HTMLIFrameElement.prototype, 'sandbox', {
            configurable: true, enumerable: true,
            get() {
              semanticReceiver(this, HTMLIFrameElement);
              if (!iframeSandboxLists.has(this)) iframeSandboxLists.set(this, tokenList(this, 'sandbox'));
              return iframeSandboxLists.get(this);
            },
            set(value) { this.sandbox.value = semanticString(value); }
          });
          semanticProperty(HTMLOptionElement, 'value', id => host.attr(id, 'value') ?? node(id).text,
            (id, value) => host.setAttr(id, 'value', semanticString(value)));
          for (const type of [HTMLInputElement, HTMLTextAreaElement]) {
            semanticProperty(type, 'value', id => host.formValue(id), (id, value) => {
              const text=value===null?'':semanticString(value);
              if(type===HTMLInputElement&&host.inputType(id)==='file'){
                if(text!=='')throw new DOMException('File selection cannot be assigned a path','InvalidStateError');
                inputFiles.delete(node(id));
              }
              host.setFormValue(id,text);
            });
            semanticProperty(type, 'defaultValue', id => host.formDefaultValue(id),
              (id, value) => host.setFormDefaultValue(id, semanticString(value)));
            semanticProperty(type, 'selectionStart', id => host.formSelectionStart(id),
              (id, value) => host.setFormSelection(id, Number(value)|0, host.formSelectionEnd(id)));
            semanticProperty(type, 'selectionEnd', id => host.formSelectionEnd(id),
              (id, value) => {const end=Number(value)>>>0;host.setFormSelection(id,Math.min(end,host.formSelectionStart(id)),Math.min(end,2147483647))});
            Object.defineProperty(type.prototype,'setSelectionRange',{configurable:true,writable:true,value:function(start,end){
              const id=semanticReceiver(this,type);end=Math.min(Number(end)>>>0,2147483647);host.setFormSelection(id,Math.min(Number(start)>>>0,end),end);
            }});
          }

          for (const type of [SVGElement, SVGSVGElement, HTMLElement, HTMLHtmlElement, HTMLHeadElement, HTMLBodyElement, HTMLDivElement,
            HTMLSpanElement, HTMLParagraphElement, HTMLHeadingElement, HTMLBRElement, HTMLHRElement,
            HTMLPreElement, HTMLUListElement, HTMLDListElement, HTMLOListElement, HTMLLIElement,
            HTMLTimeElement, HTMLDataElement, HTMLQuoteElement, HTMLModElement, HTMLDetailsElement, HTMLFormElement,
            HTMLAnchorElement, HTMLImageElement, HTMLMetaElement, HTMLStyleElement, HTMLScriptElement, HTMLLinkElement, HTMLInputElement, HTMLIFrameElement, HTMLTextAreaElement,
            HTMLSelectElement, HTMLButtonElement, HTMLOptionElement, HTMLLabelElement, HTMLDialogElement,
            HTMLMenuElement, HTMLMeterElement, HTMLProgressElement, HTMLOutputElement,
            HTMLPictureElement, HTMLSourceElement, HTMLTrackElement,
            HTMLDataListElement, HTMLOptGroupElement]) {
            Object.defineProperty(globalThis, type.name, { value: type, writable: true, configurable: true });
              Object.defineProperty(type.prototype, Symbol.toStringTag, {value:type.name,configurable:true});
          }
        """;
}
