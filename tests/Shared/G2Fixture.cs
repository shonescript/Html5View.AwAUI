using System.Globalization;
using System.Text;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Imaging;

namespace Shone.Html5;

// Both hosts load these exact bytes and invoke advance(1)..advance(Steps), one turn at a time.
internal static class G2Fixture
{
    internal const int Steps = 12;
    internal static string Html { get; } = CreateHtml();

    private static string CreateHtml()
    {
        using var sprite = new Bitmap(new PixelSize(16, 16));
        sprite.Clear(Color.Parse("#ffb020"));
        string png = Convert.ToBase64String(PngCodec.Encode(sprite));
        var page = new StringBuilder(260_000);
        page.Append("""
            <!doctype html><html><head><meta charset="utf-8"><meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src data:; base-uri 'none'; form-action 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'"><style>
            body{margin:0;background-color:#ffffff}
            .banner{width:960px;height:160px;background-color:#194368}
            #probe{transform:translateX(0px)}
            .idle{width:224px;height:64px;background-color:#16a080;color:#ffffff}
            .active{width:224px;height:64px;background-color:#113355;color:#ffdd99}
            .bit{width:192px;height:16px;background-color:#182030}
            img{display:block;width:16px;height:16px}
            canvas{display:block;width:512px;height:240px;background-color:#ffffff}
            .slot{width:960px;height:24px;background-color:#acbcde}
            .added{width:320px;height:24px;background-color:#ad3366}
            .a{width:960px;height:24px;background-color:#d6e8fa}
            .b{width:960px;height:24px;background-color:#e8fad6}
            .c{width:960px;height:24px;background-color:#fad6e8}
            </style></head><body><div class="banner"></div><div id="probe" class="idle">Ready</div><div id="m0" class="bit"></div><div id="m1" class="bit"></div><div id="m2" class="bit"></div><div id="m3" class="bit"></div><img id="sprite" width="16" height="16" src="data:image/png;base64,
            """).Append(png).Append("\"><canvas id=\"stage\" width=\"512\" height=\"240\"></canvas><div class=\"slot\" id=\"slot\"></div>");
        // No inter-element whitespace text nodes. The final row is also a long-page geometry sentinel.
        for (int i = 0; i < 10_000; i++)
        {
            page.Append(i == 9999 ? "<div id=\"tail\" class=\"" : "<div class=\"")
                .Append("abc"[i % 3]).Append("\">").Append(i.ToString(CultureInfo.InvariantCulture)).Append("</div>");
        }
        page.Append("""
            <script>
            var frame = 0, clicks = 0;
            var target = document.getElementById('probe');
            var ctx = document.getElementById('stage').getContext('2d');
            ctx.fillStyle = '#008898';
            ctx.fillRect(448, 16, 32, 32);
            target.addEventListener('click', function() {
                clicks++;
                target.textContent = 'Clicked';
                target.className = 'active';
            });
            function requireResult(ok) {
                if (!ok) throw new Error('G2 script result mismatch');
            }
            function drawGrid(n) {
                var image = document.getElementById('sprite');
                var count = n === 11 ? 1000 : 10000;
                var h = n === 11 ? 20 : 2;
                var dx = n === 11 ? 0 : 2;
                ctx.clearRect(0, 0, 400, 240);
                if (n === 11) ctx.fillStyle = '#cc3355';
                for (var i = 0; i < count; i++) {
                    ctx.fillRect((i % 100) * 4 + dx, Math.floor(i / 100) * h, 2, h);
                }
                for (var j = 0; j < 8; j++) {
                    ctx.drawImage(image, j * 48 + dx * 12, 208, 16, 16);
                }
            }
            function advance(n) {
                requireResult(n === frame + 1);
                if (n <= 4) scrollTo(0, n === 2 ? 160 : n === 4 ? 0 : 80);
                if (n === 5) target.click();
                if (n === 6) {
                    target.style.width = '240px';
                    target.style.width = '256px';
                    requireResult(target.offsetWidth === 256 && target.offsetWidth === 256);
                    target.style.width = '320px';
                    requireResult(target.getBoundingClientRect().width === 320);
                }
                if (n === 7) target.style.width = '288px';
                if (n === 8 || n === 9) {
                    target.style.transform = n === 8 ? 'translateX(80px)' : 'translateX(0px)';
                    target.style.opacity = n === 8 ? '0.5' : '1';
                }
                if (n === 10) {
                    var slot = document.getElementById('slot');
                    var child = document.createElement('div');
                    child.className = 'added';
                    slot.appendChild(child);
                    slot.removeChild(child);
                    slot.appendChild(child);
                    requireResult(document.querySelector('.added') === child);
                }
                if (n >= 11) drawGrid(n);
                var phase = 0;
                Promise.resolve().then(function() {
                    requireResult(phase === 1);
                    phase = 2;
                    requestAnimationFrame(function() {
                        requireResult(phase === 2 && frame === n - 1);
                        requireResult(clicks === (n < 5 ? 0 : 1));
                        requireResult(target.textContent === (n < 5 ? 'Ready' : 'Clicked'));
                        if (n === 4) requireResult(document.getElementById('tail').getBoundingClientRect().top === 240544);
                        for (var b = 0; b < 4; b++) {
                            document.getElementById('m' + b).style.backgroundColor = (n & (1 << b)) ? '#f89538' : '#182030';
                        }
                        frame = n;
                    });
                });
                phase = 1;
            }
            </script></body></html>
            """);
        return page.ToString();
    }

