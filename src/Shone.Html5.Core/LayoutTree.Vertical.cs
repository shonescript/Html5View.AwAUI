using System.Numerics;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Text;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    // Use the original paragraph for segmentation and source offsets. A column
    // stores only grapheme placements and references to its shaped glyphs.
    private void ArrangeText(Paragraph paragraph, in BoxStyle root, float width, float height)
    {
        if (root.Visual is not { } visual || paragraph.Layout.LineCount == 0 || paragraph.Objects.Length > 0 ||
            paragraph.InlinePseudos != null) return;
        var layout = paragraph.Layout;
        if (!visual.Vertical)
        {
            if (!visual.TrimTop && !visual.TrimBottom) return;
            var font = Font(root);
            var names = font.FontFamilies.Count == 0 ? _text.DefaultFontFamilies : font.FontFamilies;
            var metrics = _text.Fonts.Match(new FontQuery(names, font.FontWeight, font.FontStyle))?.Metrics ?? default;
            float scale = metrics.GetScale(font.FontSize);
            float ascent = scale > 0 ? metrics.Ascender * scale : .8f * font.FontSize;
            float descent = scale > 0 ? -metrics.Descender * scale : .2f * font.FontSize;
            if (visual.TrimTop) paragraph.TrimTop = Math.Max(0, layout.GetLine(0).Baseline - ascent);
            if (visual.TrimBottom) paragraph.TrimBottom = Math.Max(0, layout.Height - layout.GetLine(layout.LineCount - 1).Baseline - descent);
            paragraph.InkOverflow = Math.Max(paragraph.InkOverflow, Math.Max(paragraph.TrimTop, paragraph.TrimBottom));
            if (paragraph.TrimTop > 0)
            {
                foreach (int id in paragraph.TextIds)
                    if (_dom.Tag(id) == "#text") _boxes[id].Local = _boxes[id].Local.Offset(0, -paragraph.TrimTop);
                HashSet<int>? shifted = null;
                foreach (ref readonly var part in paragraph.Fragments.AsSpan())
                    if ((shifted ??= []).Add(part.Node))
                        _boxes[part.Node].Local = _boxes[part.Node].Local.Offset(0, -paragraph.TrimTop);
            }
            return;
        }

        string source = layout.Text;
        if (source.Length is 0 or > 4096 || paragraph.TextIds.Length == 0 || paragraph.Generated != null) return;
        float step = Math.Max(1, root.LineHeight);
        float extent = root.Height.HasValue && height > 0 ? height : root.MaxHeightSize.Resolve(height) ?? float.PositiveInfinity;
        float x = visual.RightToLeft ? Math.Max(0, width - step) : 0;
        float y = 0, bottom = 0;
        int line = 1, run = 0;
        bool collapse = root.WhiteSpace is WhiteSpace.Normal or WhiteSpace.NoWrap or WhiteSpace.PreLine;
        bool wrap = root.WhiteSpace is not (WhiteSpace.NoWrap or WhiteSpace.Pre);
        bool space = true;
        List<Paragraph.VerticalCell> cells = [];
        Dictionary<(int Run, string Text), TextLayout> cache = [];
        var bounds = new Rect[paragraph.TextIds.Length];
        for (int i = 0; i < source.Length;)
        {
            int start = i;
            i = Math.Max(i + 1, layout.GetGraphemeAt(i).End);
            if (paragraph.Runs is { } runs)
                while (run + 1 < runs.Length && start >= runs[run].End) run++;
            string text = source[start..i];
            bool lineBreak = text is "\u2028" || (text is "\n" or "\r" or "\r\n" && root.WhiteSpace is not (WhiteSpace.Normal or WhiteSpace.NoWrap));
            if (!lineBreak && collapse && text is " " or "\n" or "\r" or "\r\n" or "\t")
            {
                if (space) continue;
                space = true;
                text = " ";
            }
            else space = lineBreak;
            ref readonly var style = ref _boxes[paragraph.TextIds[run]].Style;
            var orientation = style.Visual?.Get("text-orientation");
            bool sideways = orientation == "sideways" || orientation != "upright" && text[0] < 0x2e80;
            if (!cache.TryGetValue((run, text), out var glyph))
            {
                if (cache.Count >= 512) return;
                glyph = _text.CreateLayout(text, new ParagraphStyle { TextStyle = Font(style), WhiteSpace = WhiteSpace.Pre }, 1_000_000);
                cache[(run, text)] = glyph;
            }
            float advance = sideways ? Math.Max(1, glyph.Width) : Math.Max(1, style.FontSize + style.LetterSpacing);
            if (lineBreak || wrap && y > 0 && y + advance > extent)
            {
                if (visual.MaxLines > 0 && ++line > visual.MaxLines) break;
                x += visual.RightToLeft ? -step : step;
                y = 0;
                if (lineBreak) continue;
            }
            var box = new Rect(x, y, step, advance);
            cells.Add(new(start, i, box, glyph, sideways, run));
            bounds[run] = bounds[run].Union(box);
            y += advance;
            bottom = Math.Max(bottom, y);
        }
        paragraph.Columns = cells.ToArray();
        paragraph.ColumnHeight = bottom;
        for (int i = 0; i < bounds.Length; i++)
            _boxes[paragraph.TextIds[i]].Local = bounds[i];
        if (paragraph.Fragments.Length == 0) return;
        Dictionary<int, Rect> parents = [];
        for (int i = 0; i < bounds.Length; i++)
        {
            int node = paragraph.TextIds[i];
            for (int depth = 0; depth < 64; depth++)
            {
                node = _dom.FlatParent(node);
                if (node <= 0 || _boxes[node].Style.Display >= BoxDisplay.Block) break;
                parents[node] = parents.GetValueOrDefault(node).Union(bounds[i]);
            }
        }
        foreach (ref var part in paragraph.Fragments.AsSpan())
            if (parents.TryGetValue(part.Node, out var area))
            {
                _boxes[part.Node].Local = area;
                part = part with { Bounds = area };
            }
    }

    private void PaintColumns(DrawingContext dc, Paragraph paragraph, float x, float y, Rect clip)
    {
        if (_dom.Selected is { Collapsed: false } range) Highlight(dc, paragraph, x, y, range);
        Flush(dc);
        _paintedBottom = float.PositiveInfinity;
        foreach (ref readonly var cell in paragraph.Columns.AsSpan())
        {
            var box = cell.Box.Offset(x, y);
            if (!clip.Intersects(box)) continue;
            ref readonly var style = ref _boxes[paragraph.TextIds[cell.Run]].Style;
            if (style.Invisible) continue;
            var ink = new Paint(style.Foreground);
            float cx = box.Left + box.Width * .5f, cy = box.Top + box.Height * .5f;
            if (cell.Sideways)
            {
                dc.Save();
                dc.Transform(Matrix3x2.CreateRotation(MathF.PI / 2, new Vector2(cx, cy)));
            }
            cell.Glyph.Paint(dc, new Point(cx - cell.Glyph.Width * .5f, cy - cell.Glyph.Height * .5f), ink);
            if (cell.Sideways) dc.Restore();
        }
    }
}
