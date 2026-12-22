using AwAUI;
using AwAUI.UI;
using Shone.Html5;

namespace Shone;

/// <summary>Native viewport. G1 provides only the internal calibration scene, not HTML loading.</summary>
public sealed partial class Html5View : Component
{
    private readonly Ref<Element> _surface = new();
    private readonly Canvas2DCommandBuffer _commands = new();
    private readonly Action<DrawingSurfacePaintContext> _draw;

    public Html5View() => _draw = Draw;

    // Restricted to the in-process demo and tests. No script is evaluated during paint.
    internal Action<Canvas2DCommandBuffer, Size>? RecordScene { get; init; }
    internal Action? AdvanceScene { get; init; }

    protected override Node Build() => new DrawingSurface
    {
        Id = "html5-viewport",
        Ref = _surface,
        Style = "display:block;width:100%;height:100%;flex:1 1 auto",
        Draw = _draw,
        OnClick = _ =>
        {
            if (AdvanceScene is null) return;
            AdvanceScene();
            RequestPaint();
        }
    };

    internal void RequestPaint() => (_surface.Current as DrawingSurfaceElement)?.InvalidatePaint();

    private void Draw(DrawingSurfacePaintContext frame)
    {
        if (RecordScene is null || frame.ContentBox.IsEmpty) return;
        var target = frame.DrawingContext;
        target.Save();
        try
        {
            target.Translate(frame.ContentBox.X, frame.ContentBox.Y);
            var context = new Canvas2DContext(target, frame.TextEngine, frame.ContentBox.Size, frame.Scale);
            RecordScene(_commands, frame.ContentBox.Size);
            Canvas2DCommandPlayer.Replay(_commands, context);
        }
        finally
        {
            _commands.Clear();
            target.Restore();
        }
    }
}
