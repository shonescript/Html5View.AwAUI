namespace Shone.Html5;

internal static class G3ResponsiveFixture
{
    internal const string Html = """
        <!doctype html><style>
        :root{--ink:#2b8a5a;--dimension:96px}body{margin:0}
        #swatch{width:20px;height:48px;background:red}
        @media screen and (min-width:900px) and (orientation:landscape){
          #swatch:first-child{width:var(--dimension);background:var(--ink)}
        }
        @media print{#swatch{height:300px!important}}
        .lead + .target{width:72px} .target{width:10px}
        #list > :last-child{height:21px}
        </style><body><div id=swatch></div><div id=list><div class=lead></div><!--gap--><div class=target></div></div><div id=out>pending</div>
        <script>
        // NavigateToString can run before the native child gets its first layout.
        // Observe the requested viewport before testing a width-dependent rule.
        function verifyResponsive() {
          if(innerWidth!==1280 || innerHeight!==900) return;
          removeEventListener('resize',verifyResponsive);
          const out=document.getElementById('out');
          try {
            const first=document.querySelector('#list > :first-child'), target=document.querySelector('.lead + .target');
            if(document.querySelector(':root')!==document.documentElement||!target||target.offsetWidth!==72||target.offsetHeight!==21)throw Error('selectors');
            first.className=''; if(target.offsetWidth!==10)throw Error('adjacent invalidation');
            first.className='lead'; if(target.offsetWidth!==72)throw Error('reapply');
            const swatch=document.getElementById('swatch');
            if(!matchMedia('screen and (min-width:900px) and (orientation:landscape)').matches||swatch.offsetWidth!==96)throw Error('media '+innerWidth+'x'+innerHeight+' observed '+swatch.offsetWidth);
            document.body.style.setProperty('--dimension','80px');
            if(swatch.offsetWidth!==80||swatch.offsetWidth!==80)throw Error('inherited var');
            document.body.style.removeProperty('--dimension');
            if(swatch.offsetWidth!==96)throw Error('inheritance recovery');
            out.textContent='PASS';
          } catch(e) {out.textContent='FAIL: '+e.message}
        }
        addEventListener('resize',verifyResponsive);
        verifyResponsive();
        </script>
        """;
}
