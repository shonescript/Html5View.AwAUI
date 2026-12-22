using AwAUI;

namespace Shone.Html5;

internal static class G4GridFixture
{
    // CSS pixels after the script has resized the tracks, inserted a tile and enabled dense flow.
    internal static void CheckPixels(Func<int, int, Color> sample)
    {
        Expect(70, 45, "#0000ff");   // widened first column spans the row gap
        Expect(85, 20, "#112233");   // new column gap
        Expect(215, 20, "#00ff00");  // span paints across the second gap
        Expect(130, 45, "#112233");
        Expect(130, 65, "#ffff00");  // appended tile
        Expect(215, 65, "#112233");
        Expect(420, 65, "#ff0000");  // outside the original grid
        Expect(130, 105, "#00ff00"); // dense backfill
        Expect(130, 145, "#112233"); // vacated sparse slot
        Expect(40, 180, "#0000ff");  // order wins over DOM order
        Expect(120, 180, "#ff0000"); // z-index wins over order
        Expect(110, 220, "#0000ff");
        Expect(220, 220, "#112233"); // auto-fill retains empty tracks
        Expect(110, 260, "#ff0000");
        Expect(220, 260, "#0000ff"); // auto-fit collapses them
        Expect(90, 350, "#ff0000");
        Expect(130, 370, "#00ff00");
        Expect(130, 350, "#112233");
        Expect(65, 395, "#0000ff");  // named area spans both columns
        Expect(30, 440, "#ff0000");
        Expect(130, 440, "#00ff00");

        void Expect(int x, int y, string hex)
        {
            var pixel = sample(x, y);
            if (pixel != Color.Parse(hex)) throw new InvalidDataException($"G4 Grid pixel {x},{y}: {pixel}, expected {hex}");
        }
    }

