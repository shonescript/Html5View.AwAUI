using System.Text;
using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    // Positive handles are script-created faces. Negative handles identify the
    // currently active CSS rules without exposing URLs from opaque sheets.
    private readonly Dictionary<int, CssWebFont> _fontDescriptors = [];
    private readonly Dictionary<CssWebFont, int> _cssFontHandles = new(ReferenceEqualityComparer.Instance);
    private IReadOnlyList<CssWebFont>? _reportedFonts;
    private readonly HashSet<int> _addedFonts = [];
    private int _fontSerial, _cssFontSerial, _fontSourceChars;
    private JsFunction? _fontNotify;
    private bool _fontPending;
    internal Func<CssWebFont, bool, int>? FontStatus;
    internal Action<int, CssWebFont?>? FontSelection;

    internal void NotifyFontFaces()
    {
        if (_fontNotify == null || _fontPending) return;
        _fontPending = true;
        _requestFrame?.Invoke();
    }

    private void DeliverFontFaces(JsEngine engine)
    {
        _fontPending = false;
        if (_fontNotify == null) return;
        try { engine.Invoke(_fontNotify); }
        catch (JsException error) { _reported ??= error; }
        Checkpoint(engine);
    }

    private void ReleaseFontFaces()
    {
        _fontNotify = null;
        FontStatus = null;
        FontSelection = null;
        _fontDescriptors.Clear();
        _cssFontHandles.Clear();
        _reportedFonts = null;
        _addedFonts.Clear();
    }

    private void BindFontFaces(JsEngine engine, LayoutTree layout)
    {
        engine.SetFunction<JsValue>("__page_watchFonts", callback => _fontNotify = JsFunction.FromValue(engine, callback));
        engine.SetFunction<int, string, string, int>("__page_defineFont", (id, css, source) =>
        {
            if (id < 0 || id != 0 && !_fontDescriptors.ContainsKey(id) || id == 0 && _fontSerial >= 256 ||
                css.Length > 2048 || source.Length > 1_500_000 || CssCascade.ParseScriptFont(css, source) is not { } font) return 0;
            if (id == 0)
            {
                if (_fontSourceChars + source.Length > 5_600_000) return 0;
                if (font.Source.Length is > 0 and <= 8192 &&
                    !font.Source.StartsWith("data:", StringComparison.OrdinalIgnoreCase) &&
                    Uri.TryCreate(_environment?.Invoke("base"), UriKind.Absolute, out var basis) &&
                    Uri.TryCreate(basis, font.Source, out var resolved))
                    font = font with { Source = resolved.AbsoluteUri };
                _fontSourceChars += source.Length;
                id = ++_fontSerial;
            }
            else font = font with { Source = _fontDescriptors[id].Source };
            _fontDescriptors[id] = font;
            if (_addedFonts.Contains(id)) FontSelection?.Invoke(id, font);
            return id;
        });
        engine.SetFunction<int, bool, bool>("__page_includeFont", (id, include) =>
        {
            if (id <= 0 || !_fontDescriptors.TryGetValue(id, out var font)) return false;
            if (include && _addedFonts.Count >= 64 && !_addedFonts.Contains(id)) return false;
            if (include ? _addedFonts.Add(id) : _addedFonts.Remove(id)) FontSelection?.Invoke(id, include ? font : null);
            return true;
        });
        engine.SetFunction<int, bool, int>("__page_fontStatus", (id, start) =>
            _fontDescriptors.TryGetValue(id, out var font) ? FontStatus?.Invoke(font, start) ?? 3 : 3);
        engine.SetFunction<int, string, bool>("__page_fontCovers", (id, text) =>
        {
            if (!_fontDescriptors.TryGetValue(id, out var font)) return false;
            if (font.Ranges.Length == 0) return true;
            foreach (var rune in text.EnumerateRunes()) if (font.Covers(rune.Value)) return true;
            return false;
        });
        engine.SetFunction("__page_activeFonts", (ref JsCallContext c) =>
        {
            layout.Ensure(true);
            var rules = layout.ActiveFonts;
            if (ReferenceEquals(_reportedFonts, rules)) return JsValue.Null;
            foreach (var (rule, id) in _cssFontHandles)
                if (!rules.Contains(rule, ReferenceEqualityComparer.Instance))
                {
                    _cssFontHandles.Remove(rule);
                    _fontDescriptors.Remove(id);
                }
            var entries = new JsValue[rules.Count];
            for (int i = 0; i < rules.Count; i++)
            {
                var rule = rules[i];
                if (!_cssFontHandles.TryGetValue(rule, out int id))
                {
                    _cssFontHandles.Add(rule, id = --_cssFontSerial);
                    _fontDescriptors.Add(id, rule);
                }
                string ranges = rule.Ranges.Length == 0 ? "U+0-10FFFF" :
                    string.Join(", ", rule.Ranges.Select(pair => $"U+{pair.Low:X}-{pair.High:X}"));
                entries[i] = c.CreateArray([id, rule.Family, rule.Style.ToString().ToLowerInvariant(),
                    rule.Weight.ToString(System.Globalization.CultureInfo.InvariantCulture), rule.Display, ranges]);
            }
            _reportedFonts = rules;
            return c.CreateArray(entries);
        });
    }

    private const string FontBindings = """
          const fontInfo=new WeakMap(),fontExtras=new Set(),fontLoading=new Set(),fontCss=new Map();
          const fontDefaults={style:'normal',weight:'normal',stretch:'normal',unicodeRange:'U+0-10FFFF',
            variant:'normal',featureSettings:'normal',variationSettings:'normal',display:'auto',
            ascentOverride:'normal',descentOverride:'normal',lineGapOverride:'normal'};
          const fontSetToken={},fontsDone=[],fontsFailed=[];
          let documentFonts=null,fontReady=null,finishFontReady=null,watchingFonts=false,updatingFonts=false;
          function watchFonts(){if(!watchingFonts){watchingFonts=true;host.watchFonts(updateFonts)}}
          function makeFontState(face,id,source,options){
            const state={id,source,options,status:'unloaded'};
            state.loaded=new Promise((resolve,reject)=>{state.resolve=resolve;state.reject=reject});
            state.loaded.catch(()=>{});
            fontInfo.set(face,state);return state;
          }
          function setFontDescriptors(state,options){
            const {family,style,weight,unicodeRange,display}=options;
            if(!family||/[{};"]/.test(family)||!/^(auto|block|swap|fallback|optional)$/.test(display)||
              [style,weight,unicodeRange].some(value=>/[{};]/.test(value)))
              throw new DOMException('Invalid font descriptor','SyntaxError');
            const id=host.defineFont(state.id,'font-family:"'+family+'";font-style:'+style+';font-weight:'+weight+
              ';unicode-range:'+unicodeRange+';font-display:'+display+';',state.source);
            if(!id)throw new DOMException('Invalid or unsupported font source','SyntaxError');
            state.id=id;state.options=options;
          }
          function fontSetEvent(type,faces){
            if(documentFonts)queueMicrotask(()=>documentFonts.dispatchEvent(new FontFaceSetLoadEvent(type,{fontfaces:faces})));
          }
          function inFontSet(face){return fontExtras.has(face)||fontCss.get(fontInfo.get(face).id)===face}
          function refreshFont(face,start=false){
            const state=fontInfo.get(face);
            if(state.status==='loaded'||state.status==='error')return state.status;
            const status=host.fontStatus(state.id,start);
            if(status===0&&state.status!=='loading')return state.status;
            if(status===1){
              state.status='loading';fontLoading.add(face);
              if(inFontSet(face)&&!finishFontReady){
                fontReady=new Promise(resolve=>{finishFontReady=resolve});
                fontSetEvent('loading',[]);
              }
              return state.status;
            }
            const waiting=fontLoading.delete(face);
            if(status===2){state.status='loaded';state.resolve(face)}
            else{state.status='error';state.reject(new DOMException('Font loading failed','NetworkError'))}
            if(waiting&&inFontSet(face))(status===2?fontsDone:fontsFailed).push(face);
            return state.status;
          }
          function updateFonts(){
            if(updatingFonts)return;
            updatingFonts=true;
            try{
              if(documentFonts){
                const rules=host.activeFonts();
                if(rules){
                  const active=new Set();
                  for(const [id,family,style,weight,display,unicodeRange] of rules){
                    active.add(id);
                    if(!fontCss.has(id)){
                      const face=Object.create(FontFace.prototype);
                      makeFontState(face,id,null,{...fontDefaults,family,style,weight,display,unicodeRange});fontCss.set(id,face);
                    }
                  }
                  for(const id of fontCss.keys())if(!active.has(id))fontCss.delete(id);
                }
                for(const face of fontCss.values())refreshFont(face);
                for(const face of fontExtras)refreshFont(face);
              }
              for(const face of fontLoading)if(!inFontSet(face))refreshFont(face);
              if(finishFontReady&&!Array.from(fontLoading).some(inFontSet)){
                const resolve=finishFontReady;finishFontReady=null;resolve(documentFonts);
                fontSetEvent('loadingdone',fontsDone.splice(0));
                if(fontsFailed.length)fontSetEvent('loadingerror',fontsFailed.splice(0));
              }
            }finally{updatingFonts=false}
          }
          class FontFace {
            constructor(family,source,descriptors={}){
              if(arguments.length<2)throw new TypeError('Expected family and source');
              watchFonts();
              const binary=source instanceof ArrayBuffer||ArrayBuffer.isView(source);
              if(binary){
                if(source.byteLength>1048576)throw new RangeError('Font data limit exceeded');
                const bytes=source instanceof ArrayBuffer?new Uint8Array(source):new Uint8Array(source.buffer,source.byteOffset,source.byteLength);
                source='url("data:font/ttf;base64,'+bytes.toBase64()+'")';
              }
              const options={...fontDefaults,family:String(family).trim().replace(/^(['"])(.*)\1$/,'$2')};
              for(const key of Object.keys(fontDefaults))if(descriptors?.[key]!=null)options[key]=String(descriptors[key]).trim();
              const state=makeFontState(this,0,String(source),options);
              try{setFontDescriptors(state,options);if(binary)refreshFont(this,true)}
              catch(error){state.status='error';state.reject(error)}
            }
            get status(){return refreshFont(this)}
            get loaded(){refreshFont(this);return fontInfo.get(this).loaded}
            load(){refreshFont(this,true);return fontInfo.get(this).loaded}
          }
          for(const key of ['family',...Object.keys(fontDefaults)])Object.defineProperty(FontFace.prototype,key,{
            enumerable:true,configurable:true,get(){return fontInfo.get(this).options[key]},
            set(value){
              const state=fontInfo.get(this);
              if(state.id<0)throw new DOMException('CSS-connected font face','InvalidModificationError');
              value=String(value).trim();
              if(state.options[key]===value)return;
              if(['family','weight','style','display','unicodeRange'].includes(key))
                setFontDescriptors(state,{...state.options,[key]:value});
              else state.options[key]=value;
            }
          });
          class FontFaceSetLoadEvent extends Event {
            constructor(type,options={}){super(type,options);Object.defineProperty(this,'fontfaces',{value:Object.freeze(Array.from(options.fontfaces??[]))})}
          }
          function fontMatches(set,font,text){
            const shorthand=String(font).trim();
            const parsed=/(?:^|\s)(?:\d*\.?\d+(?:px|pt|em|rem|%|pc|cm|in|mm|vw|vh|ch|ex)|0|(?:xx?-)?(?:small|large)|medium|smaller|larger)(?:\s*\/\s*\S+)?\s+(.+)$/i.exec(shorthand);
            if(!parsed)throw new DOMException('Invalid font shorthand','SyntaxError');
            const flags=shorthand.slice(0,parsed.index).toLowerCase().split(/\s+/);
            const style=flags.find(word=>word==='italic'||word==='oblique')??'normal';
            const weight=flags.find(word=>/^(?:[1-9]\d{0,2}|1000|bold|bolder|lighter)$/.test(word));
            const numeric=w=>w==='bold'||w==='bolder'?700:w==='lighter'?300:Number(w)||400;
            const names=parsed[1].split(',').map(s=>s.trim().replace(/^(['"])(.*)\1$/,'$2').toLowerCase());
            const candidates=[],best=new Map();
            text=String(text);
            for(const face of set){
              const name=face.family.toLowerCase();
              if(!names.includes(name)||!host.fontCovers(fontInfo.get(face).id,text))continue;
              const score=(face.style===style?0:2000)+Math.abs(numeric(face.weight)-numeric(weight));
              candidates.push({name,face,score});
              if(!best.has(name)||best.get(name)>score)best.set(name,score);
            }
            return candidates.filter(item=>item.score===best.get(item.name)).map(item=>item.face);
          }
          class FontFaceSet extends EventTarget {
            constructor(token){super();if(token!==fontSetToken)throw new TypeError('Illegal constructor')}
            get status(){updateFonts();return finishFontReady?'loading':'loaded'}
            get ready(){updateFonts();return fontReady??=Promise.resolve(this)}
            get size(){updateFonts();return fontExtras.size+fontCss.size}
            has(face){updateFonts();return fontExtras.has(face)||fontCss.get(fontInfo.get(face)?.id)===face&&face!==undefined}
            add(face){
              const state=fontInfo.get(face);if(!state)throw new TypeError('Expected a font face');
              if(state.id<0)throw new DOMException('CSS-connected font face','InvalidModificationError');
              if(!host.includeFont(state.id,true))throw new RangeError('Font set limit exceeded');
              fontExtras.add(face);refreshFont(face);return this;
            }
            delete(face){
              if(!fontExtras.delete(face))return false;
              host.includeFont(fontInfo.get(face).id,false);updateFonts();return true;
            }
            clear(){for(const face of Array.from(fontExtras))this.delete(face)}
            values(){updateFonts();return [...fontCss.values(),...fontExtras].values()}
            keys(){return this.values()}
            entries(){return Array.from(this,face=>[face,face]).values()}
            [Symbol.iterator](){return this.values()}
            forEach(callback,thisArg){for(const face of this)callback.call(thisArg,face,face,this)}
            check(font,text=' '){return fontMatches(this,font,text).every(face=>face.status==='loaded')}
            load(font,text=' '){try{return Promise.all(fontMatches(this,font,text).map(face=>face.load()))}catch(error){return Promise.reject(error)}}
          }
          for(const type of ['loading','loadingdone','loadingerror']){
            const handler=new WeakMap();
            Object.defineProperty(FontFaceSet.prototype,'on'+type,{get(){return handler.get(this)??null},set(fn){
              if(handler.has(this))this.removeEventListener(type,handler.get(this));
              handler.delete(this);
              if(typeof fn==='function'){handler.set(this,fn);this.addEventListener(type,fn)}
            }});
          }
          Object.defineProperty(Document.prototype,'fonts',{get(){
            watchFonts();if(!documentFonts)documentFonts=new FontFaceSet(fontSetToken);return documentFonts;
          }});
          Object.assign(globalThis,{FontFace,FontFaceSet,FontFaceSetLoadEvent});
        """;
}
