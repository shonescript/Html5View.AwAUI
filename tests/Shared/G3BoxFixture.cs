namespace Shone.Html5;

internal static class G3BoxFixture
{
    internal const string Html = """
        <!doctype html><style>body{margin:0}#swatch{width:96px;height:48px;background:#2b8a5a}
        #wrap{width:300px}#first{background:#fff;width:60%;max-width:120px;min-height:22px;padding:4px 5%;border:3px solid #112233;margin:0 auto 12px}
        #second{box-sizing:border-box;width:40px;min-width:50%;height:100px;max-height:50px;border:4px solid red;margin-top:8px}
        </style><body><div id=swatch></div><div id=wrap><div id=first><div id=in style='height:10px'></div></div><div id=second></div></div><div id=out>pending</div>
        <script>(()=>{
          const by=id=>document.getElementById(id);
          const rect=(id,x,y,w,h)=>{let r=by(id).getBoundingClientRect(); if([r.left-x,r.top-y,r.width-w,r.height-h].some(v=>!Number.isFinite(v)||Math.abs(v)>0.05))throw Error(id+' '+[r.left,r.top,r.width,r.height])};
          try{
            const snap=v=>Math.max(1,Math.floor(v*devicePixelRatio))/devicePixelRatio, a=snap(3), b=snap(5);
            rect('first',75-a,48,150+2*a,30+2*a);rect('in',90,52+a,120,10);rect('second',0,90+2*a,150,50);
            by('wrap').style.width='200px';rect('first',30-a,48,140+2*a,30+2*a);rect('second',0,90+2*a,100,50);
            by('first').style.borderWidth='5px';rect('first',30-b,48,140+2*b,30+2*b);rect('second',0,90+2*b,100,50);
            by('second').style.marginTop='-2px';rect('second',0,88+2*b,100,50);
            by('out').textContent='PASS';
          }catch(e){by('out').textContent='FAIL '+e.message}
        })()</script>
        """;
}
