namespace Shone.Html5;

internal sealed partial class DomTree
{
    // Limits are per live value and per document. Values live in the owning DOM, not in a JS mirror.
    private const int MaxFormValueChars = 1 << 20, MaxFormValueCharsPerDocument = 16 << 20;
    private readonly Dictionary<int, int> _inputRevisions = [];
    internal int InputRevision(int id) => _inputRevisions.GetValueOrDefault(id);
    private void BumpInputRevision(int id) => _inputRevisions[id] = checked(InputRevision(id) + 1);

    internal string FormValue(int id)
    {
        EnsureFormControl(id);
        if (Tag(id) == "textarea") return At(id).FormValue ?? FormDefaultValue(id);
        string type = InputType(id);
        if (type == "file") return At(id).FormValue ?? "";
        if (type is "checkbox" or "radio") return Attribute(id, "value") ?? "on";
        if (type is "hidden" or "submit" or "reset" or "button" or "image") return FormDefaultValue(id);
        if (At(id).FormValue is { } live) return type == "range" ? SanitizeInput(id, live) : live;
        return SanitizeInput(id, FormDefaultValue(id));
    }

    internal string FormDefaultValue(int id)
    {
        EnsureFormControl(id);
        string value = Tag(id) == "input" ? Attribute(id, "value") ?? string.Empty : TextContent(id);
        if (value.Length > MaxFormValueChars) throw new InvalidOperationException("Form control default value limit exceeded.");
        return value;
    }

    internal void SetFormValue(int id, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        EnsureFormControl(id);
        if (value.Length > MaxFormValueChars) throw new InvalidOperationException("Form control value limit exceeded.");
        ref var node = ref At(id);
        int previousLength = node.FormValue?.Length ?? 0;
        if (value.Length > MaxFormValueCharsPerDocument - (_formValueChars - previousLength))
            throw new InvalidOperationException("Document form value budget exceeded.");
        if (node.FormValue == value) return;
        SetSelectorState(id, SelectorState.Autofill, false);
        _formValueChars += value.Length - previousLength;
        node.FormValue = value;
        if (node.Tag == "input") BumpInputRevision(id);
        int selection = node.FormSelectionStart < 0 ? value.Length : Math.Min(node.FormSelectionStart, value.Length);
        node.FormSelectionStart = selection;
        node.FormSelectionEnd = node.FormSelectionEnd < 0 ? selection : Math.Clamp(node.FormSelectionEnd, selection, value.Length);
        FormValueChanged?.Invoke(id);
    }

    internal void SetScriptValue(int id, string value)
    {
        if (Tag(id) == "input")
        {
            if (InputType(id) is "checkbox" or "radio" or "hidden" or "submit" or "reset" or "button" or "image")
            {
                SetFormDefaultValue(id, value);
                return;
            }
            value = SanitizeInput(id, value);
        }
        bool changed = FormValue(id) != value;
        SetFormValue(id, value);
        if (changed) SetFormSelection(id, value.Length, value.Length);
    }

    private void ChangeInputType(int id, string? oldType)
    {
        string from = HtmlInputValue.Type(oldType), to = InputType(id);
        if (from == to) return;
        SetSelectorState(id, SelectorState.Autofill, false);
        BumpInputRevision(id);
        if (At(id).FormValue is not { } value) return;
        _formValueChars -= value.Length;
        At(id).FormValue = null;
        if (from != "file" && to != "file")
        {
            if (to is "checkbox" or "radio" or "hidden" or "submit" or "reset" or "button" or "image")
            {
                if (value.Length != 0) SetFormDefaultValue(id, value);
            }
            else SetFormValue(id, SanitizeInput(id, value));
        }
        FormValueChanged?.Invoke(id);
    }

    internal (int Start, int End) FormSelection(int id)
    {
        EnsureFormControl(id);
        int length = FormValue(id).Length;
        ref var node = ref At(id);
        int end = node.FormSelectionEnd < 0 ? length : Math.Clamp(node.FormSelectionEnd, 0, length);
        int start = node.FormSelectionStart < 0 ? end : Math.Clamp(node.FormSelectionStart, 0, end);
        return (start, end);
    }

    internal void SetFormSelection(int id, int start, int end)
    {
        EnsureFormControl(id);
        int length = FormValue(id).Length;
        ref var node = ref At(id);
        node.FormSelectionStart = Math.Clamp(start, 0, length);
        node.FormSelectionEnd = Math.Clamp(end, node.FormSelectionStart, length);
    }

