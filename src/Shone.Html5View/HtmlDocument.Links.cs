using AwAUI;

namespace Shone.Html5;

/// <summary>Single-use host navigation request. The response is matched by reference.</summary>
public sealed record HtmlNavigationRequest(Uri Address, string Method, string Body, bool Replace);

public sealed partial class HtmlDocument
{
    /// <summary>Notification only. The document never fetches or opens the address.</summary>
    public event Action<string>? LinkRequested;
    /// <summary>Resolved link and optional title under the primary pointer. An empty string clears the hint.</summary>
    public event Action<string>? LinkHintChanged;
    private int _hintTarget = -1;
    private string _linkHint = "";

    private void UpdateLinkHint(int hit, bool refresh = false)
    {
        if (LinkHintChanged == null || !refresh && hit == _hintTarget) return;
        _hintTarget = hit;
        string hint = "";
        for (int id = hit; id > 0; id = _dom.FlatParent(id))
        {
            if (_dom.Tag(id) is "button" or "input" or "select" or "textarea") break;
            if (_dom.Tag(id) is not ("a" or "area") || _dom.Attribute(id, "href") is not { } raw) continue;
            string href = raw.Trim();
            if (href.Length <= 8192 && !ContainsControl(href))
            {
                if (TryLinkAddress(href, out var address)) hint = address.AbsoluteUri;
                else if (href.StartsWith('#') || href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ||
                    href.StartsWith("tel:", StringComparison.OrdinalIgnoreCase)) hint = href;
            }
            if (_dom.Attribute(id, "title")?.Trim() is { Length: > 0 } title)
            {
                if (title.Length > 256) title = title[..256] + "…";
                hint = hint.Length == 0 ? title : hint + "  ·  " + title;
            }
            break;
        }
        if (_linkHint == hint) return;
        _linkHint = hint;
        try { LinkHintChanged.Invoke(hint); }
        catch { /* The host status display must not interrupt pointer dispatch. */ }
    }

    private bool TryLinkAddress(string href, out Uri address)
    {
        if (StyleBase() is { } basis && Uri.TryCreate(basis, href, out var resolved)) href = resolved.AbsoluteUri;
        return TryNavigationAddress(href, out address);
    }
    /// <summary>Host opt-in for absolute HTTP(S) navigation. The host owns policy and transport.
    /// Return approved HTML using CompleteNavigation on the document thread. The two-argument
    /// completion keeps the response inert. Use CompleteTrustedNavigation only after the host
    /// has applied its trusted-network policy.</summary>
    public event Action<HtmlNavigationRequest>? NavigationRequested;
    /// <summary>Raised for a user-activated HTTP(S) window.open request. The
    /// host owns the new window and the original document remains active.</summary>
    public event Action<Uri>? PopupRequested;
    internal event Action<Uri, string>? NamedPopupRequested;
    internal event Action? CloseRequested;
    internal event Action<string>? TitleChanged;
    internal string Title
    {
        get
        {
            int node = _dom.ChildWithTag(_dom.Head, "title");
            return node < 0 ? "" : _dom.TextContent(node);
        }
    }
    private HtmlNavigationRequest? _navigation;
    internal bool IsCurrentNavigation(HtmlNavigationRequest request) => ReferenceEquals(request, _navigation);
    private (string Source, Uri Address, bool Trusted)? _nextHtml;
    private bool _allowNavigation = true;

    /// <summary>Restricts full-document navigation while preserving same-document fragment
    /// history. Trusted pages allow host navigation by default.</summary>
    public void DisableNavigation()
    {
        Check();
        if (Initialized) throw new InvalidOperationException("Configure navigation permissions before first layout.");
        _allowNavigation = false;
    }

    /// <summary>Restores the trusted-network default for host navigation.</summary>
    public void EnableNavigation()
    {
        Check();
        if (Initialized) throw new InvalidOperationException("Configure navigation permissions before first layout.");
        _allowNavigation = true;
    }

    /// <summary>Queue inert HTML for the next viewport commit. Stale requests return false.</summary>
    public bool CompleteNavigation(HtmlNavigationRequest request, string html) =>
        CompleteNavigation(request, html, trusted: false);

