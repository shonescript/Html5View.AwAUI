namespace Shone.Html5;

internal sealed partial class DomTree
{
    // Limits are per live value and per document. Values live in the owning DOM, not in a JS mirror.
    private const int MaxFormValueChars = 1 << 20, MaxFormValueCharsPerDocument = 16 << 20;

    internal string FormValue(int id)
    {
        EnsureFormControl(id);
        return At(id).FormValue ?? FormDefaultValue(id);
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
        _formValueChars += value.Length - previousLength;
        node.FormValue = value;
        int selection = node.FormSelectionStart < 0 ? value.Length : Math.Min(node.FormSelectionStart, value.Length);
        node.FormSelectionStart = selection;
        node.FormSelectionEnd = node.FormSelectionEnd < 0 ? selection : Math.Clamp(node.FormSelectionEnd, selection, value.Length);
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

    internal void ResetForm(int form)
    {
        if (!Exists(form) || Tag(form) != "form") throw new ArgumentException("Expected a form element.", nameof(form));
        var pending = new Stack<int>();
        for (int child = FirstChild(form); child >= 0; child = NextSibling(child)) pending.Push(child);
        while (pending.TryPop(out int id))
        {
            if (Tag(id) is "input" or "textarea")
            {
                ref var node = ref At(id);
                if (node.FormValue is { } value)
                {
                    _formValueChars -= value.Length;
                    node.FormValue = null;
                    node.FormSelectionStart = node.FormSelectionEnd = -1;
                    FormValueChanged?.Invoke(id);
                }
            }
            for (int child = FirstChild(id); child >= 0; child = NextSibling(child)) pending.Push(child);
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
