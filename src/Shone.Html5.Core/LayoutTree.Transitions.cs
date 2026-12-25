namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    private const int MaxTransitions = 1024;
    private readonly Dictionary<int, StyleTransition> _transitions = [];
    private double _transitionTime;

    private readonly record struct TransitionClock(double Start, float Duration, float Delay, CssEasing? Curve)
    {
        internal float Amount(double time, out bool done)
        {
            double elapsed = time - Start - Delay;
            done = Curve == null || elapsed >= Duration;
            if (done) return 1;
            return elapsed < 0 ? 0 : Curve!.Evaluate((float)(elapsed / Duration));
        }
    }

    private readonly record struct StyleTransition(TransitionClock Opacity, TransitionClock Transform,
        float FromOpacity, float ToOpacity,
        CssTransform FromTransform, CssTransform ToTransform, bool TargetHasTransform);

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
            // Match duplicate names from the end. Move each surviving track into
            // the matched suffix, keeping its clock, serial and paused time.
            int unmatched = Tracks.Count;
            Match(basis.Animation, now, ref serial, ref unmatched);
            if (unmatched > 0) Tracks.RemoveRange(0, unmatched);
        }

        private void Match(CssAnimation? a, double now, ref long serial, ref int unmatched)
        {
            if (a == null) return;
            Match(a.Next, now, ref serial, ref unmatched);
            for (int i = unmatched - 1; i >= 0; i--)
            {
                var track = Tracks[i];
                if (track.Animation.Name != a.Name) continue;
                if (a.Paused != track.Animation.Paused)
                {
                    if (a.Paused) track.Frozen = now - track.Start;
                    else track.Start = now - track.Frozen;
                }
                track.Animation = a;
                if (i != --unmatched)
                {
                    Tracks.RemoveAt(i);
                    Tracks.Insert(unmatched, track);
                }
                return;
            }
            Tracks.Insert(unmatched, new(++serial, a, now));
        }

        internal BoxStyle Sample(double now)
        {
            var result = Basis;
            var channels = Basis.Animation!.Channels;
            Done = true;
            foreach (var track in Tracks)
            {
                result = track.Animation.Sample(result, ref channels, track.Time(now), out track.Finished);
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
            if (InViewportTree(id)) AppendAnimations(ref c, items, id, playback, null);
        foreach (var (key, box) in _generatedBoxes)
            if (box.Playback is { } playback && InViewportTree(key.Id))
                AppendAnimations(ref c, items, key.Id, playback, key.Before ? "::before" : "::after");
        return c.CreateArray(items.ToArray());
    }

    private void AppendAnimations(ref Jaunt.JsCallContext c, List<Jaunt.JsValue> items, int id, Playback playback, string? pseudo)
    {
        foreach (var track in playback.Tracks)
        {
            var a = track.Animation;
            if (track.Finished && (a.Fill & 1)==0) continue;
            items.Add(c.CreateArray([(double)track.Serial,id,a.Name,track.Time(_transitionTime),
                track.Finished ? "finished" : a.Paused ? "paused" : "running",a.Duration,a.Delay,a.Iterations,
                a.Fill,(int)a.Direction,a.Curve?.Text ?? "ease",pseudo ?? ""]));
        }
    }

    private readonly Dictionary<int,Playback> _animations = [];
    private int _playing;
    internal bool HasTransitions => _transitions.Count != 0 || _playing != 0 || _activePseudos != 0;
    internal void ClearTransitions()
    {
        _transitions.Clear();
        _animations.Clear();
        _generatedBoxes.Clear();
        _activePseudos = 0;
        _playing = 0;
    }

    // Called by the document owner at each controlled AdvanceFrame; no independent timer is armed.
    internal void SetTransitionTime(double timestamp) => _transitionTime = timestamp;

    // Resolve calls this after computing the CSS target and before comparing/assigning Box.Style.
    // If the bounded table is full, the style change is applied immediately.
    private BoxStyle TransitionStyle(int id, BoxStyle before, BoxStyle target, bool starting)
    {
        if (target.Animation is { } animation && target.Display != BoxDisplay.None)
        {
            _transitions.Remove(id);
            if (!_animations.TryGetValue(id, out var playback))
            {
                if (_animations.Count >= MaxTransitions) return target;
                _animations[id] = playback = new();
            }
            else if (!playback.Done) _playing--;
            playback.Sync(target, _transitionTime, ref _animationSerial);
            var result = playback.Sample(_transitionTime);
            if (!playback.Done) _playing++;
            return result;
        }
        if (_animations.Remove(id, out var removed) && !removed.Done) _playing--;
        if ((!_hasResolved && !starting) || before.Display == BoxDisplay.None || target.Display == BoxDisplay.None ||
            target.Transitions is not { } config)
        {
            _transitions.Remove(id);
            return target;
        }
        if (!_transitions.TryGetValue(id, out var active) && _transitions.Count >= MaxTransitions) return target;
        TransitionClock Start(int channel, bool changed)
        {
            int i = config.IndexOf(channel);
            if (!changed || i < 0) return default;
            float duration = config.Duration[i % config.Duration.Length];
            float delay = config.Delay[i % config.Delay.Length];
            return delay + duration <= 0 ? default : new(_transitionTime, duration, delay, config.Curves[i % config.Curves.Length]);
        }
        bool keepOpacity = active.Opacity.Curve != null && active.ToOpacity == target.Opacity && config.IndexOf(1) >= 0;
        bool keepTransform = active.Transform.Curve != null && active.ToTransform == target.Transform &&
            active.TargetHasTransform == target.HasTransform && config.IndexOf(2) >= 0;
        var opacity = keepOpacity ? active.Opacity : Start(1, before.Opacity != target.Opacity);
        var transform = keepTransform ? active.Transform : Start(2, before.Transform != target.Transform);
        if (opacity.Curve == null && transform.Curve == null)
        {
            _transitions.Remove(id);
            return target;
        }
        var transition = new StyleTransition(opacity, transform, keepOpacity ? active.FromOpacity : before.Opacity,
            target.Opacity, keepTransform ? active.FromTransform : before.Transform, target.Transform, target.HasTransform);
        _transitions[id] = transition;
        return Sample(target, transition, _transitionTime, out _);
    }

    internal bool AdvanceTransitions(double timestamp)
    {
        _transitionTime = timestamp;
        if (!HasTransitions) return false;
        bool changed = AdvancePseudoBoxes(timestamp);
        if (changed) _fullDamage = true;
        _playing = 0;
        foreach (var (id, playback) in _animations)
        {
            if (!InViewportTree(id)) { _animations.Remove(id); continue; }
            if (playback.Done) continue;
            ref var style = ref _boxes[id].Style;
            var next = ApplyWebEffect(id, playback.Sample(timestamp));
            if (!playback.Done) _playing++;
            bool geometry = next.Transform != style.Transform || next.HasTransform != style.HasTransform ||
                !Equals(next.Filter, style.Filter) || !Equals(next.BackdropFilter, style.BackdropFilter) || next.Motion != style.Motion;
            if (!geometry && next.Opacity == style.Opacity && next.ClipPath == style.ClipPath) continue;
            _usesFilters |= next.Filter != null || next.BackdropFilter != null;
            UsesBackdrop |= next.BackdropFilter != null;
            style = style with { Opacity = next.Opacity, Transform = next.Transform, HasTransform = next.HasTransform,
                Filter = next.Filter, BackdropFilter = next.BackdropFilter, ClipPath = next.ClipPath, Motion = next.Motion };
            EffectDamage(id, geometry);
            changed = true;
        }
        List<int>? completed = null;
        foreach (var pair in _transitions)
        {
            int id = pair.Key;
            if ((uint)id >= (uint)_boxes.Length || !InViewportTree(id))
            {
                (completed ??= []).Add(id);
                continue;
            }
            ref var box = ref _boxes[id];
            var style = ApplyWebEffect(id, Sample(box.Style, pair.Value, timestamp, out bool done));
            bool geometry = style.Transform != box.Style.Transform || style.HasTransform != box.Style.HasTransform;
            if (geometry || style.Opacity != box.Style.Opacity)
            {
                box.Style = style;
                EffectDamage(id, geometry);
                changed = true;
            }
            if (done) (completed ??= []).Add(id);
        }
        if (completed != null)
            foreach (int id in completed) _transitions.Remove(id);
        return changed;
    }

    private void EffectDamage(int id, bool geometry)
    {
        if (geometry)
        {
            PropagateOverflow(id);
            _horizontalExtent = null;
            _refreshVisible = _fullDamage = true;
            return;
        }
        // Changing alpha or a hard clip does not move the scrollable bounds.
        // A clipped subtree or a plain empty block fits inside its known ink
        // extent. Keep the conservative fallback for overflowing descendants.
        ref readonly var b = ref _boxes[id];
        if (!b.Inline && b.Measured && b.Style.Display == BoxDisplay.Block && b.Style.Marker == MarkerType.None &&
            (b.Style.Clip || b.Flow == null && b.DeferredExtent == 0 && _dom.FlatFirst(id) < 0 &&
                !_generatedBoxes.ContainsKey((id, true)) && !_generatedBoxes.ContainsKey((id, false))))
            ChangedPixels(id);
        else _fullDamage = true;
    }

    private static BoxStyle Sample(BoxStyle target, StyleTransition transition, double timestamp, out bool done)
    {
        float alpha = transition.Opacity.Amount(timestamp, out bool opacityDone);
        float amount = transition.Transform.Amount(timestamp, out bool transformDone);
        done = opacityDone && transformDone;
        return target with
        {
            Opacity = opacityDone ? transition.ToOpacity :
                Math.Clamp(transition.FromOpacity + (transition.ToOpacity - transition.FromOpacity) * alpha, 0, 1),
            HasTransform = transition.TargetHasTransform || !transformDone,
            Transform = CssTransform.Interpolate(transition.FromTransform, transition.ToTransform, amount)
        };
    }
}
