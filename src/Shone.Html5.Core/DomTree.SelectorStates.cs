using System.Text.RegularExpressions;

namespace Shone.Html5;

internal sealed partial class DomTree
{
    // Live interaction state is not a content attribute. Keep the sparse flags on the
    // element even while detached, and never publish them to MutationObserver.
    [Flags]
    internal enum SelectorState : byte
    {
        Defined = 1, CustomError = 2, Edited = 4, Autofill = 8, Indeterminate = 16, Modal = 32
    }

    private readonly Dictionary<int, SelectorState> _selectorStates = [];
    internal event Action<int, SelectorState>? SelectorStateChanged;
    internal event Action<int, int>? TargetChanged;
    private int _fullscreenElement = -1, _pictureInPictureElement = -1;
    internal int FullscreenElement => _fullscreenElement;
    internal int PictureInPictureElement => _pictureInPictureElement;
    internal bool KeyboardFocus { get; private set; } = true;
    private string _targetFragment = "";
    internal int TargetElement { get; private set; } = -1;

    internal int SelectorParent(int id)
    {
        int p = Parent(id);
        return HasShadow && ShadowHost(p) is >= 0 and var host ? host : p;
    }

    internal void SetTargetFragment(string fragment)
    {
        int directive = fragment.IndexOf(":~:", StringComparison.Ordinal);
        if (directive >= 0) fragment = fragment[..directive];
        if (_targetFragment == fragment) return;
        if (_targetFragment.Length == 0) Changed += UpdateTarget;
        if (fragment.Length == 0) Changed -= UpdateTarget;
        _targetFragment = fragment;
        UpdateTarget(0, DomChange.Children, null);
    }

    private void UpdateTarget(int id, DomChange kind, string? name)
    {
        if (kind != DomChange.Children && name != "id") return;
        int previous = TargetElement;
        TargetElement = _targetFragment.Length == 0 ? -1 : ById(_targetFragment);
        if (previous != TargetElement) TargetChanged?.Invoke(previous, TargetElement);
    }

    internal void SetKeyboardFocus(bool keyboard)
    {
        if (KeyboardFocus == keyboard) return;
        KeyboardFocus = keyboard;
        if (FocusTarget > 0) SelectorStateChanged?.Invoke(FocusTarget, 0);
    }

    internal void SetSelectorState(int id, string name, bool enabled)
    {
        if (!IsElement(id)) return;
        switch (name)
        {
            case "fullscreen": SetExclusive(ref _fullscreenElement, id, enabled); break;
            case "picture-in-picture": SetExclusive(ref _pictureInPictureElement, id, enabled); break;
            case "defined": SetSelectorState(id, SelectorState.Defined, enabled); break;
            case "customError": SetSelectorState(id, SelectorState.CustomError, enabled); break;
            case "edited": SetSelectorState(id, SelectorState.Edited, enabled); break;
            case "indeterminate": SetSelectorState(id, SelectorState.Indeterminate, enabled); break;
        }
    }

    private void SetExclusive(ref int current, int id, bool enabled)
    {
        if (enabled == (current == id)) return;
        int previous = current;
        current = enabled ? id : -1;
        if (previous > 0) SelectorStateChanged?.Invoke(previous, 0);
        if (current > 0) SelectorStateChanged?.Invoke(current, 0);
    }

    internal void SetSelectorState(int id, SelectorState state, bool enabled)
    {
        var before = _selectorStates.GetValueOrDefault(id);
        var after = enabled ? before | state : before & ~state;
        if (before == after) return;
        if (after == 0) _selectorStates.Remove(id);
        else _selectorStates[id] = after;
        SelectorStateChanged?.Invoke(id, before ^ after);
    }

    private bool HasSelectorState(int id, SelectorState state) => (_selectorStates.GetValueOrDefault(id) & state) != 0;
    internal bool Modal(int id) => HasSelectorState(id, SelectorState.Modal);
    internal bool Autofilled(int id) => HasSelectorState(id, SelectorState.Autofill);
    internal bool Indeterminate(int id) => HasSelectorState(id, SelectorState.Indeterminate);
    internal bool IsIndeterminateCheckbox(int id) => Tag(id) == "input" && InputType(id) == "checkbox" && Indeterminate(id);

    internal bool Defined(int id)
    {
        string tag = Tag(id);
        return !tag.Contains('-') || !HtmlNode(id) || HasSelectorState(id, SelectorState.Defined) ||
            tag is "annotation-xml" or "color-profile" or "font-face" or "font-face-src" or "font-face-uri" or
                "font-face-format" or "font-face-name" or "missing-glyph";
    }

    internal bool AcceptsRequired(int id) => Tag(id) is "textarea" or "select" ||
        Tag(id) == "input" && InputType(id) is not ("hidden" or "range" or "color" or "button" or "reset" or "submit" or "image");

    internal bool AcceptsPlaceholder(int id) => Tag(id) == "textarea" ||
        Tag(id) == "input" && InputType(id) is "text" or "search" or "tel" or "url" or "email" or "password" or "number";

