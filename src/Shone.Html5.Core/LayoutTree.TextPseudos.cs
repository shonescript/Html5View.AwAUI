using System.Globalization;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Text;
using Target = Shone.Html5.CssCascade.PseudoTarget;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    private DomRange? _textFragment;
    private List<(Rect Bounds, Color Ink, int Run)>? _highlightInk;
    private readonly record struct HighlightPaint(Color Background, Color? Ink, Color? Underline = null);

    internal int TextFragment(string fragment)
    {
        if (_textFragment != null) { _textFragment = null; _fullDamage = true; }
        int directive = fragment.IndexOf(":~:text=", StringComparison.Ordinal);
        if (directive < 0) return -1;
        var query = fragment.AsSpan(directive + 8);
        int and = query.IndexOf('&');
        if (and >= 0) query = query[..and];
        if (query.IsEmpty || query.Length > 4096) return -1;
        Ensure(true);
        var match = _dom.FindTextFragment(_documentRoot, query, HasBox);
        if (match == null) return -1;
        _textFragment = match;
        _fullDamage = true;
        return _dom.FlatParent(match.Start.Node);
    }

    private bool ShapeInitial(int owner, int node, string text, ParagraphBuilder builder, float shift,
        int run, out Paragraph.InitialSpan? span)
    {
        span = null;
        int first = text.Length - text.AsSpan().TrimStart().Length;
        if (first == text.Length) return false;
        var data = CascadeAt(owner).ResolvePseudo(owner, Target.FirstLetter, _boxes[node].Style);
        if (!data.Matched) return false;
        var style = data.Style;
        int end = first;
        // CSS includes leading and trailing punctuation along with the first
        // typographic unit. Keep combining marks and surrogate pairs together.
        while (end < text.Length && Punctuation(text, end)) end += StringInfo.GetNextTextElementLength(text.AsSpan(end));
        if (end < text.Length) end += StringInfo.GetNextTextElementLength(text.AsSpan(end));
        while (end < text.Length && Punctuation(text, end)) end += StringInfo.GetNextTextElementLength(text.AsSpan(end));
        if (first > 0) builder.AddText(text[..first]);
        int start = builder.Length;
        if (style.Visual is { InitialLetter: > 1 } initial)
        {
            float size = Math.Min(16_777_216, style.FontSize + (initial.InitialLetter - 1) * _boxes[owner].Style.LineHeight);
            style = style with { FontSize = size, LineHeight = size };
        }
        builder.PushStyle(Font(style, shift));
        builder.AddText(text[first..end]);
        builder.Pop();
        span = new(run, start, builder.Length, style.Foreground, style.Background);
        if (end < text.Length) builder.AddText(text[end..]);
        return true;

        static bool Punctuation(string value, int i) => CharUnicodeInfo.GetUnicodeCategory(value, i) is
            UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation or UnicodeCategory.InitialQuotePunctuation
            or UnicodeCategory.FinalQuotePunctuation or UnicodeCategory.OtherPunctuation;
    }

    private void PaintInitialBackground(DrawingContext dc, Paragraph paragraph, Point origin)
    {
        if (paragraph.Initial is not { } initial) return;
        _selection.Clear();
        paragraph.Layout.GetSelectionRects(new TextRange(initial.Start, initial.End), _selection);
        foreach (var rect in _selection)
            HighlightBox(dc, rect.Offset(origin.X, origin.Y), new(initial.Background, initial.Foreground), initial.Run);
    }

    private HighlightPaint HighlightStyle(int owner, Target target, string? name = null)
    {
        Color background = target switch
        {
            Target.Selection => SelectionColor,
            Target.TargetText => Color.FromRgb(255, 195, 110),
            Target.Highlight => Color.FromRgb(255, 235, 95),
            _ => default
        };
        Color? line = target == Target.SpellingError ? Color.FromRgb(219, 40, 40) :
            target == Target.GrammarError ? Color.FromRgb(40, 95, 209) : null;
        var cascade = CascadeAt(owner);
        bool named = name != null && cascade.HasPseudo(Target.Highlight, name);
        bool standard = target != Target.Highlight && cascade.HasPseudo(target);
        if (!named && !standard) return new(background, null, line);
        Color? ink = null;
        bool filled = false;
        // Each property inherits along the corresponding highlight tree.
        for (int id = owner, depth = 0; id > 0 && depth < 128 && (!filled || ink == null); id = _dom.FlatParent(id), depth++)
        {
            if (named) Merge(cascade.ResolvePseudo(id, Target.Highlight, _boxes[id].Style, name));
            if (standard) Merge(cascade.ResolvePseudo(id, target, _boxes[id].Style));
            if (!_dom.HasShadow) continue;
            if (CascadeAt(_dom.FlatParent(id)) != cascade) break;
        }
        return new(background, ink, line);

        void Merge(in CssCascade.PseudoData data)
        {
            if (data.ColorSet) ink ??= data.Style.Foreground;
            if (!filled && data.BackgroundSet) { background = data.Style.Background; filled = true; }
            if (line != null && data.Matched && data.Style.Decoration != 0) line = data.Style.DecorationColor;
        }
    }

    private void HighlightBox(DrawingContext dc, Rect rect, HighlightPaint paint, int run)
    {
        if (!paint.Background.IsTransparent) Fill(dc, rect, paint.Background);
        if (paint.Underline is { } line)
            Fill(dc, new Rect(rect.X, rect.Bottom - 1, rect.Width, 1), line);
        if (paint.Ink is { } ink && (_highlightInk?.Count ?? 0) < 512)
            (_highlightInk ??= []).Add((rect, ink, run));
    }

    private void PaintHighlightedText(DrawingContext dc, Paragraph paragraph, Point origin, Rect clip)
    {
        if (_highlightInk is not { Count: > 0 } ink || dc.Depth >= 62) return;
        foreach (var item in ink)
        {
            var bounds = item.Bounds.Intersect(clip);
            if (bounds.IsEmpty || _boxes[paragraph.TextIds[item.Run]].Style.Invisible) continue;
            dc.Save();
            dc.ClipRect(bounds, false);
            if (paragraph.TextIds.Length == 1) paragraph.Layout.Paint(dc, origin, new Paint(item.Ink));
            else paragraph.Layout.Paint(dc, origin, paragraph.Breaks, paragraph.Labels, item.Run, new Paint(item.Ink));
            dc.Restore();
        }
    }
}

internal sealed partial class DomTree
{
    internal DomRange? FindTextFragment(int root, ReadOnlySpan<char> query, Func<int, bool> visible)
    {
        int comma = query.IndexOf(',');
        var start = comma < 0 ? query : query[..comma];
        var end = comma < 0 ? default : query[(comma + 1)..];
        if (start.IsEmpty) return null;
        Boundary? first = null;
        int remaining = 4 * 1024 * 1024;
        for (int id = FirstChild(root); id >= 0; id = NextWithin(root, id))
        {
            if (Tag(id) != "#text" || !visible(id)) continue;
            var text = TextContent(id).AsSpan();
            if ((remaining -= text.Length) < 0) break;
            int offset = 0;
            if (first == null)
            {
                int i = text.IndexOf(start, StringComparison.OrdinalIgnoreCase);
                if (i < 0) continue;
                first = new(id, i);
                offset = i + start.Length;
                if (end.IsEmpty) return new() { Start = first.Value, End = new(id, offset) };
            }
            int last = text[offset..].IndexOf(end, StringComparison.OrdinalIgnoreCase);
            if (last >= 0) return new() { Start = first.Value, End = new(id, offset + last + end.Length) };
        }
        return null;
    }
}
