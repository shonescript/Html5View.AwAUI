using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    private static readonly TimeSpan TaskSlice = TimeSpan.FromMilliseconds(8);

    private int ScheduleTimer(JsValue callback, int delay, bool repeat, bool internalTask = false)
    {
        if (!callback.IsFunction) throw new ArgumentException("Expected a timer callback.");
        double? previous = _tasks.NextDue;
        int handle = _tasks.Schedule(_now, delay, repeat, JsFunction.FromValue(_engine!, callback), internalTask);
        if (previous != _tasks.NextDue) RequestTaskWake();
        return handle;
    }

    private void ClearTimer(int handle, bool internalTask = false)
    {
        double? previous = _tasks.NextDue;
        if (_tasks.Cancel(handle, internalTask) && previous != _tasks.NextDue) RequestTaskWake();
    }

    // Queue a Jaunt job, not a second host microtask loop. Ignore the callback's return
    // value (especially thenables) and report thrown errors like event listener errors.
    private const string TimerBindings = """
          // Keep species lookup on a private receiver even when a site replaces
          // Promise.resolve, Promise.prototype.then or Promise[Symbol.species].
          const queueRoot = Promise.resolve();
          Object.defineProperty(queueRoot, 'constructor', {value:undefined});
          const enqueue = Promise.prototype.then.bind(queueRoot);
          function timer(schedule, callback, delay, args) {
            if (typeof callback !== 'function') throw new TypeError('Expected a timer callback');
            const handle = schedule(args.length ? callback.bind(globalThis,...args) : callback, delay | 0);
            if (handle < 0) throw new TypeError('Configured timer quota exhausted');
            if (!handle) throw new RangeError('Page timer queue limit exceeded');
            return handle;
          }
          Object.assign(globalThis, {
            queueMicrotask(callback) {
              if (typeof callback !== 'function') throw new TypeError('Expected a microtask callback');
              enqueue(() => { try { callback(); } catch (error) { host.reportJob(error); } });
            },
            setTimeout(callback, delay, ...args) { return timer(host.timeout, callback, delay, args); },
            clearTimeout(handle) { host.clearTimer(handle | 0); },
            setInterval(callback, delay, ...args) { return timer(host.interval, callback, delay, args); },
            clearInterval(handle) { host.clearTimer(handle | 0); }
          });
        """;

    private void RequestTaskWake() => _requestTask?.Invoke(_tasks.NextDue);
}
