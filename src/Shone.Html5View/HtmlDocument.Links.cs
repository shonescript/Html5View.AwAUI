using AwAUI;

namespace Shone.Html5;

public sealed partial class HtmlDocument
{
    /// <summary>Notification only. The document never fetches or opens the address.</summary>
    public event Action<string>? LinkRequested;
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
        int link = LinkAncestor(target);
        if (link < 0) { _dom.ActivateSummary(target); return; }
        if (!_dom.Connected(link)) return;
        var href = _dom.Attribute(link, "href")!.Trim();
        if (href.Length is 0 or > 8192 || href.Any(char.IsControl)) return;
        if (href[0] == '#')
        {
            string fragment = Uri.UnescapeDataString(href[1..]);
            if (fragment.Length == 0) ScrollTo(0);
            else Tree.RevealElement(_dom.ById(fragment), true);
            return;
        }
        // There is no base URL, filesystem resolver, or navigation permission.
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
