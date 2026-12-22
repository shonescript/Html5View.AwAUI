using AwAUI;
using AwAUI.Text;

namespace Shone.Html5;

// Block offsets stay relative to their formatting context, not the document. A height
// change updates a logarithmic number of prefix sums, even in a 50,000-row document.
internal sealed class FlowIndex
{
    internal struct Row
    {
        public int Node;
        public float Height;
        public Paragraph? Inline;
    }

    internal readonly List<Row> Rows = [];
    private float[]? _sums;
    internal float Total { get; private set; }
    internal float Overhang { get; private set; }

    internal void Reset()
    {
        Rows.Clear();
        Total = Overhang = 0;
    }

    internal void IncludeOverflow(float value) => Overhang = Math.Max(Overhang, value);

    internal void Seal()
    {
        int count = Rows.Count;
        if (count >= 16)
        {
            if (_sums is null || _sums.Length <= count) _sums = new float[count + 1];
            else Array.Clear(_sums, 0, count + 1);
        }
        else _sums = null;
        for (int i = 1; i <= count; i++)
        {
            float height = Rows[i - 1].Height;
            Total += height;
            if (_sums is null) continue;
            _sums[i] += height;
            int parent = i + (i & -i);
            if (parent <= count) _sums[parent] += _sums[i];
        }
    }

    internal void SetHeight(int slot, float height)
    {
        var row = Rows[slot];
        float delta = height - row.Height;
        if (delta == 0) return;
        row.Height = height;
        Rows[slot] = row;
        Total += delta;
        if (_sums is null) return;
        for (int i = slot + 1; i <= Rows.Count; i += i & -i) _sums[i] += delta;
    }

    internal float Top(int slot)
    {
        float result = 0;
        if (_sums is null)
            for (int i = 0; i < slot; i++) result += Rows[i].Height;
        else
            for (int i = slot; i > 0; i -= i & -i) result += _sums[i];
        return result;
    }

    internal int FirstVisible(float y)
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
internal readonly record struct InlineFragment(int Node, Rect Bounds, float Baseline);

internal sealed class Paragraph(TextLayout layout, int[] textIds, int[] breaks, int[] labels, int[] objects, InlineFragment[] fragments)
{
    internal readonly TextLayout Layout = layout;
    internal readonly int[] TextIds = textIds;
    internal readonly int[] Breaks = breaks;
    internal readonly int[] Labels = labels;
    internal readonly int[] Objects = objects;
    internal readonly InlineFragment[] Fragments = fragments;

    internal float Height
    {
        get
        {
            // The text engine supplies a final empty caret line after a hard break.
            // CSS does not create a line box for this empty tail.
            if (Layout.LineCount < 2) return Layout.Height;
            var last = Layout.GetLine(Layout.LineCount - 1);
            return last.StartOffset == last.EndOffset ? last.Top : Layout.Height;
        }
    }
}
