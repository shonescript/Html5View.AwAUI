using AwAUI;

namespace Shone.Html5;

public sealed partial class HtmlDocument
{
    // Hosts that implement their own suggestion UI continue to receive picker requests.
    internal bool UseInlineSuggestions { get; set; }
    private bool InlineSuggestionsEnabled => UseInlineSuggestions ||
        InputPickerOpening == null && InputPickerRequested == null;

    private bool ShowChoices(int id, bool filter = false)
    {
        bool opened = Tree.OpenChoiceMenu(id, filter);
        Request();
        return opened;
    }

    private bool PickChoice(Point? point)
    {
        int id = Tree.ChoiceMenuOwner;
        if (id < 0) return false;
        if (point is { } p && !Tree.ChoiceMenuContains(p))
        {
            bool toggle = Tree.Geometry(id).Contains(p);
            Tree.CloseChoiceMenu();
            Request();
            return toggle;
        }
        if (Tree.CommitChoiceMenu(point)) ChoiceChanged(id);
        Request();
        return true;
    }

    private bool ChoiceKey(int active, string key)
    {
        if (Tree.ChoiceMenuOwner > 0)
        {
            if (key is "Tab" or "Escape" || key == "Enter" && !Tree.ChoiceMenuHighlighted)
            {
                Tree.CloseChoiceMenu();
                Request();
                return key == "Escape";
            }
            if (Tree.MoveChoiceMenu(key)) { Request(); return true; }
            if (key == "Enter" || key is " " or "Space" && Tree.IsDropdown(active)) return PickChoice(null);
        }
        else if (active > 0 && (key is "Enter" or " " or "Space" or "F4" && Tree.IsDropdown(active) ||
            key == "ArrowDown" && InlineSuggestionsEnabled && Tree.SuggestionList(active) >= 0))
            return ShowChoices(active);
        return false;
    }

    private int _dragRange = -1;
    private string? _rangeInitial;

    private bool IsRange(int id) => id > 0 && _dom.Tag(id) == "input" && _dom.InputType(id) == "range" &&
        _dom.ComposedConnected(id) && !_dom.Disabled(id);

    private bool TryBeginRange(int target, Point local)
    {
        if (!IsRange(target)) return false;
        _dragRange = target;
        _rangeInitial = _dom.FormValue(target);
        Tree.FocusLink(target, reveal: false);
        _script?.FlushFocus();
        UpdateRange(local);
        return true;
    }

    private bool UpdateRange(Point local)
    {
        int id = _dragRange;
        if (id < 0) return false;
        if (IsRange(id) && Tree.ChangeChoice(id, local))
        {
            _dom.SetSelectorState(id, DomTree.SelectorState.Edited, true);
            _script?.DispatchInput("input", id);
            Request();
        }
        return true;
    }

    private bool FinishRange(Point? local)
    {
        int id = _dragRange;
        if (id < 0) return false;
        if (local is { } point) UpdateRange(point);
        string? initial = _rangeInitial;
        _dragRange = -1;
        _rangeInitial = null;
        if (local.HasValue && IsRange(id) && initial != _dom.FormValue(id))
            _script?.DispatchInput("change", id);
        return true;
    }
}
