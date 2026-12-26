using System.Globalization;
using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    private static void BindLanguage(JsEngine engine)
    {
        engine.SetFunction<string>("__page_language", () =>
            "zh-CN");
        engine.SetFunction<string, string, string, string>("__page_number", FormatNumber);
    }

    // Some hosts lack the ICU exports required by Jaunt. Use the platform's
    // number data for this subset only when Jaunt did not install Intl.
    private static string FormatNumber(string locale, string options, string text)
    {
        if (locale.Length > 85 || options.Length > 32 || text.Length > 1024) return "";
        CultureInfo culture;
        try { culture = new CultureInfo(locale, useUserOverride: false); }
        catch (CultureNotFoundException) { culture = CultureInfo.InvariantCulture; }
        var nfi = (NumberFormatInfo)culture.NumberFormat.Clone();
        string[] parts = options.Split('|');
        if (parts.Length != 4 || parts[0].Length is not (0 or 3) ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int min) ||
            !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int max) ||
            min > max || max > 100) return "";
        string currency = parts[0];
        if (parts[3] == "0") nfi.NumberGroupSeparator = nfi.CurrencyGroupSeparator = "";
        if (currency.Length != 0)
        {
            nfi.CurrencySymbol = currency switch
            {
                "USD" => "$", "EUR" => "€", "GBP" => "£", "CNY" or "JPY" => "¥", _ => currency
            };
            nfi.CurrencyNegativePattern = nfi.CurrencyPositivePattern switch { 0 => 1, 1 => 5, 2 => 9, _ => 8 };
        }
        bool money = currency.Length > 0;
        string format = (money ? "C" : "N") + max.ToString(CultureInfo.InvariantCulture);
        string formatted;
        if (decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var exact))
            formatted = Math.Round(exact, Math.Min(28, max), MidpointRounding.AwayFromZero).ToString(format, nfi);
        else if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
            formatted = number.ToString(format, nfi);
        else formatted = nfi.NaNSymbol;
        string separator = money ? nfi.CurrencyDecimalSeparator : nfi.NumberDecimalSeparator;
        string group = money ? nfi.CurrencyGroupSeparator : nfi.NumberGroupSeparator;
        int point = formatted.IndexOf(separator, StringComparison.Ordinal);
        if (point >= 0 && point + separator.Length + max <= formatted.Length && min < max)
        {
            int start = point + separator.Length, end = start + max, keep = end;
            while (keep > start + min && formatted[keep - 1] == '0') keep--;
            if (keep == start) keep = point;
            formatted = formatted.Remove(keep, end - keep);
        }
        return string.Join('|', formatted, separator, group, money ? nfi.CurrencySymbol : "");
    }

    private const string LanguageBindings = """
          const language = host.language(), userAgent=host.environment('agent');
          const chromeVersion=/\bChrome\/(\d+(?:\.\d+)*)/.exec(userAgent)?.[1];
          const browserBrands=version=>Object.freeze((version?['Chromium','Google Chrome']:[]).map(
            brand=>Object.freeze({brand,version})));
          const brands=browserBrands(chromeVersion?.split('.')[0]);
          const userAgentData=Object.freeze({
            brands, mobile:false, platform:'Windows',
            async getHighEntropyValues(hints){
              const result={brands,mobile:false,platform:'Windows'};
              if(Array.from(hints,String).includes('fullVersionList'))result.fullVersionList=browserBrands(chromeVersion);
              return result;
            }
          });
          class PluginArray {
            constructor(){throw new TypeError('Illegal constructor')}
            get length(){return 0}
            item(){return null}
            namedItem(){return null}
            refresh(){}
            [Symbol.iterator](){return [][Symbol.iterator]()}
            get [Symbol.toStringTag](){return 'PluginArray'}
          }
          class MimeTypeArray {
            constructor(){throw new TypeError('Illegal constructor')}
            get length(){return 0}
            item(){return null}
            namedItem(){return null}
            [Symbol.iterator](){return [][Symbol.iterator]()}
            get [Symbol.toStringTag](){return 'MimeTypeArray'}
          }
          const plugins=Object.freeze(Object.create(PluginArray.prototype));
          const mimeTypes=Object.freeze(Object.create(MimeTypeArray.prototype));
          class Navigator {
            constructor(){throw new TypeError('Illegal constructor')}
            javaEnabled(){return false}
            get [Symbol.toStringTag](){return 'Navigator'}
          }
          const navigatorProperties={ userAgent,userAgentData,platform:'Win32',appVersion:userAgent.replace(/^Mozilla\//,''),
              appCodeName:'Mozilla',appName:'Netscape',product:'Gecko',productSub:'20030107',vendor:'Google Inc.',vendorSub:'',
              plugins,mimeTypes,
              get onLine(){return host.environment('online')!=='false'},
              language, languages:Object.freeze([language,"zh","en"]), cookieEnabled:host.environment('cookies')==='true',
              get hardwareConcurrency(){return Math.max(1,+host.environment('cores')||1)}, maxTouchPoints:0 };
          for(const name of Object.keys(navigatorProperties))
            Object.defineProperty(Navigator.prototype,name,{configurable:true,enumerable:true,get(){return navigatorProperties[name]}});
          Object.defineProperty(globalThis,'navigator',{configurable:true,value:Object.create(Navigator.prototype)});
          Object.assign(globalThis,{Navigator,PluginArray,MimeTypeArray});
          if (typeof Intl === 'undefined') {
            function NumberFormat(locales, opts={}) {
              if (!new.target) return new NumberFormat(locales,opts);
              const locale = (Array.isArray(locales) ? locales[0] : locales) ?? language;
              const style = opts.style ?? 'decimal';
              if (style !== 'currency' && style !== 'decimal') throw new RangeError('Unsupported number style');
              if (style === 'currency' && opts.currency === undefined) throw new TypeError('Missing currency');
              const currency = style === 'currency' ? String(opts.currency).toUpperCase() : '';
              if (style === 'currency' && !/^[A-Z]{3}$/.test(currency)) throw new RangeError('Invalid currency');
              const digits = currency === 'JPY' ? 0 : currency ? 2 : 0;
              const min = Math.floor(opts.minimumFractionDigits ?? Math.min(digits,opts.maximumFractionDigits ?? digits));
              const max = Math.floor(opts.maximumFractionDigits ?? Math.max(min,currency ? digits : 3));
              if (!(min >= 0 && max >= min && max <= 100)) throw new RangeError('Invalid fraction digits');
              const config = [currency,min,max,opts.useGrouping===false?0:1].join('|');
              const read = value => {
                const raw = typeof value==='string' && value.trim()!=='' ? value.trim() :
                  typeof value==='bigint' ? String(value) : String(Number(value));
                const result = host.number(String(locale),config,raw);
                if (!result) throw new RangeError('Number formatting limit exceeded');
                return result.split('|');
              };
              this.format = value => read(value)[0];
              this.formatToParts = value => {
                const [s,decimal,group,symbol] = read(value);
                const parts=[];
                let fraction=false;
                for(let i=0;i<s.length;) {
                  const start=i, c=s[i++];
                  let type='literal';
                  if(c>='0' && c<='9') {
                    while(i<s.length && s[i]>='0' && s[i]<='9') i++;
                    type=fraction?'fraction':'integer';
                  } else if(symbol && s.startsWith(symbol,start)) {
                    type='currency'; i=start+symbol.length;
                  } else if(c===decimal) { type='decimal'; fraction=true; }
                  else if(c===group) type='group';
                  else if(c==='-') type='minusSign';
                  parts.push({type,value:s.slice(start,i)});
                }
                return parts;
              };
            }
            Object.defineProperty(globalThis,'Intl',{value:{NumberFormat},writable:true,configurable:true});
          }
        """;
}
