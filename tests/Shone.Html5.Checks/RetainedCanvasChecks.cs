using AwAUI;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static class RetainedCanvasChecks
{
    private const int Width = 40, Height = 24;
    private static readonly Rect Bounds = new(4, 2, 30, 20);

    internal static void Run()
    {
        using var backend = new SoftwareRenderBackend();
        using var target = backend.CreateOffscreenTarget(new PixelSize(Width, Height), 1);
        var changed = new List<int>();
        using var canvas = new RetainedCanvas(new TestTextEngine(), changed.Add);
        DisplayList Paint(int id = 1, Rect? bounds = null)
        {
            using var dc = new DrawingContext();
            dc.FillRect(new Rect(0, 0, Width, Height), Color.White);
            canvas.Paint(id, dc, bounds ?? Bounds);
            dc.FillRect(new Rect(0, 0, 1, 1), Color.Black); // no leaked clip or transform
            return dc.Finish();
        }

        byte[] Pixels(DisplayList list)
        {
            target.Render(list, new RenderOptions(Color.Transparent));
            byte[] data = new byte[Width * Height * 4];
            target.ReadPixels(new PixelRect(0, 0, Width, Height), data, PixelFormat.Rgba8888);
            Pixel(data, 0, 0, 0, 0, 0);
            return data;
        }

        var blank = Pixels(Paint());
        canvas.SetFill(1, "red");
        canvas.SetFill(1, "bad-color");
        canvas.FillRect(1, float.NaN, 0, 2, 2);
        canvas.FillRect(1, 0, 0, 0, 10);
        canvas.ClearRect(1, 300, 0, 3, 3);
        canvas.DrawImage(1, 7, 0, 0, 20, 20);
        canvas.Commit();
        Require(changed.Count == 0, "non-pixel changes scheduled a frame");
        canvas.FillRect(1, 150, 75, -250, -150);
        canvas.SetFill(1, "#ff0000");
        canvas.FillRect(1, 150, 0, 500, 75);
        Require(changed.SequenceEqual([1]) && Pixels(Paint()).AsSpan().SequenceEqual(blank), "dirty coalescing / premature paint");
        canvas.Commit();
        var first = Paint();
        var batch = first.Resources.OfType<DisplayList>().Single();
        var reader = batch.GetReader();
        Require(reader.MoveNext() && reader.Op == DrawOp.FillRects && reader.GetRects().Length == 2 && !reader.MoveNext(), "adjacent equal fills did not batch");
        var top = Pixels(first);
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                if (x == 0 && y == 0) continue;
                int g = x is >= 4 and < 34 && y is >= 2 and < 12 ? 0 : 255;
                Pixel(top, x, y, 255, g, g);
            }

        canvas.ClearRect(1, 100, 0, 50, 75);
        canvas.FillRect(1, 0, 75, 300, 75);
        canvas.FillRect(2, 0, 0, 300, 150);
        canvas.Commit();
        canvas.Commit();
        var second = Paint();
        Require(changed.SequenceEqual([1, 1, 2]) && ReferenceEquals(batch, second.Resources.OfType<DisplayList>().First()), "unchanged segment not retained");
        var current = Pixels(second);
        Pixel(current, 7, 4, 255, 0, 0);
        Pixel(current, 16, 4, 255, 255, 255); // clear reveals page, not transparent framebuffer
        Pixel(current, 16, 16, 255, 0, 0);
        Pixel(Pixels(Paint(2)), 12, 9, 0, 0, 0);
        Pixel(Pixels(Paint(1, new Rect(0, 0, 12, 10))), 5, 2, 255, 255, 255);
        Require(Pixels(Paint()).AsSpan().SequenceEqual(current), "CSS scaling mutated content");

        canvas.FillRect(1, 0, 0, 300, 150);
        canvas.ClearRect(1, 310, 160, -320, -170);
        canvas.FillRect(1, 0, 0, 50, 150);
        Require(Pixels(Paint()).AsSpan().SequenceEqual(current), "full clear visible before Commit");
        canvas.Commit();
        var cleared = Paint();
        Require(cleared.Resources.OfType<DisplayList>().Count() == 1, "full clear did not retire history");
        Pixel(Pixels(cleared), 5, 4, 255, 0, 0);
        Pixel(Pixels(cleared), 10, 4, 255, 255, 255);
        canvas.Resize(1, 300, 150);
        canvas.FillRect(1, 100, 0, 100, 150);
        canvas.Commit();
        var reset = Pixels(Paint());
        Pixel(reset, 5, 4, 255, 255, 255);
        Pixel(reset, 18, 4, 0, 0, 0);
        canvas.Resize(1, 0, 0);
        canvas.FillRect(1, 0, 0, 20, 20);
        Require(Pixels(Paint()).AsSpan().SequenceEqual(reset), "uncommitted resize changed scale");
        canvas.Commit();
        Require(Pixels(Paint()).AsSpan().SequenceEqual(blank) && Pixels(first).AsSpan().SequenceEqual(top), "reset invalidated old frame snapshot");

        using var blue = new Bitmap(new PixelSize(2, 2));
        using var green = new Bitmap(new PixelSize(2, 2));
        blue.Clear(Color.FromRgb(0, 0, 255));
        green.Clear(Color.FromRgb(0, 255, 0));
        canvas.Resize(1, 30, 20);
        canvas.SetImage(7, blue);
        canvas.DrawImage(1, 7, 15, 20, -15, -20);
        canvas.SetImage(7, green);
        canvas.DrawImage(1, 7, 15, 0, 15, 20);
        canvas.RemoveImage(7);
        canvas.DrawImage(1, 7, 0, 0, 30, 20); // src changed; no new version available yet
        canvas.Commit();
        canvas.SetImage(7, blue);
        canvas.SetFill(1, "rgba(255,0,0,0.5)");
        canvas.FillRect(1, 0, 10, 30, 10);
        canvas.Commit();
        var images = Pixels(Paint());
        Pixel(images, 8, 5, 0, 0, 255);
        Pixel(images, 23, 5, 0, 255, 0);
        Pixel(images, 8, 15, 128, 0, 127, 1);
        Pixel(images, 23, 15, 128, 127, 0, 1);
        green.Clear(Color.Black);
        Reject(() => Paint(), "borrowed image version");
        canvas.ClearRect(1, 0, 0, 30, 20);
        canvas.Commit();
        canvas.DrawImage(1, 7, 0, 0, 30, 20);
        blue.Clear(Color.White);
        Reject(canvas.Commit, "borrowed image version");
        canvas.Resize(1, 30, 20);
        canvas.Commit();
        canvas.Dispose();
        Require(!blue.IsDisposed && !green.IsDisposed, "disposed a host-owned image");
        Reject(canvas.Commit, nameof(RetainedCanvas));
        CheckBudgets();
        Console.WriteLine("G2 retained canvas PASS: committed snapshots, state, scaling, clear isolation, image versions, budgets and pixels.");
    }

    private static void CheckBudgets()
    {
        using var canvas = new RetainedCanvas(new TestTextEngine(), _ => { });
        for (int n = 0; n < RetainedCanvas.MaxHistoryCommands / Canvas2DCommandBuffer.MaxCommands; n++)
        {
            for (int i = 1; i < Canvas2DCommandBuffer.MaxCommands; i++) canvas.FillRect(3, 0, 0, 1, 1);
            Reject(() => canvas.FillRect(3, 0, 0, 1, 1), "pending command budget");
            canvas.Commit();
        }
        Reject(() => canvas.FillRect(3, 0, 0, 1, 1), "history budget");
        canvas.ClearRect(3, 0, 0, 300, 150);
        for (int i = 0; i < RetainedCanvas.MaxSegments; i++)
        {
            canvas.FillRect(3, 0, 0, 1, 1);
            canvas.Commit();
        }
        Reject(() => canvas.ClearRect(3, 0, 0, 1, 1), "history budget");
        canvas.Resize(3, 300, 150);
        canvas.FillRect(3, 0, 0, 1, 1);
        canvas.Commit();
    }

    private static void Reject(Action operation, string reason)
    {
        try { operation(); }
        catch (InvalidOperationException e) when (e.Message.Contains(reason, StringComparison.Ordinal)) { return; }
        throw new InvalidOperationException($"Expected rejection: {reason}");
    }

    private static void Pixel(byte[] data, int x, int y, int r, int g, int b, int tolerance = 0)
    {
        int i = 4 * (x + Width * y);
        if (Math.Abs(data[i] - r) > tolerance || Math.Abs(data[i + 1] - g) > tolerance || Math.Abs(data[i + 2] - b) > tolerance || data[i + 3] != 255)
            throw new InvalidOperationException($"Canvas pixel ({x},{y}): expected {r},{g},{b},255 got {data[i]},{data[i + 1]},{data[i + 2]},{data[i + 3]}.");
    }

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException($"G2 retained canvas: {message}");
    }
}
