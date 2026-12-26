using AwAUI;

namespace Shone.Html5;

internal sealed partial class CssCascade
{
    internal static bool TryCanvasColor(string text, out Color color) =>
        TryColor(text.ToLowerInvariant(), out color);
}