    internal bool IsTextEntry(int id) => AcceptsPlaceholder(id) ||
        Tag(id) == "input" && InputType(id) is "date" or "month" or "week" or "time" or "datetime-local" ||
        ContentEditable(id);

    private bool ContentEditable(int id)
    {
        for (int n = id; n > 0; n = Parent(n))
        {
            var value = Attribute(n, "contenteditable");
            if (value == null) continue;
            if (value.Length == 0 || value.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                value.Equals("plaintext-only", StringComparison.OrdinalIgnoreCase)) return true;
            if (value.Equals("false", StringComparison.OrdinalIgnoreCase)) return false;
        }
        return false;
    }

    internal bool ReadWrite(int id) => Tag(id) is "input" or "textarea"
        ? AcceptsRequired(id) && (Tag(id) == "textarea" || InputType(id) is not ("checkbox" or "radio" or "file")) &&
            !Disabled(id) && Attribute(id, "readonly") == null
        : ContentEditable(id);

    private bool IsSubmitButton(int id) => Tag(id) == "input" && InputType(id) is "submit" or "image" ||
        Tag(id) == "button" && Attribute(id, "type")?.ToLowerInvariant() is not ("reset" or "button");

    private int GroupRoot(int id, int form)
    {
        if (form >= 0 && Attribute(form, "id") is not { Length: > 0 }) return form;
        while (Parent(id) >= 0) id = Parent(id);
        return id;
    }

    internal bool DefaultControl(int id, ref int budget)
    {
        if (Tag(id) == "option") return Attribute(id, "selected") != null;
        if (Tag(id) == "input" && InputType(id) is "checkbox" or "radio") return Attribute(id, "checked") != null;
        if (!IsSubmitButton(id)) return false;
        int form = FormOwner(id);
        if (form < 0) return false;
        int root = GroupRoot(id, form);
        for (int n = FirstChild(root); n >= 0; n = NextWithin(root, n))
        {
            if (--budget < 0) throw new CssCascade.CssComplexityLimitException();
            if (IsSubmitButton(n) && FormOwner(n) == form) return n == id;
        }
        return false;
    }

    internal IEnumerable<int> RadioPeers(int id, int form, string name)
    {
        int root = GroupRoot(id, form);
        for (int n = root; n >= 0; n = NextWithin(root, n))
            if (n != id && Tag(n) == "input" && Attribute(n, "name") == name && InputType(n) == "radio" && FormOwner(n) == form)
                yield return n;
    }

    private (double Revision, int Root, int Form, string Name, bool Checked, bool Required) _radioGroup;
    private (bool Checked, bool Required) RadioGroup(int id, ref int budget)
    {
        if (Attribute(id, "name") is not { Length: > 0 } name) return (Checked(id), Attribute(id, "required") != null);
        int form = FormOwner(id), root = GroupRoot(id, form);
        var cached = _radioGroup;
        if (cached.Revision == QueryRevision && cached.Root == root && cached.Form == form && cached.Name == name)
            return (cached.Checked, cached.Required);
        bool hasChecked = false, required = false;
        for (int n = root; n >= 0; n = NextWithin(root, n))
        {
            if (--budget < 0) throw new CssCascade.CssComplexityLimitException();
            if (Tag(n) != "input" || Attribute(n, "name") != name || InputType(n) != "radio" || FormOwner(n) != form) continue;
            hasChecked |= Checked(n);
            required |= Attribute(n, "required") != null;
            if (hasChecked && required) break;
        }
        _radioGroup = (QueryRevision, root, form, name, hasChecked, required);
        return (hasChecked, required);
    }

    internal bool IndeterminateControl(int id, ref int budget)
    {
        if (Tag(id) == "progress") return Attribute(id, "value") == null;
        if (Tag(id) != "input") return false;
        return InputType(id) switch
        {
            "checkbox" => Indeterminate(id),
            "radio" => !RadioGroup(id, ref budget).Checked,
            _ => false
        };
    }

    private double NumericAttribute(int id, string type, string name, double fallback)
    {
        double value = HtmlInputValue.Number(type, Attribute(id, name) ?? "");
        return double.IsFinite(value) ? value : fallback;
    }

    internal bool? RangeState(int id)
    {
        if (Tag(id) != "input" || Disabled(id)) return null;
        string type = InputType(id);
        if (type is not ("number" or "range" or "date" or "month" or "week" or "time" or "datetime-local") ||
            type != "range" && Attribute(id, "readonly") != null) return null;
        double min = NumericAttribute(id, type, "min", type == "range" ? 0 : double.NegativeInfinity);
        double max = NumericAttribute(id, type, "max", type == "range" ? 100 : double.PositiveInfinity);
        if (!double.IsFinite(min) && !double.IsFinite(max)) return null;
        double n = HtmlInputValue.Number(type, FormValue(id));
        if (double.IsNaN(n)) return true;
        return type == "time" && min > max ? n >= min || n <= max : n >= min && n <= max;
    }

