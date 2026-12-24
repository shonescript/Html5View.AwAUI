using AwAUI;
using AwAUI.UI;
using AwAUI.WebView;
using Shone.Html5;

namespace Shone;

/// <summary>Browser toolbar with an optional system WebView for comparison.</summary>
public class WebViewer : Html5Viewer
{
    private readonly WebViewController _controller = new(new WebViewCreationOptions { DetachPolicy = WebViewDetachPolicy.KeepAlive });
    private readonly State<bool> _systemEngine = new(false);
    private readonly State<string> _address;
    private readonly State<bool> _sitesOpen = new(false);
    private string? _html;
    private readonly State<string> _status = new("Ready");

    public WebViewer(bool hasToolBars = true) : this(null, hasToolBars) { }
    public WebViewer(string? startUrl, bool hasToolBars = true) : base(startUrl)
    {
        HasToolBars = hasToolBars;
        _address = new(startUrl ?? "about:blank");
    }

    public bool HasToolBars { get; }
    public IReadOnlyList<string> Sites { get; init; } = ["about:blank", "https://www.cnblogs.com/"];
    public WebViewController WebViewController => _controller;
    public bool UsesWebView => _systemEngine.Value;
    public string Address => _address.Value;
    public event Action<string>? AddressSubmitted;

    public void SwitchRenderingEngine()
    {
        OnNavigationStarting();
        bool system = !_systemEngine.Peek();
        if (system)
        {
            if (_html != null) _controller.LoadHtml(_html);
            else if (Uri.TryCreate(_address.Peek(), UriKind.Absolute, out var uri)) _controller.Navigate(uri);
        }
        _systemEngine.Value = system;
    }

    /// <summary>Shows a local trusted fixture using the custom HTML engine.</summary>
    protected void ShowPage(string html, string address)
    {
        OnNavigationStarting();
        _html = html;
        _address.Value = address;
        _systemEngine.Value = false;
        _sitesOpen.Value = false;
        _status.Value = address;
        LoadHtml(html);
    }

    /// <summary>The host supplies transport and policy for external custom-engine navigation.</summary>
    public bool Navigate(string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        address = address.Trim();
        if (address != "about:blank" &&
            (!Uri.TryCreate(address, UriKind.Absolute, out var target) || target.Scheme is not ("http" or "https") ||
             target.UserInfo.Length != 0 || address.Any(char.IsControl)))
        {
            _status.Value = "Invalid address. Use HTTP(S) without credentials.";
            return false;
        }
        OnNavigationStarting();
        _sitesOpen.Value = false;
        _address.Value = address;
        if (address == "about:blank")
        {
            ShowPage("<!doctype html><html><body></body></html>", address);
            return true;
        }
        _html = null;
        if (_systemEngine.Peek()) _controller.Navigate(new Uri(address));
        else if (AddressSubmitted is { } navigate) navigate(address);
        else _status.Value = "External navigation requires a host handler.";
        return true;
    }

    protected void SetNavigationStatus(string status) => _status.Value = status;

    protected void ShowExternalPage(string html, string address)
    {
        _html = null;
        _address.Value = address;
        LoadUntrustedHtml(html);
    }

    protected virtual void OnNavigationStarting() { }

    protected virtual NodeList BuildToolbarActions() => [];