    internal const string Html = """
        <!doctype html><style>
        body{margin:0} .grid{display:grid;background:#112233}
        #tracks{width:380px;grid-template-columns:60px minmax(100px, 1fr) 2fr;grid-template-rows:repeat(2, 40px);grid-auto-rows:20px;gap:10px}
        #tall{grid-row:1 / span 2;grid-column:1;background:blue}
        #wide{grid-row:1;grid-column:2 / -1;background:lime}
        #tail{grid-row:-2 / -1;grid-column:-2 / -1;grid-column:0;background:red}
        #added{background:#ffff00}
        #flow{width:160px;grid-template-columns:repeat(3, 48px);grid-auto-rows:32px;gap:6px 8px}
        .pair{grid-column:span 2;background:blue} #small{background:lime}
        #layers{width:160px;grid-template-columns:80px 80px;grid-template-rows:40px}
        .left{grid-column:1;grid-row:1} .right{grid-column:2;grid-row:1}
        .late{order:2;background:blue} .early{order:-1;background:red}
        #front{z-index:1}
        .auto{width:310px;gap:10px;grid-auto-rows:40px}
        #fill{grid-template-columns:repeat(auto-fill, minmax(60px, 1fr))}
        #fit{grid-template-columns:repeat(auto-fit, minmax(60px, 1fr))}
        .red{background:red} .blue{background:blue}
        #align{width:220px;height:100px;grid-template-columns:repeat(2, 60px);gap:20px;grid-template-rows:60px;
               justify-content:center;align-content:end;justify-items:end;align-items:center}
        #align div{width:20px;height:20px} #self{justify-self:start;align-self:end;background:lime}
        #areas{width:200px;grid-template-columns:60px 130px;grid-template-columns:repeat(0, 20px);
               grid-template-rows:30px 40px;gap:10px;grid-template-areas:"top top" "side main";
               grid-template-areas:"top top" "top main"}
        #bar{grid-area:top;background:blue} #rail{grid-area:side;background:red} #panel{grid-area:main;background:lime}
        #columns{width:100px;grid-template-rows:repeat(2, 25px);grid-auto-flow:column;grid-auto-columns:50px}
        #first{order:-1}
        </style>
        <div class=grid id=tracks><div id=tall></div><div id=wide></div><div id=tail></div></div>
        <div class=grid id=flow><div class=pair></div><div class=pair id=second></div><div id=small></div></div>
        <div class=grid id=layers>
          <div class="left late" id=ordered></div><div class="left early" id=under></div>
          <div class="right early" id=front></div><div class="right late" id=back></div>
        </div>
        <div class="grid auto" id=fill><div class=red></div><div class=blue id=filled></div></div>
        <div class="grid auto" id=fit><div class=red></div><div class=blue id=fitted></div></div>
        <div class=grid id=align><div class=red id=item></div><div id=self></div></div>
        <div class=grid id=areas><div id=panel></div><div id=rail></div><div id=bar></div></div>
        <div class=grid id=columns><div id=next></div><div id=last></div><div id=first></div></div>
        <div class=grid id=freeze style="width:200px;height:200px;grid:minmax(120px,1fr) 1fr / minmax(120px,1fr) 1fr">
          <div id=margin style="width:20px;height:30px;margin:auto"></div><div id=frozen style="grid-area:2 / 2"></div>
        </div>
        <div class=grid id=locked style="grid:auto-flow 20px / 100px 100px;width:200px"><span id=free></span><div id=lockedRow style="grid-row:1;grid-column:span 2"></div></div>
        <div class=grid id=intrinsic style="width:240px;grid-template-columns:fit-content(90px) 1fr;grid-auto-rows:20px"><div><div id=probeWidth style="width:40px"></div></div><div id=afterFit></div></div>
        <div class=grid id=per style="width:200px;grid-template-rows:20px 30px;row-gap:10%"><div></div><div id=perChild></div></div>
        <div id=out>PENDING</div>
        <script>
        (() => {
            const by = id => document.getElementById(id);
            function rect(id,x,y,w,h) {
                const r = by(id).getBoundingClientRect();
                const a = [r.left,r.top,r.width,r.height], b = [x,y,w,h];
                if (a.some((v,i) => !Number.isFinite(v) || Math.abs(v-b[i]) > .05))
                    throw Error(id+' got '+a+' expected '+b);
            }
            try {
                const tracks = by('tracks'), flow = by('flow');
                rect('tracks',0,0,380,90);
                rect('tall',0,0,60,90);
                rect('wide',70,0,310,40);
                rect('tail',180,50,200,40);
                tracks.style.width = '320px';
                rect('tail',180,50,140,40); // minimum binds, remaining space goes to 2fr
                tracks.style.setProperty('grid-template-columns','80px minmax(100px, 1fr) 2fr');
                rect('tail',200,50,120,40);
                tracks.style.width = '460px';
                rect('tall',0,0,80,90);
                rect('wide',90,0,370,40);
                rect('tail',220,50,240,40);
                const tile = document.createElement('div');
                tile.id = 'added';
                tracks.appendChild(tile);
                rect('added',90,50,120,40);
                const extra = tracks.appendChild(document.createElement('div'));
                rect('tracks',0,0,460,120);
                rect('flow',0,120,160,70);
                extra.remove();
                rect('flow',0,90,160,70);
                rect('second',0,128,104,32);
                rect('small',112,128,48,32);
                flow.style.setProperty('grid-auto-flow','row dense');
                rect('small',112,90,48,32);
                rect('second',0,128,104,32);
                rect('ordered',0,160,80,40);
                rect('under',0,160,80,40);
                rect('front',80,160,80,40);
                rect('back',80,160,80,40);
                rect('filled',80,200,70,40);
                rect('fitted',160,240,150,40);
                rect('item',80,340,20,20);
                rect('self',120,360,20,20);
                rect('bar',0,380,200,30);
                rect('rail',0,420,60,40);
                rect('panel',70,420,130,40);
                rect('first',0,460,50,25);
                rect('next',0,485,50,25);
                rect('last',50,460,50,25);
                rect('margin',50,555,20,30);
                rect('frozen',120,630,80,80);
                by('freeze').style.gap='10%';
                rect('frozen',140,650,60,60);
                by('freeze').style.gridTemplate='"a a" 80px "b c" 100px / 100px 80px';
                by('frozen').style.gridArea='c';
                rect('frozen',120,610,80,100);
                rect('lockedRow',0,710,200,20);
                rect('free',0,730,100,20);
                rect('afterFit',40,750,200,20);
                by('probeWidth').style.width='110px';
                rect('afterFit',110,750,130,20);
                rect('per',0,770,200,50);
                rect('perChild',0,795,200,30);
                by('out').textContent = 'PASS';
            } catch (e) { by('out').textContent = String(e); }
        })();
        </script>
        """;
}
