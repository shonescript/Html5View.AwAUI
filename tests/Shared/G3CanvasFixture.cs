using AwAUI;

namespace Shone.Html5;

internal static class G3CanvasFixture
{
    internal const string Html = """
        <!doctype html><style>body{margin:0;background:white}canvas{display:block}</style>
        <body><canvas id=board width=160 height=100></canvas><div id=out>pending</div>
        <script>
        const board=document.getElementById('board'), pen=board.getContext('2d');
        const result=document.getElementById('out');
        function requireCanvas(ok,why){if(!ok)throw Error(why)}
        try {
          requireCanvas(pen.canvas===board && board.getContext('2d')===pen && !board.getContext('bogus'),'identity');
          pen.fillStyle='red'; pen.fillStyle='not-a-color';
          pen.save(); pen.translate(20,0); pen.scale(2,1); pen.fillStyle='blue';
          pen.globalAlpha=0.5; pen.globalAlpha=2; pen.lineWidth=3; pen.lineWidth=-1;
          requireCanvas(pen.getTransform().e===20 && pen.getTransform().a===2 && pen.globalAlpha===0.5 && pen.lineWidth===3,'state');
          pen.fillRect(0,0,10,20); pen.restore(); pen.restore();
          requireCanvas(pen.globalAlpha===1 && pen.fillStyle==='#ff0000' && pen.lineWidth===1,'restore');
          pen.fillRect(0,0,20,20);
          pen.beginPath(); pen.rect(40,0,20,20); pen.save(); pen.clip(); pen.beginPath();
          pen.fillStyle='lime'; pen.fillRect(40,0,40,20); pen.restore();
          pen.beginPath(); pen.moveTo(80,0); pen.lineTo(100,0); pen.lineTo(90,20); pen.closePath();
          requireCanvas(pen.isPointInPath(90,6) && !pen.isPointInPath(65,6),'path');
          pen.fillStyle='blue'; pen.fill(); pen.strokeStyle='red'; pen.lineWidth=6; pen.strokeRect(106,3,20,14);
          const grad=pen.createLinearGradient(0,20,40,20);
          grad.addColorStop(0,'red'); grad.addColorStop(1,'blue'); pen.fillStyle=grad; pen.fillRect(0,20,40,20);
          grad.addColorStop(0.5,'lime'); pen.fillRect(0,40,40,20);
          pen.save(); pen.fillStyle='red'; pen.beginPath(); pen.arc(50,30,9,0,2*Math.PI); pen.fill(); pen.restore();
          requireCanvas(pen.fillStyle===grad,'gradient identity');
          const radial=pen.createRadialGradient(140,80,0,140,80,14);
          radial.addColorStop(0,'blue'); radial.addColorStop(.6,'blue'); radial.addColorStop(1,'red');
          pen.fillStyle=radial; pen.fillRect(126,66,28,28); pen.fillStyle='red';
          pen.font='14px sans-serif'; requireCanvas(pen.measureText('Test').width>pen.measureText('T').width,'text');
          pen.fillText('Canvas',4,82,80);
          const tile=document.createElement('canvas'); tile.width=20; tile.height=20;
          const src=tile.getContext('2d'); src.fillStyle='blue'; src.fillRect(0,0,20,20);
          const before=src.getImageData(0,0,1,1); requireCanvas(before.data[2]===255 && before.data[3]===255,'read');
          pen.drawImage(tile,60,20); src.fillStyle='lime'; src.fillRect(0,0,10,20);
          pen.drawImage(tile,0,0,10,20,80,20,20,20); tile.width=20;
          requireCanvas(src.fillStyle==='#000000' && !src.getImageData(0,0,1,1).data[3] && before.data[2]===255,'reset');
          pen.drawImage(board,60,20,40,20,70,20,40,20);
          const data=src.createImageData(1,1); data.data.set([260,-2,255,255]); src.save();
          src.translate(5,5); src.globalAlpha=0; src.putImageData(data,1,1); src.restore(); data.data[0]=0;
          const read=src.getImageData(1,1,1,1);
          requireCanvas(read.data[0]===255 && read.data[1]===0 && read.data[2]===255 && read.data[3]===255,'put/read');
          src.fillStyle='magenta'; src.fillRect(0,0,20,20); pen.drawImage(tile,120,20,30,20);
          pen.fillStyle='lime'; pen.fillRect(60,40,40,20); pen.globalCompositeOperation='destination-out';
          pen.fillRect(80,40,20,20); pen.globalCompositeOperation='source-over';
          result.textContent='PASS';
        }catch(e){result.textContent='FAIL: '+e.message}
        </script>
        """;

    internal static void CheckPixels(Func<int, int, Color> sample)
    {
        void Pixel(int x, int y, string color, int tolerance = 1)
        {
            Color a = sample(x, y), b = Color.Parse(color);
            float delta = Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));
            if (delta * 255 > tolerance + .01f || a.A < .99f)
                throw new InvalidDataException($"Canvas ({x},{y}): expected {color}, got {a}");
        }
        Pixel(10,10,"#ff0000"); Pixel(30,10,"#8080ff"); Pixel(50,10,"#00ff00"); Pixel(70,10,"#ffffff");
        Pixel(90,6,"#0000ff"); Pixel(106,10,"#ff0000"); Pixel(20,30,"#800080",10); Pixel(20,50,"#00ff00",15);
        Pixel(50,30,"#ff0000"); Pixel(85,30,"#0000ff"); Pixel(105,30,"#00ff00"); Pixel(130,30,"#ff00ff");
        Pixel(70,50,"#00ff00"); Pixel(90,50,"#ffffff"); Pixel(140,80,"#0000ff");
    }
}
