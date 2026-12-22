namespace Shone.Html5;

// Shared by layout and Web IDL. Zero rowspan means the rest of the current row group.
internal static class TableAttributes
{
    internal static int ColSpan(string? raw) => ReadSpan(raw, 1, 1000);
    internal static int RowSpan(string? raw) => ReadSpan(raw, 0, 65534);

    private static int ReadSpan(string? raw, int minimum, int maximum)
    {
        var text = raw.AsSpan().TrimStart(" \t\n\r\f");
        bool negative = !text.IsEmpty && text[0] == '-';
        if (negative || !text.IsEmpty && text[0] == '+') text = text[1..];
        if (text.IsEmpty || !char.IsAsciiDigit(text[0])) return 1;
        int value = 0;
        foreach (char c in text)
        {
            if (!char.IsAsciiDigit(c)) break;
            value = value * 10 + c - '0';
            if (negative && value != 0) return 1; // -0 still parses as zero.
            if (value >= maximum) return maximum;
        }
        return Math.Max(minimum, value);
    }
}
