using System.Text;

namespace Shone.Html5;

internal readonly record struct Boundary(int Node, int Offset);

internal sealed class DomRange
{
    internal Boundary Start, End;
    internal int Handle = -1;
    internal bool Collapsed => Start == End;
}

internal sealed partial class DomTree
{
    // Live ranges refer to slots in this tree, never to a layout box or JS wrapper.
    // Pointer drags do not allocate script handles unless getRangeAt exposes one.
    private List<DomRange>? _ranges;
    internal DomRange? Selected { get; private set; }
    internal bool Backward { get; private set; }
    internal Boundary Anchor => Backward ? Selected!.End : Selected!.Start;
    internal Boundary Focus => Backward ? Selected!.Start : Selected!.End;
    internal event Action? SelectionChanged;
    internal DomRange RangeAt(int index) => _ranges![index];
    internal int Register(DomRange range)
    {
        if (range.Handle >= 0) return range.Handle;
        _ranges ??= [];
        if (_ranges.Count >= 4096) throw new InvalidOperationException("Live range limit exceeded.");
        range.Handle = _ranges.Count;
        _ranges.Add(range);
        return range.Handle;
    }

    internal int NodeLength(int id)
    {
        if (At(id).Text is { } s) return s.Length;
        int n = 0;
        for (int c = FirstChild(id); c >= 0; c = NextSibling(c)) n++;
        return n;
    }

    private int IndexInParent(int id)
    {
        int index = 0;
        while ((id = PreviousSibling(id)) >= 0) index++;
        return index;
    }

    // The only linear sibling walk is for an element/child boundary. Text to
    // text comparisons use the existing DOM order keys even in very long lists.
    internal int Compare(Boundary a, Boundary b)
    {
        if (a.Node == b.Node) return a.Offset.CompareTo(b.Offset);
        int i = a.Node, j = b.Node;
        while (At(i).Depth > At(j).Depth)
        {
            if (Parent(i) == j) return b.Offset != 0 && IndexInParent(i) < b.Offset ? -1 : 1;
            i = Parent(i);
        }
        while (At(j).Depth > At(i).Depth)
        {
            if (Parent(j) == i) return a.Offset != 0 && IndexInParent(j) < a.Offset ? 1 : -1;
            j = Parent(j);
        }
        return Precedes(i, j) ? -1 : 1;
    }

    private int RootOf(int node)
    {
        while (Parent(node) >= 0) node = Parent(node);
        return node;
    }

    // DOM compareDocumentPosition bitmask for two nodes in this tree.
    internal int DocumentPosition(int a, int b)
    {
        if (a == b) return 0;
        if (!Exists(a) || !Exists(b)) return 0;
        const int Disconnected = 1, Preceding = 2, Following = 4, Contains = 8, ContainedBy = 16, Specified = 32;
        if (RootOf(a) != RootOf(b)) return Disconnected | Specified | (a < b ? Preceding : Following);
        for (int i = Parent(b); i >= 0; i = Parent(i)) if (i == a) return ContainedBy | Following;
        for (int i = Parent(a); i >= 0; i = Parent(i)) if (i == b) return Contains | Preceding;
        return Precedes(a, b) ? Following : Preceding;
    }

    internal void SetBoundary(DomRange range, Boundary point, bool end)
    {
        var other = end ? range.Start : range.End;
        if (RootOf(other.Node) != RootOf(point.Node) || (end ? Compare(other, point) : Compare(point, other)) > 0)
            range.Start = range.End = point;
        else if (end) range.End = point;
        else range.Start = point;
        if (Selected == range)
        {
            if (!Connected(point.Node)) SelectRange(null);
            else SelectionChanged?.Invoke();
        }
    }

    internal void SelectRange(DomRange? range, bool backward = false)
    {
        Selected = range;
        Backward = backward;
        SelectionChanged?.Invoke();
    }

    internal void Select(Boundary anchor, Boundary focus)
    {
        if (!Connected(anchor.Node) || !Connected(focus.Node)) return;
        bool reverse = Compare(anchor, focus) > 0;
        var range = Selected is { Handle: -1 } previous ? previous : new DomRange();
        range.Start = reverse ? focus : anchor;
        range.End = reverse ? anchor : focus;
        SelectRange(range, reverse);
    }

    internal int Traverse(int id, bool reverse)
    {
        if (!reverse) return NextWithin(0, id);
        int previous = PreviousSibling(id);
        if (previous < 0) return Parent(id);
        while (LastChild(previous) >= 0) previous = LastChild(previous);
        return previous;
    }

    private int NodeAt(Boundary point)
    {
        if (At(point.Node).Text != null) return point.Node;
        int child = FirstChild(point.Node);
        for (int i = 0; i < point.Offset; i++) child = NextSibling(child);
        if (child >= 0) return child;
        for (int id = point.Node; id >= 0; id = Parent(id))
            if (NextSibling(id) >= 0) return NextSibling(id);
        return -1;
    }

    internal string RangeText(DomRange range)
    {
        if (range.Collapsed) return "";
        var result = new StringBuilder();
        WalkRange(range, (id, start, end) =>
        {
            if (Tag(id) == "#text") result.Append(At(id).Text!, start, end - start);
        });
        return result.ToString();
    }

    internal void WalkRange(DomRange range, Action<int, int, int> visit)
    {
        var first = range.Start;
        var last = range.End;
        int root = RootOf(first.Node);
        int stop = NodeAt(last);
        for (int id = NodeAt(first); id >= 0; id = NextWithin(root, id))
        {
            if (id == stop && id != last.Node) break;
            int start = id == first.Node ? first.Offset : 0;
            int end = id == last.Node ? last.Offset : At(id).Text?.Length ?? 0;
            visit(id, start, end);
            if (id == stop) break;
        }
    }

    // Removal relocates points in the subtree to its former slot. Insertion at
    // the boundary itself leaves that boundary before the inserted content.
    private void AdjustRanges(int parent, int removed = -1, int before = -1)
    {
        int index = -1;
        if (_ranges != null) foreach (var range in _ranges) Adjust(range);
        if (Selected is { Handle: -1 } active) Adjust(active);

        void Adjust(DomRange range)
        {
            bool changed = Fix(ref range.Start) | Fix(ref range.End);
            if (changed && range == Selected) SelectionChanged?.Invoke();
        }
        bool Fix(ref Boundary point)
        {
            if (point.Node == parent)
            {
                if (point.Offset == 0) return false;
                if (removed < 0 && before < 0) point = new(parent, 0); // replace CharacterData
                else
                {
                    if (index < 0) index = IndexInParent(removed >= 0 ? removed : before);
                    if (point.Offset <= index) return false;
                    point = new(parent, point.Offset + (removed < 0 ? 1 : -1));
                }
                return true;
            }
            if (removed < 0) return false;
            for (int i = point.Node; i >= 0; i = Parent(i))
                if (i == removed)
                {
                    if (index < 0) index = IndexInParent(removed);
                    point = new(parent, index);
                    return true;
                }
            return false;
        }
    }
}
