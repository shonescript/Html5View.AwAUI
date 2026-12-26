using AwAUI;
using AwAUI.Text;

namespace Shone.Html5;

// Block offsets stay relative to their formatting context, not the document. A height
// change updates a logarithmic number of prefix sums, even in a 50,000-row document.
public class FlowIndex
{
    // Keep hostile or runaway script-generated flows finite while preserving
    // ordinary long documents. Layout callers treat the cap as a safe extent,
    // and painting remains clipped to the viewport.
    public const float MaxFlowExtent = 16_777_216f;
    public struct Row
    {
        public int Node;
        public float Height;
        public Paragraph? Inline;
    }

    public readonly List<Row> Rows = [];
    private float[]? _sums;
    public float Total { get; private protected set; }
    public float Overhang { get; private set; }
    public float ContentOffset; // extra space above middle/bottom-aligned cell content
    public float CollapsedAfter; // last child margin carried outside an auto-height block
    public bool Horizontal; // all cells of a row share its block origin
    public int Prefix; // out-of-flow caption / column slots, always at the grid origin
    private int[]? _ends;
    private int _base;

    public void Reset()
    {
        Rows.Clear();
        Total = Overhang = ContentOffset = CollapsedAfter = 0;
        Horizontal = false;
        Prefix = _base = 0;
    }

    public void IncludeOverflow(float value) => Overhang = Math.Max(Overhang, value);

    // Sparse vertical overlap is not a symmetric overhang. A single rowspan=0 must
    // not expand every viewport to the entire group. Index max exclusive slot ends
    // only for flows with spans; the normal prefix sums remain the primary index.
    public void SpanTo(int slot, int end, int capacity)
    {
        if (_base == 0)
        {
            _base = (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)capacity);
            if (_ends == null || _ends.Length < 2 * _base) _ends = new int[2 * _base];
            else Array.Clear(_ends, 0, 2 * _base);
        }
        for (int i = slot + _base; i > 0 && _ends![i] < end; i >>= 1) _ends[i] = end;
    }

    private int Crossing(int index, int lo, int hi, int from, int first)
    {
        if (lo >= first || hi <= from || _ends![index] <= first) return first;
        if (hi == lo + 1) return lo;
        int mid = (lo + hi) >> 1;
        int left = Crossing(2 * index, lo, mid, from, first);
        return left < first ? left : Crossing(2 * index + 1, mid, hi, from, first);
    }

    public VisibleRows Visible(float start, float end) => this is IndexedFlow ? new(this, start, end) : new(this, start - Overhang, end + Overhang);

    public struct VisibleRows
    {
        private readonly FlowIndex _flow;
        private readonly int _first;
        private readonly float _start, _end;
        private int _next;
        private float _top;
        public (int Slot, float Top) Current { get; private set; }

        public VisibleRows(FlowIndex flow, float start, float end)
        {
            _flow = flow;
            _start = start;
            _first = Math.Max(flow.Prefix, flow.FirstVisible(start));
            _end = end;
            _top = flow.Horizontal ? 0 : flow.Top(_first);
        }

        public readonly VisibleRows GetEnumerator() => this;
        public bool MoveNext()
        {
            if (_flow is IndexedFlow indexed)
            {
                _next = indexed.Next(_next, _start, _end);
                if (_next >= indexed.Rows.Count) return false;
                int slot = _next++;
                if (indexed is FragmentFlow fragments) slot = fragments.PaintSlot(slot);
                Current = (slot, indexed.Top(slot));
                return true;
            }
            if (_next < _flow.Prefix) { Current = (_next++, 0); return true; }
            if (_next < _first)
            {
                _next = _flow._base == 0 ? _first : _flow.Crossing(1, 0, _flow._base, _next, _first);
                if (_next < _first) { Current = (_next, _flow.Top(_next)); _next++; return true; }
            }
            if (_next >= _flow.Rows.Count || _top > _end) return false;
            Current = (_next, _top);
            _top += _flow.Rows[_next++].Height;
            return true;
        }
    }

    public void Seal()
    {
        int count = Rows.Count;
        if (!Horizontal && count >= 16)
        {
            if (_sums is null || _sums.Length <= count) _sums = new float[count + 1];
            else Array.Clear(_sums, 0, count + 1);
        }
        else _sums = null;
        for (int i = 1; i <= count; i++)
        {
            var row = Rows[i - 1];
            if (row.Inline != null) IncludeOverflow(row.Inline.InkOverflow);
            float height = float.IsFinite(row.Height) ? Math.Max(0, row.Height) : 0;
            Total = Math.Min(MaxFlowExtent, Total + height);
            if (_sums is null) continue;
            _sums[i] += height;
            int parent = i + (i & -i);
            if (parent <= count) _sums[parent] += _sums[i];
        }
    }

    public void SetHeight(int slot, float height)
    {
        var row = Rows[slot];
        float delta = height - row.Height;
        if (delta == 0) return;
        row.Height = height;
        Rows[slot] = row;
        Total = Math.Clamp(Total + delta, 0, MaxFlowExtent);
        if (_sums is null) return;
        for (int i = slot + 1; i <= Rows.Count; i += i & -i) _sums[i] += delta;
    }

    public float Left(int slot) => this is FragmentFlow fragments ? fragments.Offsets[slot].X : 0;

    public float Top(int slot)
    {
        if (this is FragmentFlow fragments) return fragments.Offsets[slot].Y;
        if (Horizontal) return 0;
        float result = 0;
        if (_sums is null)
            for (int i = 0; i < slot; i++) result += Rows[i].Height;
        else
            for (int i = slot; i > 0; i -= i & -i) result += _sums[i];
        return result;
    }

    public int FirstVisible(float y)
    {
        if (_sums is null || y <= 0) return 0;
        int pos = 0;
        for (int bit = 1 << System.Numerics.BitOperations.Log2((uint)Rows.Count); bit != 0; bit >>= 1)
        {
            int next = pos + bit;
            if (next > Rows.Count || _sums[next] > y) continue;
            pos = next;
            y -= _sums[next];
        }
        return pos;
    }
}

