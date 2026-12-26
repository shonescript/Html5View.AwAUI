namespace Shone.Html5;

internal sealed partial class PageScript
{
    private const string URLPatternBindings = """
          const urlParts=['protocol','username','password','hostname','port','pathname','search','hash'];
          function patternParts(input,baseURL){
            if(typeof input==='object'&&input!==null){
              const {baseURL,...parts}=input;
              if(!baseURL)return parts;
              const base=new URL(baseURL);
              for(const name of urlParts){
                if(parts[name]!=null)break;
                parts[name]=base[name];
              }
              return parts;
            }
            const value=semanticString(input);
            if(value.length>8192)throw new TypeError('Pattern too long');
            const m=value.match(/^([^/]+):\/\/([^/?:#]+)(?::([^/?#]+))?(.*)$/);
            const base=m?null:new URL(baseURL);
            const path=m?m[4]:value;
            const parts={protocol:m?m[1]:base.protocol,hostname:m?m[2]:base.hostname,port:m?m[3]??'':base.port};
            const hash=path.indexOf('#'),before=hash<0?path:path.slice(0,hash);
            if(hash>=0)parts.hash=path.slice(hash+1);
            const search=before.indexOf('?');
            if(search>=0)parts.search=before.slice(search+1);
            if(before)parts.pathname=(base&&!before.startsWith('/')?base.pathname.replace(/[^/]*$/,''):'')+
              (search<0?before:before.slice(0,search));
            return parts;
          }
          function compilePart(key,value,ignoreCase){
            if(value.length>8192)throw new TypeError('Pattern too long');
            const names=[];
            let regex='^',anonymous=0;
            for(let i=0;i<value.length;i++){
              const c=value[i];
              const param=c===':'&&value.slice(i+1).match(/^[A-Za-z_][A-Za-z0-9_]*/);
              if(param||c==='*'){
                if(names.length>=32)throw new TypeError('Too many captures');
                const name=param?param[0]:String(anonymous++);
                if(names.includes(name))throw new TypeError('Duplicate parameter');
                names.push(name);
                regex+=!param?'(.*)':key==='pathname'?'([^/]+?)':key==='hostname'?'([^.]+?)':'(.+?)';
                if(param)i+=name.length;
              }else {
                const literal=c==='\\'&&i+1<value.length?value[++i]:c;
                regex+=literal.replace(/[\\^$.*+?()[\]{}|]/g,'\\$&');
              }
            }
            return {names,re:new RegExp(regex+'$',ignoreCase?'i':'')};
          }
          class URLPattern {
            constructor(input={},baseURL,options={}){
              if(baseURL&&typeof baseURL==='object'){options=baseURL;baseURL=undefined}
              const parts=patternParts(input,baseURL);
              this._matchers={};
              for(const key of urlParts){
                let value=String(parts[key]??'*');
                if(key==='protocol')value=value.replace(/:$/,'');
                if(key==='search'||key==='hash')value=value.replace(/^[?#]/,'');
                Object.defineProperty(this,key,{value,enumerable:true});
                this._matchers[key]=compilePart(key,value,options.ignoreCase||key==='protocol'||key==='hostname');
              }
            }
            test(input={},baseURL){return this.exec(input,baseURL)!==null}
            exec(input={},baseURL){
              let parts;
              try{parts=typeof input==='object'&&input!==null?patternParts(input):new URL(input,baseURL)}
              catch{return null}
              const result={inputs:baseURL===undefined?[input]:[input,baseURL]};
              for(const key of urlParts){
                let value=String(parts[key]??'');
                if(key==='protocol')value=value.replace(/:$/,'');
                if(key==='search'||key==='hash')value=value.replace(/^[?#]/,'');
                if(value.length>8192)return null;
                const {re,names}=this._matchers[key],match=re.exec(value);
                if(!match)return null;
                const groups=Object.create(null);
                names.forEach((name,index)=>groups[name]=match[index+1]);
                result[key]={input:value,groups};
              }
              return result;
            }
          }
          Object.assign(globalThis,{URLPattern});
        """;
}
