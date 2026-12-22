using System;

namespace Shone.Html5;

/// <summary>
/// A recording session for a single caller-owned drawing target. Flush consumes only pending
/// operations; it never rebinds the context or replays previous segments.
/// </summary>
internal sealed class Canvas2D
{
    readonly Canvas2DContext _context;

    internal Canvas2D(Canvas2DContext context) =>
        _context = context ?? throw new ArgumentNullException(nameof(context));

    internal Canvas2DCommandBuffer Commands { get; } = new();

    internal void Flush()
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
