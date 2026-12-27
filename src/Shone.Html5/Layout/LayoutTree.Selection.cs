using System.Globalization;
using System.Text;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Text;

namespace Shone.Html5;

public sealed partial class LayoutTree
{
    private static readonly Color SelectionColor = Color.FromRgb(168, 207, 255);
    private readonly List<(string Name, DomRange Range, CssCascade.PseudoTarget Target)> _customHighlights = [];
    public void CustomHighlight(string name, DomRange? range, string type = "")
    {
        if (range == null) _customHighlights.Clear();
        else if (_customHighlights.Count < 256) _customHighlights.Add((name, range, type switch
        {
            "spelling-error" => CssCascade.PseudoTarget.SpellingError,
            "grammar-error" => CssCascade.PseudoTarget.GrammarError,
            _ => CssCascade.PseudoTarget.Highlight
        }));
        _fullDamage = true;
    }
    private bool _hadHighlight;
    public bool SelectionDamage()
    {
        bool redraw = _hadHighlight;
        _hadHighlight = _dom.Selected is { Collapsed: false };
        if (!redraw && !_hadHighlight) return false;
        _fullDamage = true;
        return true;
    }
    public string SelectedText()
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
            if (_dom.Tag(id) is not ("#text" or "br") || !HasBox(id) ||
                _boxes[id].Style.Inert || _boxes[id].Style.Options?.Get("user-select") == "none") return;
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
    private void Highlight(DrawingContext dc, Paragraph paragraph, float x, float y, DomRange range,
        CssCascade.PseudoTarget target = CssCascade.PseudoTarget.Selection, string? name = null)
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
            var paint = HighlightStyle(_dom.FlatParent(node), target, name);
            if (paragraph.Columns is { } cells)
            {
                foreach (var cell in cells)
                    if (cell.Run == i && cell.Start < b && cell.End > a)
                        HighlightBox(dc, cell.Box.Offset(x, y), paint, i);
                continue;
            }
            _selection.Clear();
            paragraph.Layout.GetSelectionRects(new TextRange(a, b), _selection);
            foreach (var part in _selection) HighlightBox(dc, part.Offset(x, y), paint, i);
        }

        static int ShapedOffset(int[]? offsets, int value)
        {
            if (offsets == null) return value;
            int index = Array.BinarySearch(offsets, value);
            return index < 0 ? ~index : index;
        }
    }

    public Boundary? TextHit(Point point) => TextHit(point, HitTest(point));

    public Boundary? TextHit(Point point, int hit)
    {
        if (hit <= 0 || _boxes[hit].Style.Options?.Get("user-select") == "none") return null;
        int owner = _boxes[hit].Inline && _boxes[hit].Flow == null ? _boxes[hit].Owner : hit;
        ref var box = ref _boxes[owner];
        if (box.Flow is not { } flow) return null;
        var bounds = Bounds(owner);
        if (!InversePoint(VisualMatrix(owner), ref point)) return null;
        float y = point.Y - bounds.Y - box.Style.PaddingTop - flow.ContentOffset + ScrollOffset(owner);
        float nearest = float.PositiveInfinity;
        Boundary? best = null;
        foreach (var (slot, top) in flow.Visible(y, y))
        {
            if (flow.Rows[slot].Inline is not { } p || p.Layout.LineCount == 0 || y < top || y >= top + p.Height) continue;
            float x = point.X - bounds.X - box.Style.PaddingLeft - flow.Left(slot) + ScrollLeft(owner);
            if (p.Columns is { } cells)
            {
                foreach (var cell in cells)
                {
                    if (!cell.Box.Contains(new(x, y - top))) continue;
                    if (_boxes[p.TextIds[cell.Run]].Style.Inert ||
                        _boxes[p.TextIds[cell.Run]].Style.Options?.Get("user-select") == "none") continue;
                    int at = y - top > cell.Box.Y + cell.Box.Height / 2 ? cell.End : cell.Start;
                    if (p.Runs is { } mapped)
                    {
                        var run = mapped[cell.Run];
                        at = Math.Clamp(at - run.Start, 0, run.End - run.Start);
                        if (run.DomOffsets != null) at = run.DomOffsets[at];
                    }
                    return new Boundary(p.TextIds[cell.Run], p.SourceStart + at);
                }
                continue;
            }
            var pos = p.Layout.HitTest(new Point(x, y - top + p.TrimTop));
            float distance = Math.Abs(x - p.Layout.GetCaretRect(pos).Left);
            if (distance > nearest) continue;
            for (int i = 0; i < p.TextIds.Length; i++)
            {
                int node = p.TextIds[i];
                if (_dom.Tag(node) != "#text" || _boxes[node].Style.Inert || _boxes[node].Style.Options?.Get("user-select") == "none") continue;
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

    public bool MoveSelection(bool previous, bool extend)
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

    public bool TracksPointer => _css.UsesPointerState || _dom.HasShadow;

    public bool SetPointerTargets(int hover, int pressed)
    {
        int oldHover = _dom.HoverTarget, oldPressed = _dom.PressedTarget;
        _dom.HoverTarget = hover;
        _dom.PressedTarget = pressed;
        if (!TracksPointer || oldHover == hover && oldPressed == pressed) return false;
        InvalidateBranches(oldHover, hover, pointer: true);
        InvalidateBranches(oldPressed, pressed, pointer: true);
        return true;
    }

    // Only the two branches below the common ancestor change pseudo-class.
    private void InvalidateBranches(int previous, int current, bool pointer = false)
    {
        if (previous == current || _all) return;
        int a = previous, b = current, left = -1, right = -1;
        bool descend = !pointer && (_dom.HasShadow || _css.BranchDescendants);
        int depth = Depth(a) - Depth(b);
        while (depth > 0) { left = a; a = Visit(a); depth--; }
        while (depth < 0) { right = b; b = Visit(b); depth++; }
        while (a > 0 && b > 0 && a != b)
        {
            left = a;
            right = b;
            a = Visit(a);
            b = Visit(b);
        }
        if (descend)
        {
            StateChanged(left, branch: true);
            StateChanged(right, branch: true);
        }

        int Visit(int node)
        {
            if (pointer && _dom.IsElement(node))
            {
                // Inspect each changed ancestor. Invalidating the highest one
                // unconditionally would restyle the entire page on entry.
                // A shadow root elsewhere in the document is independent.
                // Retain full handling at hosts, inside roots and across slots.
                bool boundary = _dom.HasShadow && (_dom.IsShadowHost(node) ||
                    _dom.ShadowScope(node) >= 0 || _dom.AssignedSlot(node) >= 0);
                var effect = boundary ? CssCascade.PointerEffect.Related : _css.PointerChange(node);
                if (effect == CssCascade.PointerEffect.Related) StateChanged(node, branch: true);
                else
                {
                    if (_dom.HasShadow) InvalidateHostContexts(node);
                    _style.Add(node);
                    // SVG paint properties live in the retained vector, not BoxStyle.
                    if (effect != CssCascade.PointerEffect.Local || _dom.IsSvg(node)) _subtrees.Add(node);
                    if (effect == CssCascade.PointerEffect.Following) InvalidateFollowing(node);
                }
            }
            else if (!descend && _dom.IsElement(node))
            {
                _style.Add(node);
                InvalidateFollowing(node);
                InvalidateOrdinals(node);
                InvalidateRelations(node);
            }
            return _dom.FlatParent(node);
        }

        int Depth(int node)
        {
            int result = 0;
            for (; node > 0; node = _dom.FlatParent(node)) result++;
            return result;
        }
    }

    private readonly List<int> _modals = [];
    public int ActiveModal => _modals.Count == 0 ? -1 : _modals[^1];
    public bool IsModal(int id) => _modals.Contains(id);

    public void ShowModal(int id)
    {
        if (_dom.Tag(id) != "dialog" || !_dom.ComposedConnected(id) || _dom.Attribute(id, "open") == null)
            throw new InvalidOperationException("Expected an open dialog.");
        if (!_modals.Contains(id)) _modals.Add(id);
        _dom.SetSelectorState(id, DomTree.SelectorState.Modal, true);
    }

    private int _focus = -1;
    public event Action<int, int>? FocusChanged;
    private bool Focusable(int id) => (uint)id < _boxes.Length && !_boxes[id].Style.Inert &&
        (ActiveModal < 0 || _dom.FlatContains(ActiveModal, id)) && !(_dom.Tag(id) == "input" && InputType(id) == "hidden") && (!_dom.CanDisable(id) || !_dom.Disabled(id)) &&
        (_dom.Tag(id) is "input" or "textarea" or "button" or "select" or "dialog" || _dom.Tag(id) == "a" && _dom.Attribute(id, "href") != null ||
         _dom.Tag(id) is "video" or "audio" && _dom.Attribute(id,"controls")!=null ||
         _dom.Attribute(id, "tabindex") != null || _dom.Tag(id) == "summary" && _dom.Tag(_dom.FlatParent(id)) == "details" ||
         _dom.Attribute(id, "contenteditable")?.ToLowerInvariant() is "" or "true" or "plaintext-only");
    public int Focused => _focus > 0 && HasBox(_focus) && Focusable(_focus) ? _focus : -1;

    private void FocusRing(DrawingContext dc, Rect r)
    {
        var ink = Color.FromRgb(16, 86, 210);
        Fill(dc, new Rect(r.Left, r.Top, r.Width, 1), ink);
        Fill(dc, new Rect(r.Left, r.Bottom - 1, r.Width, 1), ink);
        Fill(dc, new Rect(r.Left, r.Top, 1, r.Height), ink);
        Fill(dc, new Rect(r.Right - 1, r.Top, 1, r.Height), ink);
    }

    public bool FocusLink(int id) => FocusLink(id, reveal: true);
    public bool FocusLink(int id, bool reveal)
    {
        Ensure(true);
        if (id >= 0 && (!Focusable(id) || !HasBox(id) || _boxes[id].Style.Invisible)) return false;
        if (_focus != id)
        {
            if (_focus > 0) ChangedPixels(_focus);
            int previous = _focus;
            _dom.FocusTarget = _focus = id;
            if (_css.UsesFocusWithin || _dom.HasShadow) InvalidateBranches(previous, id);
            if (_css.UsesFocus || _dom.HasShadow)
            {
                StateChanged(previous);
                StateChanged(id);
            }
            if (id > 0) ChangedPixels(id);
            FocusChanged?.Invoke(previous, id);
        }
        if (id > 0 && reveal) RevealElement(id, false);
        return true;
    }

    public int FocusCandidate(int hit)
    {
        for (int id = hit; id > 0; id = _dom.FlatParent(id))
            if (Focusable(id)) return id;
        return -1;
    }

    public bool FocusNext(bool reverse)
    {
        Ensure(true);
        int current = Focused, candidate = -1;
        long priority = reverse ? long.MinValue : long.MaxValue;
        long currentPriority = current > 0 ? TabOrder(current) : reverse ? long.MaxValue : -1;
        bool passedCurrent = false;
        int wrap = -1;
        long wrapOrder = reverse ? long.MinValue : long.MaxValue;
        Dictionary<int, int>? successors = null;
        for (int id = _dom.FlatFirst(_documentRoot); id > 0; id = NextInFocusOrder(id))
        {
            if (id == current) passedCurrent = true;
            if (!_dom.IsElement(id) || _dom.Tag(id) == "dialog" || !Focusable(id) || !HasBox(id) || _boxes[id].Style.Invisible) continue;
            long order = TabOrder(id);
            if (order < 0) continue;
            if (ActiveModal > 0 && (reverse ? order >= wrapOrder : order < wrapOrder))
            {
                wrap = id;
                wrapOrder = order;
            }
            if (id == current) continue;
            if (currentPriority < 0)
            {
                // With no focused element, forward tab starts at the first
                // focusable item and reverse tab starts at the last one.
                // There is no current boundary to compare against yet.
                candidate = id;
                if (!reverse) break;
                continue;
            }
            if (reverse)
            {
                if (order > currentPriority || order == currentPriority && passedCurrent || order < priority) continue;
            }
            else if (order < currentPriority || order == currentPriority && !passedCurrent || order >= priority) continue;
            candidate = id;
            priority = order;
        }
        if (candidate < 0 && ActiveModal > 0) candidate = wrap > 0 ? wrap : ActiveModal;
        FocusLink(candidate);
        return candidate > 0;

        int NextInFocusOrder(int id)
        {
            int child = _dom.FlatFirst(id);
            if (child > 0 && _boxes[id].Style.Options?.Get("reading-flow") is { } mode and not ("normal" or "source-order"))
                child = ReadingOrder(id, child, mode);
            if (child > 0) return child;
            for (int n = id; n > 0 && n != _documentRoot; n = _dom.FlatParent(n))
            {
                int next = successors != null && successors.TryGetValue(n, out var saved) ? saved : _dom.FlatNext(n);
                if (next > 0) return next;
            }
            return -1;
        }

        int ReadingOrder(int parent, int first, string mode)
        {
            var style = _boxes[parent].Style;
            bool flex = mode is "flex-flow" or "flex-visual";
            if (flex ? !IsFlex(style.Display) : !IsGrid(style.Display)) return first;
            bool byOrder = mode is "grid-order" or "flex-flow";
            bool columns = mode == "grid-columns" || flex && style.Grid?.Flex?.Column == true;
            List<(float Major, float Minor, int Index, int Node)> children = [];
            for (int n = first; n > 0; n = _dom.FlatNext(n))
            {
                if (children.Count >= 4096) return first;
                var rect = byOrder ? default : Bounds(n);
                var primary = byOrder ? _boxes[n].Style.Grid?.Order ?? 0 : columns ? rect.Left : rect.Top;
                children.Add((primary, byOrder ? 0 : columns ? rect.Top : rect.Left, children.Count, n));
            }
            children.Sort();
            successors ??= [];
            for (int i = 0; i < children.Count; ++i)
                successors[children[i].Node] = i + 1 == children.Count ? -1 : children[i + 1].Node;
            return children[0].Node;
        }

        long TabOrder(int id) => int.TryParse(_dom.Attribute(id, "tabindex"), out int n) && n != 0 ? n : (long)int.MaxValue + 1;
    }

}
