using Jaunt;

namespace Shone.Html5;

// Per-realm, owner-thread only. Entries are removed eagerly, so repeatedly scheduling
// and cancelling future timers cannot leave an unbounded tail of stale heap records.
internal sealed class PageTasks(int maximum = PageTasks.Capacity)
{
    internal const int Capacity = 4096;
    private sealed class Entry(int handle, JsFunction callback, int interval, bool internalTask)
    {
        internal readonly int Handle = handle;
        internal readonly JsFunction Callback = callback;
        internal readonly int Interval = interval;
        internal readonly bool InternalTask = internalTask;
        internal (double Due, int Priority, long Order) Key;
    }

    private readonly Dictionary<int, Entry> _active = [];
    private readonly SortedSet<Entry> _ordered = new(Comparer<Entry>.Create((a, b) => a.Key.CompareTo(b.Key)));
    private int _nextHandle;
    private int _timerCount;
    private long _sequence;

    internal double? NextDue => _ordered.Min?.Key.Due;

    internal int Schedule(double now, int delay, bool repeat, JsFunction callback, bool internalTask = false, int priority = 0)
    {
        if (!internalTask && _timerCount >= maximum) return maximum < Capacity ? -1 : 0;
        if (_active.Count >= Capacity) return 0;
        delay = Math.Max(repeat ? 1 : 0, delay);
        int handle = checked(++_nextHandle);
        var entry = new Entry(handle, callback, repeat ? delay : 0, internalTask) { Key = (now + delay, -priority, ++_sequence) };
        if (!internalTask) _timerCount++;
        _active.Add(handle, entry);
        _ordered.Add(entry);
        return handle;
    }

    internal bool Cancel(int handle, bool internalTask = false)
    {
        if (!_active.TryGetValue(handle, out var entry) || entry.InternalTask != internalTask) return false;
        _active.Remove(handle);
        if (!entry.InternalTask) _timerCount--;
        _ordered.Remove(entry);
        return true;
    }

    // New zero-delay timers must yield to rendering. As all new deadlines are at
    // least 'now', they cannot precede a due member of the current snapshot.
    internal long LastOrder => _sequence;

    internal bool TryTake(double now, long through, out JsFunction callback) => TryTake(now, through, out callback, out _);

    internal bool TryTake(double now, long through, out JsFunction callback, out int handle)
    {
        if (_ordered.Min is not { } entry || entry.Key.Due > now || entry.Key.Order > through)
        {
            callback = null!;
            handle = 0;
            return false;
        }
        _ordered.Remove(entry);
        if (entry.Interval == 0)
        {
            _active.Remove(entry.Handle);
            if (!entry.InternalTask) _timerCount--;
        }
        else
        {
            // Keep the original cadence across late presentation ticks. Skip
            // missed periods in one step so a paused page never drains a backlog.
            double next = entry.Key.Due + entry.Interval;
            if (next <= now)
            {
                next += (Math.Floor((now - next) / entry.Interval) + 1) * entry.Interval;
                // A large logical clock can round the next deadline back to now.
                if (next <= now) next = Math.BitIncrement(now);
            }
            entry.Key = (next, entry.Key.Priority, ++_sequence);
            _ordered.Add(entry);
        }
        callback = entry.Callback;
        handle = entry.Handle;
        return true;
    }

    internal void Clear()
    {
        _ordered.Clear();
        _active.Clear();
        _timerCount = 0;
    }
}
