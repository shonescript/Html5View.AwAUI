namespace Shone.Html5;

public sealed partial class LayoutTree
{
    private void SelectorStateChanged(int id, DomTree.SelectorState state)
    {
        if (_all || !_dom.ComposedConnected(id)) return;
        if ((state & DomTree.SelectorState.Indeterminate) != 0) ChangedPixels(id);
        if (state is DomTree.SelectorState.Edited or DomTree.SelectorState.Autofill && !_css.UsesControlState && !_dom.HasShadow) return;
        StateChanged(id);
        if ((state & DomTree.SelectorState.CustomError) != 0) InvalidateFormGroup(id);
    }

    private void TargetChanged(int previous, int current)
    {
        if (_all || !_css.UsesTarget && !_dom.HasShadow) return;
        if (_css.UsesTargetWithin || _dom.HasShadow) InvalidateBranches(previous, current);
        // When one target contains the other, the shared ancestor can still
        // gain or lose :target even though its :target-within is unchanged.
        StateChanged(previous);
        StateChanged(current);
    }

    private void InvalidateHostContexts(int id, string? name = null)
    {
        if (_hostContexts.Count == 0) return;
        // An empty string represents several attributes changed in this turn.
        if (_contextChanges.TryGetValue(id, out var previous) && previous != name)
            name = previous == null ? name : name == null ? previous : "";
        _contextChanges[id] = name;
    }

    private void FlushHostContexts()
    {
        if (!_all) foreach (int host in _hostContexts)
        {
            int root = _dom.ShadowRootOf(host);
            if (!_scopes.TryGetValue(root, out var scope)) continue;
            for (int n = host; n > 0; n = _dom.SelectorParent(n))
            {
                if (!_contextChanges.TryGetValue(n, out var name) || name != "" && !scope.ContextDependsOn(name)) continue;
                InvalidateShadowSelectors(root);
                break;
            }
        }
        _contextChanges.Clear();
    }

    private void InvalidateOrdinals(int id)
    {
        if (!_css.UsesFilteredOrdinals) return;
        int parent = _dom.FlatParent(id);
        if (parent < 0) return;
        InvalidateSelectors(parent);
    }

    private void InvalidateRelations(int id, bool branch = false, string? changedAttribute = null)
    {
        if (!_css.Relational) return;
        // RelativeMatch walks DOM children, so a document :has() cannot
        // observe mutations in a shadow tree. Pointer/focus changes can
        // additionally toggle :hover or :focus-within on the host itself.
        if (!branch && _dom.ShadowScope(id) >= 0) return;
        // :has() can only affect the changed node's ancestor chain, plus
        // preceding siblings when a relative selector begins with + or ~.
        for (int n = id; n > 0; n = branch ? _dom.FlatParent(n) : _dom.Parent(n))
        {
            Visit(n);
            if (!_css.RelationalSiblings) continue;
            for (int sibling = _dom.PreviousSibling(n); sibling > 0; sibling = _dom.PreviousSibling(sibling))
                Visit(sibling);
        }

        void Visit(int candidate)
        {
            if (!_dom.IsElement(candidate) || !_css.RelationalSubject(candidate, changedAttribute)) return;
            _style.Add(candidate);
            if (_css.RelationalDescendants)
            {
                InvalidateSelectors(candidate);
                InvalidateFollowing(candidate);
            }
            InvalidateOrdinals(candidate);
        }
    }

    private void InvalidateFormGroup(int id)
    {
        if (_all || !_css.UsesFormAggregate && !_dom.HasShadow) return;
        int form = _dom.Tag(id) == "form" ? id : _dom.FormOwner(id);
        if (form > 0) StateChanged(form);
        for (int n = id; n > 0; n = _dom.Parent(n))
        {
            if (_dom.Tag(n) is "fieldset" or "select") StateChanged(n);
            if (n == form) break;
        }
        // External radio buttons can share a form owner without being in the
        // form subtree. An unowned group can span the whole document.
        if (_dom.Tag(id) != "input" || _dom.InputType(id) != "radio" ||
            _dom.Attribute(id, "name") is not { Length: > 0 } name ||
            form > 0 && _dom.Attribute(form, "id") is not { Length: > 0 }) return;
        foreach (int radio in _dom.RadioPeers(id, form, name)) StateChanged(radio);
    }

    private void InvalidateAutomaticDirection(int id)
    {
        if (!_css.UsesDirection) return;
        for (int n = id; n > 0; n = _dom.SelectorParent(n))
        {
            var dir = _dom.Attribute(n, "dir");
            if (string.Equals(dir, "auto", StringComparison.OrdinalIgnoreCase) || _dom.Tag(n) == "bdi")
                StateChanged(n);
            if (dir != null || _dom.Tag(n) == "bdi") return;
        }
    }
}
