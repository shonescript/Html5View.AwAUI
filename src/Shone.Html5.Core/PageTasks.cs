using Jaunt;

namespace Shone.Html5;

// Per-realm, owner-thread only. Entries are removed eagerly, so repeatedly scheduling
// and cancelling future timers cannot leave an unbounded tail of stale heap records.
internal sealed class PageTasks(int maximum = PageTasks.Capacity)
{
    internal const int Capacity = 4096;
    private sealed class Entry(int handle, JsFunction callback, int interval)
    {
        internal readonly int Handle = handle;
        internal readonly JsFunction Callback = callback;
        internal readonly int Interval = interval;
        internal (double Due, long Order) Key;
    }

    private readonly Dictionary<int, Entry> _active = [];
    private readonly SortedSet<Entry> _ordered = new(Comparer<Entry>.Create((a, b) => a.Key.CompareTo(b.Key)));
    private int _nextHandle;
    private long _sequence;

    internal double? NextDue => _ordered.Min?.Key.Due;

    internal int Schedule(double now, int delay, bool repeat, JsFunction callback)
    {
        if (_active.Count >= maximum) return maximum < Capacity ? -1 : 0;
        delay = Math.Max(repeat ? 1 : 0, delay);
        int handle = checked(++_nextHandle);
        var entry = new Entry(handle, callback, repeat ? delay : 0) { Key = (now + delay, ++_sequence) };
        _active.Add(handle, entry);
        _ordered.Add(entry);
        return handle;
    }

    internal bool Cancel(int handle)
    {
        if (!_active.Remove(handle, out var entry)) return false;
        _ordered.Remove(entry);
        return true;
    }

    // New zero-delay timers must yield to rendering. As all new deadlines are at
    // least 'now', they cannot precede a due member of the current snapshot.
    internal long LastOrder => _sequence;

    internal bool TryTake(double now, long through, out JsFunction callback)
    {
        if (_ordered.Min is not { } entry || entry.Key.Due > now || entry.Key.Order > through)
        {
            callback = null!;
            return false;
        }
        _ordered.Remove(entry);
        if (entry.Interval == 0) _active.Remove(entry.Handle);
        else
        {
            // Re-arm from this tick, not from an overdue deadline. Both the callback
            // and its Jaunt checkpoint can cancel the same handle before the next tick.
            entry.Key = (now + entry.Interval, ++_sequence);
            _ordered.Add(entry);
        }
        callback = entry.Callback;
        return true;
    }

    internal void Clear()
    {
        _ordered.Clear();
        _active.Clear();
    }
}
