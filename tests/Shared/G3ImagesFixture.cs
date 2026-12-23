using AwAUI;
using AwAUI.Graphics;
using AwAUI.Imaging;

namespace Shone.Html5;

internal static class G3ImagesFixture
{
    internal static byte[] Png(int width, int height, string color)
    {
        using var image = new Bitmap(new PixelSize(width, height));
        image.Clear(Color.Parse(color));
        return PngCodec.Encode(image);
    }

    internal static string Html { get; } = $$"""
        <!doctype html><style>body{margin:0;background:white}img,svg{display:block}</style>
        <img id=sample width=40 alt="pending"><svg id=icon width="120" height="40" viewBox="0 0 60 20">
          <rect width="60" height="20" fill="#193355"/>
          <g transform="translate(4 2)" fill="#218950"><circle id=dot cx="8" cy="8" r="6"/>
          <path d="M20 2 H34 V14 H20 Z" fill="#ffc144" stroke="#f12334" stroke-width="2"/></g>
        </svg><div id=out>pending</div><script>
          const sample=document.getElementById('sample'),icon=document.getElementById('icon'),out=document.getElementById('out');
          sample.onerror=()=>out.textContent='FAIL: decode';
          sample.onload=function(e){
            try {
              if(e.target!==sample||e.bubbles||!sample.complete||sample.naturalWidth!==20||sample.naturalHeight!==10||sample.height!==20)throw Error('image dimensions');
              const dot=icon.querySelector('circle');
              if(icon.namespaceURI!=='http://www.w3.org/2000/svg'||dot.namespaceURI!==icon.namespaceURI||dot.tagName!=='circle'||!(dot instanceof SVGElement)||icon.getAttribute('viewBox')!=='0 0 60 20'||dot.nextElementSibling.tagName!=='path')throw Error('svg nodes');
              if(icon.getBoundingClientRect().top!==20||icon.getBoundingClientRect().width!==120)throw Error('svg geometry');
              out.textContent='PASS';
            }catch(e){out.textContent='FAIL: '+e.message}
          };
          sample.src='data:image/png;base64,{{Convert.ToBase64String(Png(20, 10, "#3290bb"))}}';
        </script>
        """;

    internal static void CheckPixels(Func<int, int, Color> sample)
    {
        static void Check(Color actual, string expected, string label)
        {
            if (actual != Color.Parse(expected)) throw new InvalidDataException($"Images {label}: expected {expected}, got {actual}");
        }
        Check(sample(15, 10), "#3290bb", "PNG");
        Check(sample(104, 42), "#193355", "SVG backdrop");
        Check(sample(24, 40), "#218950", "group transform/inherited fill");
        Check(sample(62, 40), "#ffc144", "path fill");
        Check(sample(48, 40), "#f12334", "path stroke");
    }
}
