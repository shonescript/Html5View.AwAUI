using System.Globalization;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Text;

namespace Shone.Html5;

internal sealed partial class SvgImage
{
    // Keep HTML text in the page arena. Record it at its original position among SVG layers
    // using the same cascade and text engine, with a separate clip for the foreign viewport.
    private static DisplayList? ForeignContent(DomTree dom, CssCascade css, TextEngine text, int root, Rect viewBox)
    {
        float Length(string name, float reference)
        {
            var value = (dom.Attribute(root, name) ?? "").AsSpan().Trim();
            bool percent = value.EndsWith("%");
            if (percent) value = value[..^1];
            else if (value.EndsWith("px")) value = value[..^2];
            if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float length)) return 0;
            if (percent) length *= reference / 100;
            return float.IsFinite(length) ? Math.Clamp(length, -1_000_000, 1_000_000) : 0;
        }

        var style = css.Compute(root, new BoxStyle());
        var bounds = new Rect(Length("x", viewBox.Width), Length("y", viewBox.Height),
            style.Width ?? Length("width", viewBox.Width), style.Height ?? Length("height", viewBox.Height));
        if (style.Display == BoxDisplay.None || style.Invisible || bounds.IsEmpty) return null;
        using var dc = new DrawingContext();
        dc.ClipRect(bounds);
        if (!style.Background.IsTransparent) dc.FillRect(bounds, style.Background);
        float y = bounds.Y;
        int budget = 512;
        for (int child = dom.FirstChild(root); child >= 0 && y < bounds.Bottom && budget > 0; child = dom.NextSibling(child))
        {
            var block = css.Compute(child, style);
            if (Hidden(child, block)) continue;
            if (dom.Tag(child) == "#text" && string.IsNullOrWhiteSpace(dom.TextContent(child))) continue;
            var builder = text.CreateParagraphBuilder(new ParagraphStyle
            {
                TextStyle = Font(block), TextAlign = block.Align, WhiteSpace = block.WhiteSpace,
                LineHeight = LineHeight.Pixels(block.LineHeight), MaxLines = 512
            });
            Append(child, block, 0);
            var layout = builder.Build();
            float left = bounds.X + block.MarginLeft, top = y + block.MarginTop;
            float width = block.Width ?? Math.Max(0, bounds.Width - block.MarginLeft - block.MarginRight);
            layout.Layout(Math.Max(1, width - block.PaddingLeft - block.PaddingRight));
            float height = block.Height ?? layout.Height + block.PaddingTop + block.PaddingBottom;
            if (!block.Background.IsTransparent) dc.FillRect(new Rect(left, top, width, height), block.Background);
            layout.Paint(dc, new Point(left + block.PaddingLeft, top + block.PaddingTop));
            y = top + height + block.MarginBottom;

            void Append(int node, BoxStyle inherited, int depth)
            {
                if (--budget < 0 || depth > 32) return;
                if (dom.Tag(node) == "#text") { builder.AddText(dom.TextContent(node)); return; }
                if (dom.Tag(node) == "br") { builder.AddText("\n"); return; }
                for (int i = dom.FirstChild(node); i >= 0 && budget > 0; i = dom.NextSibling(i))
                {
                    var item = css.Compute(i, inherited);
                    if (Hidden(i, item)) { budget--; continue; }
                    builder.PushStyle(Font(item));
                    Append(i, item, depth + 1);
                    builder.Pop();
                }
            }
        }
        return dc.Finish();

        bool Hidden(int node, BoxStyle item) => item.Invisible || item.Display == BoxDisplay.None ||
            dom.Tag(node) is "script" or "style" or "template" or "iframe" or "object" or "embed" or "svg";
        static TextStyle Font(BoxStyle item) => new()
        {
            FontSize = item.FontSize, FontWeight = new FontWeight(Math.Clamp(item.FontWeight, 1, 1000)), FontStyle = item.FontStyle,
            FontFamilies = item.FontList?.Names ?? [], LetterSpacing = item.LetterSpacing, WordSpacing = item.WordSpacing,
            Foreground = new SolidColorBrush(item.Foreground)
        };
    }
}
