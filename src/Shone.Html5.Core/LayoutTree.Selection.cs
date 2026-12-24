using System.Globalization;
using System.Text;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Text;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    private static readonly Color SelectionColor = Color.FromRgb(168, 207, 255);
    private bool _hadHighlight;
    internal bool SelectionDamage()
    {
        bool redraw = _hadHighlight;
        _hadHighlight = _dom.Selected is { Collapsed: false };
        if (!redraw && !_hadHighlight) return false;
        _fullDamage = true;
        return true;
    }
    internal string SelectedText()
    {
        Ensure(true);
        if (_dom.Selected is not { Collapsed: false } range) return "";
        // Unlike Range.toString, clipboard text omits non-rendered subtrees,
        // collapses CSS whitespace, and respects hard line and block boundaries.
        var result = new StringBuilder();
        bool pendingSpace = false;
        int block = -1;
        _dom.WalkRange(range, (id, start, end) =>
        {
            if (_dom.Tag(id) is not ("#text" or "br") || !HasBox(id)) return;
            if (_dom.Tag(id) == "br")
            {
                result.Append('\n');
                pendingSpace = false;
                return;
            }
            int parent = _dom.FlatParent(id);
            while (parent > 0 && _boxes[parent].Style.Display == BoxDisplay.Inline) parent = _dom.FlatParent(parent);
            var space = _boxes[id].Style.WhiteSpace;
            bool collapses = space is WhiteSpace.Normal or WhiteSpace.NoWrap or WhiteSpace.PreLine;
            foreach (char c in _dom.TextContent(id).AsSpan(start, end - start))
            {
                if (collapses && (c is ' ' or '\t' or '\f' || space != WhiteSpace.PreLine && c is '\r' or '\n'))
                {
                    pendingSpace = true;
                    continue;
                }
                if (result.Length != 0 && result[^1] != '\n')
                {
                    if (block != parent) result.Append('\n');
                    else if (pendingSpace && c != '\n') result.Append(' ');
                }
                block = parent;
                pendingSpace = false;
                result.Append(c);
            }
        });
        return result.ToString();
    }

    // TextLayout offsets refer to paragraph input. Uniform white space preserves
    // the original UTF-16, while locally collapsed runs carry a boundary map.
    private void Highlight(DrawingContext dc, Paragraph paragraph, float x, float y, DomRange range)
    {
        for (int i = 0; i < paragraph.TextIds.Length; i++)
        {
            int node = paragraph.TextIds[i];
            if (_dom.Tag(node) != "#text") continue;
            int start = paragraph.SourceStart;
            int length = paragraph.SourceLength > 0 ? paragraph.SourceLength : _dom.NodeLength(node);
            if (_dom.Compare(new(node, start), range.End) >= 0 || _dom.Compare(new(node, start + length), range.Start) <= 0) continue;
            int a = range.Start.Node == node ? Math.Max(0, range.Start.Offset - start) : 0;
            int b = range.End.Node == node ? Math.Min(length, range.End.Offset - start) : length;
            if (paragraph.Runs is { } runs)
            {
                var run = runs[i];
                a = run.Start + ShapedOffset(run.DomOffsets, a);
                b = run.Start + ShapedOffset(run.DomOffsets, b);
            }
            if (a >= b) continue;
            _selection.Clear();
            paragraph.Layout.GetSelectionRects(new TextRange(a, b), _selection);
            foreach (var part in _selection) Fill(dc, part.Offset(x, y), SelectionColor);
        }

        static int ShapedOffset(int[]? offsets, int value)
        {
            if (offsets == null) return value;
            int index = Array.BinarySearch(offsets, value);
            return index < 0 ? ~index : index;
        }
    }

    internal Boundary? TextHit(Point point)
    {
        int hit = HitTest(point);
        if (hit <= 0) return null;
        int owner = _boxes[hit].Inline && _boxes[hit].Flow == null ? _boxes[hit].Owner : hit;
        ref var box = ref _boxes[owner];
        if (box.Flow is not { } flow) return null;
        var bounds = Bounds(owner);
        float y = point.Y - bounds.Y - box.Style.PaddingTop - flow.ContentOffset + ScrollOffset(owner);
        float nearest = float.PositiveInfinity;
        Boundary? best = null;
        foreach (var (slot, top) in flow.Visible(y, y))
        {
            if (flow.Rows[slot].Inline is not { } p || p.Layout.LineCount == 0 || y < top || y >= top + p.Height) continue;
            float x = point.X - bounds.X - box.Style.PaddingLeft - flow.Left(slot) + ScrollLeft(owner);
            var pos = p.Layout.HitTest(new Point(x, y - top));
            float distance = Math.Abs(x - p.Layout.GetCaretRect(pos).Left);
            if (distance > nearest) continue;
            for (int i = 0; i < p.TextIds.Length; i++)
            {
                int node = p.TextIds[i];
                if (_dom.Tag(node) != "#text") continue;
                int offset = p.SourceStart + pos.Offset;
                if (p.Runs is { } runs)
                {
                    var run = runs[i];
                    if (pos.Offset < run.Start || pos.Offset > run.End) continue;
                    offset = pos.Offset - run.Start;
                    if (run.DomOffsets != null) offset = run.DomOffsets[offset];
                }
                best = new Boundary(node, offset);
                nearest = distance;
                break;
            }
        }
        return best;
    }

    internal bool MoveSelection(bool previous, bool extend)
    {
        Ensure(true);
        if (_dom.Selected is not { } range) return false;
        if (!range.Collapsed && !extend)
        {
            var edge = previous ? range.Start : range.End;
            _dom.Select(edge, edge);
            return true;
        }
        var focus = _dom.Focus;
        for (int node = focus.Node; node > 0; node = _dom.Traverse(node, previous))
        {
            if (_dom.Tag(node) != "#text" || !HasBox(node)) continue;
            string text = _dom.TextContent(node);
            int offset = node == focus.Node ? focus.Offset : previous ? text.Length : 0;
            if (previous ? offset == 0 : offset == text.Length) continue;
            ref var leaf = ref _boxes[node];
            var flow = _boxes[leaf.Owner].Flow;
            if (leaf.Inline && flow != null && (uint)leaf.Slot < flow.Rows.Count &&
                flow.Rows[leaf.Slot].Inline is { Runs: null, SourceLength: 0 } paragraph && paragraph.TextIds[0] == node)
            {
                var grapheme = paragraph.Layout.GetGraphemeAt(previous ? offset - 1 : offset);
                offset = previous ? grapheme.Start : grapheme.End;
            }
            else if (previous)
            {
                int[] breaks = StringInfo.ParseCombiningCharacters(text);
                int i = Array.BinarySearch(breaks, offset);
                offset = breaks[(i < 0 ? ~i : i) - 1];
            }
            else offset += StringInfo.GetNextTextElementLength(text.AsSpan(offset));
            var next = new Boundary(node, offset);
            _dom.Select(extend ? _dom.Anchor : next, next);
            return true;
        }
        return false;
    }

    private int _focus = -1;
    internal event Action? FocusChanged;
    private bool Focusable(int id) => (!_dom.CanDisable(id) || !_dom.Disabled(id)) &&
        (_dom.Tag(id) is "input" or "textarea" or "button" or "select" || _dom.Tag(id) == "a" && _dom.Attribute(id, "href") != null ||
         _dom.Attribute(id, "tabindex") != null);
    internal int Focused => _focus > 0 && HasBox(_focus) && Focusable(_focus) ? _focus : -1;

    private void FocusRing(DrawingContext dc, Rect r)
    {
        var ink = Color.FromRgb(16, 86, 210);
        Fill(dc, new Rect(r.Left, r.Top, r.Width, 1), ink);
        Fill(dc, new Rect(r.Left, r.Bottom - 1, r.Width, 1), ink);
        Fill(dc, new Rect(r.Left, r.Top, 1, r.Height), ink);
        Fill(dc, new Rect(r.Right - 1, r.Top, 1, r.Height), ink);
    }

    internal bool FocusLink(int id) => FocusLink(id, reveal: true);
    internal bool FocusLink(int id, bool reveal)
    {
        Ensure(true);
        if (id >= 0 && (!HasBox(id) || !Focusable(id))) return false;
        if (_focus != id)
        {
            if (_focus > 0) ChangedPixels(_focus);
            int previous = _focus;
            _dom.FocusTarget = _focus = id;
            if (_css.UsesFocus || _css.UsesFocusWithin || _dom.HasShadow)
            {
                StateChanged(previous);
                StateChanged(id);
                if (_css.UsesFocusWithin)
                {
                    for (int p = previous; p > 0; p = _dom.FlatParent(p))
                        if (!_dom.HasFocusWithin(p)) StateChanged(p);
                    for (int p = id; p > 0; p = _dom.FlatParent(p))
                    {
                        if (previous > 0 && _dom.FlatContains(p, previous)) break;
                        StateChanged(p);
                    }
                }
            }
            if (id > 0) ChangedPixels(id);
            FocusChanged?.Invoke();
        }
        if (id > 0 && reveal) RevealElement(id, false);
        return true;
    }

    internal bool FocusNext(bool reverse)
    {
        Ensure(true);
        int current = Focused;
        int first = current < 0 ? _dom.FlatFirst(0) : _dom.Traverse(current, reverse);
        int candidate = -1;
        for (int id = first; id > 0; id = _dom.Traverse(id, reverse && current >= 0))
        {
            if (!Focusable(id) || _dom.Attribute(id, "tabindex") == "-1" || !HasBox(id)) continue;
            candidate = id;
            if (!reverse || current >= 0) break;
        }
        FocusLink(candidate);
        return candidate > 0;
    }
}
