using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static partial class Program
{
    // Additional late inventory checks. These stay in a separate file so each
    // assertion can be mapped to the reference ledger without changing shared fixtures.
    private static void CoverageLate()
    {
        Case("H-0507", MutationObserverBatch);
        Case("H-0509", MutationObserverTakeRecords);
        Case("H-0510", MutationObserverValidation);
        Case("H-0511", ComputedStyleLiveNames);
        Case("H-0512", StyleReflectionAndWrites);
        Case("H-0481", WindowOpenSelfAndPopup);
    }

    private static void MutationObserverBatch()
    {
        using var page = ScriptPage("<div id=box><span id=old>one</span></div>", """
            const box=document.getElementById('box'), old=box.firstChild;
            const seen=[];
            const observer=new MutationObserver(records=>{
              for(const r of records) seen.push([r.type,r.target.id,r.attributeName,r.oldValue,
                r.addedNodes.length,r.removedNodes.length,r.previousSibling?.id??'',r.nextSibling?.id??''].join('|'));
            });
            observer.observe(box,{subtree:true,childList:true,attributes:true,attributeOldValue:true,characterData:true,characterDataOldValue:true});
            box.setAttribute('data-state','one');
            old.firstChild.data='two';
            const added=document.createElement('i'); added.id='new'; box.appendChild(added);
            log.textContent='pending';
            """);
        page.AdvanceFrame(1);
        var text = page.GetText("log");
        Require(text == "pending", "observer callback changed the page before the checkpoint");
        page.Evaluate("log.textContent=JSON.stringify(seen)");
        var result = page.GetText("log");
        Require(result == "[\"attributes|box|data-state||0|0||\",\"characterData|||one|0|0||\",\"childList|box|||1|0|old|\"]",
            "observer records did not preserve requested fields: " + result);
    }

    private static void MutationObserverTakeRecords()
    {
        using var page = ScriptPage("<div id=box></div>", """
            const box=document.getElementById('box'); let callbacks=0;
            const observer=new MutationObserver(records=>callbacks+=records.length);
            observer.observe(box,{attributes:true,attributeOldValue:true});
            box.setAttribute('data-x','a');
            const taken=observer.takeRecords();
            box.setAttribute('data-x','b');
            observer.disconnect();
            box.setAttribute('data-x','c');
            log.textContent=[taken.length,taken[0]?.oldValue??'',callbacks].join('|');
            """);
        Require(page.GetText("log") == "1||0", "takeRecords did not consume the queued mutation");
        page.Evaluate("log.textContent='still|'+callbacks");
        Require(page.GetText("log") == "still|0", "disconnect delivered a future mutation");
    }

    private static void MutationObserverValidation()
    {
        using var page = ScriptPage("<div id=box></div>", """
            const box=document.getElementById('box');
            const errors=[];
            for(const options of [{},{attributes:false,attributeOldValue:true},{attributes:false,attributeFilter:['id']},{characterData:false,characterDataOldValue:true}]){
              try { new MutationObserver(()=>{}).observe(box,options); errors.push('accepted'); }
              catch(e) { errors.push(e.name); }
            }
            try { new MutationObserver(()=>{}).observe(box,{attributes:true,attributeFilter:'id'}); errors.push('accepted'); }
            catch(e) { errors.push(e.name); }
            log.textContent=errors.join(',');
            """);
        Require(page.GetText("log") == "TypeError,TypeError,TypeError,TypeError,TypeError", "invalid observer options were accepted: " + page.GetText("log"));
    }

    private static void ComputedStyleLiveNames()
    {
        using var page = ScriptPage("<div id=box style='color:blue;margin:1px'></div>", """
            const box=document.getElementById('box'), style=getComputedStyle(box);
            const names=[]; for(let i=0;i<style.length;i++) names.push(style.item(i));
            const originalNames=names.join(',');
            const before=style.color;
            box.style.color='red';
            box.style.backgroundColor='lime';
            const currentNames=[]; for(let i=0;i<style.length;i++) currentNames.push(style.item(i));
            log.textContent=[before,style.color,names.includes('color'),names.includes('margin'),
              currentNames.join(',')===originalNames,style.backgroundColor].join('|');
            """);
        Require(page.GetText("log") == "rgb(0, 0, 255)|rgb(255, 0, 0)|true|true|true|rgb(0, 255, 0)",
            "computed style values or property-name snapshot changed: " + page.GetText("log"));
    }

    private static void StyleReflectionAndWrites()
    {
        using var page = ScriptPage("<div id=box></div>", """
            const box=document.getElementById('box'), style=box.style;
            const own=Object.prototype.hasOwnProperty.call(style,'color');
            const inherited=typeof style.getPropertyValue==='function' && typeof style.setProperty==='function';
            style.color='red';
            const reflected=style.getPropertyValue('color');
            style.setProperty('margin','2px');
            log.textContent=[own,inherited,reflected,style.margin,box.getAttribute('style')].join('|');
            """);
        Require(page.GetText("log") == "false|true|red|2px|color: red; margin: 2px;", "style reflection or writes changed ordinary accessors");
    }

    private static void WindowOpenSelfAndPopup()
    {
        using var page = ScriptPage("<div id=target></div>", """
            const selfResult=window.open('#target','_self');
            const popup=window.open('#target','popup');
            log.textContent=[selfResult===window,popup===null,location.hash].join('|');
            """);
        Require(page.GetText("log") == "true|true|#target", "window.open replaced or failed to preserve the source page");
    }
}
