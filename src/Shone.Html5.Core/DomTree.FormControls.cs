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
