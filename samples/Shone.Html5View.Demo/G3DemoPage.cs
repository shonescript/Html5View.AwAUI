using AwAUI;
using AwAUI.Graphics;
using AwAUI.Imaging;

namespace Shone.Html5;

// All graphics, observations and script are local to this page. No host navigation or asset loader.
internal static class G3DemoPage
{
    private static string Stamp()
    {
        // A small pixel-art trail marker, encoded once. Pixels are opaque straight RGBA.
        var rgba = new byte[48 * 48 * 4];
        for (int y = 0; y < 48; ++y)
        for (int x = 0; x < 48; ++x)
        {
            int i = (y * 48 + x) * 4;
            int rgb = y >= 34 ? 0x5fa89d : y >= 14 + Math.Abs(x - 18) || y >= 20 + Math.Abs(x - 32)
                ? 0x164e49 : (x - 33) * (x - 33) + (y - 12) * (y - 12) < 36 ? 0xe28545 : 0xf6eace;
            rgba[i] = (byte)(rgb >> 16);
            rgba[i + 1] = (byte)(rgb >> 8);
            rgba[i + 2] = (byte)rgb;
            rgba[i + 3] = 255;
        }
        using var bitmap = Bitmap.FromRgbaUnpremultiplied(rgba, new PixelSize(48,48), PixelFormat.Rgba8888);
        return Convert.ToBase64String(PngCodec.Encode(bitmap));
    }

