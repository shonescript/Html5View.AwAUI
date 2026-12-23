using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Shone.Html5;

// One compact, self-authored page used byte-for-byte by Jaunt, D3D11 and WebView2.
// The result is an explicit semantic record; it is never inferred from a screenshot.
internal static class G3TasksFixture
{
    internal const string Html = """
        <!doctype html><style>html,body{margin:0;padding:0}#swatch{width:96px;height:48px;background:#2457a6}#out{white-space:pre}#spacer{height:1000px}</style>
        <div id="swatch"></div><div id="out">pending</div><button id="keys">keys</button><button id="cancel">cancel</button><input id="field"><div id="spacer"></div>
        <script>
        (() => {
          const out=document.getElementById('out'), swatch=document.getElementById('swatch');
          const keys=document.getElementById('keys'), cancel=document.getElementById('cancel');
          const field=document.getElementById('field');
          const events=[], timers=[], microtasks=[], raf=[];
          let inputEvents=0, scrollEvents=0, wheelCanceled=false;
          let cancelledTimerRan=false, ticks=0, finished=false;
          const fail=error => { if (!finished) { finished=true; out.textContent=JSON.stringify({status:'FAIL',error:String(error),events:events.join('|'),inputEvents,wheelCanceled,scrollEvents,timers:timers.join('|'),microtasks:microtasks.join('|'),raf:raf.join('|'),cancelledTimerRan}); } };
          const safe=fn => function() { if (finished) return; try { return fn.apply(this,arguments); } catch (error) { fail(error); } };
          const check=(ok,label) => { if (!ok) throw new Error(label); };
          try {
            keys.addEventListener('keydown', safe(e => { check(e.key==='a','keydown key'); events.push('keydown'); }), true);
            keys.addEventListener('keypress', safe(e => { check(e.key==='a','keypress key'); events.push('keypress'); }));
            keys.addEventListener('keyup', safe(e => { check(e.key==='a','keyup key'); events.push('keyup'); }));
            for (const type of ['keydown','keypress','keyup']) {
              const event=new Event(type,{bubbles:true,cancelable:true}); event.key='a'; event.code='KeyA';
              check(keys.dispatchEvent(event),type+' unexpectedly canceled');
            }
            const denied=new Event('keypress',{bubbles:true,cancelable:true}); denied.key='a';
            cancel.addEventListener('keypress', safe(e => e.preventDefault()), {once:true});
            check(cancel.dispatchEvent(denied)===false,'preventDefault did not cancel key event');
            check(events.join('|')==='keydown|keypress|keyup','key event order');
            field.addEventListener('input', safe(() => inputEvents++));
            check(field.dispatchEvent(new Event('input',{bubbles:true})),'input event canceled');
            let lifecycle = '';
            document.addEventListener('DOMContentLoaded',safe(e=>{
              check(e.target===document && e.bubbles && !e.cancelable && document.readyState==='interactive','DOMContentLoaded');
              lifecycle+='D';
            }));
            window.addEventListener('load',safe(e=>{
              check(e.target===document && e.currentTarget===window && !e.bubbles && document.readyState==='complete','load');
              lifecycle+='L';
            }));
            window.addEventListener('scroll', safe(e => {
              check(e.target===document && e.bubbles && !e.cancelable,'document scroll');
              scrollEvents++;
            }));
            cancel.addEventListener('wheel', safe(e => e.preventDefault()));
            const wheel=new Event('wheel',{bubbles:true,cancelable:true}); wheel.deltaY=20;
            wheelCanceled=cancel.dispatchEvent(wheel)===false;
            check(wheelCanceled,'wheel preventDefault');
            scrollTo(0,20);
            setTimeout(safe(() => scrollTo(0,0)),8);

            const cancelled=setTimeout(safe(() => { cancelledTimerRan=true; }),2); clearTimeout(cancelled);
            const repeat=setInterval(safe(() => {
              timers.push('interval-'+(++ticks)); if (ticks===2) clearInterval(repeat);
            }),4);
            setTimeout(safe(() => timers.push('timeout')),5);

            queueMicrotask(safe(() => microtasks.push('queue')));
            Promise.resolve().then(safe(() => {
              microtasks.push('promise');
              queueMicrotask(safe(() => microtasks.push('nested')));
            }));

            requestAnimationFrame(safe(() => {
              raf.push('first');
              requestAnimationFrame(safe(() => raf.push('second')));
            }));
            const finish=safe(() => {
              check(!cancelledTimerRan,'cleared timeout fired');
              check(timers.join('|')==='interval-1|timeout|interval-2','timer order or interval cancellation');
              check(microtasks.join('|')==='queue|promise|nested','microtask order');
              check(raf.join('|')==='first|second','rAF order or cancellation');
              check(lifecycle==='DL','lifecycle order');
              check(inputEvents===1,'input event count');
              check(wheelCanceled && scrollEvents>0 && scrollY===0,'scroll/wheel result');
              swatch.style.backgroundColor='#2b8a5a';
              finished=true;
              out.textContent=JSON.stringify({status:'PASS',events:events.join('|'),cancelDispatch:false,
                inputEvents,wheelCanceled,scrollEvents,timers:timers.join('|'),microtasks:microtasks.join('|'),raf:raf.join('|'),cancelledTimerRan});
            });
            setTimeout(safe(() => requestAnimationFrame(safe(() => requestAnimationFrame(finish)))),40);
          } catch (error) { fail(error); }
        })();
        </script>
        """;

    internal static byte[] Utf8 => Encoding.UTF8.GetBytes(Html);
    internal static string Sha256 => Convert.ToHexString(SHA256.HashData(Utf8));

    internal static void CheckResult(string text)
    {
        try
        {
            using var json = JsonDocument.Parse(text);
            var root = json.RootElement;
            Require(root.GetProperty("status").GetString() == "PASS", "fixture reported failure: " + text);
            Require(root.GetProperty("events").GetString() == "keydown|keypress|keyup", "key event order");
            Require(!root.GetProperty("cancelDispatch").GetBoolean(), "canceled key dispatch was accepted");
            Require(root.GetProperty("inputEvents").GetInt32() == 1, "input event count");
            Require(root.GetProperty("wheelCanceled").GetBoolean(), "wheel cancellation");
            Require(root.GetProperty("scrollEvents").GetInt32() > 0, "scroll event");
            Require(root.GetProperty("timers").GetString() == "interval-1|timeout|interval-2", "timer order/cancellation");
            Require(root.GetProperty("microtasks").GetString() == "queue|promise|nested", "microtask order");
            Require(root.GetProperty("raf").GetString() == "first|second", "rAF order");
            Require(!root.GetProperty("cancelledTimerRan").GetBoolean(), "cleared timer ran");
        }
        catch (JsonException error) { throw new InvalidDataException("Malformed G3 tasks result: " + text, error); }
        catch (KeyNotFoundException error) { throw new InvalidDataException("Incomplete G3 tasks result: " + text, error); }
    }

    internal static void CheckNegative()
    {
        const string bad = "{\"status\":\"FAIL\",\"events\":\"keydown|keypress|keyup\",\"cancelDispatch\":false,\"inputEvents\":1,\"wheelCanceled\":true,\"scrollEvents\":1,\"timers\":\"interval-1|timeout|interval-2\",\"microtasks\":\"queue|promise|nested\",\"raf\":\"first|second\",\"cancelledTimerRan\":false}";
        try { CheckResult(bad); }
        catch (InvalidDataException) { return; }
        throw new InvalidDataException("G3 tasks validator accepted a negative result");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException("G3 tasks: " + message);
    }
}
