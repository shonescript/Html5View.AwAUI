using AwAUI;

namespace Shone.Html5;

// CSS pixel checks avoid dependence on the host font. Both hosts execute identical bytes.
internal static class G4Fixture
{
    internal static void CheckPixels(Func<int, int, Color> sample)
    {
        Expect(40, 48, "#ff0000");
        Expect(40, 70, "#ff0000"); // rowspan below its source row
        Expect(100, 48, "#0000ff");
        Expect(260, 48, "#0000ff"); // colspan
        Expect(120, 70, "#112233");
        Expect(260, 70, "#00ff00");
        Expect(86, 70, "#112233"); // space between columns
        Expect(40, 92, "#112233"); // span stops at footer
        void Expect(int x, int y, string hex)
        {
            var pixel = sample(x, y);
            if (pixel != Color.Parse(hex)) throw new InvalidDataException($"G4 pixel {x},{y}: {pixel}, expected {hex}");
        }
    }

    internal const string Html = """
        <!doctype html><style>
        body{margin:0} #g4{table-layout:fixed;width:296px;border-spacing:4px 3px;background:#112233}
        #g4 tr{height:20px} #g4 td,#g4 th{padding:0} #g4 caption{height:12px}
        #g4a{background:red} #g4b{background:blue} #g4d{background:lime}
        </style>
        <table id=g4><caption id=g4cap></caption><col id=g4col style="width:80px"><col span=2>
        <tfoot><tr id=g4foot><td colspan=3></tfoot>
        <tbody id=g4body><tr><td id=g4a rowspan=0><td id=g4b colspan=2>
        <tr id=g4r2><td id=g4c><td id=g4d></tbody>
        <thead><tr id=g4head><th colspan=3></thead></table>
        <div id=g4end style="height:2px"></div>
        <table id=g4auto style="border-spacing:0"><tr><td style="padding:0"><div style="width:44px;height:9px"></div>
        <td style="padding:0"><div id=g4block style="width:68px;height:8px"></div></table>
        <div id=out>PENDING</div>
        """ + G4DomFixture.Html + """
        <script>
        (() => {
            const by = id => document.getElementById(id);
            const out = by('out');
            function rect(id,x,y,w,h) {
                const r = by(id).getBoundingClientRect();
                const a = [r.left,r.top,r.width,r.height], b = [x,y,w,h];
                if (a.some((v,i) => !Number.isFinite(v) || Math.abs(v-b[i]) > .05))
                    throw Error(id+' got '+a+' expected '+b);
            }
            try {
                const dom =
        """ + G4DomFixture.Script + """
                ;
                if(dom !== 'ok') throw Error(dom);
                const table = by('g4'), section = by('g4body');
                rect('g4cap',0,0,296,12);
                rect('g4',0,0,296,107);
                rect('g4head',4,15,288,20);
                rect('g4body',4,38,288,43);
                rect('g4a',4,38,80,43);
                rect('g4b',88,38,204,20);
                rect('g4d',192,61,100,20);
                rect('g4foot',4,84,288,20);
                rect('g4auto',0,109,112,9);
                by('g4block').style.width = '88px';
                rect('g4auto',0,109,132,9);
                const row = section.insertRow();
                row.innerHTML = '<td colspan=2 id=g4extra>';
                rect('g4extra',88,84,204,20);
                rect('g4a',4,38,80,66);
                rect('g4foot',4,107,288,20);
                by('g4a').rowSpan = 1;
                rect('g4c',4,61,80,20);
                by('g4a').rowSpan = 30;
                section.deleteRow(-1);
                rect('g4a',4,38,80,43);
                by('g4col').style.width = '100px';
                rect('g4b',108,38,184,20);
                by('g4b').colSpan = 1;
                rect('g4b',108,38,90,20);
                by('g4r2').style.display = 'none';
                rect('g4d',0,0,0,0);
                rect('g4a',4,38,100,20);
                by('g4r2').style.display = '';
                by('g4cap').style.captionSide = 'bottom';
                rect('g4cap',0,95,296,12);
                table.style.borderSpacing = '0';
                rect('g4d',198,40,98,20);
                rect('g4cap',0,80,296,12);
                table.style.borderSpacing = '4px 3px';
                by('g4cap').style.captionSide = 'top';
                by('g4col').style.width = '80px';
                by('g4b').colSpan = 2;
                rect('g4a',4,38,80,43);
                rect('g4d',192,61,100,20);
                out.textContent = 'PASS';
            } catch (e) { out.textContent = String(e); }
        })();
        </script>
        """;
}