    internal bool Checked(int id) => At(id).Checked ?? Attribute(id, Tag(id) == "option" ? "selected" : "checked") != null;
    internal bool SelectionDirty(int id) => At(id).Checked.HasValue;

    internal void SetChecked(int id, bool value)
    {
        if (Tag(id) is not ("input" or "option")) throw new ArgumentException("Expected input or option.", nameof(id));
        if (At(id).Checked == value) return;
        At(id).Checked = value;
        NotifyChoice(id);
    }

    internal int HoverTarget { get; set; } = -1;
    internal int PressedTarget { get; set; } = -1;
    internal int FocusTarget { get; set; } = -1;

    internal bool HasFocusWithin(int id) => FlatContains(id, FocusTarget);

    internal bool FlatContains(int id, int child)
    {
        for (int current = child; current > 0; current = FlatParent(current))
            if (id == current) return true;
        return false;
    }

    internal bool CanDisable(int id) => Tag(id) is "input" or "button" or "select" or "textarea" or
        "fieldset" or "optgroup" or "option" || _customControls.Contains(id);

    internal bool Disabled(int id)
    {
        if (Tag(id) == "option") return OptionDisabled(id);
        if (Attribute(id, "disabled") != null) return true;
        if (Tag(id) == "optgroup") return false;
        // A disabled fieldset exempts descendants of its first legend.
        for (int child = id, p = Parent(id); p > 0; child = p, p = Parent(p))
        {
            if (Tag(p) != "fieldset" || Attribute(p, "disabled") == null) continue;
            if (Tag(child) != "legend") return true;
            for (int prev = PreviousSibling(child); prev > 0; prev = PreviousSibling(prev))
                if (Tag(prev) == "legend") return true;
        }
        return false;
    }

    internal bool IsChecked(int id)
    {
        if (Tag(id) == "input") return Attribute(id, "type")?.ToLowerInvariant() is "checkbox" or "radio" && Checked(id);
        if (Tag(id) != "option") return false;
        int owner = Parent(id);
        if (Tag(owner) == "optgroup") owner = Parent(owner);
        return Tag(owner) == "select" && Attribute(owner, "multiple") == null ? SelectedOption(owner) == id : Checked(id);
    }

    internal bool IsEditable(int id) => !Disabled(id) && Attribute(id,"readonly") == null &&
        (Tag(id) == "textarea" || Tag(id) == "input" && Attribute(id,"type")?.ToLowerInvariant() is
            null or "" or "text" or "search" or "tel" or "url" or "email" or "password" or "number");

    private void NotifyChoice(int id)
    {
        _attributeRevision++;
        if (Tag(id) == "option")
            while (id > 0 && Tag(id) != "select") id = Parent(id);
        if (id > 0) FormValueChanged?.Invoke(id);
    }

    internal void ActivateChoice(int id)
    {
        if (Tag(id) != "input" || Disabled(id)) return;
        string? type = Attribute(id,"type")?.ToLowerInvariant();
        if (type == "checkbox")
        {
            SetSelectorState(id, SelectorState.Indeterminate, false);
            SetChecked(id,!Checked(id));
            SetSelectorState(id, SelectorState.Edited, true);
        }
        if (type != "radio" || Checked(id)) return;
        if (Attribute(id,"name") is { Length: > 0 } name)
        {
            int form = FormOwner(id);
            int root = id;
            while (Parent(root) >= 0) root = Parent(root);
            for (int i=FirstChild(root); i>=0; i=NextWithin(root,i))
                if (i!=id && Tag(i)=="input" && Attribute(i,"name")==name && Checked(i) &&
                    string.Equals(Attribute(i,"type"),"radio",StringComparison.OrdinalIgnoreCase) && FormOwner(i)==form)
                    SetChecked(i,false);
        }
        SetChecked(id,true);
        SetSelectorState(id, SelectorState.Edited, true);
    }

    internal IEnumerable<int> Options(int id)
    {
        for (int i=FirstChild(id);i>=0;i=NextWithin(id,i))
            if (Tag(i)=="option" && !IsSvg(i)) yield return i;
    }

    internal bool OptionDisabled(int id) => Attribute(id,"disabled")!=null ||
        Tag(Parent(id))=="optgroup" && Attribute(Parent(id),"disabled")!=null;

    private int _cachedSelect = -1, _cachedOption;
    private double _cachedSelectionRevision = -1;

