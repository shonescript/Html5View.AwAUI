using AwAUI;
using AwAUI.UI;
using AwAUI.WebView;

namespace Shone;

/// <summary>Windows browser shell with a toolbar and a selectable system WebView engine.</summary>
public class WebViewer : Html5Viewer
{
    private readonly WebViewController _controller = new(new WebViewCreationOptions { DetachPolicy = WebViewDetachPolicy.KeepAlive });
    private readonly State<bool> _systemEngine;
    private readonly State<string> _address;

    public WebViewer(bool hasToolBars = true) : this(null, hasToolBars) { }
    public WebViewer(string? startUrl, bool hasToolBars = true) : base(startUrl)
    {
        HasToolBars = hasToolBars;
        _systemEngine = new(false);
        _address = new(startUrl ?? "about:blank");
    }

    public bool HasToolBars { get; }
    public WebViewController WebViewController => _controller;
    public bool UsesWebView => _systemEngine.Value;

    public void SwitchRenderingEngine() => _systemEngine.Value = !_systemEngine.Value;

    protected override Node Build()
    {
        Node content = _systemEngine.Value
            ? new WebView { Controller = _controller, Style = "flex:1;width:100%;min-height:0;" }
            : base.Build();
        var children = new NodeList();
        if (HasToolBars)
        {
            children.Add(new Button("←") { OnClick = _ => _controller.GoBack() });
            children.Add(new Button("→") { OnClick = _ => _controller.GoForward() });
            children.Add(new Button("⟳") { OnClick = _ => _controller.Reload() });
            children.Add(new Text(_address.Value));
            children.Add(new Button("Engine") { OnClick = _ => SwitchRenderingEngine() });
        }
        children.Add(new Div { Style = "flex:1;display:flex;min-height:0;overflow:hidden;", Children = [content] });
        return new Div { Style = "width:100%;height:100%;display:flex;flex-direction:column;", Children = children };
    }

    protected override void OnUnmount()
    {
        _controller.Dispose();
        base.OnUnmount();
    }
}
