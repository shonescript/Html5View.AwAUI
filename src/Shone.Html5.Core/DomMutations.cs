namespace Shone.Html5;

internal sealed partial class DomTree
{
    // Null until the first registration, and again after the last disconnect.
    internal DomMutations? Mutations { get; set; }
}

// This journal stores stable arena handles, not JS wrappers or live sibling links.
// A mutation only inspects registrations on the target's ancestor chain.
internal sealed class DomMutations(DomTree dom, Action wake)
{
    [Flags]
    internal enum Options { Children = 1, Attributes = 2, Text = 4, Subtree = 8, OldAttribute = 16, OldText = 32 }
    internal readonly record struct Record(string Type, int Target, string? Name = null, string? Old = null,
        int[]? Added = null, int[]? Removed = null, int Previous = -1, int Next = -1, string? Namespace = null);
    private sealed record Registration(int Observer, int Origin, Options Flags, HashSet<string>? Filter);
    private readonly Dictionary<int, List<Registration>> _targets = [];
    private readonly Dictionary<int, List<int>> _observed = [];
    private readonly Dictionary<int, List<Record>> _queues = [];
    private readonly Dictionary<int, List<(int Node, Registration Source)>> _transient = [];
    private readonly Dictionary<int, bool> _matched = [];
    private readonly List<int> _pending = [];
    private readonly HashSet<int> _scheduled = [];
    private int _registrations, _transientCount, _records, _handles, _chars;
    private bool _overflow;
    private const int MaxHandles = 65536;
    // Each shadow tree can register two slot observers, a component root
    // observer and a reflected-attribute observer on its host.
    private const int MaxRegistrations = 2048 + 4 * DomTree.MaxShadowRoots;
    internal bool Empty => _registrations == 0;
    internal bool Pending => _pending.Count != 0 || _overflow;

