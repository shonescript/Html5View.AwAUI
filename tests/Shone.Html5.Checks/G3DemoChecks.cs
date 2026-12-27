using AwAUI;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;

namespace Shone.Html5;

internal static class G3DemoChecks
{
    internal static void Run()
    {
        BrowserShellChecks.ThemeChecks();
        var platform = new HeadlessPlatform();
        using var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Size = new Size(980,720) });
        using var renderer = new SoftwareRenderBackend();
        using var page = HtmlDocument.ParseTrusted(DemoPage1.Content);
        using var host = new UIHost(window,renderer,new TestTextEngine(),platform.Dispatcher);
        window.Show();
        host.Mount(new Html5View { Document=page });
        void Settle()
        {
            for (int i=0;i<8;i++) platform.RunFrame();
            if(page.NeedsFrame) throw new InvalidDataException("Demo did not settle");
        }
        Settle();
        var wide = page.GetBoundingClientRect("chart");
        var label = page.GetText("period");
        if (wide.Width < 500 || wide.Height < 100 || label.Length==0) throw new InvalidDataException("Demo first frame");
        page.Evaluate("""
            if (!el('stamp').naturalWidth || !el('sizeValue').textContent || !el('icon').getBoundingClientRect().width)
              throw Error('PNG, SVG or resize observer');
            if (!el('canvasCard').hasAttribute('data-visible')) throw Error('intersection observer');
            """);
        if (page.GetText("copy").Length < 12) throw new InvalidDataException("Missing field notes");
        page.Zoom = 1.6f;
        Settle();
        if(page.GetBoundingClientRect("chart").Width >= wide.Width || page.GetText("mode") != "窄屏") throw new InvalidDataException("Demo narrow breakpoint");
        if (!page.KeyDown("0", control: true) || page.Zoom != 1) throw new InvalidDataException("Zoom reset");
        Settle();
        var action=page.GetBoundingClientRect("change");
        page.Click(new Point(action.X+8,action.Y+8));
        Settle();
        if (page.GetText("period") == label || page.GetText("count") != "01" || page.GetText("log") != "已切换至 6 月 13 日　26 cm")
            throw new InvalidDataException("Demo click and mutation delivery");
        page.Evaluate("el('jump').click()");
        Settle();
        if(page.ScrollY<=0)throw new InvalidDataException("Demo anchor did not scroll");
        page.Evaluate("el('back').click(); const r=document.createRange();r.selectNodeContents(el('copy'));getSelection().addRange(r)");
        Settle();
        if(page.ScrollY!=0 || page.SelectedText.Length<12) throw new InvalidDataException("Demo selection or return");
        var metrics=page.Metrics;
        for(int i=0;i<120;i++)platform.RunFrame();
        if(metrics!=page.Metrics) throw new InvalidDataException("Demo idle churn");
        Console.WriteLine("G3 demo PASS: offline assets, chart update, zoom, observers, anchor, selection, idle");
    }
}