    /// <summary>Queues host-approved HTML as a trusted document so scripts and external
    /// resources continue under the current trusted-document policy.</summary>
    public bool CompleteTrustedNavigation(HtmlNavigationRequest request, string html) =>
        CompleteNavigation(request, html, trusted: true);

    private bool CompleteNavigation(HtmlNavigationRequest request, string html, bool trusted)
    {
        if (_disposed) return false;
        Check();
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(html);
        if (!ReferenceEquals(request, _navigation)) return false;
        if (html.Length > 8_000_000) throw new ArgumentOutOfRangeException(nameof(html));
        _navigation = null;
        _nextHtml = (html, request.Address, trusted && _trusted);
        Request();
        return true;
    }

    internal HtmlDocument? TakeNavigation()
    {
        Check();
        if (_nextHtml is not { } pending) return null;
        _nextHtml = null;
        // A completed navigation was fetched and approved by the host. Preserve
        // the current document's trust and explicit permission restrictions so
        // trusted sites can continue executing after a full-document redirect.
        var next = pending.Trusted ? new HtmlDocument(pending.Source, true, _inlineModules) : ParseUntrusted(pending.Source);
        next._scriptsDisabled = _scriptsDisabled;
        next._allowNavigation = _allowNavigation;
        next._allowStyleResources = _allowStyleResources;
        next._allowCrossOriginRequests = _allowCrossOriginRequests;
        next._allowExternalFrames = _allowExternalFrames;
        next._sandboxForms = _sandboxForms;
        next.Address = pending.Address;
        next.IsOnline = IsOnline;
        next.UserAgent = UserAgent;
        next.AvailableScreen = AvailableScreen;
        next.SetMediaPreferences(_reducedMotion, _darkScheme, _forcedColors);
        next.Zoom = Zoom;
        return next;
    }

    private bool RequestPopup(string target, string name)
    {
        if (!_allowNavigation || PopupRequested == null && NamedPopupRequested == null || target.Length is 0 or > 8192 ||
            ContainsControl(target) || !TryLinkAddress(target.Trim(), out var address)) return false;
        NamedPopupRequested?.Invoke(address, name.Length > 256 ? name[..256] : name);
        PopupRequested?.Invoke(address);
        return true;
    }

    private void RequestNavigation(string target, string method, string data, bool replace)
    {
        if (method == "GET" && target.StartsWith('#')) { SetFragment(target, replace); return; }
        if (method is not ("GET" or "POST") ||
            target.Length is 0 or > 8192 || target.Any(char.IsControl) || data.Length > 1_048_576 ||
            !TryNavigationAddress(target, out var uri)) return;
        if (method == "GET" && uri.Fragment.Length != 0 && _address == uri)
        {
            SetFragment(uri.Fragment, replace);
            return;
        }
        if (!_allowNavigation || NavigationRequested == null) return;
        _nextHtml = null;
        var request = _navigation = new HtmlNavigationRequest(uri, method, data, replace);
        try { NavigationRequested(request); }
        catch
        {
            if (ReferenceEquals(_navigation, request)) _navigation = null;
            throw;
        }
    }

    private bool TryNavigationAddress(string target, out Uri address)
    {
        address = null!;
        bool valid = _address == null ? Uri.TryCreate(target, UriKind.Absolute, out var uri) : Uri.TryCreate(_address, target, out uri);
        if (!valid || uri == null || uri.Scheme is not ("http" or "https") ||
            uri.Host.Length == 0 || uri.UserInfo.Length != 0 || uri.AbsoluteUri.Length > 8192 ||
            uri.Fragment.Length > MaxFragmentChars || Uri.UnescapeDataString(uri.Fragment).Any(char.IsControl)) return false;
        address = uri;
        return true;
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
        if (href[0] == '#' && StyleBase() == null)
        {
            NavigateFragment(href);
            return;
        }
        if (!TryLinkAddress(href, out var address)) return;
        if (address.Fragment.Length != 0 && _address == address) NavigateFragment(address.Fragment);
        else if (!_allowNavigation) return;
        else if (NavigationRequested != null) RequestNavigation(address.AbsoluteUri, "GET", "", false);
        else LinkRequested?.Invoke(address.AbsoluteUri);
    }

    private void SelectionChanged()
    {
        if (Tree.SelectionDamage()) Request();
    }

    private bool _cancelledMouseDown;
    private Point? _hoverPoint;

