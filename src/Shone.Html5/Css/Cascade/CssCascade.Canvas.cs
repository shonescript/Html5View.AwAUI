using AwAUI;

namespace Shone.Html5;

public sealed partial class CssCascade
{
    public static bool TryCanvasColor(string text, out Color color) =>
        TryColor(text.ToLowerInvariant(), out color);
}
