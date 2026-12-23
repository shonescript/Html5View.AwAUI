using AwAUI;

namespace Shone.Html5;

// One trusted page shared by the native, GPU and WebView2 G4 flow comparators.
internal static class G4FlowFixture
{
    internal static void CheckPixels(Func<int, int, Color> sample)
    {
        Expect(12, 12, "#ff0000");      // left float
        Expect(335, 12, "#0000ff");     // right float
        Expect(12, 52, "#00ff00");      // BFC/flow-root child
        Expect(12, 190, "#ff0000");     // first balanced column item
        Expect(120, 190, "#00ff00");    // first item in second balanced column
        Expect(230, 190, "#ff8800");    // first item in third balanced column
        Expect(100, 390, "#ff0000");    // percentage-offset absolute child
        Expect(30, 450, "#0000ff");     // stretched absolute child
        Expect(12, 535, "#ff8800");     // integrated float in a column card
        Expect(140, 530, "#ff00ff");    // integrated absolute badge
        Expect(55, 400, "#00aaaa");     // through static wrapper
        Expect(105, 200, "#eeeeee");    // column gutter
        Expect(210, 235, "#ff8800");    // spanner across the gutter
        Expect(180, 290, "#aa00aa");    // sequential second column
        Expect(175, 535, "#0088ff");    // float moved with its column
        Expect(300, 530, "#ffff00");    // nested badge
        Expect(1250, 875, "#800080");   // fixed at the viewport edge
        Expect(140, 600, "#0088ff");    // absolute grid area
        Expect(30, 600, "#ff8800");     // first track still occupied by normal flow
        Expect(14, 665, "#00aaaa");     // left float cleared alone
        Expect(165, 665, "#0000ff");    // right float above following block background
        Expect(30, 720, "#ff0000");     // first piece of fragmented block
        Expect(105, 700, "#eeeeee");    // gutter is not part of the union box
        Expect(135, 700, "#ff0000");    // second piece
        Expect(135, 720, "#eeeeee");    // unused end of second column

        void Expect(int x, int y, string hex)
        {
            var actual = sample(x, y);
            if (actual != Color.Parse(hex))
                throw new InvalidDataException($"G4 flow pixel {x},{y}: {actual}, expected {hex}");
        }
    }

