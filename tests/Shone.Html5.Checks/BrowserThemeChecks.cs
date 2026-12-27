using AwAUI;
using AwAUI.Headless;
using AwAUI.Imaging;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.Text.Testing;
using AwAUI.Themes.Fluent;
using AwAUI.UI;

namespace Shone.Html5;

internal static partial class BrowserShellChecks
{
    internal static void ThemeChecks()
    {
        var platform = new HeadlessPlatform();
        using var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Size = new Size(1100, 720) });
        using var renderer = new SoftwareRenderBackend();
        var fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        TextEngine text = Directory.Exists(fonts)
            ? new DefaultTextEngine(new FontCollection { SystemFonts = new DirectorySystemFontProvider([fonts]) },
                BasicTextShaper.Instance, ["Segoe UI", "Microsoft YaHei", "sans-serif"])
            : new TestTextEngine();
        using var host = new UIHost(window, renderer, text, platform.Dispatcher, platform.HeadlessSettings);
        using var handler = new FixtureHandler();
        var browser = new DemoBrowser(new HttpClient(handler));
        window.Show();
        host.Mount(browser);
        var output = Directory.CreateDirectory(Path.Combine("artifacts", "browser-shell"));
        void Render()
        {
            for (int i = 0; i < 4; i++) platform.RunFrame();
        }
        Element Element(string id) => Find(host.Root.RootElement, id) ?? throw new InvalidOperationException("Missing " + id);
        void Click(string id)
        {
            host.Root.Input.DispatchClick(Element(id));
            Render();
        }
        BoxStyle Style(string selector)
        {
            var page = browser.Document!;
            int id = page.Dom.Query(selector);
            Check(id > 0, selector);
            return page.Tree.ContainerStyleAt(id);
        }
        Color CanvasPixel()
        {
            var bounds = Element("html5-viewport").GetBoundingClientRect();
            return window.Framebuffer!.GetPixel((int)bounds.X + 2, (int)bounds.Y + 2);
        }

        Render();
        foreach (string id in new[] { "demo-page2", "docnode-page" })
        {
            Click(id);
            var page = browser.Document!;
            foreach (bool dark in new[] { false, true })
            {
                platform.AppearancePreference.PrefersDark = dark;
                Render();
                Check(browser.Document == page && page.Tree.Media.Dark == dark, id + " live theme switch");
                var body = Style("body");
                Check(body.Background == CanvasPixel() && (body.Background.R < .5) == dark, id + " painted canvas");
                Contrast(Style("h1").Foreground, body.Background, id + " heading");
                Contrast(Style("p").Foreground, body.Background, id + " paragraph");
                if (id == "demo-page2")
                {
                    Contrast(Style(".hint").Foreground, body.Background, "GrayText");
                    Contrast(Style("pre").Foreground, Style("pre").Background, "light-dark");
                    Check(Style(".panel").Flow?.Edges?.Ink == page.Tree.Media.Colors!.ButtonBorder, "ButtonBorder");
                    Check(Style(".sample").Foreground == Color.Parse("#174570") &&
                        Style(".sample").Background == Color.Parse("#e0efff"), "explicit author colors");
                }
                var shell = Element("browser-shell").ComputedStyle!;
                Contrast(Element("browser-status").ComputedStyle!.Color.Value, shell.BackgroundColor.Value, "status");
                foreach (string control in new[] { "browser-back", "address-bar", id })
                {
                    var style = Element(control).ComputedStyle!;
                    Contrast(style.Color.Value, style.BackgroundColor.Value, control);
                    Check((style.BackgroundColor.Value.R < .5) == dark, control + " background");
                }
                PngCodec.Save(window.Framebuffer!, Path.Combine(output.FullName, $"{id}-{(dark ? "dark" : "light")}.png"));
            }
        }

        var current = browser.Document;
        host.UseFluentTheme();
        browser.ThemeStyle = "color-scheme:light;";
        Render();
        Check(Element("browser-shell").ComputedStyle!.BackgroundColor.Value.R > .5 &&
            Element("browser-back").ComputedStyle!.BackgroundColor.Value.R > .5 && CanvasPixel().R > .5,
            "local light scheme with dark Fluent host");
        browser.ThemeStyle = "color-scheme:light;--html5-canvas:#fff4dd;--html5-text:#382509;" +
            "--html5-chrome:#d8e6ff;--html5-control:#e1eeff;--html5-field:#fafcff;--html5-surface:#fff0e8;";
        Render();
        Check(current == browser.Document && !current!.Tree.Media.Dark && CanvasPixel() == Color.Parse("#fff4dd") &&
            Style("h1").Foreground == Color.Parse("#382509"), "override scheme and document colors without reload");
        Click("common-sites");
        Check(Element("browser-shell").ComputedStyle!.BackgroundColor.Value == Color.Parse("#d8e6ff") &&
            Element("address-bar").ComputedStyle!.BackgroundColor.Value == Color.Parse("#fafcff") &&
            Element("browser-sites-menu").ComputedStyle!.BackgroundColor.Value == Color.Parse("#fff0e8") &&
            Element("browser-site-0").ComputedStyle!.BackgroundColor.Value == Color.Parse("#e1eeff"), "menu and toolbar overrides");
        Click("common-sites");
        browser.ThemeStyle = "color-scheme:light;--html5-canvas:#eefaff;--html5-text:#152436;";
        Render();
        Check(CanvasPixel() == Color.Parse("#eefaff") && Style("h1").Foreground == Color.Parse("#152436"), "palette-only change");
        browser.ThemeStyle = null;
        Render();
        Check(current == browser.Document && current!.Tree.Media.Dark && CanvasPixel().R < .5, "return to host colors");
        platform.HeadlessSettings.SetHighContrast(true);
        Render();
        Check(current!.Tree.Media.ForcedColors && CanvasPixel() == Color.Black, "high contrast canvas");
        Contrast(Style("p").Foreground, CanvasPixel(), "high contrast text");
        platform.AppearancePreference.PrefersDark = false;
        Render();
        Check(CanvasPixel() == Color.White, "light high contrast canvas");
        Contrast(Style("p").Foreground, CanvasPixel(), "light high contrast text");
        Contrast(Element("browser-status").ComputedStyle!.Color.Value,
            Element("browser-shell").ComputedStyle!.BackgroundColor.Value, "light high contrast status");
        platform.HeadlessSettings.SetHighContrast(false);
        platform.AppearancePreference.PrefersDark = true;
        browser.LoadUntrustedHtml("<body style='background:white'><p>plain</p><a href='#'>link</a></body>");
        Render();
        Contrast(Style("p").Foreground, CanvasPixel(), "legacy white background");
        Contrast(Style("a").Foreground, CanvasPixel(), "legacy link");
        browser.LoadHtml("<body style='background:white;color:inherit'><p>inherited</p></body>");
        Render();
        Contrast(Style("p").Foreground, CanvasPixel(), "inherited default text on white");
        browser.LoadHtml("<html style='color:navy'><body style='background:white;color:inherit'><p>navy</p></body></html>");
        Render();
        Check(Style("p").Foreground == Color.Parse("#000080"), "explicit inherited text on white");
        browser.LoadHtml("<body style='color:#1c2938'><p>plain</p></body>");
        Render();
        Contrast(Style("p").Foreground, CanvasPixel(), "legacy dark text");
        browser.LoadHtml("<html style='color-scheme:only light'><p>light</p></html>");
        Render();
        Check(CanvasPixel() == Color.White && Style("p").Foreground == Color.Black, "author forces light canvas");
        host.Root.Unmount();

        var view = new Html5View { Html = """
            <p id=mode></p><div style="color:color-mix(in srgb, CanvasText 80%, Canvas)">mixed</div><script>
            const m=matchMedia('(prefers-color-scheme: dark)'), out=document.getElementById('mode');
            out.textContent=m.matches?'D':'L'; m.onchange=e=>out.textContent+=e.matches?'D':'L';
            </script><a href='#mode'>link</a>
            """ };
        host.Mount(view);
        Render();
        var document = view.CurrentDocument!;
        Check(document.GetText("mode") == "D", "first script sees host theme");
        Contrast(document.Tree.ContainerStyleAt(document.Dom.Query("p")).Foreground, CanvasPixel(), "unstyled document");
        Contrast(document.Tree.ContainerStyleAt(document.Dom.Query("div")).Foreground, CanvasPixel(), "dark mixed system colors");
        platform.AppearancePreference.PrefersDark = false;
        Render();
        Check(document.GetText("mode") == "DL" && CanvasPixel().R > .5, "single media change");
        Contrast(document.Tree.ContainerStyleAt(document.Dom.Query("div")).Foreground, CanvasPixel(), "light mixed system colors");
        document.SetMediaPreferences(true, true, false);
        Render();
        Check(document.Tree.Media.ReducedMotion && document.GetText("mode") == "DLD" && CanvasPixel().R < .5, "explicit document preferences");
        Console.WriteLine("Browser themes PASS. Light, dark, custom, demo pages, menu, media events and author colors.");
    }

    private static void Contrast(Color text, Color background, string description)
    {
        static double Linear(double c) => c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4);
        static double Luminance(Color c) => .2126 * Linear(c.R) + .7152 * Linear(c.G) + .0722 * Linear(c.B);
        double a = Luminance(text), b = Luminance(background);
        Check(text.IsOpaque && background.IsOpaque && (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05) >= 4.5,
            $"{description} contrast {text} on {background}");
    }
}
