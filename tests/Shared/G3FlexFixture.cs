using AwAUI;

namespace Shone.Html5;

internal static class G3FlexFixture
{
    internal const string Html = """
        <!doctype html><style>
        body{margin:0}.row{display:flex;background:#112233}
        #bar{width:320px;height:60px;gap:10px;align-items:center}
        #a{order:1;flex:2 1 60px;background:blue;align-self:stretch}
        #b{order:-1;flex:1 1 60px;height:20px;background:lime}
        #c{flex:none;width:60px;height:30px;background:red;align-self:flex-end}
        #wrap{width:150px;height:100px;flex-flow:row-reverse wrap-reverse;gap:10px 20px;align-content:space-between;justify-content:center}
        #wrap div{width:60px;height:30px;background:blue}
        #col{width:120px;height:140px;flex-flow:column-reverse;gap:10px;align-items:flex-end}
        #short{width:40px;flex:0 1 80px;background:red}
        #long{width:60px;flex:0 2 80px;background:lime}
        #layers{width:180px;height:40px;flex-direction:row-reverse}
        #later{order:2;width:90px;background:blue;transform:translateX(40px)}
        #earlier{order:-1;width:90px;background:red}
        </style><body>
        <div class=row id=bar><span id=a></span><div id=b></div><div id=c></div></div>
        <div class=row id=wrap><div id=d></div><div id=e></div><div id=f></div></div>
        <div class=row id=col><div id=short></div><div id=long></div></div>
        <div class=row id=layers><div id=later></div><div id=earlier></div></div>
        <div id=out>PENDING</div>
        <script>
        (()=>{
          const by=id=>document.getElementById(id);
          function rect(id,x,y,w,h){
            const r=by(id).getBoundingClientRect(), got=[r.left,r.top,r.width,r.height], expected=[x,y,w,h];
            if(got.some((v,i)=>!Number.isFinite(v)||Math.abs(v-expected[i])>.05))throw Error(id+' got '+got+' expected '+expected);
          }
          try {
            rect('a',180,0,140,60); rect('b',0,20,100,20); rect('c',110,30,60,30);
            by('bar').style.width='260px'; rect('a',160,0,100,60);
            by('bar').style.flexDirection='row-reverse'; rect('a',0,0,100,60); rect('b',180,20,80,20);
            if(by('bar').firstChild!==by('a'))throw Error('DOM reordered');
            rect('d',85,130,60,30); rect('e',5,130,60,30); rect('f',45,60,60,30);
            by('wrap').style.flexWrap='wrap'; rect('f',45,130,60,30);
            rect('short',80,230,40,70); rect('long',60,160,60,60);
            by('col').style.flexDirection='column'; rect('long',60,240,60,60);
            rect('later',40,300,90,40); rect('earlier',90,300,90,40);
            by('out').textContent='PASS';
          }catch(e){by('out').textContent='FAIL: '+e.message;}
        })();
        </script>
        """;

    internal static void CheckPixels(Func<int, int, Color> sample)
    {
        Expect(50, 20, "#0000ff"); Expect(105, 20, "#112233"); Expect(145, 40, "#ff0000"); Expect(210, 30, "#00ff00");
        Expect(115, 75, "#0000ff"); Expect(115, 145, "#112233"); Expect(75, 145, "#0000ff");
        Expect(100, 195, "#ff0000"); Expect(100, 235, "#112233"); Expect(90, 265, "#00ff00");
        Expect(110, 320, "#0000ff"); Expect(155, 320, "#ff0000");
        void Expect(int x, int y, string hex)
        {
            var actual = sample(x, y);
            if (actual != Color.Parse(hex)) throw new InvalidDataException($"Flex pixel {x},{y}: {actual}, expected {hex}");
        }
    }
}
