using AwAUI.Css.Media;
using AwAUI.Css.Values;
using AwAUI.UI;
using Shone.Html5;

namespace Shone;

public sealed partial class Html5View
{
    internal const string CanvasStyle = "background-color:var(--html5-canvas,Canvas);color:var(--html5-text,CanvasText);";
    private const string ScrollTrack = "var(--html5-scroll-track,light-dark(#00000014,#ffffff20))";
    private const string ScrollThumb = "var(--html5-scroll-thumb,light-dark(#505050a6,#d0d0d0a6))";
    private string? _themeStyle;
    private DocumentColors? _colors;

    /// <summary>AwAUI CSS declarations, for example "color-scheme:dark;--html5-canvas:#182334;--html5-text:#eef5ff;".</summary>
    public string? ThemeStyle
    {
        get => _themeStyle;
        set
        {
            if (_themeStyle == value) return;
            _themeStyle = value;
            if (IsMounted) Invalidate();
        }
    }

    // The host already observes platform changes. Read its resolved style before the
    // first script runs, and after layout even if a static page has no pending frame.
    private void SyncTheme(UIRoot root)
    {
        if (_page == null || root.Pipeline is not RenderPipeline pipeline ||
            _surface.Current?.ComputedStyle is not { } style) return;

        var environment = pipeline.StyleEngine.Environment;
        var media = environment.Media;
        bool dark = (style.ColorScheme & (CssColorScheme.Light | CssColorScheme.Dark)) switch
        {
            CssColorScheme.Dark => true,
            CssColorScheme.Light => false,
            _ => media.ColorScheme == MediaColorScheme.Dark
        };
        var text = style.Color.Value;
        var canvas = style.BackgroundColor.Resolve(text);
        var gray = CssSystemColors.Resolve(CssSystemColor.GrayText, dark, environment);
        var border = CssSystemColors.Resolve(CssSystemColor.ButtonBorder, dark, environment);
        var link = CssSystemColors.Resolve(CssSystemColor.LinkText, dark, environment);
        if (_colors == null || _colors.Dark != dark || _colors.Canvas != canvas || _colors.CanvasText != text ||
            _colors.GrayText != gray || _colors.ButtonBorder != border || _colors.LinkText != link)
            _colors = new(dark, canvas, text, gray, border, link);
        _page.ApplyHostPreferences(new(media.PrefersReducedMotion, media.ForcedColors, _colors));
    }
}