    internal const string Html = """
        <!doctype html><style>
        *{box-sizing:border-box}body{margin:0;background:#ffffff}
        #flow-stage{width:360px;height:180px;display:flow-root;background:#eeeeee}
        #left{float:left;width:70px;height:40px;background:red}
        #right{float:right;width:60px;height:30px;background:blue}
        #avoid{display:flow-root;width:300px;height:36px;background:lime}
        #clear-left{clear:left;height:20px;background:#ff8800}
        #clear-right{clear:right;height:20px;background:#ff00ff}
        #clear-both{clear:both;height:20px;background:#00ffff}
        #columns-stage{width:360px;height:180px;padding:0;background:#dddddd;display:flow-root}
        #balanced{width:320px;column-count:3;column-gap:10px;column-fill:balance;background:#eeeeee}
        .col-item{height:24px;break-inside:avoid}
        #c1{background:red}#c2{background:blue}#c3{background:lime}#c4{background:#00aaaa}#c5{background:#ff8800}#c6{background:#0088ff}
        #span{column-span:all;height:16px;background:#ff8800}
        #auto{width:320px;height:60px;column-count:2;column-gap:10px;column-fill:auto;background:#cccccc}
        .auto-item{height:60px;break-inside:avoid;background:#aa00aa}
        #pos-stage{position:relative;width:360px;height:160px;padding:10px;background:#dddddd}
        #percent{position:absolute;left:10%;right:20px;top:10px;bottom:70px;background:red}
        #stretch{position:absolute;left:20px;right:30px;top:70px;bottom:10px;background:blue;z-index:2}
        #static-wrapper{position:static}
        #nested{position:absolute;left:40px;top:30px;width:30px;height:20px;background:#00aaaa;z-index:3}
        #fixed{position:fixed;right:12px;bottom:12px;width:25px;height:25px;background:#800080;z-index:20}
        #integrated{width:320px;height:60px;column-count:2;column-gap:10px;column-fill:auto;background:#dddddd}
        .card{position:relative;display:flow-root;width:155px;height:60px;break-inside:avoid;background:#fafafa}
        .thumb{float:left;width:38px;height:38px;margin:4px;background:#ff8800}
        .badge{position:absolute;right:4px;top:4px;width:20px;height:16px;background:#ff00ff;z-index:2}
        #i2 .thumb{background:#0088ff}#i2 .badge{background:#ffff00}
        #overlay-grid{display:grid;position:relative;grid-template-columns:80px 140px;grid-template-rows:60px;gap:10px;width:230px}
        #overlay{position:absolute;grid-column:2 / 3;grid-row:1 / 2;inset:5px 10px;background:#0088ff;z-index:2}
        #first{float:right;background:#ff8800}#second{background:lime}
        #isolated{display:flow-root;width:180px}
        #out{position:absolute;left:-1000px;top:-1000px}
        </style>
        <div id=flow-stage>
          <div id=left></div><div id=right></div><div id=avoid></div>
          <div id=clear-left></div><div id=clear-right></div><div id=clear-both></div>
        </div>
        <div id=columns-stage>
          <div id=balanced><div id=c1 class=col-item></div><div id=c2 class=col-item></div>
            <div id=c3 class=col-item></div><div id=c4 class=col-item></div><div id=c5 class=col-item></div><div id=c6 class=col-item></div><div id=span></div></div>
          <div id=auto><div class=auto-item></div><div class=auto-item id=next></div></div>
        </div>
        <div id=pos-stage><div id=percent></div><div id=stretch></div><div id=static-wrapper><div id=nested></div></div></div>
        <div id=integrated><div id=i1 class=card><div class=thumb></div><div class=badge></div></div>
          <div id=i2 class=card><div class=thumb id=thumb></div><div class=badge id=badge></div></div></div>
        <div id=overlay-grid><div id=overlay></div><div id=first></div><div id=second></div></div>
        <div id=isolated><i style="float:left;width:50px;height:20px"></i><i style="float:right;width:40px;height:50px;background:blue"></i>
          <div id=clear style="clear:left;height:10px;background:#00aaaa"></div></div>
        <div id=slices style="columns:2;column-fill:auto;column-gap:10px;width:210px;height:40px;background:#eeeeee"><div id=piece style="height:60px;background:red"></div></div>
        <div id=viewport style="position:fixed;inset:0"></div><div id=fixed></div><div id=out>PENDING</div>
        <script>
        (() => {
          const by=id=>document.getElementById(id), r=id=>by(id).getBoundingClientRect();
          function rect(id,x,y,w,h) {
            const q=r(id), a=[q.left,q.top,q.width,q.height], b=[x,y,w,h];
            if(a.some((v,i)=>!Number.isFinite(v)||Math.abs(v-b[i])>.05)) throw Error(id+' got '+a+' expected '+b);
          }
          try {
            const left=by('left'), right=by('right');
            rect('left',0,0,70,40); rect('right',300,0,60,30); rect('avoid',0,40,300,36);
            rect('clear-left',0,76,360,20); rect('clear-right',0,96,360,20); rect('clear-both',0,116,360,20);
            for(let i=0;i<6;i++) rect('c'+(i+1),110*Math.floor(i/2),180+24*(i%2),100,24);
            rect('span',0,228,320,16); rect('balanced',0,180,320,64); rect('next',165,244,155,60);
            rect('percent',36,370,304,80); rect('stretch',20,430,310,80); rect('nested',40,390,30,20);
            const viewport=r('viewport');
            rect('fixed',viewport.width-37,viewport.height-37,25,25); by('viewport').remove();
            rect('i2',165,520,155,60);
            rect('thumb',169,524,38,38); rect('badge',296,524,20,16);
            rect('first',0,580,80,60); rect('second',90,580,140,60); rect('overlay',100,585,120,50);
            by('overlay').style.gridColumn='1 / 2'; rect('overlay',10,585,60,50);
            by('overlay').style.removeProperty('grid-column'); rect('overlay',100,585,120,50);
            rect('clear',0,660,180,10); rect('isolated',0,640,180,50);
            by('clear').style.clear='right'; rect('clear',0,690,180,10); rect('isolated',0,640,180,60);
            by('clear').style.clear='both'; rect('clear',0,690,180,10); by('clear').style.clear='left';
            rect('piece',0,690,210,40); by('piece').style.height='35px'; rect('piece',0,690,100,35);
            by('piece').style.height='60px'; rect('piece',0,690,210,40);
            // Dynamic width and removal must invalidate the float index, then restore the baseline.
            const parent=right.parentNode, marker=right.nextSibling;
            left.style.width='50px'; rect('avoid',50,30,300,36);
            right.remove(); rect('avoid',50,0,300,36);
            parent.insertBefore(right,marker); left.style.removeProperty('width'); rect('avoid',0,40,300,36);
            left.style.cssFloat='right'; rect('left',290,0,70,40); rect('right',230,0,60,30);
            left.style.cssFloat='invalid'; rect('left',290,0,70,40); left.style.removeProperty('float');
            by('auto').style.columns='90px 3'; rect('next',110,244,100,60);
            by('auto').style.removeProperty('columns'); rect('next',165,244,155,60);
            const added=document.createElement('div'); added.className='col-item'; added.id='dynamic'; added.style.background='#123456'; by('balanced').appendChild(added);
            rect('dynamic',0,244,100,24);
            by('balanced').style.height='80px'; rect('dynamic',0,244,210,16);
            by('balanced').style.removeProperty('height'); rect('dynamic',0,244,100,24);
            added.remove();
            by('percent').style.left='20%'; rect('percent',72,370,268,80);
            by('percent').style.removeProperty('left'); rect('percent',36,370,304,80);
            by('pos-stage').style.left='8px'; rect('nested',48,390,30,20); rect('i1',0,520,155,60);
            by('pos-stage').style.removeProperty('left');
            by('out').textContent='PASS';
          } catch(e) { by('out').textContent=String(e); }
        })();
        </script>
        """;
}
