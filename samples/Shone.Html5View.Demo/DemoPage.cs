namespace Shone.Html5;

// A local application document. No host side scene generator or network resources.
internal static class DemoPage
{
    internal const string Content = """
        <!doctype html><html><head><style>
        body{margin:0;background:#0b1720;color:#daeaf0;font-size:16px;line-height:24px}
        main{padding:34px 44px 60px}
        .kicker{color:#81f2c3;font-size:13px;line-height:22px;font-weight:bold}
        h1{font-size:32px;line-height:48px;margin-top:6px;margin-bottom:8px;color:#f5fbff}
        .note{color:#a0baca;margin-bottom:26px}
        canvas{display:block;width:100%;height:224px;background:#112733}
        .rule{height:3px;background:#203e4a}
        #progress{height:3px;background:#76efc1;width:18%}
        #details{margin-top:22px;font-size:18px;line-height:28px;color:#f1f8ff}
        #next{background:#78edc1;color:#0d2b2d;padding:10px 18px;margin-top:20px;width:162px;font-weight:bold}
        .warm #progress{background:#ffcb7a}
        .warm #next{background:#ffcb7a}
        #log{margin-top:18px;color:#83a2b4;font-size:13px;line-height:20px}
        #log div{margin-top:4px}
        </style></head><body><main id="panel"><div class="kicker">G2   /   HTML  ·  JAUNT.X  ·  CANVAS 2D</div><h1>Shone.Html5View</h1><div class="note">点击图表或下方按钮，查看 <strong>同一份 HTML 文档</strong> 中的脚本、布局与画布更新。</div><canvas id="plot" width="852" height="224"></canvas><div class="rule"><div id="progress"></div></div><div id="details"></div><div id="next">切换波形　→</div><div id="log">更新记录 · 可向下滚动</div></main><script>
        const el = id => document.getElementById(id);
        const plot = el('plot'), ctx = plot.getContext('2d');
        let step = 0, running = false;
        function paint(phase) {
          ctx.clearRect(0, 0, 852, 224);
          ctx.fillStyle = '#1f404c';
          for (let i=0; i<70; i++) for(let j=0; j<18; j++) ctx.fillRect(8 + 12*i, 6 + 12*j, 8, 8);
          for (let band=0; band<3; band++) {
            ctx.fillStyle = (step%2 ? ['#85563a','#d68b4b','#ffcf80'] : ['#216367','#2aaf96','#80f7c8'])[band];
            for (let i=0; i<70; i++) {
              const y = 8 + Math.round(4*Math.sin(i*.13+phase)+1.75*Math.cos(i*.38-phase));
              for (let j=0; j<18; j++) {
                const d = Math.abs(j-y);
                if ((d===0 ? 2 : d<=1 ? 1 : d<=3 ? 0 : -1) === band) ctx.fillRect(8+12*i, 6+12*j, 8, 8);
              }
            }
          }
        }
        function update() {
          if (running) return;
          running = true;
          const from = step++;
          el('panel').className = step%2 ? 'warm' : '';
          el('progress').style.width = (18+step%6*15)+'%';
          const message = '第 '+step+' 轮　 /　进度条宽度 '+el('progress').offsetWidth+' px';
          el('details').textContent = message;
          Promise.resolve().then(() => {
            const log = el('log');
            const item = document.createElement('div');
            item.textContent = message;
            log.appendChild(item);
            if (step>24) log.removeChild(log.firstChild.nextSibling);
            let n=0;
            function frame() {
              paint(from + (++n)/16);
              if (n<16) requestAnimationFrame(frame); else running=false;
            }
            requestAnimationFrame(frame);
          });
        }
        plot.addEventListener('click', update);
        el('next').addEventListener('click', update);
        el('details').textContent='初始画面　 /　点击后执行 16 帧，再回到空闲状态';
        paint(0);
        </script></body></html>
        """;
}
