namespace Shone.Html5;

/// <summary>
/// A recording session for a single caller-owned drawing target. Flush consumes only pending
/// operations; it never rebinds the context or replays previous segments.
/// </summary>
public sealed class Canvas2D
{
    readonly Canvas2DContext _context;

    public Canvas2D(Canvas2DContext context) =>
        _context = context ?? throw new ArgumentNullException(nameof(context));

    public Canvas2DCommandBuffer Commands { get; } = new();

    public void Flush()
    {
        if (Commands.CommandCount == 0) return;
        try
        {
            Canvas2DCommandPlayer.Replay(Commands, _context);
        }
        finally
        {
            // A failed segment may already have drawn a prefix. Never submit that prefix twice.
            Commands.Clear();
        }
    }
}
