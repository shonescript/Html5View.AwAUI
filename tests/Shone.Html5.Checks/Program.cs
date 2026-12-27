using System.Globalization;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;

namespace Shone.Html5;

internal static class Program
{
    private static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        if (Console.IsOutputRedirected) Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        try
        {
            if (args is ["--js-to-html"])
            {
                JsToHtmlChecks.Run();
                return 0;
            }
            if (args is ["--browser-shell"])
            {
                BrowserShellChecks.Run();
                return 0;
            }
            if (args is ["--audit", var output])
            {
                BuildAudit.Run(output);
                return 0;
            }
            if (args is ["--compare-g2", var directory])
            {
                G2Compare.Run(directory);
                return 0;
            }
            if (args is ["--g4-nesting"])
            {
                G4NestingChecks.Run();
                return 0;
            }
            if (args is ["--g5-unit"])
            {
                G5UnitChecks.Run();
                return 0;
            }
            if (args is ["--g4-runtime"])
            {
                G4RuntimeChecks.Run();
                return 0;
            }
            if (args is ["--g4-pseudo"])
            {
                G4PseudoChecks.Run();
                return 0;
            }
            if (args is ["--bench-nesting"])
            {
                G4NestingBench.Run();
                return 0;
            }
            if (args is ["--g4-flow"])
            {
                using var doc = HtmlDocument.ParseTrusted(G4FlowFixture.Html);
                doc.Layout(new TestTextEngine(), new Size(1280, 900));
                doc.AdvanceFrame(0);
                G4FlowChecks.Run(doc);
                return 0;
            }
            if (args is ["--g4-grid"])
            {
                GridStyleChecks.Run();
                GridPlacementChecks.Run();
                using var doc = HtmlDocument.ParseTrusted(G4GridFixture.Html);
                doc.Layout(new TestTextEngine(), new Size(1280, 900));
                doc.AdvanceFrame(0);
                if (doc.GetText("out") != "PASS") throw new InvalidDataException("G4 Grid: " + doc.GetText("out"));
                Console.WriteLine("G4 shared Grid placement and synchronous geometry PASS");
                GridLayoutChecks.Run(doc);
                return 0;
            }
            if (args is ["--g4"])
            {
                TableParsingChecks.Run();
                using var doc = HtmlDocument.ParseTrusted(G4Fixture.Html);
                doc.Layout(new TestTextEngine(), new Size(1280, 900));
                Require(doc.GetText("out") == "PASS", "G4 fixture: " + doc.GetText("out"));
                Console.WriteLine("G4 shared table DOM and synchronous geometry PASS");
                TableLayoutChecks.Run(doc);
                return 0;
            }
            if (args is ["--phase1"])
            {
                G3TasksChecks.Run();
                return 0;
            }
            if (args is ["--g3-tasks"])
            {
                G3TasksSharedChecks.Run();
                return 0;
            }
            if (args is ["--g3-semantics"])
            {
                G3SemanticsChecks.Run();
                G3DisclosureChecks.Run();
                return 0;
            }
            if (args is ["--g3-responsive"])
            {
                G3MediaChecks.Run();
                G3VariableChecks.Run();
                G3ResponsiveChecks.Run();
                return 0;
            }
            if (args is ["--g3-box"])
            {
                G3BoxChecks.Run();
                return 0;
            }
            if (args is ["--g3-flex"])
            {
                G3FlexChecks.Run();
                return 0;
            }
            if (args is ["--g3-interaction"])
            {
                G3InteractionChecks.Run();
                return 0;
            }
            if (args is ["--g3-images"])
            {
                G3ImagesChecks.Run();
                return 0;
            }
            if (args is ["--g3-observers"])
            {
                G3ObserversChecks.Run();
                return 0;
            }
            if (args is ["--g3-canvas"])
            {
                G3CanvasChecks.Run();
                return 0;
            }
            if (args is ["--g3-lifetime"])
            {
                G3LifetimeChecks.Run();
                return 0;
            }
            if (args is ["--g3-demo"])
            {
                G3DemoChecks.Run();
                return 0;
            }
            if (args is ["--g3-all"])
            {
                G3TasksChecks.Run();
                G3TasksSharedChecks.Run();
                G3ModuleChecks.Run();
                RunG3DocumentChecks();
                G3VariableChecks.Run();
                G3MediaChecks.Run();
                G3ResponsiveChecks.Run();
                G3SemanticsChecks.Run();
                G3DisclosureChecks.Run();
                G3BoxChecks.Run();
                G3FlexChecks.Run();
                G3InteractionChecks.Run();
                G3ImagesChecks.Run();
                G3ObserversChecks.Run();
                G3CanvasChecks.Run();
                G3DemoChecks.Run();
                return 0;
            }
            if (args is ["--g3"])
            {
                RunG3DocumentChecks();
                return 0;
            }
            if (args is ["--bench-responsive"])
            {
                G3Bench.Responsive();
                return 0;
            }
            if (args is ["--bench-g3"])
            {
                G3Bench.Run();
                return 0;
            }
            if (args is ["--bench-flow"])
            {
                G4FlowBench.Run();
                return 0;
            }
            if (args is ["--bench-grid"])
            {
                GridBench.Run();
                return 0;
            }
            if (args is ["--bench-table"])
            {
                TableBench.Run();
                return 0;
            }
            if (args is ["--bench-parse"])
            {
                ParseBench.Run();
                return 0;
            }
            if (args is ["--g2"])
            {
                DomChecks.Run();
                CssChecks.Run();
                RetainedCanvasChecks.Run();
                G2Checks.Run();
                return 0;
            }
            if (args.Length != 0) throw new ArgumentException("Usage: Shone.Html5.Checks [--g2 | --g3 | --g3-tasks | --g3-semantics | --g3-responsive | --g3-box | --g3-flex | --g3-interaction | --g3-images | --g3-observers | --g3-canvas | --g3-demo | --g3-lifetime | --g3-all | --phase1 | --g4 | --g4-grid | --g4-flow | --g4-nesting | --g4-pseudo | --g4-runtime | --g5-unit | --bench-grid | --bench-table | --bench-flow | --bench-g3 | --bench-responsive | --bench-nesting | --bench-parse | --compare-g2 directory | --audit report-directory]");
            JauntChecks.Run();
            CheckCanvas();
            CheckViewport();
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static void RunG3DocumentChecks()
    {
        using var doc = HtmlDocument.ParseTrusted(G3Fixture.Html);
        doc.Layout(new TestTextEngine(), new Size(800, 600));
        Require(doc.GetText("out") == "PASS", "G3 fixture: " + doc.GetText("out"));
        Console.WriteLine("G3 shared fixture PASS");
        DocumentChecks.Run();
        SemanticObjectChecks.Run();
        SemanticStyleChecks.Run();
        Console.WriteLine("G3 semantic objects and style PASS");
    }

    private static void CheckCanvas()
    {
        using var dc = new DrawingContext();
        var text = new TestTextEngine();
        var context = new Canvas2DContext(dc, text, new Size(100, 100));
        var canvas = new Canvas2D(context);
        var buffer = canvas.Commands;
        buffer.SetFillColor(Color.White);
        for (int i = 0; i < 10_000; ++i) buffer.FillRect(i % 100, i / 100, 1, 1);
        canvas.Flush();
        canvas.Flush();
        var list = dc.Finish();
        var reader = list.GetReader();
        int rects = 0;
        while (reader.MoveNext())
        {
            Require(reader.Op == DrawOp.FillRects, "unexpected command in rectangle run");
            rects += reader.GetRects().Length;
        }
        Require(rects == 10_000 && list.CommandCount <= 100 && buffer.CommandCount == 0, "rectangle batching");

        dc.Reset();
        // Exercise an explicit state barrier, a segment boundary, alpha accumulation and negative width.
        using var reference = new DrawingContext();
        var single = new Canvas2DContext(reference, text, new Size(100, 100));
        single.FillStyle = new CanvasStyle(Color.White);
        single.GlobalAlpha = .5f;
        single.FillRect(0, 0, 60, 40);
        single.FillRect(80, 0, -50, 40);
        single.Save();
        single.Translate(10, 45);
        single.FillStyle = new CanvasStyle(Color.Black);
        single.FillRect(0, 0, 15, 20);
        single.Restore();
        single.FillRect(10, 75, 20, 10);
        buffer.SetGlobalAlpha(.5f);
        buffer.FillRect(0, 0, 60, 40);
        buffer.FillRect(80, 0, -50, 40);
        buffer.Save();
        buffer.Translate(10, 45);
        buffer.SetFillColor(Color.Black);
        canvas.Flush();
        buffer.FillRect(0, 0, 15, 20);
        buffer.Restore();
        buffer.FillRect(10, 75, 20, 10);
        canvas.Flush();
        using var backend = new SoftwareRenderBackend();
        using var target = backend.CreateOffscreenTarget(new PixelSize(100, 100), 1);
        byte[] Pixels(DisplayList commands)
        {
            target.Render(commands, new RenderOptions(Color.Transparent));
            var data = new byte[100 * 100 * 4];
            target.ReadPixels(new PixelRect(0, 0, 100, 100), data, PixelFormat.Rgba8888);
            return data;
        }
        byte[] result = Pixels(dc.Finish());
        Require(result.AsSpan().SequenceEqual(Pixels(reference.Finish())), "batch pixels differ from single draws");
        Require(result[3] is 127 or 128 && result[40 * 4 + 3] is 191 or 192, "overlap must blend twice");
        Require(result[4 * (50 * 100 + 15)] == 0 && result[4 * (50 * 100 + 15) + 3] > 0, "translated black rectangle");
        for (int i = 0; i < Canvas2DCommandBuffer.MaxCommands; i++) buffer.BeginPath();
        bool rejected = false;
        try { buffer.BeginPath(); }
        catch (InvalidOperationException) { rejected = true; }
        Require(rejected, "command limit");
        buffer.Clear();
        Console.WriteLine($"Canvas PASS: {rects} rectangles, {list.CommandCount} batch command(s), pixel diff=0, barriers, bounds.");
    }

    private static void CheckViewport()
    {
        var platform = new HeadlessPlatform();
        using var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Size = new Size(320, 180) });
        using var backend = new SoftwareRenderBackend();
        using var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher);
        int step = 0, paints = 0;
        using var session = new TrustedJauntSession(() => step, value => step = value);
        var script = TrustedJauntSession.CompileTrusted("Promise.resolve().then(() => writeProbe(readProbe() + 1));");
        var view = new Html5View
        {
            AdvanceScene = () =>
            {
                Require(session.TryPost(session.Generation, script), "post pointer turn");
                session.RunNext();
            },
            RecordScene = (commands, size) =>
            {
                paints++;
                // Same eight-bit marker and inverse used by the external WebView fixture.
                float w = size.Width / 8, h = size.Height / 3;
                for (int col = 0; col < 8; col++)
                {
                    bool bit = (step & (1 << col)) != 0;
                    commands.SetFillColor(bit ? Color.White : Color.Black);
                    commands.FillRect(col * w, 0, w, h);
                    commands.SetFillColor(Color.Parse(col == step % 8 ? "#F89538" : "#13263C"));
                    commands.FillRect(col * w, h, w, h);
                    commands.SetFillColor(bit ? Color.Black : Color.White);
                    commands.FillRect(col * w, 2 * h, w, h);
                }
            }
        };
        window.Show();
        host.Mount(view);
        platform.RunFrame();
        Require(paints > 0 && FrameCheck.Inspect(window.Framebuffer!, 0, null).Verdict == FrameVerdict.Normal,
            "initial headless frame");
        for (int i = 1; i <= 8; i++)
        {
            window.SendPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1, new Point(160, 90),
                PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, TimeSpan.FromMilliseconds(20 * i)));
            window.SendPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1, new Point(160, 90),
                PointerButtons.Left, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(20 * i + 5)));
            platform.RunFrame();
            var frame = FrameCheck.Inspect(window.Framebuffer!, i, i - 1);
            Require(step == i && frame.Verdict == FrameVerdict.Normal, $"pointer -> Promise -> frame: step={step}, {frame}");
        }
        int settled = paints;
        for (int i = 0; i < 3600; i++) platform.RunFrame();
        Require(paints == settled, "idle viewport repainted");
        Console.WriteLine("Headless PASS: 8 clicks -> Jaunt Promise -> 8 verified frame markers, 3600 idle ticks with no viewport paint.");
    }

    private static void Require(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException($"G1 check failed: {name}");
    }
}
