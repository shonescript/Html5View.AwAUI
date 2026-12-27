using AwAUI;
using AwAUI.Text.Testing;
using System.Text;

namespace Shone.Html5;

internal static partial class Program
{
    private static void ResourceCases()
    {
        Case("H-0073", CanvasFrames);
        Case("H-0074", CanvasBlend);
        Case("H-0075", CanvasPixels);
        Case("H-0076", CanvasDimensions);
        Case("H-0077", CanvasReset);
        Case("H-0079", EmptyCanvas);
        Case("H-0101[1]", () => ValidBase64("", ""));
        Case("H-0101[2]", () => ValidBase64(" \t\n\f\r", ""));
        Case("H-0101[3]", () => ValidBase64("SQ", "I"));
        Case("H-0101[4]", () => ValidBase64("Sf==", "I"));
        Case("H-0101[5]", () => ValidBase64("%53Q%3d%3D", "I"));
        Case("H-0101[6]", () => ValidBase64("Y\rW\tJ\n=", "ab"));
        Case("H-0101[7]", () => ValidBase64("Y %0cWI", "ab"));
        Case("H-0101[8]", () => ValidBase64("YWJj", "abc"));
        Case("H-0102[1]", () => BadBase64("z"));
        Case("H-0102[2]", () => BadBase64("bQ="));
        Case("H-0102[3]", () => BadBase64("bQ==="));
        Case("H-0102[4]", () => BadBase64("b==="));
        Case("H-0102[5]", () => BadBase64("bQ=b"));
        Case("H-0102[6]", () => BadBase64("b=Q="));
        Case("H-0102[7]", () => BadBase64("bQ==QQ=="));
        Case("H-0102[8]", () => BadBase64("bQ==%00"));
        Case("H-0102[9]", () => BadBase64("bQ%"));
        Case("H-0102[10]", () => BadBase64("b%G0Q"));
        Case("H-0102[11]", () => BadBase64("\vbQ"));
        Case("H-0102[12]", () => BadBase64("bQ\u00a0"));
        Case("H-0102[13]", () => BadBase64("a_-"));
        Case("H-0102[14]", () => BadBase64("%FEbQ="));
        Case("H-0224", PageInteractive);
        Case("H-0232", RectangleSnapshots);
        Case("H-0233", LocalDates);
        Case("H-0234", TitleHeading);
        Case("H-0235", RandomView);
        Case("H-0236", RetainedRequest);
    }

    private static void ValidBase64(string payload, string expected)
    {
        Require(DataUrl.TryBase64(payload, expected.Length, out var bytes) &&
            bytes.SequenceEqual(Encoding.ASCII.GetBytes(expected)), "incorrect payload");
        Require(!DataUrl.TryBase64(payload, expected.Length-1, out bytes) && bytes.Length==0, "overflow leaked bytes");
    }

    private static void BadBase64(string payload)
    {
        Require(!DataUrl.TryBase64(payload, 100, out var bytes) && bytes.Length==0, "malformed input accepted");
        Require(DataUrl.TryBase64("ZXg=", 2, out bytes) && bytes.AsSpan().SequenceEqual("ex"u8), "decoder state leaked");
    }

    private static HtmlDocument Drawing(string dimensions, string code) =>
        ScriptPage($"<canvas id=pad {dimensions}>fallback</canvas>",
            "const pad=document.querySelector('canvas'), pen=pad.getContext('2d',{willReadFrequently:true,colorSpace:'display-p3'});" + code);

    private static void CanvasFrames()
    {
        using var page=Drawing("width=1 height=1", """
            let calls=0;
            function paint(t){
              pen.fillStyle=['#00ff00','#0000ff','#ff0000'][calls++];
              pen.fillRect(0,0,1,1);
              const next=requestAnimationFrame(paint);
              if(t===60)cancelAnimationFrame(next);
              log.textContent=String(calls);
            }
            requestAnimationFrame(paint);
            """);
        byte[][] expected=[[0,255,0,255],[0,0,255,255],[255,0,0,255]];
        for(int i=0;i<3;i++)
        {
            page.AdvanceFrame(20*(i+1));
            Require(page.GetCanvasSnapshot("pad",3)==null,"snapshot limit");
            byte[]? pixels=page.GetCanvasSnapshot("pad",4);
            Require(pixels!=null&&pixels.SequenceEqual(expected[i]),"frame "+i);
            pixels![3]=0;
        }
        page.AdvanceFrame(100);
        Require(!page.NeedsFrame&&page.GetText("log")=="3"&&page.GetCanvasSnapshot("pad",4)![3]==255,"cancel or snapshot alias");
    }

