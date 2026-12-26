using AwAUI;
using AwAUI.Graphics;
using AwAUI.Text;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    // A native form popup is viewport-relative, above fixed content. Keep it
    // out of the page's layout, scroll extent and retained document bands.
    private readonly record struct MenuItem(int Node, string Label, bool Disabled, bool Heading, bool Indent);
    private sealed class ChoiceMenu(int owner, int source, Rect bounds, float line, int rows, List<MenuItem> items)
    {
        internal readonly int Owner = owner, Source = source, Rows = rows;
        internal readonly Rect Bounds = bounds;
        internal readonly float Line = line;
        internal readonly List<MenuItem> Items = items;
        internal readonly Dictionary<int, ControlText> Labels = [];
        internal int Start, Highlight = -1;

        internal int At(Point point)
        {
            int offset = (int)MathF.Floor((point.Y - Bounds.Top - 1) / Line);
            return Bounds.Contains(point) && (uint)offset < Rows ? Start + offset : -1;
        }

        internal void HighlightRow(int index)
        {
            Highlight = index;
            if (index >= 0) Start = Math.Clamp(Start, Math.Max(0, index - Rows + 1), index);
        }
    }

    private ChoiceMenu? _choiceMenu;
    internal int ChoiceMenuOwner => _choiceMenu?.Owner ?? -1;
    internal bool ChoiceMenuHighlighted => _choiceMenu is { Highlight: >= 0 };
    internal bool ChoiceMenuContains(Point point) => _choiceMenu?.Bounds.Contains(point) == true;
    internal bool IsDropdown(int id) => _dom.Tag(id) == "select" &&
        _dom.Attribute(id, "multiple") == null && SelectRows(id) == 1;

    internal int SuggestionList(int id)
    {
        if (_dom.Tag(id) != "input" || _dom.Attribute(id, "list") is not { Length: > 0 } key ||
            !_dom.IsEditable(id) || InputType(id) == "password") return -1;
        int root = id;
        while (_dom.Parent(root) >= 0) root = _dom.Parent(root);
        int list = _dom.ScopedId(root, key);
        return _dom.Tag(list) == "datalist" ? list : -1;
    }

    internal bool CloseChoiceMenu()
    {
        if (_choiceMenu is not { } menu) return false;
        _choiceMenu = null;
        Damage(menu.Bounds, true);
        return true;
    }

    private void DismissChangedMenu(int id, DomChange kind, string? name)
    {
        if (_choiceMenu is not { } menu) return;
        if (kind == DomChange.Children && (!_dom.ComposedConnected(menu.Owner) || !_dom.ComposedConnected(menu.Source)) ||
            id == menu.Owner && name is "type" or "list" or "readonly" or "multiple" or "size" ||
            name is "hidden" or "inert" or "disabled" && _dom.FlatContains(id, menu.Owner))
        {
            CloseChoiceMenu();
            return;
        }
        if (kind == DomChange.Attribute && name is not ("id" or "label" or "value" or "disabled" or "selected" or "hidden"))
            return;
        // The displayed rows are a snapshot. A changed option or optgroup must
        // never let a stale label commit a different value.
        for (int node = id; node > 0; node = _dom.Parent(node))
            if (node == menu.Source) { CloseChoiceMenu(); return; }
    }

    internal bool OpenChoiceMenu(int id, bool filter = false)
    {
        CloseChoiceMenu();
        Ensure(true);
        if (!HasBox(id) || _dom.Disabled(id) || _boxes[id].Style.Invisible) return false;
        bool select = IsDropdown(id);
        int source = select ? id : SuggestionList(id);
        if (source < 0) return false;
        var anchor = Geometry(id);
        if (!anchor.Intersects(Screen)) return false;
        ref readonly var style = ref _boxes[id].Style;
        float line = Math.Clamp(MathF.Ceiling(style.LineHeight) + 7, 22, 96);
        string query = filter && !select ? _dom.FormValue(id) : "";
        List<MenuItem> items = [];
        int selected = select ? _dom.SelectedOption(id) : -1;
        int highlight = -1, lastGroup = -1, scanned = 0, remaining = 65536;
        foreach (int option in _dom.Options(source))
        {
            if (++scanned > 4096 || items.Count >= 1024 || remaining <= 0) break;
            int group = _dom.Parent(option);
            bool grouped = _dom.Tag(group) == "optgroup";
            if (_dom.Attribute(option, "hidden") != null || grouped && _dom.Attribute(group, "hidden") != null)
                continue;
            bool disabled = _dom.OptionDisabled(option);
            string text = OptionLabel(option);
            if (!select)
            {
                if (disabled) continue;
                string value = SuggestionValue(id, option);
                if (value.Length == 0 || query.Length != 0 && !value.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !text.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                text = text.Length == 0 || text == value ? value : value + "   " + text;
            }
            else if (grouped && group != lastGroup && _dom.Attribute(group, "label") is { Length: > 0 } label)
            {
                if (label.Length > remaining) break;
                remaining -= label.Length;
                items.Add(new(group, label, true, true, false));
            }
            if (text.Length > remaining) break;
            remaining -= text.Length;
            lastGroup = group;
            if (selected == option && !disabled) highlight = items.Count;
            items.Add(new(option, text, disabled, false, grouped));
        }
        if (items.Count == 0) return false;
        float roomBelow = Screen.Bottom - anchor.Bottom, roomAbove = anchor.Top;
        int rows = Math.Min(Math.Min(items.Count, 12), (int)((Math.Max(roomBelow, roomAbove) - 2) / line));
        if (rows < 1) return false;
        float height = line * rows + 2;
        float width = Math.Min(Screen.Width, Math.Max(anchor.Width, Math.Min(320, style.FontSize * 12)));
        float left = Math.Clamp(anchor.Left, 0, Screen.Width - width);
        float top = roomBelow >= height ? anchor.Bottom : anchor.Top - height;
        _choiceMenu = new ChoiceMenu(id, source, new Rect(left, top, width, height), line, rows, items);
        _choiceMenu.HighlightRow(highlight);
        Damage(_choiceMenu.Bounds, true);
        return true;
    }

    private string SuggestionValue(int id, int option) => _dom.SanitizeInput(id,
        _dom.Attribute(option, "value") ?? _dom.TextContent(option).Trim());

    internal bool HoverChoiceMenu(Point point)
    {
        if (_choiceMenu is not { } menu || menu.At(point) is not (>= 0 and var index) ||
            menu.Items[index].Disabled || index == menu.Highlight) return false;
        menu.HighlightRow(index);
        Damage(menu.Bounds, true);
        return true;
    }

    internal void ScrollChoiceMenu(float delta, bool pages)
    {
        if (_choiceMenu is not { } menu || delta == 0 || !float.IsFinite(delta)) return;
        float distance = pages ? delta * menu.Rows : delta / menu.Line;
        menu.Start = (int)Math.Clamp(menu.Start + Math.Sign(delta) * Math.Max(1, MathF.Round(Math.Abs(distance))),
            0, menu.Items.Count - menu.Rows);
        Damage(menu.Bounds, true);
    }

    internal bool MoveChoiceMenu(string key)
    {
        if (_choiceMenu is not { } menu || key is not ("ArrowUp" or "ArrowDown" or "Home" or "End")) return false;
        if (menu.Source != menu.Owner && key is "Home" or "End") return false;
        int direction = key is "ArrowUp" or "End" ? -1 : 1;
        int next = key is "Home" or "End" || menu.Highlight < 0 ?
            direction > 0 ? 0 : menu.Items.Count - 1 : menu.Highlight + direction;
        for (; (uint)next < menu.Items.Count; next += direction)
        {
            if (menu.Items[next].Disabled) continue;
            menu.HighlightRow(next);
            Damage(menu.Bounds, true);
            break;
        }
        return true;
    }

    internal bool CommitChoiceMenu(Point? point)
    {
        if (_choiceMenu is not { } menu) return false;
        int index = point is { } p ? menu.At(p) : menu.Highlight;
        if ((uint)index >= menu.Items.Count || menu.Items[index].Disabled) return false;
        CloseChoiceMenu();
        int id = menu.Owner, option = menu.Items[index].Node;
        if (!_dom.ComposedConnected(id) || _dom.Disabled(id) || _dom.OptionDisabled(option) ||
            !_dom.Options(menu.Source).Contains(option)) return false;
        if (menu.Source != id)
        {
            if (SuggestionList(id) != menu.Source) return false;
            string value = SuggestionValue(id, option);
            if (value.Length is 0 or > 65536 || value == _dom.FormValue(id)) return false;
            _dom.SetScriptValue(id, value);
            return true;
        }
        if (!IsDropdown(id) || _dom.SelectedOption(id) == option) return false;
        foreach (int item in _dom.Options(id))
            if (item == option || _dom.Checked(item)) _dom.SetChecked(item, item == option);
        return true;
    }

    private void PaintChoiceMenu(DrawingContext dc, Rect clip)
    {
        if (_choiceMenu is not { } menu || !menu.Bounds.Intersects(clip)) return;
        var bounds = menu.Bounds;
        Flush(dc);
        dc.Save();
        dc.ClipRect(bounds);
        dc.FillRect(bounds, Color.FromRgb(100, 110, 125));
        dc.FillRect(bounds.Inflate(-1), Color.White);
        var style = _boxes[menu.Owner].Style with { WhiteSpace = WhiteSpace.NoWrap };
        for (int i = 0; i < menu.Rows; i++)
        {
            int index = menu.Start + i;
            var item = menu.Items[index];
            var row = new Rect(bounds.Left + 1, bounds.Top + 1 + i * menu.Line, bounds.Width - 2, menu.Line);
            if (!row.Intersects(clip)) continue;
            if (index == menu.Highlight) dc.FillRect(row, Color.FromRgb(24, 103, 207));
            var text = ChoiceLabel(item.Node, item.Label, item.Heading ? style with { FontWeight = 700 } : style, menu.Labels);
            var ink = index == menu.Highlight ? Color.White : item.Disabled && !item.Heading ?
                Color.FromRgb(130, 130, 130) : Color.Black;
            text.Layout.Paint(dc, new Point(row.Left + (item.Indent ? 20 : 6), row.Top + (menu.Line - text.Layout.Height) / 2), new Paint(ink));
        }
        if (menu.Items.Count > menu.Rows)
        {
            float unit = (bounds.Height - 2) / menu.Items.Count;
            dc.FillRect(new Rect(bounds.Right - 6, bounds.Top + 1 + menu.Start * unit, 5, Math.Max(4, menu.Rows * unit)),
                Color.FromRgb(135, 143, 155));
        }
        dc.Restore();
    }
}
