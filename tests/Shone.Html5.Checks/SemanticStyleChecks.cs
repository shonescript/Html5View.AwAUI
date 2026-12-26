using AwAUI;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static class SemanticStyleChecks
{
    internal static void Run()
    {
        DefaultsAndCascade();
        WhitespaceAndGeometry();
        InlinePaint();
        Console.WriteLine("Semantic style checks PASS: UA defaults, overrides, line boxes, inline paint and invalidation.");
    }

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Semantic CSS: " + message);
    }

    private static void DefaultsAndCascade()
    {
        var dom = DomTree.Parse("""
            <style>.plain {font: normal 12px/15px sans-serif; color:inherit; background:none; text-decoration:none}
            .plain {background-color:transparent; white-space:normal} h2.plain {margin:0} </style>
            <div style="font:20px/1.5 serif;color:red">
            <h1>A</h1><h2>B</h2><h3>C</h3><h4>D</h4><h5>E</h5><h6>F</h6>
            <em><strong><span>x</span></strong></em><i>I</i><small>X</small><mark>Y</mark>
            <del>X</del><s>X</s><u>X</u><ins>X</ins><code>X</code><pre>X</pre></div>
            """);
        var css = new CssCascade(dom);
        var parent = css.Compute(dom.Query("div"), new());
        BoxStyle Read(string tag) => css.Compute(dom.Query(tag), parent);
        float[] sizes = [40, 30, 23.4f, 20, 16.6f, 13.4f];
        for (int i = 0; i < sizes.Length; i++)
        {
            var heading = Read("h" + (i + 1));
            Require(heading.Display == BoxDisplay.Block && heading.Bold && Math.Abs(heading.FontSize - sizes[i]) < .001f &&
                heading.MarginTop > 0 && heading.MarginBottom == heading.MarginTop && heading.LineHeight == heading.FontSize * 1.5f,
                $"heading level {i + 1}");
        }
        var strong = css.Compute(dom.Query("strong"), Read("em"));
        var nested = css.Compute(dom.Query("span"), strong);
        var text = css.Compute(dom.FirstChild(dom.Query("span")), nested);
        Require(text.FontStyle == FontStyle.Italic && text.Bold && text.Foreground == Color.Parse("#f00") &&
            text.Family == GenericFamily.Serif && Read("i").FontStyle == FontStyle.Italic, "nested emphasis through a text node");
        Require(Read("small").FontSize < parent.FontSize && Read("small").LineHeight < parent.LineHeight, "relative smaller text");
        Require(Read("mark").Foreground == Color.Black && Read("mark").Background == Color.Parse("#ff0"), "mark colors");
        Require(Read("del").Decoration == TextDecorationLine.LineThrough && Read("s").Decoration == TextDecorationLine.LineThrough &&
            Read("u").Decoration == TextDecorationLine.Underline && Read("ins").Decoration == TextDecorationLine.Underline, "annotations");
        Require(Read("code").Family == GenericFamily.Monospace && Read("code").WhiteSpace == WhiteSpace.Normal &&
            Read("pre").Family == GenericFamily.Monospace && Read("pre").WhiteSpace == WhiteSpace.Pre, "code versus pre");
        foreach (var tag in new[] { "h2", "i", "strong", "small", "mark", "u", "del", "pre", "code" })
        {
            int id = dom.Query(tag);
            var before = Read(tag);
            dom.SetAttribute(id, "class", "plain");
            var plain = Read(tag);
            Require(!plain.Bold && plain.FontSize == 12 && plain.LineHeight == 15 && plain.FontStyle == FontStyle.Normal &&
                plain.Family == GenericFamily.SansSerif && plain.Foreground == parent.Foreground && plain.Background.IsTransparent &&
                plain.Decoration == 0 && plain.WhiteSpace == WhiteSpace.Normal && (tag != "h2" || plain.MarginTop == 0), "author reset: " + tag);
            dom.SetAttribute(id, "class", null);
            Require(Read(tag) == before, "UA restoration: " + tag);
        }
        dom.SetAttribute(dom.Query("em"), "style", "font:italic bold 16px/23px monospace;white-space:pre-wrap");
        var child = css.Compute(dom.Query("small"), Read("em"));
        Require(child.LineHeight == 23 && child.Bold && child.FontStyle == FontStyle.Italic && child.WhiteSpace == WhiteSpace.PreWrap &&
            child.Family == GenericFamily.Monospace, "absolute line-height inherited without scaling");
        dom.SetAttribute(dom.Query("u"), "style", "text-decoration-line:line-through underline; text-decoration:none underline");
        Require(Read("u").Decoration == (TextDecorationLine.LineThrough | TextDecorationLine.Underline), "ignore invalid decoration");
    }

    private static void WhitespaceAndGeometry()
    {
        using var page = HtmlDocument.Parse("""
            <style>body{margin:0;font:10px/14px sans-serif} pre{margin:0;width:20px}</style>
            <div id=a>   A  <!--x--><em>   B </em><span hidden>hidden</span>  <span id=c>C</span>  </div>
            <div id=empty> <span>  </span> </div>
            <div id=br> A <br><br>  <span id=last>B</span><br></div>
            <pre id=pre>  A   <span id=tail>B</span>
            C
            </pre><pre id=spaces>   </pre>
            <div id=toggle>A   <span id=b>B</span></div><div id=end>z</div>
            """);
        page.Layout(new TestTextEngine(), new Size(240, 250));
        Rect Box(string id) => page.GetBoundingClientRect(id);
        Require(Box("a").Height == 14 && Box("c").Left == 40 && Box("empty").Height == 0,
            $"cross-run collapse: a={Box("a")} c={Box("c")} empty={Box("empty")}");
        Require(Box("last").Left == 0 && Box("last").Top == Box("br").Top + 2 * 14 + (14 - 10) / 2 &&
            Box("last").Height == 10 && Box("br").Height == 42,
            $"consecutive and trailing br: {Box("br")}, {Box("last")}");
        Require(Box("tail").Left == 60 && Box("pre").Height == 28 && Box("spaces").Height == 14,
            $"pre width, spaces and terminal newline: {Box("tail")}, {Box("pre")}, {Box("spaces")}");
        Require(page.GetText("toggle") == "A   B" && Box("b").Left == 20, "whitespace collapse must not change DOM text");
        var before = page.Metrics;
        page.SetAttribute("toggle", "style", "white-space:pre");
        Require(Box("b").Left == 40 && page.Metrics.Paragraphs == before.Paragraphs + 1, "white-space invalidates just its paragraph");
        float oldY = Box("end").Top;
        page.SetText("b", "B\nC");
        Require(Box("end").Top == oldY + 14 && page.GetText("b") == "B\nC", "pre text mutation and following block");
        page.SetAttribute("toggle", "style", null);
        Require(Box("end").Top == oldY && Box("b").Left == 20, "removing pre restores collapse");
        var stable = page.Metrics;
        _ = Box("b");
        Require(stable == page.Metrics, "clean synchronous read caused work");
        page.SetAttribute("toggle", "style", "font-style:italic;font-family:monospace");
        var bounds = Box("b");
        Require(page.Metrics.Paragraphs == stable.Paragraphs + 1, "font change did not reshape the paragraph");
        page.RecalculateForComparison();
        Require(bounds == Box("b"), "incremental geometry differs from full calculation");
    }

    private static void InlinePaint()
    {
        using var page = HtmlDocument.Parse("""
            <style>body{margin:0;font:10px/20px sans-serif}div{width:40px}mark strong{color:transparent}</style>
            <div>A <mark id=m><strong>B B</strong></mark></div>
            <div><u id=u style="color:red"><span style="color:black;text-decoration:none">A A</span></u></div>
            <div><del id=d style="color:blue"><span style="color:black">A A</span></del></div>
            """);
        page.Layout(new TestTextEngine(), new Size(64, 96));
        using var backend = new SoftwareRenderBackend();
        using var target = backend.CreateOffscreenTarget(new PixelSize(64, 96), 1);
        byte[] Snapshot()
        {
            using var dc = new DrawingContext();
            page.Paint(dc, new Rect(0, 0, 64, 96));
            target.Render(dc.Finish(), new RenderOptions(Color.White));
            var pixels = new byte[64 * 96 * 4];
            target.ReadPixels(new PixelRect(0, 0, 64, 96), pixels, PixelFormat.Rgba8888);
            return pixels;
        }
        static bool Pixel(byte[] pixels, int x, int y, byte r, byte g, byte b)
        {
            int p = (y * 64 + x) * 4;
            return pixels[p] == r && pixels[p + 1] == g && pixels[p + 2] == b;
        }
        var image = Snapshot();
        // Sample the font box without the test font's solid glyphs hiding it.
        Require(Pixel(image, 24, 1, 255, 255, 255) && Pixel(image, 4, 21, 255, 255, 255) &&
            Pixel(image, 24, 6, 255, 255, 0) && Pixel(image, 4, 26, 255, 255, 0) &&
            Pixel(image, 24, 26, 255, 255, 255), "nested mark must cover only its line fragments");
        Require(Pixel(image, 15, 54, 255, 0, 0) && Pixel(image, 15, 70, 0, 0, 255), "decoration color and line placement");
        var before = page.Metrics;
        page.SetAttribute("u", "style", "text-decoration:none");
        page.SetAttribute("d", "style", "text-decoration-line:none");
        page.SetAttribute("m", "style", "background-color:lime");
        page.AdvanceFrame(1);
        var after = Snapshot();
        Require(before.Layouts == page.Metrics.Layouts && before.Paragraphs == page.Metrics.Paragraphs &&
            Pixel(after, 15, 54, 255, 255, 255) && Pixel(after, 15, 70, 255, 255, 255) &&
            Pixel(after, 24, 6, 0, 255, 0) && Pixel(after, 4, 26, 0, 255, 0) && Pixel(after, 24, 26, 255, 255, 255),
            "paint-only changes must not cause layout");
        page.RecalculateForComparison();
        Require(after.AsSpan().SequenceEqual(Snapshot()), "incremental and full pixels differ");
    }
}
