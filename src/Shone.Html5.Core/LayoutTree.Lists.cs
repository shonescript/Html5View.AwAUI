using System.Globalization;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Text;

namespace Shone.Html5;

internal enum MarkerType : byte { None, Disc, Circle, Square, Decimal, LowerAlpha, UpperAlpha, LowerRoman, UpperRoman, DisclosureOpen, DisclosureClosed }

internal sealed partial class LayoutTree
{
    // Compute ordinals while building the block index, but shape markers only when
    // their rows are exposed. Color is deliberately not part of the shaping key.
    private readonly record struct MarkerKey(MarkerType Type, int Value, float Size, float Height, int Weight,
        FontStyle Style, GenericFamily Family, FontFamilyList? List, float LetterSpacing, float WordSpacing,
        TextTransform Casing, string? Text = null);
    private readonly Dictionary<MarkerKey, TextLayout> _markerCache = [];
    private readonly Dictionary<int, (TextLayout Layout, Color? Ink)> _visibleMarkers = [];

    internal bool HitDisclosure(int id, Point local)
    {
        if (!_dom.HasDefaultSummary(id)) return false;
        ref readonly var s = ref _boxes[id].Style;
        float y = local.Y - Bounds(id).Top - s.PaddingTop;
        return y >= -s.LineHeight && y < 0;
    }

    private void PrepareDisclosure(int id, in BoxStyle style)
    {
        bool open = _dom.Attribute(id, "open") != null;
        var key = new MarkerKey(MarkerType.None, open ? 1 : 0, style.FontSize, style.LineHeight,
            style.FontWeight, style.FontStyle, style.Family, style.FontList, style.LetterSpacing, style.WordSpacing,
            style.Visual?.Casing ?? TextTransform.None);
        if (!_markerCache.TryGetValue(key, out var layout))
        {
            if (_markerCache.Count >= 512) _markerCache.Clear();
            layout = _text.CreateLayout(open ? "▼ Details" : "▶ Details", Formatting(style with { WhiteSpace = WhiteSpace.NoWrap, TextIndent = default }), 1_000_000);
            _markerCache.Add(key, layout);
            _paragraphs++;
        }
        _visibleMarkers[id] = (layout, null);
    }

    private void PaintDisclosure(DrawingContext dc, int id, Point at, in BoxStyle style)
    {
        if (!_visibleMarkers.TryGetValue(id, out var layout)) return;
        Flush(dc);
        _paintedBottom = float.PositiveInfinity;
        layout.Layout.Paint(dc, at, new Paint(style.Foreground));
    }

    private int FirstOrdinal(int list, bool reversed)
    {
        if (Integer(_dom.Attribute(list, "start")) is int start) return start;
        if (!reversed) return 1;
        int count = 0;
        for (int i = _dom.FlatFirst(list); i >= 0; i = _dom.FlatNext(i))
            if (_dom.Tag(i) == "li") count++;
        return count;
    }

    private static int? Integer(string? input)
    {
        var s = input.AsSpan().TrimStart(" \t\n\r\f");
        int count = !s.IsEmpty && s[0] is '+' or '-' ? 1 : 0;
        while (count < s.Length && char.IsAsciiDigit(s[count])) count++;
        return int.TryParse(s[..count], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int number) ? number : null;
    }

    internal static string MarkerLabel(MarkerType type, int number)
    {
        if (type == MarkerType.Disc) return "•";
        if (type == MarkerType.Circle) return "◦";
        if (type == MarkerType.Square) return "▪";
        if (type == MarkerType.None) return "";
        if (type == MarkerType.DisclosureOpen) return "▼";
        if (type == MarkerType.DisclosureClosed) return "▶";
        Span<char> buffer = stackalloc char[20];
        if (type is MarkerType.LowerAlpha or MarkerType.UpperAlpha && number > 0)
        {
            int pos = buffer.Length;
            buffer[--pos] = '.';
            while (number > 0)
            {
                --number;
                buffer[--pos] = (char)((type == MarkerType.UpperAlpha ? 'A' : 'a') + number % 26);
                number /= 26;
            }
            return new string(buffer[pos..]);
        }
        if (type is MarkerType.LowerRoman or MarkerType.UpperRoman && number is > 0 and <= 3999)
        {
            ReadOnlySpan<int> units = [1000, 900, 500, 400, 100, 90, 50, 40, 10, 9, 5, 4, 1];
            const string glyphs = "M CM D CD C XC L XL X IX V IV I";
            int pos = 0, index = 0;
            foreach (var range in glyphs.AsSpan().Split(' '))
            {
                int unit = units[index++];
                while (number >= unit)
                {
                    foreach (char c in glyphs.AsSpan(range)) buffer[pos++] = type == MarkerType.UpperRoman ? c : char.ToLowerInvariant(c);
                    number -= unit;
                }
            }
            buffer[pos++] = '.';
            return new string(buffer[..pos]);
        }
        return string.Create(CultureInfo.InvariantCulture, $"{number}.");
    }

    private void PrepareMarker(int id, in Box box)
    {
        var style = box.Style;
        string? text = null;
        Color? ink = null;
        var cascade = CascadeAt(id);
        if (cascade.HasPseudo(CssCascade.PseudoTarget.Marker))
        {
            var data = cascade.ResolvePseudo(id, CssCascade.PseudoTarget.Marker, style);
            if (data.Style.Invisible || data.Style.Display == BoxDisplay.None || data.ContentSet && string.IsNullOrEmpty(data.Content)) return;
            text = data.Content;
            style = data.Style with { Marker = style.Marker };
            if (data.ColorSet) ink = style.Foreground;
        }
        if (style.Marker == MarkerType.None && text == null) return;
        int number = style.Marker <= MarkerType.Square ? 0 : box.Ordinal;
        var key = new MarkerKey(style.Marker, number, style.FontSize, style.LineHeight,
            style.FontWeight, style.FontStyle, style.Family, style.FontList, style.LetterSpacing, style.WordSpacing,
            style.Visual?.Casing ?? TextTransform.None, text);
        if (!_markerCache.TryGetValue(key, out var layout))
        {
            if (_markerCache.Count >= 512) _markerCache.Clear();
            var format = Formatting(style with { WhiteSpace = WhiteSpace.NoWrap, TextIndent = default });
            layout = _text.CreateLayout(text ?? MarkerLabel(style.Marker, number), format, 1_000_000);
            _paragraphs++;
            _markerCache.Add(key, layout);
        }
        _visibleMarkers[id] = (layout, ink);
    }

    private void PaintMarker(DrawingContext dc, int id, Rect rect, in BoxStyle style)
    {
        if (!_visibleMarkers.TryGetValue(id, out var layout)) return;
        Flush(dc);
        _paintedBottom = float.PositiveInfinity;
        float left = _dom.IsPrimarySummary(id) ? rect.Left + style.PaddingLeft - style.FontSize * 1.25f :
            rect.Left - layout.Layout.Width - style.FontSize * .4f;
        layout.Layout.Paint(dc, new Point(left, rect.Top + style.PaddingTop), new Paint(layout.Ink ?? style.Foreground));
    }
}
