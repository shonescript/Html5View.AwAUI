namespace Shone.Html5;

internal sealed record CssTransitions(float[] Properties, float[] Duration, float[] Delay, CssEasing[] Curves)
{
    internal const int All = 63;
    internal static readonly CssTransitions Initial = new([All], [0], [0], [CssEasing.Default]);

    internal int IndexOf(int mask)
    {
        for (int i = Properties.Length - 1; i >= 0; i--)
            if (((int)Properties[i] & mask) != 0) return i;
        return -1;
    }
}

internal sealed partial class CssCascade
{
    private readonly Dictionary<(float, float, float, float, float, float, float, float), CssTransitions> _transitionLists = [];

    private CssTransitions? Transitions(ReadOnlySpan<Declaration> values, CssTransitions? parent)
    {
        var properties = values[(int)Property.TransitionProperty];
        var duration = values[(int)Property.TransitionDuration];
        var delay = values[(int)Property.TransitionDelay];
        var timing = values[(int)Property.TransitionTiming];
        if ((properties.Rank | duration.Rank | delay.Rank | timing.Rank) == 0) return null;
        if (properties.Rank == 0 || properties.Unit == Unit.Initial) properties.Number = CssTransitions.All;
        bool inherit = properties.Unit == Unit.Inherit || duration.Unit == Unit.Inherit ||
            delay.Unit == Unit.Inherit || timing.Unit == Unit.Inherit;
        var key = (properties.Number, properties.Y, duration.Number, duration.Y, delay.Number, delay.Y, timing.Number, timing.Y);
        if (!inherit && _transitionLists.TryGetValue(key, out var cached)) return cached;

        float[] List(Declaration d, float[] inherited) => d.Unit == Unit.Inherit ? inherited :
            d.Y == 0 ? [d.Number] : _animationLists[(int)d.Y - 1];
        parent ??= CssTransitions.Initial;
        var result = new CssTransitions(List(properties, parent.Properties), List(duration, parent.Duration),
            List(delay, parent.Delay), timing.Unit == Unit.Inherit ? parent.Curves : timing.Y == 0 ?
                [_easings[(int)timing.Number]] : Array.ConvertAll(_animationLists[(int)timing.Y - 1], i => _easings[(int)i]));
        if (!inherit && _transitionLists.Count < 4096) _transitionLists.Add(key, result);
        return result;
    }
}