// Preserve per-line fragments in DOM order. A union rect is suitable for getBoundingClientRect,
// but a multi-line highlight must not fill the unused ends of the first and last lines.
public readonly record struct InlineFragment(int Node, Rect Bounds, float Baseline);

public sealed class Paragraph(TextLayout layout, int[] textIds, int[] breaks, int[] labels, int[] objects, InlineFragment[] fragments)
{
    public readonly TextLayout Layout = layout;
    public readonly int[] TextIds = textIds;
    public readonly int[] Breaks = breaks;
    public readonly int[] Labels = labels;
    public readonly int[] Objects = objects;
    public readonly InlineFragment[] Fragments = fragments;
    public int SourceStart;
    public int SourceLength;
    public float InkOverflow;
    public readonly record struct VerticalCell(int Start, int End, Rect Box, TextLayout Glyph, bool Sideways, int Run);
    public VerticalCell[]? Columns;
    public float ColumnHeight, TrimTop, TrimBottom;
    public Dictionary<int, (Color Ink, bool Hidden, BoxShadow Shadow)>? Generated;
    public sealed record InlinePseudo(int Slot, BoxStyle Style, Size Size);
    public List<InlinePseudo>? InlinePseudos;
    public TextRun[]? Runs; // null for a direct, single text node
    public sealed record InitialSpan(int Run, int Start, int End, Color Foreground, Color Background);
    public InitialSpan? Initial;

    public readonly record struct TextRun(int Start, int End, int[]? DomOffsets);

    public float Height
    {
        get
        {
            // The text engine supplies a final empty caret line after a hard break.
            // CSS does not create a line box for this empty tail.
            if (Columns != null) return ColumnHeight;
            if (Layout.LineCount < 2) return Math.Max(0, Layout.Height - TrimTop - TrimBottom);
            var last = Layout.GetLine(Layout.LineCount - 1);
            return Math.Max(0, (last.StartOffset == last.EndOffset ? last.Top : Layout.Height) - TrimTop - TrimBottom);
        }
    }
}