    internal bool MatchesValidity(int id, string pseudo, ref int budget)
    {
        bool valid = pseudo is "valid" or "user-valid";
        bool user = pseudo is "user-valid" or "user-invalid";
        if (Tag(id) is "form" or "fieldset")
        {
            if (user) return false;
            bool form = Tag(id) == "form";
            int root = form ? GroupRoot(id, id) : id;
            for (int n = FirstChild(root); n >= 0; n = NextWithin(root, n))
            {
                if (--budget < 0) throw new CssCascade.CssComplexityLimitException();
                if (ValidationCandidate(n) && (!form || FormOwner(n) == id) && !ValidControl(n, ref budget)) return !valid;
            }
            return valid;
        }
        if (user && !HasSelectorState(id, SelectorState.Edited)) return false;
        return ValidationCandidate(id) && ValidControl(id, ref budget) == valid;
    }

    private bool ValidationCandidate(int id)
    {
        string tag = Tag(id);
        if (tag is not ("input" or "textarea" or "button" or "select") && !_customControls.Contains(id)) return false;
        if (Disabled(id) || tag == "button" && !IsSubmitButton(id) ||
            tag == "input" && InputType(id) is "hidden" or "reset" or "button") return false;
        if (Attribute(id, "readonly") != null && (tag == "textarea" || tag == "input" &&
            InputType(id) is not ("checkbox" or "radio" or "file" or "color" or "range" or "submit" or "image"))) return false;
        for (int n = Parent(id); n > 0; n = Parent(n)) if (Tag(n) == "datalist") return false;
        return true;
    }

    private bool ValidControl(int id, ref int budget)
    {
        if (HasSelectorState(id, SelectorState.CustomError)) return false;
        bool required = AcceptsRequired(id) && Attribute(id, "required") != null;
        string tag = Tag(id);
        if (tag == "select")
        {
            if (!required) return true;
            int selected = SelectedOption(id);
            if (selected < 0) return false;
            return Attribute(id, "multiple") != null || int.TryParse(Attribute(id, "size"), out var size) && size > 1 ||
                Parent(selected) != id || Options(id).FirstOrDefault(-1) != selected ||
                (Attribute(selected, "value") ?? TextContent(selected).Trim()).Length > 0;
        }
        if (tag is not ("input" or "textarea")) return true;
        string type = tag == "textarea" ? tag : InputType(id);
        if (type == "checkbox") return !required || Checked(id);
        if (type == "radio")
        {
            var group = RadioGroup(id, ref budget);
            return !group.Required || group.Checked;
        }
        string value = FormValue(id);
        if (value.Length == 0) return !required;
        if (type is "number" or "range" or "date" or "month" or "week" or "time" or "datetime-local")
        {
            double n = HtmlInputValue.Number(type, value);
            if (!double.IsFinite(n) || RangeState(id) == false) return false;
            if (string.Equals(Attribute(id, "step"), "any", StringComparison.OrdinalIgnoreCase)) return true;
            double origin = NumericAttribute(id, type, "min", NumericAttribute(id, type, "value", type == "week" ? -259200000 : 0));
            double step = NumericAttribute(id, "number", "step", 0);
            if (step <= 0) step = type is "time" or "datetime-local" ? 60 : 1;
            step *= type switch { "date" => 86400000, "week" => 604800000, "time" or "datetime-local" => 1000, _ => 1 };
            double units = (n - origin) / step;
            return Math.Abs(units - Math.Round(units)) <= 1e-8;
        }
        if (type is not ("text" or "textarea" or "search" or "url" or "tel" or "email" or "password")) return true;
        if (int.TryParse(Attribute(id, "minlength"), out int min) && value.Length < min ||
            int.TryParse(Attribute(id, "maxlength"), out int max) && max >= 0 && value.Length > max) return false;
        if (type == "url" && !Uri.TryCreate(value, UriKind.Absolute, out _)) return false;
        string? pattern = tag == "input" ? Attribute(id, "pattern") : null;
        if (pattern is { Length: > 4096 }) pattern = null;
        if (type != "email" && pattern == null) return true;
        var remaining = value.AsSpan();
        bool multiple = type == "email" && Attribute(id, "multiple") != null;
        while (true)
        {
            if (--budget < 0) throw new CssCascade.CssComplexityLimitException();
            int comma = multiple ? remaining.IndexOf(',') : -1;
            var part = comma < 0 ? remaining : remaining[..comma];
            if (type == "email" && !ValidEmail(part.Trim())) return false;
            if (pattern != null)
            {
                try
                {
                    if (!Regex.IsMatch(part, @"\A(?:" + pattern + @")\z", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(10))) return false;
                }
                catch (ArgumentException) { pattern = null; }
                catch (RegexMatchTimeoutException) { return false; }
            }
            if (comma < 0) return true;
            remaining = remaining[(comma + 1)..];
        }
    }

    private static bool ValidEmail(ReadOnlySpan<char> email)
    {
        int at = email.IndexOf('@');
        if (at <= 0 || email[..at].ContainsAnyExcept("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.!#$%&'*+/=?^_`{|}~-")) return false;
        var domain = email[(at + 1)..];
        foreach (var range in domain.Split('.'))
        {
            var label = domain[range];
            if (label.Length is < 1 or > 63 || label[0] == '-' || label[^1] == '-' ||
                label.ContainsAnyExcept("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-")) return false;
        }
        return !domain.IsEmpty;
    }
}