    private static void CanvasBlend()
    {
        using var page=Drawing("width=4 height=3", """
            pen.fillStyle='#0000ff';pen.fillRect(-2,-2,5,4);
            pen.save();pen.globalAlpha=.5;pen.fillStyle='red';pen.fillRect(1,0,5,1);pen.restore();
            pen.fillStyle='broken';pen.fillRect(4,3,-1,-1);pen.clearRect(0,1,2,2);
            """);
        byte[] expected=[
            0,0,255,255, 128,0,128,255, 128,0,128,255, 255,0,0,128,
            0,0,0,0, 0,0,0,0, 0,0,255,255, 0,0,0,0,
            0,0,0,0, 0,0,0,0, 0,0,0,0, 0,0,255,255];
        byte[]? actual=page.GetCanvasSnapshot("pad",48);
        Require(actual!=null&&actual.SequenceEqual(expected),string.Join(",",actual??[]));
        page.Evaluate("pen.clearRect(0,0,4,3)");
        Require(page.GetCanvasSnapshot("pad",48)==null,"full clear retained content");
    }

    private static void CanvasPixels()
    {
        using var page=Drawing("width=2 height=2", """
            // Keep the byte-for-byte copy test in the backing bitmap's sRGB color space.
            const source=pen.createImageData(4,2,{colorSpace:'srgb'});
            if(source.colorSpace!=='srgb'||source.data.length!==32||!(source.data instanceof Uint8ClampedArray))throw Error('format');
            source.data.set([1,2,3,255,400,-3,33,90,15,25,35,255,10,20,30,255]);
            pen.globalAlpha=0;pen.putImageData(source,-1,0,3,1,-2,-1);
            source.data.fill(0);
            const read=pen.getImageData(2,1,-3,-1,{colorSpace:'srgb'}), blank=pen.createImageData(read);
            if(read.width!==3||read.height!==1||read.colorSpace!=='srgb'||blank.colorSpace!==read.colorSpace||
               blank.data.some(x=>x!==0))throw Error('copy');
            log.textContent=read.data.join(',');
            """);
        Require(page.GetText("log")=="0,0,0,0,255,0,33,90,15,25,35,255",page.GetText("log"));
        page.Evaluate("read.data.fill(0)");
        Require(page.GetCanvasSnapshot("pad",16)![0]==255,"read aliases bitmap");
    }

    private static void CanvasDimensions()
    {
        using var page=Drawing("", """
            const settings=pen.getContextAttributes();
            if(!settings.willReadFrequently||settings.alpha!==true||settings.colorSpace!=='display-p3'||
               pad.width!==300||pad.height!==150||pen!==pad.getContext('2d')||pad.getContext('webgl')!==null||pen.canvas!==pad)
              throw Error('context');
            pad.height=1;pad.width=2;
            if(pen.createImageData(1,1).colorSpace!==settings.colorSpace)throw Error('image color space');
            const empty=()=>{
              const pixel=pen.getImageData(0,0,1,1);
              return pixel.colorSpace===settings.colorSpace&&pixel.data[3]===0;
            };
            pen.fillStyle='blue';pen.save();pen.fillRect(0,0,1,1);
            pad.width=2;pen.restore();
            if(!empty()||pen.fillStyle!=='#000000')throw Error('property reset');
            pen.fillRect(0,0,1,1);pad.setAttribute('Height','1');
            if(!empty())throw Error('attribute reset');
            pad.removeAttribute('height');if(pad.height!==150)throw Error('fallback');
            pad.height=1;pen.fillStyle='rgba(0,0,255,0.5)';pen.fillRect(1,0,1,1);
            """);
        int id=page.Dom.ById("pad");
        Require(page.Dom.Attribute(id,"width")=="2"&&page.Dom.Attribute(id,"height")=="1"&&
            page.GetCanvasSnapshot("pad",8)!.AsSpan().SequenceEqual(new byte[]{0,0,0,0,0,0,255,128}),"reflected dimensions");
    }

    private static void CanvasReset()
    {
        using var page=Drawing("width=3 height=1","""
            pen.fillStyle='blue';pen.save();pen.globalAlpha=.4;pen.fillRect(0,0,3,1);
            pen.reset();pen.restore();
            if(pen.fillStyle!=='#000000'||pen.globalAlpha!==1||pen.getImageData(0,0,3,1).data.some(Boolean))throw Error('state');
            """);
        Require(page.GetCanvasSnapshot("pad",12)==null,"reset kept drawing");
        page.Evaluate("pen.fillRect(0,0,1,1)");
        Require(page.GetCanvasSnapshot("pad",12)![3]==255,"reset disabled drawing");
    }

    private static void EmptyCanvas()
    {
        using var page=ScriptPage("<canvas id=empty width=0 height=7></canvas><canvas id=huge width=90000 height=100000></canvas>", """
            for(const canvas of document.querySelectorAll('canvas')){
              const pen=canvas.getContext('2d');
              pen.fillRect(0,0,90000,90000);pen.putImageData(pen.createImageData(1,1),0,0);
              if(pen.getImageData(0,0,1,1).data[3]!==0)throw Error('unexpected pixel');
              try{pen.getImageData(0,0,90000,90000)}catch(e){log.textContent+=e.name+'/'}
              try{pen.createImageData(1,0)}catch(e){log.textContent+=e.name+'/'}
            }
            """);
        Require(page.GetText("log")=="RangeError/IndexSizeError/RangeError/IndexSizeError/"&&
            page.GetCanvasSnapshot("huge",int.MaxValue)==null&&page.GetCanvasSnapshot("empty",int.MaxValue)==null,"empty surfaces");
        page.Evaluate("const c=document.querySelector('#huge');c.width=c.height=1;c.getContext('2d').fillRect(0,0,1,1)");
        Require(page.GetCanvasSnapshot("huge",4)![3]==255,"recovery");
    }

