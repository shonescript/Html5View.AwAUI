namespace Shone.Html5;

internal static class G3ObserversFixture
{
    internal const string Html = """
        <!doctype html><style>
        body{margin:0}#swatch{width:96px;height:48px;background:red}
        #clip{width:60px;height:20px;overflow:hidden}#box{width:100px;height:20px}
        </style><body><div id=swatch></div><div id=clip><div id=box></div></div><div id=src data-a=old><i>before</i></div><div id=out>pending</div>
        <script>
        (()=>{
          const get=id=>document.getElementById(id), out=get('out'), src=get('src'), removed=src.firstChild;
          const clip=get('clip'), box=get('box'), swatch=get('swatch');
          let order='', sized=false, seen=false;
          function done(){
            if(order==='PMQ' && sized && seen){swatch.style.backgroundColor='#2b8a5a';out.textContent='PASS'}
          }
          const changes=new MutationObserver((records,self)=>{
            if(self!==changes || records.length!==2 || records[0].oldValue!=='old' || records[1].type!=='childList' ||
               records[1].addedNodes.length!==2 || records[1].removedNodes[0]!==removed){out.textContent='FAIL mutation';return}
            order+='M'; self.disconnect();
          });
          changes.observe(src,{attributeOldValue:true,childList:true});
          Promise.resolve().then(()=>{order+='P'});
          src.setAttribute('data-a','new');src.innerHTML='<b>after</b><i></i>';
          Promise.resolve().then(()=>{order+='Q';done()});
          const resize=new ResizeObserver((entries,self)=>{
            const e=entries[0];
            if(e.target!==box || e.contentRect.width!==100){out.textContent='FAIL size';return}
            self.disconnect();sized=true;done();
          });
          resize.observe(box);
          const visibility=new IntersectionObserver((entries,self)=>{
            const e=entries[0];
            if(e.target!==box || !e.isIntersecting || e.intersectionRect.width!==60 || Math.abs(e.intersectionRatio-.6)>.001){out.textContent='FAIL clip';return}
            self.disconnect();seen=true;done();
          },{root:clip,threshold:[.5,1]});
          visibility.observe(box);
        })();
        </script>
        """;
}
