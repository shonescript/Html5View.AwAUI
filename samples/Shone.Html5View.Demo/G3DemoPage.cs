using System.Globalization;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Imaging;
using AwAUI.Text.Testing;

namespace Shone.Html5;

// One offline, trusted document exercises the common layout and drawing path.
internal static class G3DemoPage
{
    private static string Png
    {
        get
        {
            using var bitmap = new Bitmap(new PixelSize(32, 20));
            bitmap.Clear(Color.Parse("#4e89bb"));
            return Convert.ToBase64String(PngCodec.Encode(bitmap));
        }
    }

    internal static string Content => $$$"""
        <!doctype html><style>
        *{box-sizing:border-box}body{margin:0;background:#f4f2e9;color:#253847;font:16px/1.55 sans-serif}
        main{max-width:1040px;margin:auto;padding:24px;display:flex;flex-direction:column;gap:14px}
        .hero{display:flex;align-items:center;justify-content:space-between;gap:22px}
        h1{font-size:28px;line-height:1.2;margin:0;color:#183e54}
        .muted{color:#536d78}.cards{display:flex;flex-wrap:wrap;gap:12px;align-items:stretch}
        .card{min-width:210px;flex:1 1 30%;padding:14px;border:2px solid #8ba0a6;border-radius:10px;background:#fff}
        .accent{color:#24634f}.actions{display:flex;gap:9px;align-items:center;flex-wrap:wrap}
        #change{padding:9px 16px;border:1px solid #315b63;background:#315b63;color:white;border-radius:8px}
        #copy{max-width:65ch;user-select:text}.chip{display:inline-flex;align-items:center;min-width:38px;padding:3px 8px;border-radius:20px;background:#d8e8e5}
        #chart{width:100%;height:170px;border:1px solid #99aeb2;border-radius:8px;background:white}
        .poster{display:flex;gap:12px;align-items:center}.poster img{width:64px;height:40px}.poster svg{width:120px;height:40px}
        .info{font-size:13px;color:#617680}a{color:#164f87}#size{display:flex;gap:6px;align-items:center}
        @media (max-width:700px){main{padding:12px}.hero{flex-direction:column;align-items:flex-start}.card{min-width:150px;flex-basis:42%}h1{font-size:23px}}
        </style><body><main id=main>
          <div class=hero><div><div class=muted>山野手记　/　离线版</div><h1>溪流观测札记</h1></div><span id=mode class=chip>宽屏</span></div>
          <div class=cards><div class=card><div class=accent>今日水位</div><div id=period>低水期　/　18 cm</div><div class=info>每次改动都在同一份可信离线页面中完成。</div></div>
          <div class=card><div class=accent>记录</div><div id=count>00</div><div id=copy>溪谷浅处，白石与午后的倒影交错；记录经过变化之后仍可拖选与复制。</div></div></div>
          <div class=actions><button id=change type=button>切换观测记录</button><a id=jump href=#appendix>查看附页</a><a id=back href=#main>回到顶部</a><div id=size>宽度：<span id=sizeValue></span>px</div></div>
          <div class=card id=canvasCard><div class=accent>离线图记</div><canvas id=chart width=760 height=170></canvas>
            <div class=poster><img id=stamp alt="溪流印记" width=64 height=40 src="data:image/png;base64,{{{Png}}}"><svg id=icon width=120 height=40 viewBox="0 0 120 40"><rect width=120 height=40 rx="8" fill="#d8e8e5"></rect><path d="M12 22 Q28 4 44 22 T76 22" fill="none" stroke="#286c60" stroke-width="3"></path><circle cx="94" cy="20" r="9" fill="#efad62"></circle></svg></div>
          </div><div class=info>滚轮可浏览；拖动文字可选择，Ctrl+C 在宿主剪贴板可用时复制。没有文件或网络请求。</div>
          <div id=appendix class=card style="flex:0 0 900px">溪流沿岸的风向、光线与水纹记录留在本地离线文档中。</div>
          </main><script>
            const el=id=>document.getElementById(id), c=el('chart'), ctx=c.getContext('2d');
            let count=0;
            function paint(){ctx.clearRect(0,0,760,170);ctx.fillStyle='#e6efed';for(let i=0;i<19;i++)ctx.fillRect(10+i*40,10,25,150);
              ctx.fillStyle='#286c60';for(let i=0;i<19;i++){let h=30+(i*37+count*19)%100;ctx.fillRect(12+i*40,160-h,21,h)}
              ctx.fillStyle='#a85442';ctx.fillRect(0,125,760,2)}
            paint();
            const compact=()=>el('mode').textContent=innerWidth<700?'窄屏':'宽屏';
            addEventListener('resize',compact);compact();
            el('change').addEventListener('click',()=>{count++;el('count').textContent=String(count).padStart(2,'0');
              el('period').textContent=count%2?'涨水期　/　26 cm':'低水期　/　18 cm';paint()});
            const mo=new MutationObserver(()=>{});mo.observe(el('count'),{childList:true,characterData:true,subtree:true});
            const ro=new ResizeObserver(entries=>{el('sizeValue').textContent=String(Math.round(entries[0].contentRect.width));});ro.observe(el('main'));
            const io=new IntersectionObserver(entries=>{if(entries.some(e=>e.isIntersecting))el('canvasCard').setAttribute('data-visible','yes')},{threshold:.1});io.observe(el('canvasCard'));
          </script></body>
        """;
}