    private static void PageInteractive()
    {
        using var page=ScriptPage("", """
            window.sj_evt={fire(key){log.textContent+=this===window.sj_evt?key:'bad'}};
            addEventListener('load',()=>log.textContent+='loaded/');
            """);
        Require(page.GetText("log")=="","early event");
        page.AdvanceFrame(1);
        page.AdvanceFrame(2);
        Require(page.GetText("log")=="loaded/onP1",page.GetText("log"));
    }

    private static void RectangleSnapshots() => ScriptResult("""
        const panel=document.body.appendChild(document.createElement('div'));
        panel.style.cssText='position:absolute;left:11px;top:15px;width:37px;height:22px';
        const a=panel.getBoundingClientRect(), descriptor=Object.getOwnPropertyDescriptor(DOMRectReadOnly.prototype,'width');
        if(!(a instanceof DOMRect)||Object.hasOwn(a,'width')||typeof descriptor.get!=='function'||
           descriptor.set!==undefined||!descriptor.configurable||descriptor.enumerable)
          throw Error('descriptor');
        a.custom=1;panel.style.width='75px';
        const b=panel.getBoundingClientRect(), plain=a.toJSON();
        if(b.custom!==undefined||plain===a||plain.width!==37||b.width!==75)throw Error('snapshot');
        plain.width=0;out.textContent=[a.x,a.y,a.left,a.top,a.right,a.bottom,a.width,a.height].join();
        ""","11,15,11,15,48,37,37,22");

    private static void LocalDates()
    {
        using var page=ScriptPage("", """
            function sample(iso){
              const d=new Date(iso);
              log.textContent=[d.getTimezoneOffset(),d.getHours(),d.getUTCHours(),d.getTime()].join()
            }
            """);
        foreach(int month in new[]{1,7})
        {
            var utc=new DateTimeOffset(2026,month,19,21,23,0,TimeSpan.Zero);
            page.Evaluate($"sample('{utc:O}')");
            var local=utc.ToLocalTime();
            Require(page.GetText("log")==$"{-local.Offset.TotalMinutes},{local.Hour},21,{utc.ToUnixTimeMilliseconds()}",page.GetText("log"));
        }
    }

    private static void TitleHeading()
    {
        using var page=HtmlDocument.ParseTrusted("""
            <title id=t>目录与说明</title><h1 id=h></h1><script>
            const heading=document.querySelector('h1'), label=document.getElementsByTagName('title')[0];
            heading.textContent=label.text;label.text='内容更新';
            </script>
            """);
        page.Layout(new TestTextEngine(),new Size(210,110));
        Require(page.GetText("h")=="目录与说明"&&page.GetText("t")=="内容更新","title reflection");
        page.Evaluate("document.title='changed';heading.textContent=label.text");
        Require(page.GetText("h")=="changed","title stale");
    }

    private static void RandomView() => DomProbe("", """
        const buffer=new Uint8Array(50);buffer.fill(253);
        const bytes=buffer.subarray(1,49);
        check(crypto.getRandomValues(bytes)===bytes&&bytes.length===48&&bytes.every(n=>n>=0&&n<=255),'integer view');
        check(bytes.some(n=>n!==253)&&buffer[0]===253&&buffer[49]===253,'view range');
        expect('TypeMismatchError',()=>crypto.getRandomValues(new Float32Array(8)));
        expect('QuotaExceededError',()=>crypto.getRandomValues(new Uint8Array(65537)));
        """);

    private static void RetainedRequest()
    {
        using var page=HtmlDocument.ParseTrusted("""
            <output id=o></output><script>
            (()=>{
              const request=new XMLHttpRequest(),owner=document.body;
              owner.marker='preserved';request.open('GET','/pending');
              request.onreadystatechange=()=>{
                if(request.readyState===4)document.querySelector('output').textContent=[
                  document.body===owner,document.body.marker,request.status,request.responseText].join()
              };
              request.send();
            })()
            </script>
            """);
        page.Address=new Uri("https://example.org/page");
        List<HtmlHostRequestToken> requests=[];
        page.SetRequestHandler(requests.Add);
        page.Layout(new TestTextEngine(),new Size(280,100));
        Require(requests.Count==1,"missing request");
        GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
        var reply=new HtmlHostResponse(200,null,"release"u8.ToArray());
        Require(page.CompleteHostRequest(requests[0],reply)&&!page.CompleteHostRequest(requests[0],reply),"response identity");
        page.AdvanceFrame(5);
        Require(page.GetText("o")=="true,preserved,200,release",page.GetText("o"));
    }
}