    // A widget may replace its hovered descendants while the mouse is still.
    // Re-hit after the mutation batch, without synthesizing another mousemove
    // or moving the active press to a different control.
    private void RefreshDetachedHover()
    {
        if (_hoverPoint is not { } point || _dom.HoverTarget <= 0 || _dom.ComposedConnected(_dom.HoverTarget)) return;
        int hit = Tree.HitTest(point);
        if (hit == 0) hit = _dom.DocumentElement;
        Tree.SetPointerTargets(hit, _dom.PressedTarget);
        UpdateLinkHint(hit);
    }

    internal bool RoutePointer(string type, PagePointer pointer)
    {
        Check();
        if (!Initialized) return false;
        if (type == "pointerdown" && pointer.Primary) _cancelledMouseDown = false;
        if (pointer.Primary && type is "pointerdown" or "pointermove" or "pointerup" &&
            Tree.ChoiceMenuContains(new Point(pointer.X, pointer.Y)))
        {
            if (type == "pointermove" && Tree.HoverChoiceMenu(new Point(pointer.X, pointer.Y))) Request();
            return true;
        }
        bool listening = _script?.HasPointerListeners == true;
        if (!listening && !Tree.TracksPointer && LinkHintChanged == null && _dom.HoverTarget < 0 && _dom.PressedTarget < 0) return true;
        int previous = _dom.HoverTarget;
        int hit = type is "pointerleave" or "pointercancel" ? -1 : Tree.HitTest(new Point(pointer.X, pointer.Y));
        if (pointer.Primary)
        {
            _hoverPoint = hit >= 0 && pointer.Kind != "touch" ? new Point(pointer.X, pointer.Y) : null;
            if (pointer.Kind != "touch") UpdateLinkHint(hit);
        }
        int captured = _script?.PointerTarget(pointer.Id) ?? -1;
        if (captured > 0 && _dom.ComposedConnected(captured)) hit = captured;
        if (hit == 0) hit = _dom.DocumentElement;
        if (pointer.Primary)
        {
            int pressed = type switch
            {
                "pointerdown" when pointer.Button == 0 => hit,
                "pointerup" or "pointercancel" or "pointerleave" => -1,
                _ => _dom.PressedTarget
            };
            if (Tree.SetPointerTargets(hit, pressed)) Request();
        }
        if (!listening) return true;
        UpdateTime(_clock?.Invoke() ?? PageTime);
        var script = _script!;
        if (type == "pointercancel")
        {
            script.DispatchPointer(type, hit > 0 ? hit : previous, pointer);
            hit = -1;
        }
        if (pointer.Primary && hit != previous)
        {
            if (previous > 0)
            {
                var exit = pointer with { Related = hit, Detail = 0 };
                script.DispatchPointer("pointerout", previous, exit);
                script.DispatchPointer("mouseout", previous, exit);
                for (int id = previous; id > 0 && !_dom.FlatContains(id, hit); id = _dom.FlatParent(id))
                {
                    script.DispatchPointer("pointerleave", id, exit);
                    script.DispatchPointer("mouseleave", id, exit);
                }
            }
            if (hit > 0)
            {
                var enter = pointer with { Related = previous, Detail = 0 };
                script.DispatchPointer("pointerover", hit, enter);
                script.DispatchPointer("mouseover", hit, enter);
                EnterBranch(hit, enter);
            }
        }
        if (hit <= 0 || !_dom.ComposedConnected(hit)) return true;
        bool allowed = script.DispatchPointer(type, hit, pointer);
        if (pointer.Primary && allowed && !_cancelledMouseDown)
        {
            string mouse = type switch { "pointerdown" => "mousedown", "pointerup" => "mouseup", _ => "mousemove" };
            allowed = script.DispatchPointer(mouse, hit, pointer with { Button = Math.Max(0, pointer.Button) });
        }
        if (pointer.Primary && type == "pointerdown") _cancelledMouseDown = !allowed;
        return allowed;

        void EnterBranch(int id, PagePointer enter)
        {
            if (id <= 0 || _dom.FlatContains(id, previous)) return;
            EnterBranch(_dom.FlatParent(id), enter);
            script.DispatchPointer("pointerenter", id, enter);
            script.DispatchPointer("mouseenter", id, enter);
        }
    }

