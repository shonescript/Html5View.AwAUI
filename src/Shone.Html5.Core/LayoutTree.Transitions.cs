namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    private const int MaxTransitions = 1024;
    private readonly Dictionary<int, StyleTransition> _transitions = [];
    private double _transitionTime;

    private readonly record struct StyleTransition(
        double Start, float Duration, byte Properties, byte ConfiguredProperties,
        float FromOpacity, float ToOpacity,
        float FromX, float ToX, float FromY, float ToY);

    internal bool HasTransitions => _transitions.Count != 0;
    internal void ClearTransitions() => _transitions.Clear();

    // Called by the document owner at each controlled AdvanceFrame; no independent timer is armed.
    internal void SetTransitionTime(double timestamp) => _transitionTime = timestamp;

    // Resolve calls this after computing the CSS target and before comparing/assigning Box.Style.
    // If the bounded table is full, the style change is applied immediately.
    private BoxStyle TransitionStyle(int id, BoxStyle before, BoxStyle target)
    {
        if (_transitions.TryGetValue(id, out var active))
        {
            if (active.ToOpacity == target.Opacity && active.ToX == target.TranslateX && active.ToY == target.TranslateY &&
                active.ConfiguredProperties == target.TransitionProperties && active.Duration == target.TransitionDuration)
                return Sample(target, active, _transitionTime, out _);
            _transitions.Remove(id);
        }

        byte properties = target.TransitionProperties;
        if (!_hasResolved || target.TransitionDuration <= 0 || properties == 0) return target;

        bool opacityChanged = before.Opacity != target.Opacity && (properties & 1) != 0;
        bool translateChanged = (before.TranslateX != target.TranslateX || before.TranslateY != target.TranslateY) && (properties & 2) != 0;
        if (!opacityChanged && !translateChanged || _transitions.Count >= MaxTransitions) return target;
        byte activeProperties = (byte)((opacityChanged ? 1 : 0) | (translateChanged ? 2 : 0));
        var transition = new StyleTransition(_transitionTime, target.TransitionDuration, activeProperties, properties,
            before.Opacity, target.Opacity, before.TranslateX, target.TranslateX, before.TranslateY, target.TranslateY);
        _transitions[id] = transition;
        return Sample(target, transition, _transitionTime, out _);
    }

    internal bool AdvanceTransitions(double timestamp)
    {
        _transitionTime = timestamp;
        if (_transitions.Count == 0) return false;
        bool changed = false;
        List<int>? completed = null;
        foreach (var pair in _transitions)
        {
            int id = pair.Key;
            if ((uint)id >= (uint)_boxes.Length || !_dom.Connected(id))
            {
                (completed ??= []).Add(id);
                continue;
            }
            var box = _boxes[id];
            var style = Sample(box.Style, pair.Value, timestamp, out bool done);
            if (style.Opacity != box.Style.Opacity || style.TranslateX != box.Style.TranslateX || style.TranslateY != box.Style.TranslateY)
            {
                box.Style = style;
                _boxes[id] = box;
                changed = true;
            }
            if (done) (completed ??= []).Add(id);
        }
        if (completed != null)
            foreach (int id in completed) _transitions.Remove(id);
        if (changed)
        {
            // Conservative damage also refreshes paint order/bounds without re-running layout.
            _fullDamage = true;
            _refreshVisible = true;
        }
        return changed;
    }

    private static BoxStyle Sample(BoxStyle target, StyleTransition transition, double timestamp, out bool done)
    {
        float amount = (float)Math.Clamp((timestamp - transition.Start) / transition.Duration, 0, 1);
        done = amount >= 1;
        return target with
        {
            Opacity = (transition.Properties & 1) != 0
                ? transition.FromOpacity + (transition.ToOpacity - transition.FromOpacity) * amount : target.Opacity,
            TranslateX = (transition.Properties & 2) != 0
                ? transition.FromX + (transition.ToX - transition.FromX) * amount : target.TranslateX,
            TranslateY = (transition.Properties & 2) != 0
                ? transition.FromY + (transition.ToY - transition.FromY) * amount : target.TranslateY
        };
    }
}
