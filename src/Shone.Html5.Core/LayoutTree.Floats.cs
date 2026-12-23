using AwAUI;
using AwAUI.Text;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    private readonly record struct Band(float Left, float Right, float Next);
    private readonly record struct Edge(bool Left, float X, float Top, float Bottom);

    // Keep float margin boxes separate from normal block advances. A float that
    // dropped to a later band need not push the following line down with it.
    private struct Exclusions(float width)
    {
        private List<Edge>? _edges;
        private float _left, _right;
        private int _floatStart, _lineStart;
        internal float LastTop { get; private set; }
        internal readonly float Width = width;
        internal readonly bool Active(float y) => y < Math.Max(_left, _right);
        internal readonly float Clear(float y, FloatSide side) => side switch
        {
            FloatSide.Left => Math.Max(y, _left), FloatSide.Right => Math.Max(y, _right),
            FloatSide.Both => Math.Max(y, Math.Max(_left, _right)), _ => y
        };

        internal void Add(bool left, float x, float top, float bottom, float cursor)
        {
            LastTop = top;
            if (bottom <= top) return;
            _edges ??= [];
            if (cursor >= Math.Max(_left, _right))
            {
                _edges.Clear();
                _floatStart = _lineStart = 0;
            }
            if (left) _left = Math.Max(_left, bottom);
            else _right = Math.Max(_right, bottom);
            var edge = new Edge(left, x, top, bottom);
            // A row of equal-height tiles needs one edge rather than a scan of all tiles.
            if (_edges.Count > 0 && _edges[^1] is var last && last.Left == left && last.Top == top && last.Bottom == bottom)
                _edges[^1] = edge;
            else _edges.Add(edge);
        }

        internal Band Fit(ref float y, float required, ref int work, bool floating = false)
        {
            // The float cursor and normal cursor advance independently. A tile
            // wall can have thousands of completed bands before the first line.
            ref int first = ref (floating ? ref _floatStart : ref _lineStart);
            while (Active(y))
            {
                float left = 0, right = Width, next = float.PositiveInfinity;
                while (first < _edges!.Count && _edges[first].Bottom <= y) first++;
                for (int i = first; i < _edges.Count; i++)
                {
                    if (--work < 0) throw new InvalidOperationException("Float exclusion budget exceeded.");
                    var edge = _edges[i];
                    if (edge.Bottom <= y) continue;
                    if (edge.Top > y) { next = Math.Min(next, edge.Top); break; }
                    if (edge.Left) left = Math.Max(left, edge.X);
                    else right = Math.Min(right, edge.X);
                    next = Math.Min(next, edge.Bottom);
                }
                if (right - left >= required || (left == 0 && right == Width)) return new(left, right, next);
                y = next;
            }
            return new(0, Width, float.PositiveInfinity);
        }
    }

    private bool CanWrap(int id)
    {
        if (_boxes[id].Complex || _dom.FirstChild(id) < 0) return false;
        for (int n = _dom.FirstChild(id); n >= 0; n = _dom.NextSibling(n))
            if (_boxes[n].Style.Display >= BoxDisplay.Block) return false;
        return true;
    }

    // A normal block background extends beneath floats. Narrow its line boxes,
    // not the block itself. Rebuild when the surrounding exclusions change.
    private void WrapBlock(int id, float width, float height, Exclusions floats, float top)
    {
        ref var b = ref _boxes[id];
        ref readonly var s = ref b.Style;
        b.Measured = b.Wrapped = true;
        b.Dirty = false;
        b.Available = width;
        b.AvailableHeight = height;
        b.DeferredExtent = 0;
        _layouts++;
        float px = s.PaddingLeft + s.PaddingRight, py = s.PaddingTop + s.PaddingBottom;
        float inner = Math.Max(0, s.WidthSize.Resolve(width) is float w ? w - (s.BorderBox ? px : 0) : width - px - s.MarginLeft - s.MarginRight);
        var flow = StartFragments(id);
        float y = 0;
        InlineAroundFloats(id, _dom.FirstChild(id), -1, flow, ref floats, ref y, height, false,
            s.MarginLeft + s.PaddingLeft, top + s.MarginTop + s.PaddingTop, inner);
        float used = s.HeightSize.Resolve(height) is float h ? Math.Max(0, h - (s.BorderBox ? py : 0)) : y;
        FinishFragments(flow, y, used);
        b.Local = new Rect(s.MarginLeft, s.MarginTop, inner + px, used + py);
    }

    private void InlineAroundFloats(int owner, int first, int end, FragmentFlow flow, ref Exclusions floats,
        ref float y, float height, bool columns, float dx = 0, float dy = 0, float? contentWidth = null)
    {
        ref readonly var style = ref _boxes[owner].Style;
        bool plain = _dom.NextSibling(first) == end && _dom.Tag(first) == "#text";
        string? text = plain ? _dom.TextContent(first) : null;
        if (text != null && OnlyCollapsible(text, style.WhiteSpace)) return;
        float width = contentWidth ?? floats.Width;
        float cursor = y + dy;
        int sourceStart = 0;
        do
        {
            var band = floats.Fit(ref cursor, Math.Min(width, .01f), ref _flowWork);
            float left = Math.Max(0, band.Left - dx);
            float available = Math.Max(0, Math.Min(width, band.Right - dx) - left);
            if (text == null)
            {
                var paragraph = BuildInline(owner, first, end, available, height, flow.Rows.Count);
                if (paragraph == null) return;
                if (float.IsFinite(band.Next) && paragraph.Layout.LineCount > 0 && paragraph.Layout.GetLine(0).Width > available)
                {
                    cursor = band.Next;
                    continue;
                }
                flow.Add(new() { Node = first, Inline = paragraph, Height = paragraph.Height }, left, cursor - dy, 2);
                cursor += paragraph.Height;
                break;
            }
            // TextLayout shapes a constant-width run. Split only at an actual line
            // boundary when the next exclusion expires or a column can break.
            ChargeFlow(1 + text.Length / 16);
            _paragraphs++;
            var layout = _text.CreateLayout(text, Formatting(style), available);
            if (layout.LineCount == 0) break;
            if (layout.GetLine(0).Width > available && float.IsFinite(band.Next))
            {
                cursor = band.Next;
                continue;
            }
            int line = 1;
            while (line < layout.LineCount && cursor + layout.GetLine(line).Top < band.Next) line++;
            int finish = line == layout.LineCount ? text.Length : layout.GetLine(line).StartOffset;
            if (finish <= 0) finish = text.Length;
            if (columns && line > 1)
            {
                if (line > 65_536) throw new InvalidOperationException("Column line budget exceeded.");
                ChargeFlow(line);
                for (int i = 0; i < line; i++)
                {
                    int start = layout.GetLine(i).StartOffset;
                    int stop = i + 1 == line ? finish : layout.GetLine(i + 1).StartOffset;
                    if (stop > start) AddText(owner, first, flow, Shape(text[start..stop], style, available), left, dy, ref cursor, sourceStart + start, stop - start);
                }
            }
            else AddText(owner, first, flow, finish == text.Length ? layout : Shape(text[..finish], style, available), left, dy, ref cursor, sourceStart, finish);
            sourceStart += finish;
            if (finish == text.Length) break;
            text = text[finish..];
        } while (true);
        y = cursor - dy;
    }

    private TextLayout Shape(string text, in BoxStyle style, float width)
    {
        _paragraphs++;
        return _text.CreateLayout(text, Formatting(style), width);
    }

    private void AddText(int owner, int leaf, FragmentFlow flow, TextLayout layout, float x, float dy, ref float y, int start, int length)
    {
        var paragraph = SingleText(owner, leaf, flow.Rows.Count, layout);
        paragraph.SourceStart = start;
        paragraph.SourceLength = length;
        flow.Add(new() { Node = leaf, Inline = paragraph, Height = paragraph.Height }, x, y - dy, 2);
        y += paragraph.Height;
    }
}
