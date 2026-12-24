namespace Shone.Html5;

internal static class DataUrl
{
    // Decode percent escapes before applying Infra's forgiving-base64 rules.
    // Validate the exact decoded size before allocating the output.
    internal static bool TryBase64(ReadOnlySpan<char> input, int limit, out byte[] bytes)
    {
        bytes = [];
        if (limit < 0) return false;
        int symbols = 0, padding = 0;
        for (int i = 0; i < input.Length; i++)
        {
            int value = Symbol(input, ref i);
            if (value == -2) continue;
            if (value == -3)
            {
                if (++padding > 2) return false;
                continue;
            }
            if (value < 0 || padding != 0) return false;
            symbols++;
        }
        if (symbols % 4 == 1 || padding != 0 && (symbols + padding) % 4 != 0) return false;
        int length = (int)((long)symbols * 3 / 4);
        if (length > limit) return false;
        bytes = new byte[length];
        int bits = 0, offset = 0, accumulator = 0;
        for (int i = 0; i < input.Length; i++)
        {
            int value = Symbol(input, ref i);
            if (value < 0) continue;
            accumulator = (accumulator << 6) | value;
            bits += 6;
            if (bits < 8) continue;
            bits -= 8;
            bytes[offset++] = (byte)(accumulator >> bits);
        }
        return true;
    }

    private static int Symbol(ReadOnlySpan<char> text, ref int index)
    {
        char c = text[index];
        if (c == '%')
        {
            if (text.Length - index < 3 || !Uri.IsHexDigit(text[index+1]) || !Uri.IsHexDigit(text[index+2])) return -1;
            c = (char)(Uri.FromHex(text[index+1]) * 16 + Uri.FromHex(text[index+2]));
            index += 2;
        }
        return c switch
        {
            >= 'A' and <= 'Z' => c - 'A',
            >= 'a' and <= 'z' => c - 'a' + 26,
            >= '0' and <= '9' => c - '0' + 52,
            '+' => 62, '/' => 63, '=' => -3,
            ' ' or '\n' or '\r' or '\t' or '\f' => -2,
            _ => -1
        };
    }
}