    internal static string Content { get; } = $$$"""
        <!doctype html><html lang="zh"><head><title>溪流观测札记</title><style>
        :root{--ink:#153e3c;--teal:#126858;--muted:#526e69}
        *{box-sizing:border-box}body{margin:0;background:#f5f4ed;color:var(--ink);font:16px/1.55 sans-serif}
        main{max-width:1100px;margin:0 auto;padding:20px 34px 32px}
        .row{display:flex;align-items:center;justify-content:space-between;gap:12px}
        .brand{display:flex;align-items:center;gap:12px;font-weight:bold}
        #stamp{width:40px;height:40px}.small{font-size:13px;line-height:21px;color:var(--muted)}
        .hero{margin:18px 0;background:#164842;color:#fff;padding:20px 26px}
        .hero .small{color:#b1d8cc}h1{font-size:34px;line-height:46px;margin:4px 0 8px}
        #icon{width:300px;height:128px;flex:none}.eyebrow{font-size:12px;color:#f6ce8a;font-weight:bold}
        #period{font-size:21px;font-weight:bold;line-height:32px}.sheet{background:white;padding:20px 24px}
        .title{font-weight:bold;font-size:18px;line-height:30px}a{color:var(--teal)}
        #change{padding:9px 16px;background:var(--teal);color:white;text-decoration:none;font-size:14px}
        #chart{display:block;width:100%;height:145px;margin:14px 0 6px}
        .axis{font-size:12px;color:var(--muted)}.notes{display:flex;gap:22px;margin:18px 0}
        .note{flex:1;min-width:0;padding:18px 20px;background:#e3eee7}.note+.note{background:#f0e6d4}
        .note .title{margin-bottom:6px}#log{margin-top:10px;font-size:14px;color:#77512e}
        #appendix{padding:18px 24px;background:white}#records{height:146px;overflow:auto;margin-top:12px}
        .entry{padding:9px 12px;margin-bottom:4px;background:#f4f7f4;font-size:14px}
        .foot{margin-top:16px;flex-wrap:wrap}.status{color:#8d4c20}
        @media(max-width:700px){main{padding:14px}.hero{padding:14px 16px}#icon{width:170px;height:96px}
          .sheet,#appendix{padding:14px}.notes{flex-direction:column;gap:10px}.note{flex:none}h1{font-size:25px;line-height:36px}}
        @media(max-width:480px){#icon{display:none}.row{flex-wrap:wrap}.hero{margin:12px 0}#chart{height:110px}}
        </style></head><body><main id=main>
        <div class=row><div class=brand><img id=stamp alt="山间溪流" src="data:image/png;base64,{{{Stamp()}}}"><span>山野手记　/　溪谷站</span></div><a id=jump href="#appendix">查看观测表 ↓</a></div>
        <div class="hero row"><div><div class=eyebrow>FIELD NOTES　 /　 06</div><h1>溪流观测札记</h1><div id=period>低水期　/　18 cm</div><div class=small id=weather>晴 · 水面平缓，浅滩可见</div></div>
        <svg id=icon width="300" height="128" viewBox="0 0 300 128"><circle cx="220" cy="36" r="26" fill="#f5bd70"/>
          <path d="M0 82 L76 24 L117 58 L166 12 L259 86 Z" fill="#5c9989"/>
          <path d="M42 90 L105 50 L152 83 L218 55 L259 75 L300 43 L300 94 Z" fill="#28665d"/>
          <path d="M0 83 Q90 69 165 88 T300 78 L300 128 L0 128 Z" fill="#91cabc"/>
          <path d="M20 98 H80 M106 109 H178 M190 98 H263 M142 119 H206" fill="none" stroke="#e2eee2" stroke-width="3"/>
        </svg></div>
        <section class=sheet id=canvasCard><div class=row><div><div class=title>水位变化　<span class=small>厘米</span></div><div id=day class=small>6 月 12 日　06:00 – 18:00</div></div><a href="#chart" id=change>切换观测日 →</a></div>
        <canvas id=chart width=780 height=145></canvas><div class="row axis"><span>06:00</span><span>09:00</span><span>12:00</span><span>15:00</span><span>18:00</span></div></section>
        <div class=notes><div class=note><div class=title>岸边速写</div><div id=copy>浅滩的白石露出水面，树影落在石缝里。午后风起，水纹从西岸向东岸一圈圈荡开。</div></div>
        <div class=note><div class="row title"><span>观测摘要</span><span id=count>00</span></div><div id=summary>午后水位略有回落，傍晚趋于平稳。</div><div id=log>今日首次读数　18 cm</div></div></div>
        <section id=appendix><div class=row><div class=title>逐时观测表</div><a id=back href="#main">返回顶部 ↑</a></div><div class=small>在表内滚动查看其余时段，或拖选文字后按 Ctrl+C 复制。</div><div id=records></div></section>
        <div class="row foot small"><div id=size>版心 <span id=sizeValue></span> px　/　<span id=mode></span></div><div>Ctrl + / − 缩放　·　Ctrl 0 还原</div></div>
        </main><script>
        const el=id=>document.getElementById(id), ctx=el('chart').getContext('2d');
        const days=[[18,17,16,18,19,22,24,23,21,20,19,18,18],[26,27,29,30,32,34,33,31,30,30,29,27,26]];
        const bars=ctx.createLinearGradient(0,0,0,145);
        bars.addColorStop(0,'#298d79');bars.addColorStop(1,'#a5d8c6');
        let count=0;
        function paint(){
          const values=days[count%2];
          ctx.clearRect(0,0,780,145);
          ctx.fillStyle='#e4ede9';for(let y=24;y<145;y+=40)ctx.fillRect(0,y,780,1);
          ctx.fillStyle=bars;
          values.forEach((v,i)=>ctx.fillRect(12+i*60,144-v*3.6,36,v*3.6));
          ctx.beginPath();ctx.strokeStyle='#13584e';ctx.lineWidth=2;
          values.forEach((v,i)=>ctx.lineTo(30+i*60,144-v*3.6));ctx.stroke();
          ctx.fillStyle='#d87b39';values.forEach((v,i)=>{ctx.beginPath();ctx.arc(30+i*60,144-v*3.6,4,0,2*Math.PI);ctx.fill()});
          el('records').innerHTML=values.map((v,i)=>'<div class="entry row"><span>'+String(i+6).padStart(2,'0')+':00</span><strong>'+v+' cm</strong><span>'+(i===0?'起始读数':v>values[i-1]?'上升':v===values[i-1]?'持平':'回落')+'</span></div>').join('');
          el('records').scrollTop=0;
        }
        const compact=matchMedia('(max-width:700px)');
        function updateMode(){el('mode').textContent=compact.matches?'窄屏':'宽屏'}
        compact.onchange=updateMode;updateMode();paint();
        new MutationObserver(()=>{
          el('count').textContent=String(count).padStart(2,'0');
          el('log').textContent='已切换至 '+el('day').textContent.split('　')[0]+'　'+days[count%2][0]+' cm';
          paint();
        }).observe(el('period'),{childList:true});
        el('change').onclick=e=>{
          e.preventDefault();count++;const rising=count%2;
          el('period').textContent=rising?'涨水期　/　26 cm':'低水期　/　18 cm';
          el('day').textContent=(rising?'6 月 13 日':'6 月 12 日')+'　06:00 – 18:00';
          el('weather').textContent=rising?'雨后 · 溪水漫过浅滩':'晴 · 水面平缓，浅滩可见';
          el('summary').textContent=rising?'夜雨汇入上游，上午水位持续上涨。':'午后水位略有回落，傍晚趋于平稳。';
        };
        new ResizeObserver(([e])=>{const width=String(Math.round(e.contentRect.width));if(el('sizeValue').textContent!==width)el('sizeValue').textContent=width}).observe(el('main'));
        new IntersectionObserver(([e])=>el('canvasCard').setAttribute('data-visible',e.isIntersecting?'yes':'no'),{threshold:.1}).observe(el('canvasCard'));
        </script></body></html>
        """;
}
