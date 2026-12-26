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
    private readonly Ref<Element> _sitesAnchor = new();
    private readonly Ref<Element> _sitesMenu = new();
    private string _lastAddress;
    private string? _html;
    private readonly State<string> _status = new("Ready");
    private readonly State<string> _linkHint = new("");
    private HtmlDocument? _statusDocument;

    public WebViewer(bool hasToolBars = true) : this(null, hasToolBars) { }
    public WebViewer(string? startUrl, bool hasToolBars = true) : base(startUrl)
    {
        HasToolBars = hasToolBars;
        _lastAddress = startUrl ?? "about:blank";
        _address = new(_lastAddress);
    }

    public bool HasToolBars { get; }
    public IReadOnlyList<string> Sites { get; init; } = ["about:blank", "https://www.cnblogs.com/"];
    public IReadOnlyList<string> SiteLabels { get; init; } = [];
    public WebViewController WebViewController => _controller;
    public bool UsesWebView => _systemEngine.Value;
    public string Address => _address.Value;
    public event Action<string>? AddressSubmitted;

    protected override void OnDocumentReplaced(HtmlDocument document)
    {
        base.OnDocumentReplaced(document);
        _statusDocument = document;
        _linkHint.Value = "";
        document.LinkHintChanged += hint =>
        {
            if (!_systemEngine.Peek() && ReferenceEquals(document, _statusDocument))
                _linkHint.Value = StatusText(hint, 2048);
        };
        document.ScriptError += (source, error) =>
        {
            if (_systemEngine.Peek() || !ReferenceEquals(document, _statusDocument)) return;
            string origin = Uri.TryCreate(source, UriKind.Absolute, out var url) && url.Scheme is "http" or "https"
                ? url.GetLeftPart(UriPartial.Path) : source;
            string diagnostic = error is Jaunt.JsCompileException syntax
                ? $"JS {syntax.Code}  {StatusText(origin, 240)} ({syntax.Line},{syntax.Column})  {StatusText(syntax.Description, 512)}"
                : $"JS  {StatusText(origin, 240)}  {StatusText(error.Message, 512)}";
            if (_status.Peek() == diagnostic) return;
            _status.Value = diagnostic;
        };
    }

    private static string StatusText(string value, int limit)
    {
        if (value.Length > limit) value = value[..limit] + "…";
        return value.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
    }

    private void BeginNavigation()
    {
        _statusDocument = null;
        _linkHint.Value = "";
        OnNavigationStarting();
    }

    public void SwitchRenderingEngine()
    {
        if (_html == null && !IsValidAddress(_lastAddress))
        {
            _status.Value = "Invalid address. Use HTTP(S) without credentials.";
            return;
        }
        BeginNavigation();
        bool system = !_systemEngine.Peek();
        _address.Value = _lastAddress;
        _systemEngine.Value = system;
        if (system)
        {
            _status.Value = "WebView loading " + _address.Peek();
            // The controller keeps the latest navigation until its native view is ready.
            if (_html != null) _controller.LoadHtml(_html);
            else if (Uri.TryCreate(_address.Peek(), UriKind.Absolute, out var uri)) _controller.Navigate(uri);
        }
        else if (_html == null)
        {
            Navigate(_address.Peek());
        }
        else
        {
            _statusDocument = Document;
            _status.Value = _lastAddress;
        }
    }

    /// <summary>Shows a local trusted fixture using the custom HTML engine.</summary>
    protected void ShowPage(string html, string address)
    {
        BeginNavigation();
        _html = html;
        _lastAddress = address;
        _address.Value = address;
        _systemEngine.Value = false;
        _sitesOpen.Value = false;
        _status.Value = address;
        LoadHtml(html);
        ConfigureLocalDocument(Document!);
    }

    /// <summary>Lets the host provide resources for trusted local pages before their first layout.</summary>
    protected virtual void ConfigureLocalDocument(HtmlDocument document) { }

    /// <summary>The host supplies transport and policy for external custom-engine navigation.</summary>
    public bool Navigate(string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        address = address.Trim();
        if (!IsValidAddress(address))
        {
            _status.Value = "Invalid address. Use HTTP(S) without credentials.";
            return false;
        }
        BeginNavigation();
        _sitesOpen.Value = false;
        _lastAddress = address;
        _address.Value = address;
        if (address == "about:blank")
        {
            const string blank = "<!doctype html><html><body></body></html>";
            if (_systemEngine.Peek())
            {
                _html = blank;
                LoadHtml(blank);
                _controller.LoadHtml(blank);
            }
            else ShowPage(blank, address);
            return true;
        }
        _html = null;
        if (_systemEngine.Peek()) _controller.Navigate(new Uri(address));
        else if (AddressSubmitted is { } navigate) navigate(address);
        else _status.Value = "External navigation requires a host handler.";
        return true;
    }

    private static bool IsValidAddress(string address) => address == "about:blank" ||
        Uri.TryCreate(address, UriKind.Absolute, out var target) && target.Scheme is "http" or "https" &&
        target.UserInfo.Length == 0 && !address.Any(char.IsControl);

    protected void SetNavigationStatus(string status) => _status.Value = status;

    protected void ShowExternalPage(string html, string address, bool trusted)
    {
        _html = null;
        _lastAddress = address;
        _address.Value = address;
        LoadHtml(html, trusted);
    }

    protected virtual void OnNavigationStarting() { }

    protected virtual NodeList BuildToolbarActions() => [];

    protected override Node Build()
    {
        UseEffect(() =>
        {
            if (!_sitesOpen.Peek() || Root is not { } root) return null;
            root.LayoutCompleted += PositionSitesMenu;
            return () => root.LayoutCompleted -= PositionSitesMenu;
        }, _sitesOpen.Value);
        Node content = _systemEngine.Value
            ? new WebView
            {
                Id = "browser-webview",
                Controller = _controller,
                Style = "flex:1;width:100%;min-height:0;",
                OnInitializationFailed = e => _status.Value = "WebView initialization failed " + e.Reason + " " + e.Message,
                OnNavigationCompleted = WebNavigationCompleted,
                OnProcessTerminated = e => _status.Value = "WebView terminated " + e.Kind
            }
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
                new Button("➡️") { Id = "browser-go", OnClick = _ => Navigate(_address.Peek()) },
                new Button(_systemEngine.Value ? "Html5View»" : "WebView»") { Id = "browser-engine", OnClick = _ => SwitchRenderingEngine() }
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
        children.Add(new Text(_linkHint.Value is { Length: > 0 } hint ? hint : _status.Value)
        {
            Id = "browser-status",
            Style = "flex-shrink:0;width:100%;height:24px;padding:3px 8px;font-size:12px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;background:#f3f5f7;"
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

    private void WebNavigationCompleted(WebNavigationCompletedEventArgs navigation)
    {
        if (navigation.IsSuccess && _html == null && IsValidAddress(navigation.Uri.AbsoluteUri))
        {
            _lastAddress = navigation.Uri.AbsoluteUri;
            _address.Value = _lastAddress;
        }
        _status.Value = navigation.IsSuccess
            ? "WebView loaded " + navigation.Uri
            : "WebView navigation failed " + navigation.ErrorMessage;
    }

    private void PositionSitesMenu(UIRoot root)
    {
        if (_sitesAnchor.Current is not { } anchor || _sitesMenu.Current is not { } menu) return;
        var bounds = anchor.GetBoundingClientRect();
        var width = menu.GetBoundingClientRect().Width;
        menu.SetStyleOverride("left", FormattableString.Invariant($"{Math.Max(0, bounds.Right - width)}px"));
        menu.SetStyleOverride("top", FormattableString.Invariant($"{bounds.Bottom}px"));
    }

    private static bool InsideSites(Element target)
    {
        for (var element = target; element != null; element = element.Parent)
            if (element.Id is "browser-sites" or "browser-sites-menu") return true;
        return false;
    }

    private Node BuildAddressBar()
    {
        var menu = new NodeList
        {
            new Button("常用网站▾")
            {
                Id = "common-sites",
                Ref = _sitesAnchor,
                AriaLabel = "常用网站",
                Style = "width:80px;",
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
                string label = i < SiteLabels.Count ? SiteLabels[i] : site;
                items.Add(new Button(label)
                {
                    Id = $"browser-site-{i}",
                    Role = Role.MenuItem,
                    Style = "width:100%;justify-content:flex-start;flex-shrink:0;overflow:hidden;text-overflow:ellipsis;",
                    OnClick = _ => Navigate(site)
                });
            }
            menu.Add(new Portal
            {
                Children =
                [
                    new Div
                    {
                        Id = "browser-sites-menu",
                        Ref = _sitesMenu,
                        Role = Role.Menu,
                        Style = "position:fixed;left:0;top:0;width:260px;max-width:100vw;max-height:240px;overflow:auto;display:flex;flex-direction:column;gap:4px;padding:6px;background:white;border:1px solid #c8ced6;",
                        OnKeyDown = e => { if (e.Key == "Escape") _sitesOpen.Value = false; },
                        Children = items
                    }
                ]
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
                    Style = "flex: 1; min-width: 0; color: black;",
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
        _statusDocument = null;
        _controller.Dispose();
        base.OnUnmount();
    }
}
