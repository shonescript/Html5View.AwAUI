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
        return AwAppBuilder.Create()
            .UsePlatformDetect()
            .UseGpuRenderer(!args.Contains("--software"))
            .UseDefaultTextEngine()
            .Run<DemoApplication>(args);
    }
}

internal sealed class DemoApplication : Application
{
    internal static bool Calibration { get; set; }
    internal static bool LegacyPage { get; set; }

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
            main.Closed += _ => page.Dispose();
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
