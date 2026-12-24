using Shone.Html5;

namespace Shone.Html5View.Tests;

public static class CompatibilityChecks
{
    public static void ParseAndMutate()
    {
        using var document = HtmlDocument.Parse("<main id='root'><p id='value'>ok</p></main>");
        if (document.NodeCount < 2) throw new InvalidOperationException("DOM parse failed.");
        document.SetText("value", "changed");
        if (document.GetText("value") != "changed") throw new InvalidOperationException("DOM mutation failed.");
    }
}
