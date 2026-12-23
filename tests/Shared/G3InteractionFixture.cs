using AwAUI;

namespace Shone.Html5;

internal static class G3InteractionFixture
{
    internal const string Html = """
        <!doctype html><style>
        body { margin:0; background:white; font-size:16px; line-height:24px }
        #outer { overflow:hidden; width:180px; height:80px; background:#224466 }
        #inner { overflow:hidden; width:120px; height:60px; background:red }
        #bar { height:40px; background:#008844 }
        #words { width:300px }
        </style><div id=outer><div style="height:20px"></div><div id=inner><div style="height:32px"></div><div id=bar></div><div style="height:60px;background:#ffcc00"></div></div><div style="height:60px"></div></div>
        <div id=words>A😄B<span id=tail>cd</span></div><a id=link href="#bar">jump</a><div id=out></div>
        <script>
        const by = id => document.getElementById(id), innerBox=by('inner'), outerBox=by('outer');
        outerBox.scrollTop=8; innerBox.scrollTop=32;
        const r=document.createRange(), s=window.getSelection();
        r.setStart(by('words').firstChild,1); r.setEnd(by('tail').firstChild,1);
        s.removeAllRanges(); s.addRange(r);
        const selected=s.rangeCount===1 && s.getRangeAt(0)===r && r.toString()==='😄Bc' && s.toString()==='😄Bc';
        s.removeAllRanges();
        by('link').addEventListener('click',e=>e.preventDefault()); by('link').click();
        by('out').textContent=selected && by('link').href.endsWith('#bar') && by('bar').getBoundingClientRect().top===12 &&
          innerBox.scrollHeight===132 && innerBox.clientHeight===60 && innerBox.scrollTop===32 && outerBox.scrollTop===8 ? 'PASS':'FAIL';
        </script>
        """;

    internal static void CheckPixels(Func<int, int, Color> sample)
    {
        if (sample(10, 5) != Color.Parse("#224466") || sample(10, 15) != Color.Parse("#008844") ||
            sample(10, 60) != Color.Parse("#ffcc00") || sample(10, 75) != Color.Parse("#224466") ||
            sample(140, 25) != Color.Parse("#224466") || sample(200, 25) != Color.White)
            throw new InvalidDataException("G3 nested offsets or clipping");
    }
}
