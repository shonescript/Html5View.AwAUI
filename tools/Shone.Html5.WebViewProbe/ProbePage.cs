namespace Shone.Html5;

internal static class ProbePage
{
    public const int Count = 8;

    // The host advances the page only after it has checked the previous snapshot.
    // The message acknowledges the request, never the ID painted into the pixels.
    public static string Create(bool faults) => $$"""
        <!doctype html>
        <meta charset="utf-8">
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; base-uri 'none'; form-action 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'">
        <style>
          body { margin:0; display:grid; grid-template:repeat(3,1fr)/repeat(8,1fr); height:100vh; overflow:hidden }
        </style>
        <body>
        <script>
          const inject = {{(faults ? "true" : "false")}};
          const cells = Array.from({length:24}, () => document.body.appendChild(document.createElement('div')));
          function paint(n) {
            const id = inject && n === 2 ? 66 : n;
            if (!(inject && n === 5)) {
              for (let i=0; i<8; ++i) {
                const on = (id >> i) & 1;
                cells[i].style.background = on ? 'white' : 'black';
                cells[i+8].style.background = i === id % 8 && !(inject && n === 3) ? '#F89538' : '#13263C';
                cells[i+16].style.background = on ? 'black' : 'white';
              }
            }
            requestAnimationFrame(() => requestAnimationFrame(() => awaui.postMessage('ready:' + n)));
          }
          // The native child can start at 2x2 while its first layout is pending.
          function start() {
            if (innerWidth !== 1280 || innerHeight !== 900) return;
            removeEventListener('resize', start);
            awaui.addEventListener(message => paint(Number(message)));
            awaui.postMessage(`viewport:${innerWidth}x${innerHeight} dpr=${devicePixelRatio}`);
            paint(1);
          }
          addEventListener('resize', start);
          start();
        </script>
        """;

    public static (FrameVerdict Verdict, int Id) Expected(int step, bool faults) => (faults, step) switch
    {
        (true, 2) => (FrameVerdict.WrongFrame, 66),
        (true, 3) => (FrameVerdict.MissingPaint, 3),
        (true, 5) => (FrameVerdict.RepeatedFrame, 4),
        _ => (FrameVerdict.Normal, step)
    };
}
