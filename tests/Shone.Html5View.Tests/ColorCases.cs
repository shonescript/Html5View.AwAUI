using AwAUI;

namespace Shone.Html5;

internal static partial class Program
{
    private static void ColorCases()
    {
        Case("H-0277[1]", () => ColorValue("oklab(50% 0 0 / 60%)", 99, 99, 99, 153));
        Case("H-0277[2]", () => ColorValue("OKLCH(86.644% .29483 142.495deg / .4)", 0, 255, 0, 102));
        Case("H-0277[3]", () => ColorValue("color-mix(in oklab, blue, red)", 140, 83, 162, 255));
        Case("H-0277[4]", () => ColorValue("color-mix(in srgb, lime, blue)", 0, 128, 128, 255));
        Case("H-0277[5]", () => ColorValue("color-mix(in srgb-linear, black, yellow)", 188, 188, 0, 255));
        Case("H-0277[6]", () => ColorValue("color-mix(in srgb, lime 10%, blue 30%)", 0, 64, 191, 102));
        Case("H-0277[7]", () => ColorValue("color-mix(in srgb, red 80%, lime 40%)", 170, 85, 0, 255));
        Case("H-0277[8]", () => ColorValue("color-mix(in oklab, transparent, oklch(100% 0 10) 40%)", 255, 255, 255, 102));
        Case("H-0277[9]", () => ColorValue("color-mix(in srgb, black, color-mix(in srgb, #ff0, rgb(0,0,255)))", 64, 64, 64, 255));
        Case("H-0278[1]", () => RejectColor("oklab(34%, .1, .2)"));
        Case("H-0278[2]", () => RejectColor("oklch(.8 .03 1em)"));
        Case("H-0278[3]", () => RejectColor("oklab(.6 .1 .2"));
        Case("H-0278[4]", () => RejectColor("color-mix(in srgb, lime, oklch(1 0 0)"));
        Case("H-0278[5]", () => RejectColor("color-mix(in fake, lime, red)"));
        Case("H-0278[6]", () => RejectColor("color-mix(in srgb, black 0%, lime 0%)"));
        Case("H-0278[7]", () => RejectColor("color-mix(in srgb-linear, yellow, red -2%)"));
        Case("H-0278[8]", () => RejectColor("color-mix(in oklab, teal, no-such-ink)"));
        Case("H-0279", EffectsUseFinalColor);
        Case("H-0280[1]", SupportsMatchesCascade);
        Case("H-0280[2]", SupportsMatchesCascade);
    }

    private static void ColorValue(string token, int r, int g, int b, int a)
    {
        using var page = HtmlDocument.Parse($"<style>@supports(color:{token}){{#x{{width:19px}}}}</style><div id=x style='color:{token}'></div>");
        var value = Style(page, "x");
        static int Byte(float channel) => (int)MathF.Round(channel * 255);
        var c = value.Foreground;
        Require(value.Width == 19 && (Byte(c.R), Byte(c.G), Byte(c.B), Byte(c.A)) == (r, g, b, a), $"{token} produced {c}");
        page.SetAttribute("x", "style", "color:black");
        Require(Style(page, "x").Foreground == Color.Black, "stale color");
    }

    private static void RejectColor(string token)
    {
        using var page = HtmlDocument.Parse($"<style>@supports(background-color:{token}){{#x{{width:27px}}}}</style><div id=x style='background-color:lime;background-color:{token}'></div>");
        Require(Style(page, "x") is { Width:null } style && style.Background == Color.Parse("#00ff00"), $"accepted {token}");
        page.SetAttribute("x", "style", "background-color:oklab(100% 0 0)");
        Require(Style(page, "x").Background.R > .99f, "valid replacement failed");
    }

    private static void EffectsUseFinalColor()
    {
        using var page = HtmlDocument.Parse("""
            <div id=x style="color:rgb(12 34 56);border:2px solid currentColor;
                text-decoration:underline; text-decoration-color:currentColor;
                outline:1px solid currentColor; box-shadow:0 0 1px currentColor">ink</div>
            """);
        var style = Style(page, "x");
        Require(style.Foreground == Color.Parse("#0c2238") &&
            style.DecorationColor == style.Foreground && style.OutlineColor == style.Foreground,
            $"effects did not use final text color {style.Foreground}/{style.DecorationColor}/{style.OutlineColor}");
        page.SetAttribute("x", "style", "color:rgb(90 80 70);border:2px solid currentColor;text-decoration:underline;outline:1px solid currentColor");
        var updated = Style(page, "x");
        Require(updated.DecorationColor == updated.Foreground && updated.OutlineColor == updated.Foreground &&
            updated.Foreground != style.Foreground, "color mutation left dependent effects stale");
    }

    private static void SupportsMatchesCascade()
    {
        using var page = HtmlDocument.Parse("""
            <style>
              @supports (color: oklab(50% 0 0)) { #x { color: oklab(50% 0 0); width:19px } }
              @supports (color: color-mix(in srgb, red, blue)) { #y { color: color-mix(in srgb, red, blue); width:23px } }
            </style>
            <div id=x></div><div id=y></div>
            """);
        var x = Style(page, "x");
        var y = Style(page, "y");
        Require(x.Width == 19 && y.Width == 23 && x.Foreground != Color.Black && y.Foreground != Color.Black,
            $"supports and cascade disagree {x.Width}/{x.Foreground} {y.Width}/{y.Foreground}");
        page.SetAttribute("x", "style", "color:invalid;width:31px");
        var invalid = Style(page, "x");
        Require(invalid.Width == 31 && invalid.Foreground != Color.Black,
            "invalid inline color displaced the valid cascaded declaration");
    }
}