    private static int Scroll(int step) => step switch
    {
        1 or 3 => 80, 2 => 160, >= 0 and <= Steps => 0,
        _ => throw new ArgumentOutOfRangeException(nameof(step))
    };

    private static int Width(int step) => step switch { < 6 => 224, 6 => 320, _ => 288 };

    internal static void CheckGeometry(int step, float left, float top, float width, float height)
    {
        int y = 160 - Scroll(step), x = step == 8 ? 80 : 0;
        if (left != x || top != y || width != Width(step) || height != 64)
            throw new InvalidDataException($"Step {step}: probe ({left},{top},{width},{height}), expected ({x},{y},{Width(step)},64).");
    }

    internal static void Check(int step, Func<int, int, Color> sample) => CheckAndReadFrame(step, sample);

    internal static int CheckAndReadFrame(int step, Func<int, int, Color> sample)
    {
        int scroll = Scroll(step);
        void Expect(int x, int documentY, Color expected)
        {
            int y = documentY - scroll;
            var actual = sample(x, y);
            if (actual != expected)
                throw new InvalidDataException($"Step {step}: pixel ({x},{y}) was {actual}, expected {expected}.");
        }

        // Read back the number from the painted bars, not the JS acknowledgement.
        int id = 0;
        for (int b = 0; b < 4; b++)
        {
            int y = 232 + 16 * b - scroll;
            var color = sample(96, y);
            if (color == Color.Parse("#f89538")) id |= 1 << b;
            else if (color != Color.Parse("#182030")) throw new InvalidDataException($"Step {step}: invalid frame bit {b}: {color}.");
        }
        if (id != step) throw new InvalidDataException($"Step {step}: pixels identify frame {id}.");

        if (scroll < 160) Expect(640, 152, Color.Parse("#194368"));
        int right = (step == 8 ? 80 : 0) + Width(step);
        var probe = Color.Parse(step switch { < 5 => "#16a080", 8 => "#8899aa", _ => "#113355" });
        Expect(32, 208, step == 8 ? Color.White : probe);
        Expect(right - 8, 208, probe);
        Expect(right + 8, 208, Color.White);
        Expect(8, 296, Color.Parse("#ffb020"));
        Expect(464, 336, Color.Parse("#008898")); // Never redrawn or cleared.
        Expect(192, 556, Color.Parse(step < 10 ? "#acbcde" : "#ad3366"));
        for (int i = 0; 580 + i * 24 - scroll < 900; i++)
            Expect(800, 580 + i * 24, Color.Parse((i % 3) switch { 0 => "#d6e8fa", 1 => "#e8fad6", _ => "#fad6e8" }));

        if (step < 11)
        {
            Expect(8, 520, Color.White);
            return id;
        }
        int dx = step == 11 ? 0 : 2;
        int h = step == 11 ? 20 : 2;
        var fill = Color.Parse("#cc3355");
        for (int y = 304 + h / 2; y < 504; y += h)
        for (int x = 0; x < 400; x += 4)
        {
            Expect(x + dx + 1, y, fill);
            Expect(x + 3 - dx, y, Color.White);
        }
        for (int x = 8; x < 384; x += 48)
        {
            Expect(x + dx * 12, 520, Color.Parse("#ffb020"));
            Expect(x + 24 - dx * 12, 520, Color.White);
        }
        return id;
    }
}
