using AwAUI;

namespace Shone.Html5;

/// <summary>Single-use host navigation request. The response is matched by reference.</summary>
public sealed record HtmlNavigationRequest(Uri Address, string Method, string Body, bool Replace);

public sealed partial class HtmlDocument
{
    /// <summary>Notification only. The document never fetches or opens the address.</summary>
    public event Action<string>? LinkRequested;
    /// <summary>Host opt-in for absolute HTTP(S) navigation. The host owns policy and transport.
    /// Return approved HTML using CompleteNavigation on the document thread.</summary>
    public event Action<HtmlNavigationRequest>? NavigationRequested;
    private HtmlNavigationRequest? _navigation;
    private string? _nextHtml;

    /// <summary>Queue inert HTML for the next viewport commit. Stale requests return false.</summary>
    public bool CompleteNavigation(HtmlNavigationRequest request, string html)
    {
        if (_disposed) return false;
        Check();
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(html);
        if (!ReferenceEquals(request, _navigation)) return false;
        if (html.Length > 8_000_000) throw new ArgumentOutOfRangeException(nameof(html));
        _navigation = null;
        _nextHtml = html;
        Request();
        return true;
    }

    internal HtmlDocument? TakeNavigation()
    {
        Check();
        if (_nextHtml is not { } html) return null;
        _nextHtml = null;
        var next = Parse(html);
        next.Zoom = Zoom;
        return next;
    }

    private void RequestNavigation(string target, string method, string data, bool replace)
    {
        if (replace && target.StartsWith('#')) { SetFragment(target, true); return; }
        if (NavigationRequested == null || method is not ("GET" or "POST") ||
            target.Length is 0 or > 8192 || target.Any(char.IsControl) || data.Length > 1_048_576 ||
            !Uri.TryCreate(target, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.Host.Length == 0 || uri.UserInfo.Length != 0) return;
        _nextHtml = null;
        _navigation = new(uri, method, data, replace);
        NavigationRequested(_navigation);
    }
    public string SelectedText { get { Check(); return Initialized ? Tree.SelectedText() : ""; } }

    private int LinkAncestor(int target)
    {
        for (int id = target; id > 0; id = _dom.Parent(id))
        {
            if (_dom.Tag(id) == "a" && _dom.Attribute(id, "href") != null) return id;
            if (_dom.Tag(id) is "button" or "input" or "select" or "textarea") break;
        }
        return -1;
    }

    private void Activate(int target)
    {
        if (_script == null && _dom.Tag(target) == "input") _dom.ActivateChoice(target);
        int link = LinkAncestor(target);
        if (link < 0) { _dom.ActivateSummary(target); return; }
        if (!_dom.Connected(link)) return;
        var href = _dom.Attribute(link, "href")!.Trim();
        if (href.Length is 0 or > 8192 || href.Any(char.IsControl)) return;
        if (href[0] == '#')
        {
            NavigateFragment(href);
            return;
        }
        if (NavigationRequested != null) { RequestNavigation(href, "GET", "", false); return; }
        if (Uri.TryCreate(href, UriKind.Absolute, out var address) && address.Scheme is "http" or "https" &&
            address.Host.Length != 0 && address.UserInfo.Length == 0) LinkRequested?.Invoke(address.AbsoluteUri);
    }

    private void SelectionChanged()
    {
        if (Tree.SelectionDamage()) Request();
    }

    private bool _selecting, _dragged;
    private Point _down;
    internal bool PointerDown(Point local, bool shift = false)
    {
        Check();
        _selecting = _dragged = false;
        if (!Initialized) return false;
        _down = local;
        if (Tree.TextHit(local) is not { } hit)
        {
            if (_dom.Selected != null) _dom.SelectRange(null);
            return false;
        }
        _dom.Select(shift && _dom.Selected != null ? _dom.Anchor : hit, hit);
        return _selecting = true;
    }

    internal void PointerMove(Point local)
    {
        Check();
        if (!_selecting || _dom.Selected == null) return;
        if (!_dragged && Math.Abs(_down.X - local.X) + Math.Abs(_down.Y - local.Y) < 3) return;
        _dragged = true;
        if (Tree.TextHit(local) is { } end && end != _dom.Focus) _dom.Select(_dom.Anchor, end);
    }

    internal bool PointerUp(Point local)
    {
        PointerMove(local);
        _selecting = false;
        return _dragged;
    }

    internal void CancelSelectionDrag() => _selecting = _dragged = false;

    private void ChoiceChanged(int id)
    {
        _script?.DispatchInput("input", id);
        _script?.DispatchInput("change", id);
        Request();
    }

    internal bool KeyDown(string key, bool shift = false, bool control = false, Action<string>? copy = null)
    {
        Check();
        if (!Initialized) return false;
        UpdateTime(_clock?.Invoke() ?? PageTime);
        Tree.Ensure(true);
        int active = Tree.Focused;
        if (_script != null && !_script.DispatchKey(active > 0 ? active : Math.Max(0, _dom.Body), key, shift, control)) return true;
        if (control)
        {
            if (key is "+" or "=" or "-" or "0")
            {
                Zoom = key == "0" ? 1 : Math.Clamp(MathF.Round(Zoom * 10 + (key == "-" ? -1 : 1)) / 10, .5f, 3f);
                return true;
            }
            if (key is "c" or "C" && copy != null && SelectedText is { Length: > 0 } text) { copy(text); return true; }
            if (key is "a" or "A" && _dom.Body > 0)
            {
                _dom.Select(new(_dom.Body, 0), new(_dom.Body, _dom.NodeLength(_dom.Body)));
                return true;
            }
            return false;
        }
        if (active > 0 && active == Tree.Focused)
        {
            var tag = _dom.Tag(active);
            string? type = tag == "input" ? _dom.Attribute(active, "type")?.ToLowerInvariant() : null;
            if ((tag == "select" || type == "range") &&
                key is "Home" or "End" or "ArrowLeft" or "ArrowRight" or "ArrowUp" or "ArrowDown")
            {
                if (Tree.ChangeChoice(active, null, key)) ChoiceChanged(active);
                return true;
            }
            if ((key is " " or "Space" or "Enter") && (tag == "button" || type is "button" or "submit" or "reset" ||
                key != "Enter" && type is "checkbox" or "radio"))
            {
                if (_script == null) Activate(active);
                else _script.DispatchInput("click", active);
                return true;
            }
        }
        switch (key)
        {
            case "Tab": return Tree.FocusNext(shift);
            case "Enter" when active > 0 && active == Tree.Focused && LinkAncestor(active) == active:
                if (_script == null) Activate(active);
                else _script.DispatchInput("click", active);
                return true;
            case "ArrowLeft": case "ArrowRight": return Tree.MoveSelection(key == "ArrowLeft", shift);
            case "ArrowDown": case "ArrowUp": return Tree.ScrollChain(Math.Max(0, active), key == "ArrowDown" ? 40 : -40);
            case "PageDown": case "PageUp": return Tree.ScrollChain(Math.Max(0, active), key == "PageDown" ? Tree.Viewport.Height : -Tree.Viewport.Height);
            default: return false;
        }
    }
}