    internal void Observe(int observer, int target, Options flags, HashSet<string>? filter)
    {
        var registration = new Registration(observer, target, flags, filter);
        if (_targets.TryGetValue(target, out var list))
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Origin != target || list[i].Observer != observer) continue;
                ClearTransient(observer, target);
                list[i] = registration;
                return;
            }
        }
        if (_registrations >= MaxRegistrations) throw new InvalidOperationException("MutationObserver registration limit exceeded.");
        _registrations++;
        Add(target, registration);
        if (!_observed.TryGetValue(observer, out var nodes))
        {
            _observed.Add(observer, nodes = []);
            _queues.Add(observer, []);
        }
        nodes.Add(target);
    }

    private void Add(int target, Registration registration)
    {
        if (!_targets.TryGetValue(target, out var list)) _targets.Add(target, list = []);
        list.Add(registration);
    }

    internal void Disconnect(int observer)
    {
        if (!_observed.Remove(observer, out var nodes)) return;
        ClearTransient(observer);
        foreach (int target in nodes)
        {
            var list = _targets[target];
            _registrations -= list.RemoveAll(r => r.Observer == observer);
            if (list.Count == 0) _targets.Remove(target);
        }
        Take(observer, false);
        _queues.Remove(observer);
        if (_scheduled.Remove(observer)) _pending.Remove(observer);
    }

    private void ClearTransient(int observer, int origin = -1)
    {
        // Delivery can involve hundreds of component roots in one turn. Visit
        // only this observer's temporarily retained descendants.
        if (!_transient.TryGetValue(observer, out var retained)) return;
        for (int i = retained.Count - 1; i >= 0; i--)
        {
            var (node, r) = retained[i];
            if (origin >= 0 && origin != r.Origin) continue;
            var list = _targets[node];
            list.Remove(r);
            if (list.Count == 0) _targets.Remove(node);
            retained[i] = retained[^1];
            retained.RemoveAt(retained.Count - 1);
            _transientCount--;
        }
        if (retained.Count == 0) _transient.Remove(observer);
    }

    internal int[] BeginDelivery()
    {
        if (_overflow) throw new InvalidOperationException("MutationObserver queue budget exceeded.");
        var result = _pending.ToArray();
        _scheduled.Clear();
        _pending.Clear();
        return result;
    }

    internal Record[] Take(int observer, bool delivering)
    {
        if (delivering) ClearTransient(observer);
        if (!_queues.TryGetValue(observer, out var queue) || queue.Count == 0) return [];
        var result = queue.ToArray();
        queue.Clear();
        if (queue.Capacity > 128) queue.Capacity = 0;
        foreach (var r in result)
        {
            _records--;
            _chars -= r.Old?.Length ?? 0;
            _handles -= (r.Added?.Length ?? 0) + (r.Removed?.Length ?? 0);
        }
        return result;
    }

    internal void Attribute(int id, string name, string? old, string? ns = null)
    {
        if (ns != null) name = name[(name.IndexOf(':') + 1)..];
        Notify(new("attributes", id, name, old, Namespace: ns), Options.Attributes, Options.OldAttribute);
    }
    internal void Character(int id, string old) => Notify(new("characterData", id, Old: old), Options.Text, Options.OldText);
    internal void Children(int id, int[] added, int[] removed, int previous = -1, int next = -1) =>
        Notify(new("childList", id, Added: added, Removed: removed, Previous: previous, Next: next), Options.Children, 0);

    internal bool TracksChildren(int parent)
    {
        for (int i = parent; i >= 0; i = dom.Parent(i))
            if (_targets.TryGetValue(i, out var list))
                foreach (var r in list)
                    if ((r.Flags & Options.Subtree) != 0 || i == parent && (r.Flags & Options.Children) != 0) return true;
        return false;
    }

    private int[] Capture(int parent)
    {
        List<int> ids = [];
        for (int i = dom.FirstChild(parent); i >= 0; i = dom.NextSibling(i))
        {
            if (ids.Count == MaxHandles) { Overflow(); return []; }
            ids.Add(i);
        }
        return ids.ToArray();
    }

    internal void ReplaceText(int parent, int replacement)
    {
        if (TracksChildren(parent)) Children(parent, replacement < 0 ? [] : [replacement], Capture(parent));
    }

    internal void ReplaceChild(int parent, int fragment, int removed)
    {
        if (TracksChildren(parent))
            Children(parent, Capture(fragment), [removed], dom.PreviousSibling(removed), dom.NextSibling(removed));
    }

    internal void Transfer(int parent, int fragment, bool replace, int before)
    {
        bool source = !replace && TracksChildren(fragment), destination = TracksChildren(parent);
        if (!source && !destination) return;
        var moved = Capture(fragment);
        if (source) Children(fragment, [], moved);
        if (destination) Children(parent, moved, replace ? Capture(parent) : [],
            replace ? -1 : before < 0 ? dom.LastChild(parent) : dom.PreviousSibling(before), before);
    }

    // Never abort midway through linking or indexing the DOM. Fail at the next checkpoint.
    private void Overflow()
    {
        bool notify = !Pending;
        _overflow = true;
        if (notify) wake();
    }

    private void Schedule(int observer)
    {
        if (!_scheduled.Add(observer)) return;
        _pending.Add(observer);
        if (_pending.Count == 1) wake();
    }

    private void Notify(Record record, Options kind, Options oldFlag)
    {
        if (_overflow) return;
        _matched.Clear();
        for (int node = record.Target; node >= 0; node = dom.Parent(node))
        {
            if (!_targets.TryGetValue(node, out var list)) continue;
            foreach (var r in list)
            {
                bool subtree = (r.Flags & Options.Subtree) != 0;
                if (!subtree && node != record.Target) continue;
                if (subtree && record.Removed is { Length: > 0 } removed)
                {
                    // Removed descendants remain observable until this observer's next delivery.
                    foreach (int child in removed)
                    {
                        if (_targets.TryGetValue(child, out var existing) && existing.Contains(r)) continue;
                        if (_transientCount >= 8192) { Overflow(); return; }
                        Add(child, r);
                        if (!_transient.TryGetValue(r.Observer, out var retained)) _transient.Add(r.Observer, retained = []);
                        retained.Add((child, r));
                        _transientCount++;
                    }
                    Schedule(r.Observer);
                }
                if ((r.Flags & kind) == 0 || record.Name != null && r.Filter != null &&
                    (record.Namespace != null || !r.Filter.Contains(record.Name))) continue;
                _matched[r.Observer] = (r.Flags & oldFlag) != 0 || _matched.GetValueOrDefault(r.Observer);
            }
        }
        foreach (var (observer, old) in _matched)
        {
            int chars = old ? record.Old?.Length ?? 0 : 0;
            int handles = (record.Added?.Length ?? 0) + (record.Removed?.Length ?? 0);
            if (_records >= 8192 || _handles + handles > MaxHandles || chars > (2 << 20) - _chars) { Overflow(); return; }
            _records++;
            _chars += chars;
            _handles += handles;
            _queues[observer].Add(old ? record : record with { Old = null });
            Schedule(observer);
        }
    }
}