    internal int SelectedOption(int id)
    {
        if (_cachedSelect == id && _cachedSelectionRevision == QueryRevision) return _cachedOption;
        _cachedSelect = id;
        _cachedSelectionRevision = QueryRevision;
        int first=-1,selected=-1;
        bool dirty=false;
        foreach (int option in Options(id))
        {
            if (first<0 && !OptionDisabled(option)) first=option;
            if (Checked(option)) selected=option;
            dirty |= SelectionDirty(option);
        }
        return _cachedOption = selected>=0 || dirty || Attribute(id,"multiple")!=null || int.TryParse(Attribute(id,"size"),out int n) && n>1
            ? selected : first;
    }

    internal int FormOwner(int id)
    {
        if (Attribute(id,"form") is { } key)
        {
            if (key.Length==0) return -1;
            int root=id;
            while (Parent(root)>=0) root=Parent(root);
            int candidate=root==0 ? ById(key) : ScopedId(root,key);
            return Tag(candidate)=="form" ? candidate : -1;
        }
        for(int i=Parent(id); i>=0; i=Parent(i)) if(Tag(i)=="form") return i;
        return -1;
    }

    private readonly HashSet<int> _customControls = [];
    private readonly Dictionary<int,HashSet<string>> _customStates = [];

    internal void RegisterControl(int id)
    {
        if (IsElement(id) && Tag(id).Contains('-') && _customControls.Add(id)) _attributeRevision++;
    }

    internal bool HasCustomState(int id, string key) => _customStates.TryGetValue(id, out var states) && states.Contains(key);

    internal void SetCustomState(int id, string key, bool enabled)
    {
        if (!IsElement(id) || !Tag(id).Contains('-') || key.Length > 128) throw new ArgumentException("Invalid custom state.");
        if (!_customStates.TryGetValue(id, out var states))
        {
            if (!enabled) return;
            _customStates[id] = states = new(StringComparer.Ordinal);
        }
        if (enabled && states.Count >= 128 && !states.Contains(key)) throw new InvalidOperationException("Custom state limit exceeded.");
        if (!(enabled ? states.Add(key) : states.Remove(key))) return;
        if (states.Count == 0) _customStates.Remove(id);
        SelectorStateChanged?.Invoke(id, 0);
    }

    internal IEnumerable<int> FormControls(int form)
    {
        if (!Exists(form) || Tag(form) != "form") throw new ArgumentException("Expected a form element.", nameof(form));
        int root=form;
        if(Attribute(form,"id") is {Length:>0})
            while(Parent(root)>=0) root=Parent(root);
        for(int id=FirstChild(root); id>=0; id=NextWithin(root,id))
            if((Tag(id) is "input" or "textarea" or "button" or "select" or "fieldset" or "output" or "object" || _customControls.Contains(id)) &&
                !IsSvg(id) && !(Tag(id) == "input" && string.Equals(Attribute(id,"type"),"image",StringComparison.OrdinalIgnoreCase)) && FormOwner(id)==form)
                yield return id;
    }

    internal void ResetForm(int form)
    {
        foreach(int id in FormControls(form))
        {
            SetSelectorState(id, SelectorState.Autofill | SelectorState.Edited, false);
            if(Tag(id)=="select")
            {
                for(int option=FirstChild(id);option>=0;option=NextWithin(id,option))
                    if(Tag(option)=="option")At(option).Checked=null;
                _attributeRevision++;
                FormValueChanged?.Invoke(id);
            }
            else if (Tag(id) is "input" or "textarea")
            {
                if (Tag(id) == "input") BumpInputRevision(id);
                ref var node = ref At(id);
                if (node.Checked.HasValue) { node.Checked = null; NotifyChoice(id); }
                node.FormSelectionStart = node.FormSelectionEnd = -1;
                if (node.FormValue is { } value)
                {
                    _formValueChars -= value.Length;
                    node.FormValue = null;
                    FormValueChanged?.Invoke(id);
                }
            }
        }
    }

    internal void SetFormDefaultValue(int id, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        EnsureFormControl(id);
        if (value.Length > MaxFormValueChars) throw new InvalidOperationException("Form control default value limit exceeded.");
        if (Tag(id) == "input") SetAttribute(id, "value", value);
        else SetText(id, value);
    }

    private void EnsureFormControl(int id)
    {
        if (!Exists(id) || Tag(id) is not ("input" or "textarea"))
            throw new ArgumentException("Expected an input or textarea element.", nameof(id));
    }
}
