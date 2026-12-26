using AwAUI;
using AwAUI.Text;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    private readonly record struct Band(float Left, float Right, float Next);
    private readonly record struct Edge(bool Left, float X, float Top, float Bottom, RoundRect? Shape);

    // Keep float margin boxes separate from normal block advances. A float that
    // dropped to a later band need not push the following line down with it.
    private Exclusions? _floatScratch;

    private sealed class Exclusions
    {
        private List<Edge>? _edges;
        private float _left, _right;
        private int _floatStart, _lineStart;
        private float _lastTop;
        internal float LastTop => _lastTop - Y;
        internal float X, Y, Width;
        internal bool Reusable => _edges == null || _edges.Capacity <= 4096;
        internal void Reset(float width)
        {
            X = Y = _left = _right = _lastTop = 0;
            _floatStart = _lineStart = 0;
            Width = width;
            _edges?.Clear();
        }
        internal bool Active(float y) => _edges != null && y + Y < Math.Max(_left, _right);
        internal float Clear(float y, FloatSide side) => side switch
        {
            FloatSide.Left => Math.Max(y, _left - Y), FloatSide.Right => Math.Max(y, _right - Y),
            FloatSide.Both => Math.Max(y, Math.Max(_left, _right) - Y), _ => y
        };

        internal void Add(bool left, float x, float top, float bottom, float cursor, float width, CssClip? shape)
        {
            x += X;
            top += Y;
            bottom += Y;
            cursor += Y;
            _lastTop = top;
            if (bottom <= top) return;
            _edges ??= [];
            if (cursor >= Math.Max(_left, _right))
            {
                _edges.Clear();
                _floatStart = _lineStart = 0;
            }
            if (left) _left = Math.Max(_left, bottom);
            else _right = Math.Max(_right, bottom);
            var edge = new Edge(left, x, top, bottom, shape?.Resolve(new Rect(left ? x - width : x, top, width, bottom - top)));
            // A row of equal-height tiles needs one edge rather than a scan of all tiles.
            if (shape == null && _edges.Count > 0 && _edges[^1] is var last && last.Shape == null &&
                last.Left == left && last.Top == top && last.Bottom == bottom)
                _edges[^1] = edge;
            else _edges.Add(edge);
        }

        internal Band Fit(ref float y, float required, ref int work, bool floating = false, float lineHeight = 0)
        {
            // If exclusion scanning exceeds its independent budget, continue with
            // the full formatting width. Text and floats remain placeable and the
            // ordinary flow budget is unaffected.
            if (work <= 0) return new(0, Width, float.PositiveInfinity);
            // The float cursor and normal cursor advance independently. A tile
            // wall can have thousands of completed bands before the first line.
            ref int first = ref (floating ? ref _floatStart : ref _lineStart);
            while (Active(y))
            {
                float left = 0, right = Width, next = float.PositiveInfinity;
                while (first < _edges!.Count && _edges[first].Bottom <= y + Y) first++;
                for (int i = first; i < _edges.Count; i++)
                {
                    if (--work < 0)
                    {
                        work = 0;
                        return new(0, Width, float.PositiveInfinity);
                    }
                    var edge = _edges[i];
                    if (edge.Bottom <= y + Y) continue;
                    if (edge.Top > y + Y) { next = Math.Min(next, edge.Top - Y); break; }
                    float boundary = edge.X;
                    if (!floating && lineHeight > 0 && edge.Shape is { } shape)
                    {
                        // Keep floats on their rectangular margin boxes. For text use
                        // the widest horizontal chord touched by this line's band.
                        var rect = shape.Rect;
                        if (rect.IsEmpty || y + Y >= rect.Bottom) continue;
                        if (y + Y + lineHeight <= rect.Top) { next = Math.Min(next, rect.Top - Y); continue; }
                        var radius = shape.TopLeft;
                        float delta = 0;
                        if (radius.Height > 0)
                        {
                            float d = Math.Max(rect.Top + radius.Height - y - Y - lineHeight, y + Y - rect.Bottom + radius.Height);
                            float ratio = Math.Clamp(d / radius.Height, 0, 1);
                            delta = radius.Width * (1 - MathF.Sqrt(1 - ratio * ratio));
                        }
                        boundary = edge.Left ? Math.Min(edge.X, rect.Right - delta) : Math.Max(edge.X, rect.Left + delta);
                        next = Math.Min(next, y + Math.Max(1, lineHeight));
                    }
                    if (edge.Left) left = Math.Max(left, boundary - X);
                    else right = Math.Min(right, boundary - X);
                    next = Math.Min(next, edge.Bottom - Y);
                }
                if (right - left >= required || (left == 0 && right == Width)) return new(left, right, next);
                y = next;
            }
            return new(0, Width, float.PositiveInfinity);
        }
    }

    private void InlineAroundFloats(int owner, int first, int end, FragmentFlow flow, Exclusions floats,
        ref float y, float height, bool columns, byte ownerText, float dx = 0, float dy = 0, float? contentWidth = null)
    {
        ref readonly var style = ref _boxes[owner].Style;
        bool plain = ownerText == 0 && _dom.FlatNext(first) == end && _dom.Tag(first) == "#text";
        string? text = plain ? _dom.TextContent(first) : null;
        if (text != null && OnlyCollapsible(text, style.WhiteSpace)) return;
        float width = contentWidth ?? floats.Width;
        float cursor = y + dy;
        int sourceStart = 0;
        do
        {
            var band = floats.Fit(ref cursor, Math.Min(width, .01f), ref _floatWork, lineHeight: style.LineHeight);
            float left = Math.Max(0, band.Left - dx);
            float available = Math.Max(0, Math.Min(width, band.Right - dx) - left);
            if (text == null)
            {
                var paragraph = BuildInline(owner, first, end, available, height, flow.Rows.Count, ownerText);
                if (paragraph == null) return;
                if (float.IsFinite(band.Next) && paragraph.Layout.LineCount > 0 && paragraph.Layout.GetLine(0).Width > available)
                {
                    cursor = band.Next;
                    continue;
                }
                flow.Add(new() { Node = first < 0 ? owner : first, Inline = paragraph, Height = paragraph.Height }, left, cursor - dy, 2);
                cursor += paragraph.Height;
                break;
            }
            // TextLayout shapes a constant-width run. Split only at an actual line
            // boundary when the next exclusion expires or a column can break.
            ChargeFlow(1 + text.Length / 16);
            _paragraphs++;
            // Fragments separated by float bands or columns continue the same paragraph.
            var layout = LayoutFragment(text, style, sourceStart, available);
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
                    if (stop > start) AddText(owner, first, flow, Shape(text[start..stop], style, available, sourceStart + start), left, dy, ref cursor, sourceStart + start, stop - start);
                }
            }
            else AddText(owner, first, flow, finish == text.Length ? layout : Shape(text[..finish], style, available, sourceStart), left, dy, ref cursor, sourceStart, finish);
            sourceStart += finish;
            if (finish == text.Length) break;
            text = text[finish..];
        } while (true);
        y = cursor - dy;
    }

    private TextLayout LayoutFragment(string text, in BoxStyle style, int start, float width) =>
        start == 0 || style.TextIndent == default ? LayoutText(text, style, width) :
            LayoutText(text, style with { TextIndent = default }, width);

    private TextLayout Shape(string text, in BoxStyle style, float width, int start)
    {
        _paragraphs++;
        return LayoutFragment(text, style, start, width);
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
