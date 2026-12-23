using AwAUI;
using AwAUI.Desktop;
using AwAUI.Platform;
using AwAUI.UI;

namespace Shone.Html5;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        DemoApplication.Calibration = args.Contains("--g1");
        DemoApplication.LegacyPage = args.Contains("--g2");
        bool smoke = args is ["--smoke"];
        using var deadline = smoke ? new Timer(_ => Environment.Exit(2), null, TimeSpan.FromSeconds(25), Timeout.InfiniteTimeSpan) : null;
        var app = AwAppBuilder.Create()
            .UsePlatformDetect()
            .UseGpuRenderer(!args.Contains("--software"))
            .UseDefaultTextEngine();
        if (smoke) app.ConfigureHost(DemoApplication.ConfigureSmoke);
        int exitCode = app.Run<DemoApplication>(smoke ? [] : args);
        return smoke && !DemoApplication.SmokePassed ? 2 : exitCode;
    }
}

internal sealed class DemoApplication : Application
{
    internal static bool Calibration { get; set; }
    internal static bool LegacyPage { get; set; }
    private static HtmlDocument? _page;
    internal static bool SmokePassed { get; private set; }

    // Run the published executable itself, including platform, fonts, script and
    // window teardown. A closed or blank window must not count as a smoke pass.
    internal static void ConfigureSmoke(UIHost host, DesktopHostContext context)
    {
        var window = host.TopLevel ?? throw new InvalidOperationException("Missing demo window.");
        var dispatcher = host.Dispatcher ?? throw new InvalidOperationException("Missing dispatcher.");
        bool clicked = false;
        host.FrameCompleted += Completed;
        window.Closed += _ => host.FrameCompleted -= Completed;
        void Completed(UIHost current)
        {
            if (!current.LastFrame.Rendered || current.LastDamage is { IsEmpty: true }) return;
            current.FrameCompleted -= Completed;
            dispatcher.Post(() =>
            {
                if (window.IsClosed) return;
                if (_page is { } page && !clicked && page.GetText("count") == "00")
                {
                    var button = page.GetBoundingClientRect("change");
                    if (!button.IsEmpty && button.IsFinite)
                    {
                        clicked = true;
                        current.FrameCompleted += Completed;
                        page.Click(new Point(button.X + 8, button.Y + 8));
                        return;
                    }
                }
                SmokePassed = clicked && _page?.GetText("count") == "01" && _page.GetText("log").Contains("26 cm");
                window.Close();
            });
        }
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (Lifetime is not DesktopApplicationLifetime desktop)
            throw new PlatformNotSupportedException("The demo requires a desktop host.");

        if (!Calibration)
        {
            var page = HtmlDocument.ParseTrusted(LegacyPage ? DemoPage.Content : G3DemoPage.Content);
            var main = new Window(new WindowOptions
            {
                Title = LegacyPage ? "Shone.Html5View  /  G2 动态文档" : "山野手记  /  Shone.Html5View",
                Size = LegacyPage ? new Size(940, 640) : new Size(980, 720)
            }) { Content = new Html5View { Document = page } };
            _page = page;
            main.Closed += _ => { _page = null; page.Dispose(); };
            desktop.MainWindow = main;
            return;
        }

        int sequence = 0;
        var turn = TrustedJauntSession.CompileTrusted("Promise.resolve().then(() => writeProbe(readProbe() + 1))");
        var session = new TrustedJauntSession(() => sequence, value => sequence = value);
        void Advance()
        {
            if (!session.TryPost(session.Generation, turn))
                throw new InvalidOperationException("Calibration task rejected.");
            session.RunNext();
        }
        Advance();
        var window = new Window(new WindowOptions
        {
            Title = "Shone.Html5View  /  G1 绘制与任务验证",
            Size = new Size(940, 600)
        })
        {
            Content = new Html5View
            {
                AdvanceScene = Advance,
                RecordScene = (commands, size) => CalibrationScene.Draw(commands, size, sequence)
            }
        };
        window.Closed += _ => session.Dispose();
        desktop.MainWindow = window;
    }
}
