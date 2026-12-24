using AwAUI;
using AwAUI.UI;

namespace Shone.Html5;

/// <summary>Demo browser shell exposing a site list and rendering-engine toggle.</summary>
public sealed class ShoneBrowser : Shone.WebViewer
{
    public ShoneBrowser() : base(hasToolBars: true) { }

    public IReadOnlyList<string> Sites { get; init; } = ["about:blank", "https://www.cnblogs.com/"];
}
