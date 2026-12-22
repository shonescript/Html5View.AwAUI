using AwAUI;

namespace Shone.Html5;

// A discrete fixture, not a frame counter. A click runs one Jaunt turn, then requests one repaint.
internal static class CalibrationScene
{
    private static readonly Color[] Ink = [Color.Parse("#234450"), Color.Parse("#287C85"),
        Color.Parse("#32B9A8"), Color.Parse("#7BF6C3"), Color.Parse("#FFCA73")];

    internal static void Draw(Canvas2DCommandBuffer canvas, Size size, int sequence)
    {
        const int columns = 100, rows = 100;
        float width = size.Width, height = size.Height;
        canvas.SetFillCss("#0B1720");
        canvas.FillRect(0, 0, width, height);
        if (width < 260 || height < 160) return;
        float left = MathF.Min(44, width / 16);
        float span = width - left * 2;
        bool compact = width < 620 || height < 340;
        float top = compact ? 58 : 130;
        float bottom = height - (compact ? 44 : 92);
        Label("Shone.Html5View", left, compact ? 35 : 82, compact ? 20 : 32, "#ECF9FA");
        if (!compact)
        {
            Label("G1   /   NATIVE CANVAS", left, 39, 13, "#7BF6C3");
            Label("Jaunt.X    +    AwAUI", width - left - 166, 39, 16, "#AAC5CF");
            Label("100 × 100     /     10,000 个矩形", left, height - 48, 16, "#D1E6EB");
        }
        Label($"#{sequence:D4}", width - left - (compact ? 54 : 93), compact ? 35 : 82,
            compact ? 16 : 28, "#FFCA73");
        Label("点击画布，执行下一轮 Promise", compact ? left : width - left - 222,
            height - (compact ? 15 : 48), compact ? 13 : 16, "#7BF6C3");

        float dx = span / columns, dy = (bottom - top) / rows;
        // Non-overlapping cells have no order dependency. Emit a single contiguous run per color.
        Span<float> wave = stackalloc float[columns];
        for (int i = 0; i < columns; ++i)
            wave[i] = 50 + 23 * MathF.Sin(i * .09f + sequence * .53f) + 9 * MathF.Cos(i * .23f - sequence * .4f);
        for (int band = 0; band < Ink.Length; band++)
        {
            canvas.SetFillColor(Ink[band]);
            for (int y = 0; y < rows; ++y)
            for (int x = 0; x < columns; ++x)
            {
                float distance = Math.Abs(wave[x] - y);
                int tone = distance switch { < 1.2f => 4, < 5 => 3, < 12 => 2, < 23 => 1, _ => 0 };
                if (tone == band)
                    canvas.FillRect(left + dx * x, top + dy * y, dx * .82f, dy * .78f);
            }
        }

        void Label(string text, float x, float y, int px, string color)
        {
            canvas.SetFillCss(color);
            canvas.SetFont($"{px}px Microsoft YaHei UI");
            canvas.FillText(text, x, y);
        }
    }
}
