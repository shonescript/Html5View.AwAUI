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
}
