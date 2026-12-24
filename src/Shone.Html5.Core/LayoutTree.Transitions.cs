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

    private long _animationSerial;
    private sealed class Playback
    {
        internal BoxStyle Basis;
        internal bool Done;
        internal readonly List<Track> Tracks = [];

        internal sealed class Track(long serial, CssAnimation animation, double start)
        {
            internal readonly long Serial = serial;
            internal CssAnimation Animation = animation;
            internal double Start = start, Frozen;
            internal bool Finished;
            internal double Time(double now) => Animation.Paused ? Frozen : now - Start;
        }

        internal void Sync(BoxStyle basis, double now, ref long serial)
        {
            Basis = basis;
            int index = 0;
            for (var a=basis.Animation;a!=null;a=a.Next,index++)
            {
                if (index == Tracks.Count) Tracks.Add(new(++serial,a,now));
                else if (Tracks[index].Animation.Name != a.Name) Tracks[index] = new(++serial,a,now);
                else
                {
                    var track = Tracks[index];
                    if (a.Paused != track.Animation.Paused)
                    {
                        if (a.Paused) track.Frozen = now - track.Start;
                        else track.Start = now - track.Frozen;
                    }
                    track.Animation = a;
                }
            }
            if (Tracks.Count>index) Tracks.RemoveRange(index,Tracks.Count-index);
        }

        internal BoxStyle Sample(double now)
        {
            var result = Basis;
            Done = true;
            foreach (var track in Tracks)
            {
                result = track.Animation.Sample(result,track.Time(now),out track.Finished);
                if (!track.Finished && !track.Animation.Paused) Done = false;
            }
            return result;
        }
    }

    internal Jaunt.JsValue AnimationList(ref Jaunt.JsCallContext c)
    {
        Ensure(true);
        List<Jaunt.JsValue> items = [];
        foreach (var (id, playback) in _animations)
        {
            if (!_dom.ComposedConnected(id)) continue;
            foreach (var track in playback.Tracks)
            {
                var a = track.Animation;
                if (track.Finished && (a.Fill & 1)==0) continue;
                items.Add(c.CreateArray([(double)track.Serial,id,a.Name,track.Time(_transitionTime),
                    track.Finished ? "finished" : a.Paused ? "paused" : "running",a.Duration,a.Delay,a.Iterations,
                    a.Fill,(int)a.Direction,a.Curve?.Text ?? "ease"]));
            }
        }
        return c.CreateArray(items.ToArray());
    }

    private readonly Dictionary<int,Playback> _animations = [];
    private bool _playing;
    internal bool HasTransitions => _transitions.Count != 0 || _playing;
    internal void ClearTransitions()
    {
        _transitions.Clear();
        _animations.Clear();
        _playing = false;
    }

    // Called by the document owner at each controlled AdvanceFrame; no independent timer is armed.
    internal void SetTransitionTime(double timestamp) => _transitionTime = timestamp;

    // Resolve calls this after computing the CSS target and before comparing/assigning Box.Style.
    // If the bounded table is full, the style change is applied immediately.
    private BoxStyle TransitionStyle(int id, BoxStyle before, BoxStyle target)
    {
        if (target.Animation is { } animation && target.Display != BoxDisplay.None)
        {
            _transitions.Remove(id);
            if (!_animations.TryGetValue(id, out var playback))
            {
                if (_animations.Count >= MaxTransitions) return target;
                _animations[id] = playback = new();
            }
            playback.Sync(target, _transitionTime, ref _animationSerial);
            var result = playback.Sample(_transitionTime);
            _playing |= !playback.Done;
            return result;
        }
        _animations.Remove(id);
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
        if (!HasTransitions) return false;
        bool changed = false;
        _playing = false;
        foreach (var (id, playback) in _animations)
        {
            if (!_dom.ComposedConnected(id)) { _animations.Remove(id); continue; }
            if (playback.Done) continue;
            ref var style = ref _boxes[id].Style;
            var next = ApplyWebEffect(id, playback.Sample(timestamp));
            _playing |= !playback.Done;
            if (next.Opacity == style.Opacity && next.TranslateX == style.TranslateX && next.TranslateY == style.TranslateY &&
                next.TranslateXFraction == style.TranslateXFraction && next.TranslateYFraction == style.TranslateYFraction &&
                next.HasTransform == style.HasTransform) continue;
            style = style with { Opacity = next.Opacity, TranslateX = next.TranslateX, TranslateY = next.TranslateY,
                TranslateXFraction = next.TranslateXFraction, TranslateYFraction = next.TranslateYFraction, HasTransform = next.HasTransform };
            PropagateOverflow(id);
            changed = true;
        }
        List<int>? completed = null;
        foreach (var pair in _transitions)
        {
            int id = pair.Key;
            if ((uint)id >= (uint)_boxes.Length || !_dom.ComposedConnected(id))
            {
                (completed ??= []).Add(id);
                continue;
            }
            var box = _boxes[id];
            var style = ApplyWebEffect(id, Sample(box.Style, pair.Value, timestamp, out bool done));
            if (style.Opacity != box.Style.Opacity || style.TranslateX != box.Style.TranslateX || style.TranslateY != box.Style.TranslateY)
            {
                box.Style = style;
                _boxes[id] = box;
                PropagateOverflow(id);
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