    private bool _selecting, _dragged;
    private LayoutTree.ResizeDrag? _resizeDrag;
    private LayoutTree.ScrollBarDrag? _scrollBarDrag;
    private Point _down;
    internal bool PointerDown(Point local, bool shift = false)
    {
        Check();
        _selecting = _dragged = false;
        _resizeDrag = null;
        _scrollBarDrag = null;
        if (!Initialized) return false;
        _dom.SetKeyboardFocus(false);
        _down = local;
        if (Tree.ChoiceMenuContains(local)) return false;
        int target = Tree.HitTest(local);
        _resizeDrag = Tree.PickResizeGrip(target, local);
        if (_resizeDrag.HasValue) return true;
        _scrollBarDrag = Tree.PressScrollBar(target, local);
        if (_scrollBarDrag.HasValue) return _dragged = true;
        if (TryBeginRange(target, local)) return true;
        if (Tree.TextHit(local, target) is not { } hit)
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
        if (UpdateRange(local)) return;
        if (_scrollBarDrag is { } bar)
        {
            Tree.DragScrollBar(bar, local);
            return;
        }
        if (_resizeDrag is { } resize)
        {
            if ((_dragged || _down != local) && Tree.DragResizeGrip(resize, _down, local))
            {
                _dragged = true;
                Request();
            }
            return;
        }
        if (!_selecting || _dom.Selected == null) return;
        if (!_dragged && Math.Abs(_down.X - local.X) + Math.Abs(_down.Y - local.Y) < 3) return;
        _dragged = true;
        if (Tree.TextHit(local) is { } end && end != _dom.Focus) _dom.Select(_dom.Anchor, end);
    }

    internal bool PointerUp(Point local)
    {
        if (FinishRange(local)) return true;
        PointerMove(local);
        _selecting = false;
        _resizeDrag = null;
        _scrollBarDrag = null;
        return _dragged;
    }

    internal void CancelSelectionDrag()
    {
        FinishRange(null);
        _resizeDrag = null;
        _scrollBarDrag = null;
        _selecting = _dragged = false;
    }

    private void ChoiceChanged(int id)
    {
        _dom.SetSelectorState(id, DomTree.SelectorState.Edited, true);
        _script?.DispatchInput("input", id);
        _script?.DispatchInput("change", id);
        Request();
    }

    internal bool KeyUp(string key, bool shift, bool control, AwAUI.UI.KeyEvent? native = null)
    {
        Check();
        if (!Initialized || _script == null) return false;
        UpdateTime(_clock?.Invoke() ?? PageTime);
        int active = Tree.Focused;
        return !_script.DispatchKey(active > 0 ? active : Math.Max(0, _dom.Body), key, shift, control, true,
            native?.PhysicalKey.ToString() ?? "", native == null ? -1 : (int)native.Modifiers, native == null ? 0 : (int)native.Location,
            composing: _textClient?.Composition != null);
    }

    internal void Blur()
    {
        if (!Initialized || _disposed) return;
        Tree.FocusLink(-1, reveal: false);
        _script?.FlushFocus();
    }

    internal bool KeyDown(string key, bool shift = false, bool control = false, Action<string>? copy = null, AwAUI.UI.KeyEvent? native = null)
    {
        Check();
        if (!Initialized) return false;
        if (!control && key is not ("Alt" or "Meta" or "Control" or "Shift")) _dom.SetKeyboardFocus(true);
        UpdateTime(_clock?.Invoke() ?? PageTime);
        Tree.Ensure(true);
        int active = Tree.Focused;
        if (_script != null && !_script.DispatchKey(active > 0 ? active : Math.Max(0, _dom.Body), key, shift, control, false,
            native?.PhysicalKey.ToString() ?? "", native == null ? -1 : (int)native.Modifiers, native == null ? 0 : (int)native.Location,
            native?.IsRepeat == true, _textClient?.Composition != null)) return true;
        if (!control && _textClient?.Composition == null && active == Tree.Focused && ChoiceKey(active, key)) return true;
        if (active > 0 && active == _textControl && active == Tree.Focused &&
            HandleEditingKey(active, key, shift, control, copy)) return true;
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
            case "Tab":
                bool moved = Tree.FocusNext(shift);
                _script?.FlushFocus();
                return moved || Tree.Focused > 0;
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