    protected override Node Build()
    {
        Node content = _systemEngine.Value
            ? new WebView { Controller = _controller, Style = "flex:1;width:100%;min-height:0;" }
            : base.Build();
        var children = new NodeList();
        if (HasToolBars)
        {
            var buttons = new NodeList
            {
                new Button("←") { Id = "browser-back", OnClick = _ => { if (UsesWebView) _controller.GoBack(); else Document?.Back(); } },
                new Button("→") { Id = "browser-forward", OnClick = _ => { if (UsesWebView) _controller.GoForward(); else Document?.Forward(); } },
                new Button("⟳") { Id = "browser-reload", OnClick = _ => Reload() },
                BuildAddressBar(),
                new Button("前往") { Id = "browser-go", OnClick = _ => Navigate(_address.Peek()) },
                new Button(_systemEngine.Value ? "WebView" : "Html5View") { Id = "browser-engine", OnClick = _ => SwitchRenderingEngine() }
            };
            foreach (var action in BuildToolbarActions()) buttons.Add(action);
            children.Add(new Div
            {
                Id = "browser-toolbar",
                Role = Role.Toolbar,
                Style = "position:relative;z-index:10;display:flex;flex-direction:row;align-items:center;flex-wrap:wrap;gap:6px;padding:6px;flex-shrink:0;background:#f3f5f7;",
                Children = buttons
            });
        }
        children.Add(new Div
        {
            Id = "browser-content",
            Style = "flex:1;display:flex;flex-direction:column;min-height:0;min-width:0;overflow:hidden;",
            Children = [content]
        });
        children.Add(new Text(_status.Value)
        {
            Id = "browser-status",
            Style = "flex-shrink:0;padding:3px 8px;font-size:12px;background:#f3f5f7;"
        });
        return new Div
        {
            Id = "browser-shell",
            Style = "width:100%;height:100%;min-height:0;display:flex;flex-direction:column;",
            OnPointerDown = e =>
            {
                if (_sitesOpen.Peek() && e.Target is Element target && !InsideSites(target)) _sitesOpen.Value = false;
            },
            Children = children
        };
    }

    private static bool InsideSites(Element target)
    {
        for (var element = target; element != null; element = element.Parent)
            if (element.Id == "browser-sites") return true;
        return false;
    }

    private Node BuildAddressBar()
    {
        var menu = new NodeList
        {
            new Button("常用网站 ▾")
            {
                Id = "common-sites",
                AriaLabel = "常用网站",
                Style = "width:132px;",
                OnClick = _ => _sitesOpen.Value = !_sitesOpen.Peek(),
                OnKeyDown = e => { if (e.Key == "Escape") _sitesOpen.Value = false; }
            }
        };
        if (_sitesOpen.Value)
        {
            var items = new NodeList();
            for (int i = 0; i < Sites.Count; i++)
            {
                string site = Sites[i];
                items.Add(new Button(site)
                {
                    Id = $"browser-site-{i}",
                    Role = Role.MenuItem,
                    Style = "width:100%;justify-content:flex-start;flex-shrink:0;overflow:hidden;text-overflow:ellipsis;",
                    OnClick = _ => Navigate(site)
                });
            }
            menu.Add(new Div
            {
                Id = "browser-sites-menu",
                Role = Role.Menu,
                Style = "position:absolute;top:100%;right:0;width:260px;max-height:240px;overflow:auto;display:flex;flex-direction:column;gap:4px;padding:6px;background:white;border:1px solid #c8ced6;z-index:20;",
                OnKeyDown = e => { if (e.Key == "Escape") _sitesOpen.Value = false; },
                Children = items
            });
        }
        return new Div
        {
            Style = "flex:1;min-width:280px;display:flex;align-items:center;gap:6px;",
            Children =
            [
                new Input
                {
                    Id = "address-bar",
                    AriaLabel = "地址栏",
                    Style = "flex:1;min-width:0;",
                    Value = _address.Value,
                    Placeholder = "输入完整的 http 或 https 地址",
                    OnInput = e => _address.Value = e.Value ?? "",
                    OnSubmit = _ => Navigate(_address.Peek())
                },
                new Div { Id = "browser-sites", Style = "position:relative;flex-shrink:0;", Children = menu }
            ]
        };
    }

    private void Reload()
    {
        if (UsesWebView) _controller.Reload();
        else if (_html is { } html) LoadHtml(html);
        else Navigate(_address.Peek());
    }

    protected override void OnUnmount()
    {
        _controller.Dispose();
        base.OnUnmount();
    }
}