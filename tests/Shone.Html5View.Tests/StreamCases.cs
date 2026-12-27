using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static partial class Program
{
    private static void StreamCases()
    {
        Case("H-0164[1]", PolicyTransforms);
        Case("H-0165[1]", BinaryResponse);
        Case("H-0166", StreamChunks);
        Case("H-0167", StreamOrder);
        Case("H-0168", CompressionLimit);
        Case("H-0195[1]", HeaderIteration);
        Case("H-0196[3]", StreamingUtf8);
        Case("H-0197[3]", HydrateMenu);
        Case("H-0198[3]", EventReceivers);
        Run("trusted inline module lifecycle and denial", ModuleLifecycle);
        Run("live descendant collection updates", DescendantQueries);
    }

    private static void PolicyTransforms() => DomProbe("", """
        const options={createHTML:value=>'<b>'+value+'</b>',createScript:value=>'void '+value,createScriptURL:value=>'local/'+value};
        const rule=trustedTypes.createPolicy('render',options);
        check(rule===trustedTypes.getPolicy('render')&&trustedTypes.getPolicy('other')===null,'policy lookup');
        const html=rule.createHTML(7),script=rule.createScript(9),url=rule.createScriptURL('a');
        check(trustedTypes.isHTML(html)&&trustedTypes.isScript(script)&&trustedTypes.isScriptURL(url),'trusted types');
        check(String(html)==='<b>7</b>'&&String(script)==='void 9'&&String(url)==='local/a','mapping');
        expect('TypeError',()=>trustedTypes.createPolicy('render',{}));
        """);

    private static HtmlDocument ModulePage(string body,Action<HtmlHostRequestToken>? requests=null)
    {
        var page=HtmlDocument.ParseTrusted("""
            <output id=out></output><script>addEventListener('load',()=>document.querySelector('output').textContent+='!')</script>
            <script type=module>
            const result=document.querySelector('output'), verify=(condition,text)=>{if(!condition)throw Error(text)};
            """+body+"</script>",enableInlineModules:true);
        try
        {
            page.Address=new Uri("https://example.org/application");
            if(requests!=null)page.SetRequestHandler(requests);
            page.Layout(new TestTextEngine(),new Size(220,100));
            return page;
        }
        catch { page.Dispose();throw; }
    }

    private static void ModuleLifecycle()
    {
        const string markup="""
            <output id=o></output><script type=module>
            const secret=13;await Promise.resolve();
            document.querySelector('output').textContent+=(this===undefined&&window.secret===undefined)?'M':'bad';
            </script><script>document.querySelector('output').textContent='C'</script>
            <script type=module src='https://example.org/disabled'>throw Error('external')</script>
            """;
        foreach(bool enabled in new[]{false,true})
        {
            using var page=HtmlDocument.ParseTrusted(markup,enabled);
            page.Layout(new TestTextEngine(),new Size(220,100));
            page.AdvanceFrame(5);
            Require(page.GetText("o")==(enabled?"CM":"C"),"module order or disabled execution");
        }
    }

    private static void BinaryResponse()
    {
        List<HtmlHostRequestToken> requests=[];
        using var page=ModulePage("""
            const viaHost=await fetch('/asset'), buffer=await viaHost.arrayBuffer();
            verify(buffer instanceof ArrayBuffer&&new Uint8Array(buffer).join()==='67,255,68','binary transfer');
            const bytes=new Uint8Array([67,255,68]),made=new Response(bytes);
            const clone=made.clone();bytes.fill(0);
            verify(await clone.text()==='C�D'&&!made.bodyUsed,'clone');
            const copy=await made.arrayBuffer();
            verify(copy instanceof ArrayBuffer&&new Uint8Array(copy).join()==='67,255,68','owned bytes');
            let failed=false;try{await made.text()}catch(e){failed=e instanceof TypeError}
            verify(failed&&made.bodyUsed,'one-shot');
            const info=await new Response('{"items":13}',{headers:{'Content-Type':'application/json'}}).json();
            verify(info.items===13&&new Response(null).body===null&&new Response(new Uint8Array()).body!==null&&
              new Response(null,{status:204}).body===null,'body shape');
            const hash=await crypto.subtle.digest('SHA-256',new TextEncoder().encode('hello'));
            verify(hash instanceof ArrayBuffer&&new Uint8Array(hash).toHex()==='2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824','digest');
            const bulk=await crypto.subtle.digest('SHA-256',new Uint8Array(5242880));
            verify(bulk instanceof ArrayBuffer&&bulk.byteLength===32,'large buffer');
            result.textContent+='ok';
            """,requests.Add);
        page.AdvanceFrame(1);
        Require(requests.Count==1&&page.GetText("out")=="","early load or missed request");
        Require(page.CompleteHostRequest(requests[0],new HtmlHostResponse(200,null,new byte[]{67,255,68})),"rejected reply");
        page.AdvanceFrame(2);
        // Completing a deferred module can queue the window load event for the next frame.
        if (!page.WindowLoaded && page.NeedsFrame) page.AdvanceFrame(3);
        Require(page.WindowLoaded && page.GetText("out")=="ok!",page.GetText("out"));
    }

    private static void StreamChunks()
    {
        using var page=ModulePage("""
            const stream=new ReadableStream({start(c){c.enqueue('part');c.close()}});
            const reader=stream.getReader();
            let locked=false;try{stream.getReader()}catch(e){locked=e instanceof TypeError}
            const item=await reader.read();
            verify(locked&&stream.locked&&item.value==='part'&&!item.done&&(await reader.read()).done,'reader lock');
            reader.releaseLock();verify(!stream.locked,'unlock');
            let canceled;
            const cancel=new ReadableStream({cancel(value){canceled=value;return 12}});
            verify(await cancel.cancel('user')===undefined&&canceled==='user'&&!cancel.locked,'cancel');
            async function convert(pair,chunks){
              const writer=pair.writable.getWriter();
              for(const input of chunks)await writer.write(input);
              await writer.close();
              return (await pair.readable.getReader().read()).value;
            }
            verify(await convert(new TransformStream({transform(n,c){c.enqueue(n*2)}}),[7])===14,'transform');
            const symbol=new TextEncoder().encode('🌊');
            verify(await convert(new TextDecoderStream(),[symbol.slice(0,2),symbol.slice(2)])==='🌊','decoder');
            const zipped=await convert(new CompressionStream('gzip'),[symbol,new Uint8Array([65])]);
            verify(zipped.length>2&&zipped[0]===31&&zipped[1]===139,'gzip header');
            const bytes=await convert(new DecompressionStream('gzip'),[zipped]);
            result.textContent=new TextDecoder().decode(bytes);
            """);
        page.AdvanceFrame(5);
        Require(page.GetText("out")=="🌊A!",page.GetText("out"));
    }

    private static void StreamOrder()
    {
        using var page=ModulePage("""
            const trace=[];
            let pending=false;
            const source=new ReadableStream({
              async pull(c){await Promise.resolve();c.enqueue(11);c.enqueue(15);c.close()}
            });
            const sink=new WritableStream({
              async write(n){verify(!pending,'overlap');pending=true;await Promise.resolve();trace.push(n);pending=false},
              close(){trace.push('end')}
            });
            await source.pipeTo(sink);verify(!source.locked&&!sink.locked,'locks');
            const pair=new TransformStream({
              async transform(n,c){await Promise.resolve();c.enqueue(n+3)},
              async flush(c){await Promise.resolve();c.enqueue('tail')}
            });
            const writer=pair.writable.getWriter();
            await writer.write(7);await writer.close();
            const reader=pair.readable.getReader();
            trace.push((await reader.read()).value,(await reader.read()).value,(await reader.read()).done);
            result.textContent=trace.join();
            """);
        page.AdvanceFrame(5);
        Require(page.GetText("out")=="11,15,end,10,tail,true!",page.GetText("out"));
    }

    private static void CompressionLimit()
    {
        using var page=ModulePage("""
            for(const split of [0,17]){
              const writer=new CompressionStream('gzip').writable.getWriter();
              if(split)await writer.write(new Uint8Array(split));
              try{await writer.write(new Uint8Array(4194305-split))}
              catch(e){result.textContent+=e.name}
            }
            """);
        page.AdvanceFrame(5);
        Require(page.GetText("out")=="TypeErrorTypeError!",page.GetText("out"));
    }

    private static void HeaderIteration() => DomProbe("", """
        const h=new Headers({'X-Size':'8','X-Mode':'  png '});
        const i=h.entries(),copy=new Headers(h);
        check(i[Symbol.iterator]()===i&&JSON.stringify([...i])==='[["x-mode","png"],["x-size","8"]]','iterator');
        check([...h.keys()].join()==='x-mode,x-size'&&[...h.values()].join()==='png,8'&&
          JSON.stringify([...copy])===JSON.stringify([...h]),'iteration');
        h.append('X-MODE','jpg');h.delete('X-Size');
        check(h.get('x-mode')==='png, jpg'&&!h.has('x-size')&&copy.get('x-size')==='8','independent copy');
        expect('TypeError',()=>h.set('invalid name','x'));
        """);

    private static void StreamingUtf8() => DomProbe("", """
        const encoder=new TextEncoder(),decoder=new TextDecoder('utf8'), bytes=encoder.encode('R星🌊S');
        check(bytes instanceof Uint8Array&&bytes.buffer instanceof ArrayBuffer,'realm');
        bytes[0]=81;check(decoder.decode(bytes.buffer)==='Q星🌊S','UTF-8');
        const part=encoder.encodeInto('P🌊光',bytes.subarray(1,7));
        check(part.read===3&&part.written===5&&bytes[0]===81&&bytes[6]===140,'codepoint boundary');
        const prefix=decoder.decode(new DataView(bytes.buffer,1,3),{stream:true});
        check(prefix+decoder.decode(bytes.subarray(4,6))==='P🌊','carry');
        check(decoder.decode(new Uint8Array([239,187]),{stream:true})+decoder.decode(new Uint8Array([191,84]))==='T','BOM');
        check(decoder.decode(encoder.encode('\udfff'))==='�','surrogate');
        expect('TypeError',()=>new TextDecoder('utf-8',{fatal:true}).decode(new Uint8Array([192,128])));
        expect('TypeError',()=>encoder.encodeInto('!',new Uint8ClampedArray(2)));
        """);

    private static void HydrateMenu()
    {
        using var page=HtmlDocument.ParseTrusted("""
            <nav><button id=switch aria-expanded=false style="width:150px;height:36px">old</button></nav>
            <script>self.feed=[[1,'选项'],[0,'skip']]</script>
            <script>
            const button=document.querySelector('button');
            const stream=new ReadableStream({start(control){
              const send=([kind,value])=>{if(kind===1)control.enqueue(new TextEncoder().encode(value))};
              feed.forEach(send);feed.push=send;
              document.addEventListener('DOMContentLoaded',()=>control.close());
            }});
            (async()=>{
              const reader=stream.getReader(),decode=new TextDecoder();let text='';
              for(;;){const next=await reader.read();if(next.done)break;text+=decode.decode(next.value,{stream:true})}
              const pairs=new URL('https://example.org/?p=3&p=5').searchParams;
              for(const iter of [pairs.entries(),pairs])for(const [name,n] of iter)text+=name+n;
              button.textContent=text+decode.decode();
              document.addEventListener('click',e=>{if(e.target===button)button.setAttribute('aria-expanded','true')});
            })()
            </script><script>feed.push([1,'🌿'])</script>
            """);
        page.Layout(new TestTextEngine(),new Size(300,120));
        int id=page.Dom.ById("switch");
        page.AdvanceFrame(0);
        Require(page.GetText("switch")=="选项🌿p3p5p3p5"&&page.Dom.Attribute(id,"aria-expanded")=="false",page.GetText("switch"));
        var bounds=page.GetBoundingClientRect("switch");
        page.Click(new Point(bounds.Left+4,bounds.Top+4));
        Require(page.Dom.ById("switch")==id&&page.Dom.Attribute(id,"aria-expanded")=="true","delegated activation");
    }

    private static void EventReceivers() => DomProbe("", """
        const seen=[];
        function note(e){'use strict';check(this===e.currentTarget,'receiver');seen.push(this===document?'d':'w')}
        addEventListener('test',note);parent.addEventListener('test',note);document.addEventListener('test',note);
        dispatchEvent(new Event('test'));document.dispatchEvent(new Event('test'));
        self.removeEventListener('test',note);window.dispatchEvent(new Event('test'));
        expect('TypeError',()=>EventTarget.prototype.addEventListener.call({},'test',note));
        const channel=new BroadcastChannel('events');
        for(const item of [navigation,visualViewport,performance,channel,matchMedia('screen')]){
          item.addEventListener('probe',e=>{if(e.target===item)seen.push('x')});item.dispatchEvent(new Event('probe'));
        }
        channel.close();
        check(!navigator.addEventListener&&!document.querySelectorAll('b').addEventListener&&seen.join('')==='wdxxxxx',seen.join());
        """);

    private static void DescendantQueries() => DomProbe("<main><b class='red' name='key'></b></main><b class='red'></b>", """
        const parent=document.querySelector('main'),tags=parent.getElementsByTagName('B'),
          names=document.getElementsByName('key'),classes=parent.getElementsByClassName('red');
        check(tags instanceof HTMLCollection&&tags.length===1&&classes.length===1&&names[0]===tags[0],'initial');
        const second=parent.appendChild(el('b'));second.className='red';second.id='next';
        check(tags.length===2&&classes.length===2&&tags.next===second&&tags.item(3)===null,'added');
        tags[0].remove();second.className='blue';
        check(!names.length&&!classes.length&&tags[0]===second,'live');
        """);
}
