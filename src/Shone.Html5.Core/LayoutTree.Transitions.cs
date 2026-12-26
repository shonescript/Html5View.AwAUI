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

    private readonly record struct DimensionTransition(TransitionClock Clock, float From, float To, BoxSize Target)
    {
        internal BoxSize Sample(double time, out bool done)
        {
            float t = Clock.Amount(time, out done);
            return done ? Target : new(Math.Max(0, From + (To - From) * t), SizeUnit.Pixels);
        }
    }

    private readonly record struct StyleTransition(TransitionClock Opacity, TransitionClock Transform,
        float FromOpacity, float ToOpacity,
        CssTransform FromTransform, CssTransform ToTransform, bool TargetHasTransform,
        TransitionClock Display, BoxDisplay FromDisplay, BoxDisplay ToDisplay,
        TransitionClock Visibility, bool FromInvisible, bool ToInvisible, DimensionTransition Width, DimensionTransition Height);

    private long _animationSerial;
    private sealed class Playback
    {
        internal BoxStyle Basis;
        internal bool Done;
        internal string? Timeline;
        internal readonly List<Track> Tracks = [];

        internal sealed class Track(long serial, CssAnimation animation, double start)
        {
            internal readonly long Serial = serial;
            internal CssAnimation Animation = animation;
            internal double Start = start, Frozen;
            internal bool Finished;
            internal float? Progress;
            internal double Time(double now) => Animation.Paused ? Frozen : now - Start;
        }

        internal void Sync(BoxStyle basis, double now, ref long serial)
        {
            Basis = basis;
            Timeline = basis.Options?.Get("animation-timeline");
            if (Timeline == "auto") Timeline = null;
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

        internal BoxStyle Sample(double now, float? progress = null)
        {
            var result = Basis;
            var channels = Basis.Animation!.Channels;
            string? composition = Basis.Options?.Get("animation-composition");
            Done = true;
            if (Timeline != null && !progress.HasValue) return result;
            foreach (var track in Tracks)
            {
                if (!track.Animation.Paused || !track.Progress.HasValue || Timeline == null) track.Progress = progress;
                result = track.Animation.Sample(result, ref channels, track.Time(now), out track.Finished, track.Progress, composition);
                if (Timeline == null && !track.Finished && !track.Animation.Paused) Done = false;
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
            items.Add(c.CreateArray([(double)track.Serial,id,a.Name,track.Progress is { } p ? p * a.Duration : track.Time(_transitionTime),
                track.Finished ? "finished" : a.Paused ? "paused" : "running",a.Duration,a.Delay,a.Iterations,
                a.Fill,(int)a.Direction,a.Curve?.Text ?? "ease",pseudo ?? ""]));
        }
    }

    private readonly Dictionary<int,Playback> _animations = [];
    private bool _hasTimelines;

    // Sample after layout or scroll. A stationary scrollport needs no frame timer.
    private void SampleTimelines()
    {
        if (!_hasTimelines) return;
        _hasTimelines = false;
        foreach (var (id, playback) in _animations)
        {
            if (playback.Timeline == null || !InViewportTree(id)) continue;
            _hasTimelines = true;
            var next = ApplyWebEffect(id, playback.Sample(_transitionTime, TimelineProgress(id, playback)));
            ApplyAnimatedEffects(id, next);
        }
        foreach (var (key, box) in _generatedBoxes)
        {
            if (box.Playback is not { Timeline: not null } playback || !InViewportTree(key.Id)) continue;
            _hasTimelines = true;
            var next = playback.Sample(_transitionTime, TimelineProgress(key.Id, playback));
            UpdatePseudoStyle(key.Id, box, next, box.InFlow);
        }
    }

    private float? TimelineProgress(int id, Playback playback)
    {
        string timeline = playback.Timeline!;
        if (timeline is "none" || timeline.StartsWith("--", StringComparison.Ordinal)) return null;
        bool horizontal = timeline.Contains('x') || timeline.Contains("inline", StringComparison.Ordinal);
        int port = timeline.Contains("self", StringComparison.Ordinal) ? id : _documentRoot;
        if (port != id && !timeline.Contains("root", StringComparison.Ordinal))
            for (int p = _dom.FlatParent(id); p > 0 && p != _html && p != _documentRoot; p = _dom.FlatParent(p))
                if (_boxes[p].Style.Overflow >= OverflowMode.Hidden) { port = p; break; }
        bool root = port == _documentRoot || port == _html;
        float progress, edge = 0;
        if (timeline.StartsWith("view(", StringComparison.Ordinal))
        {
            var viewport = root ? Screen : ScrollPort(port);
            var bounds = Bounds(id);
            ref var style = ref _boxes[id].Style;
            float size = horizontal ? bounds.Width : bounds.Height;
            float extent = horizontal ? viewport.Width : viewport.Height;
            if (size + extent <= 0) return null;
            float offset = horizontal ? viewport.Right - bounds.Left + style.TranslateX + style.TranslateXFraction * size :
                viewport.Bottom - bounds.Top + style.TranslateY + style.TranslateYFraction * size;
            progress = offset / (size + extent);
            edge = Math.Min(size, extent) / (size + extent);
        }
        else
        {
            float max = horizontal ? root ? (_horizontalExtent ??= RightEdge(_documentRoot, 0)) - _viewport.Width :
                RightEdge(port, 0, true) - _boxes[port].Local.Width : root ? ContentHeight - _viewport.Height :
                MeasuredScrollExtent(_boxes[port]) - _boxes[port].Local.Height;
            if (!(max > 0)) return null;
            progress = (horizontal ? root ? ScrollX : ScrollLeft(port) : root ? ScrollY : ScrollOffset(port)) / max;
        }
        if (playback.Basis.Options?.Get("animation-range") is { } range &&
            CssCascade.AnimationRange(range, out float start, out float end, edge))
            progress = end > start ? (progress - start) / (end - start) : progress < start ? -1 : 1;
        return progress;
    }
    private int _playing;
    internal bool HasTransitions => _transitions.Count != 0 || _playing != 0 || _activePseudos != 0;
    internal void ClearTransitions()
    {
        _transitions.Clear();
        _animations.Clear();
        _hasTimelines = false;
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
            if (playback.Timeline != null) _hasTimelines = _refreshVisible = true;
            var result = playback.Sample(_transitionTime);
            if (!playback.Done) _playing++;
            return result;
        }
        if (_animations.Remove(id, out var removed) && !removed.Done) _playing--;
        if ((!_hasResolved && !starting) || before.Display == BoxDisplay.None ||
            target.Transitions is not { } config)
        {
            _transitions.Remove(id);
            return target;
        }
        if (!_transitions.TryGetValue(id, out var active) && _transitions.Count >= MaxTransitions) return target;
        bool AllowDisplay()
        {
            int i = config.IndexOf(4);
            if (i < 0 || target.Options?.Get("transition-behavior") is not { } behavior) return false;
            var tokens = behavior.Split(',', StringSplitOptions.TrimEntries);
            return tokens[i % tokens.Length] == "allow-discrete";
        }
        TransitionClock Start(int channel, bool changed)
        {
            int i = config.IndexOf(channel);
            if (!changed || i < 0) return default;
            float duration = config.Duration[i % config.Duration.Length];
            float delay = config.Delay[i % config.Delay.Length];
            return delay + duration <= 0 ? default : new(_transitionTime, duration, delay, config.Curves[i % config.Curves.Length]);
        }
        bool discrete = AllowDisplay();
        bool keepDisplay = discrete && active.Display.Curve != null && active.ToDisplay == target.Display;
        var display = keepDisplay ? active.Display : Start(4, discrete && before.Display != target.Display);
        if (target.Display == BoxDisplay.None && display.Curve == null)
        {
            _transitions.Remove(id);
            return target;
        }
        bool keepVisibility = active.Visibility.Curve != null && active.ToInvisible == target.Invisible && config.IndexOf(8) >= 0;
        var visibility = keepVisibility ? active.Visibility : Start(8, before.Invisible != target.Invisible);
        DimensionTransition Dimension(bool horizontal, DimensionTransition old)
        {
            int channel = horizontal ? 16 : 32;
            BoxSize from = horizontal ? before.WidthSize : before.HeightSize;
            BoxSize to = horizontal ? target.WidthSize : target.HeightSize;
            var immediate = new DimensionTransition(default, 0, 0, to);
            if (config.IndexOf(channel) < 0) return immediate;
            if (old.Clock.Curve != null && old.Target == to) return old;
            var clock = Start(channel, from != to);
            if (clock.Curve == null) return immediate;
            ref readonly var box = ref _boxes[id];
            float basis = horizontal ? box.Available : box.AvailableHeight;
            float? a = from.Resolve(basis), b = to.Resolve(basis);
            if (a == null || b == null)
            {
                bool calculated = from.Calculated || to.Calculated;
                if (!box.Measured || a == null && b == null && (!calculated || from.Unit != to.Unit) ||
                    !calculated && target.Options?.Get("interpolate-size") != "allow-keywords")
                    return immediate;
                float padding = horizontal ? target.PaddingLeft + target.PaddingRight : target.PaddingTop + target.PaddingBottom;
                float extra = target.BorderBox ? padding : 0;
                a ??= (horizontal ? box.Local.Width : box.Local.Height) - padding + extra;
                if (!b.HasValue)
                {
                    if (!horizontal)
                    {
                        if (box.Flow == null && box.DeferredExtent > 0) RealizeContent(id);
                        float natural = Math.Max(0, (box.Flow?.Total ?? 0) - (box.Flow?.CollapsedAfter ?? 0));
                        b = natural + extra;
                    }
                    else
                    {
                        float available = basis - padding - target.MarginLeft - target.MarginRight;
                        if (to.Unit == SizeUnit.Auto) b = available + extra;
                        else
                        {
                            var (min, max) = IntrinsicChildren(id);
                            b = IntrinsicWidth(to.Unit, min, max, available) + extra;
                        }
                    }
                    b = to.FromIntrinsic(Math.Max(0, b.Value));
                }
            }
            return float.IsFinite(a.Value) && float.IsFinite(b.Value) ? new(clock, a.Value, b.Value, to) : immediate;
        }
        var width = Dimension(true, active.Width);
        var height = Dimension(false, active.Height);
        bool keepOpacity = active.Opacity.Curve != null && active.ToOpacity == target.Opacity && config.IndexOf(1) >= 0;
        bool keepTransform = active.Transform.Curve != null && active.ToTransform == target.Transform &&
            active.TargetHasTransform == target.HasTransform && config.IndexOf(2) >= 0;
        var opacity = keepOpacity ? active.Opacity : Start(1, before.Opacity != target.Opacity);
        var transform = keepTransform ? active.Transform : Start(2, before.Transform != target.Transform);
        if (opacity.Curve == null && transform.Curve == null && display.Curve == null && visibility.Curve == null &&
            width.Clock.Curve == null && height.Clock.Curve == null)
        {
            _transitions.Remove(id);
            return target;
        }
        var transition = new StyleTransition(opacity, transform, keepOpacity ? active.FromOpacity : before.Opacity,
            target.Opacity, keepTransform ? active.FromTransform : before.Transform, target.Transform, target.HasTransform,
            display, keepDisplay ? active.FromDisplay : before.Display, target.Display,
            visibility, keepVisibility ? active.FromInvisible : before.Invisible, target.Invisible, width, height);
        _transitions[id] = transition;
        return Sample(target, transition, _transitionTime, out _);
    }

    internal bool AdvanceTransitions(double timestamp)
    {
        _transitionTime = timestamp;
        if (!HasTransitions) return false;
        bool changed = AdvancePseudoBoxes(timestamp);
        _playing = 0;
        foreach (var (id, playback) in _animations)
        {
            if (!InViewportTree(id)) { _animations.Remove(id); continue; }
            if (playback.Done) continue;
            var next = ApplyWebEffect(id, playback.Sample(timestamp));
            if (!playback.Done) _playing++;
            changed |= ApplyAnimatedEffects(id, next);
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
            bool display = style.Display != box.Style.Display;
            bool size = style.WidthSize != box.Style.WidthSize || style.HeightSize != box.Style.HeightSize;
            bool visibility = style.Invisible != box.Style.Invisible;
            if (geometry || style.Opacity != box.Style.Opacity || display || size || visibility)
            {
                if (geometry) DamageEffectBounds(id);
                box.Style = style;
                if (display)
                {
                    box.Measured = false;
                    Invalidate(_dom.FlatParent(id));
                }
                else if (size) Invalidate(id);
                else EffectDamage(id, geometry);
                if (visibility)
                {
                    _style.Add(id);
                    _subtrees.Add(id);
                    _fullDamage = true;
                }
                changed = true;
            }
            if (done) (completed ??= []).Add(id);
        }
        if (completed != null)
            foreach (int id in completed) _transitions.Remove(id);
        return changed;
    }

    private bool ApplyAnimatedEffects(int id, in BoxStyle next)
    {
        ref var style = ref _boxes[id].Style;
        bool geometry = next.Transform != style.Transform || next.HasTransform != style.HasTransform ||
            !Equals(next.Filter, style.Filter) || !Equals(next.BackdropFilter, style.BackdropFilter) || next.Motion != style.Motion;
        bool clip = next.ClipPath != style.ClipPath;
        if (!geometry && !clip && next.Opacity == style.Opacity) return false;
        // A moving or expanding clip can expose pixels outside its old bounds.
        // Opacity alone has the same footprint on both sides of the edit.
        if (geometry || clip) DamageEffectBounds(id);
        _usesFilters |= next.Filter != null || next.BackdropFilter != null;
        UsesBackdrop |= next.BackdropFilter != null;
        style = style with { Opacity = next.Opacity, Transform = next.Transform, HasTransform = next.HasTransform,
            Filter = next.Filter, BackdropFilter = next.BackdropFilter, ClipPath = next.ClipPath, Motion = next.Motion };
        EffectDamage(id, geometry);
        return true;
    }

    private void EffectDamage(int id, bool geometry)
    {
        if (geometry)
        {
            PropagateOverflow(id);
            _horizontalExtent = null;
            _refreshVisible = true;
        }
        DamageEffectBounds(id);
    }

    // Called on either side of a style assignment. Never walk an unbounded
    // subtree to narrow damage: an enclosing paint clip is also a safe bound.
    private void DamageEffectBounds(int id)
    {
        if (_fullDamage) return;
        if (id == _html || id == _body || id == _documentRoot) { _fullDamage = true; return; }
        int budget = 16;
        if (TryDamageEffectTree(id, ref budget)) return;
        int target = id;
        for (int depth = 0; depth < 64 && (uint)id < _boxes.Length; depth++)
        {
            ref readonly var box = ref _boxes[id];
            if (id == _documentRoot || box.Style.Fixed || id == box.Owner || (uint)box.Owner >= _boxes.Length) break;
            id = box.Owner;
            if (!HasEffectBox(id)) continue;
            ref readonly var style = ref _boxes[id].Style;
            if (style.ClipPath is { } path)
            {
                DamageInk(id, path.Resolve(Bounds(id)).Rect);
                return;
            }
            if (style.Clip || style.Mask != null || style.MaskStack != null)
            {
                DamageInk(id, Bounds(id));
                return;
            }
        }
        DamageSubtree(target);
    }

    private bool HasEffectBox(int id)
    {
        ref readonly var b = ref _boxes[id];
        if (!b.Measured || b.Dirty || Slices(id) != null) return false;
        // Inline text and spans are painted by the enclosing paragraph.
        return b.Style.Display is BoxDisplay.Block or BoxDisplay.FlowRoot or BoxDisplay.Flex or BoxDisplay.Grid or
            BoxDisplay.InlineBlock or BoxDisplay.InlineFlex or BoxDisplay.InlineGrid ||
            b.Style.Display == BoxDisplay.Inline && _dom.Tag(id) is "img" or "canvas" or "svg" or "iframe" or "video";
    }

    private bool TryDamageEffectTree(int id, ref int budget)
    {
        if (--budget < 0 || (uint)id >= _boxes.Length || id == _html || id == _body || id == _documentRoot || !HasEffectBox(id))
            return false;
        ref readonly var b = ref _boxes[id];
        ref readonly var style = ref b.Style;
        if (style.ClipPath is { } path)
        {
            DamageInk(id, path.Resolve(Bounds(id)).Rect);
            return true;
        }
        // Markers are painted before the overflow clip. Glyphs in a paragraph
        // can extend outside the line boxes, even when the flow fits exactly.
        if (style.Marker != MarkerType.None && _dom.Tag(id) == "li") return false;
        if (!style.Clip && style.Mask == null && style.MaskStack == null)
        {
            if (b.DeferredExtent > 0 || _dom.Tag(id) == "details") return false;
            if (b.Flow is { } flow)
            {
                if (flow.Rows.Count > budget) return false;
                foreach (var row in flow.Rows)
                {
                    if (row.Inline is { } paragraph)
                    {
                        if (paragraph.TextIds.Length != 0 || paragraph.Fragments.Length != 0) return false;
                        foreach (int child in paragraph.Objects)
                            if (!TryDamageEffectTree(child, ref budget)) return false;
                    }
                    else if (!TryDamageEffectTree(row.Node, ref budget)) return false;
                }
            }
            if (_generatedBoxes.Count > 0)
            {
                if (_generatedBoxes.TryGetValue((id, true), out var before)) DamagePseudoBox(id, before);
                if (_generatedBoxes.TryGetValue((id, false), out var after)) DamagePseudoBox(id, after);
            }
        }
        ChangedPixels(id);
        return true;
    }

    private static BoxStyle Sample(BoxStyle target, StyleTransition transition, double timestamp, out bool done)
    {
        float alpha = transition.Opacity.Amount(timestamp, out bool opacityDone);
        float amount = transition.Transform.Amount(timestamp, out bool transformDone);
        float display = transition.Display.Amount(timestamp, out bool displayDone);
        float visibility = transition.Visibility.Amount(timestamp, out bool visibilityDone);
        var width = transition.Width.Sample(timestamp, out bool widthDone);
        var height = transition.Height.Sample(timestamp, out bool heightDone);
        done = opacityDone && transformDone && displayDone && visibilityDone && widthDone && heightDone;
        return target with
        {
            // On later frames target is the used box style. Resolve has already
            // blockified positioned elements and flex/grid items. A transform
            // transition must not restore the original inline display.
            WidthSize = transition.Width.Clock.Curve == null ? target.WidthSize : width,
            HeightSize = transition.Height.Clock.Curve == null ? target.HeightSize : height,
            Display = transition.Display.Curve == null ? target.Display :
                displayDone || transition.ToDisplay != BoxDisplay.None && display >= .5f ?
                transition.ToDisplay : transition.FromDisplay,
            Invisible = transition.Visibility.Curve == null ? target.Invisible :
                visibilityDone ? transition.ToInvisible : visibility <= 0 ? transition.FromInvisible :
                visibility >= 1 ? transition.ToInvisible : transition.FromInvisible && transition.ToInvisible,
            Opacity = transition.Opacity.Curve == null ? target.Opacity : opacityDone ? transition.ToOpacity :
                Math.Clamp(transition.FromOpacity + (transition.ToOpacity - transition.FromOpacity) * alpha, 0, 1),
            HasTransform = transition.Transform.Curve == null ? target.HasTransform : transition.TargetHasTransform || !transformDone,
            Transform = transition.Transform.Curve == null ? target.Transform :
                CssTransform.Interpolate(transition.FromTransform, transition.ToTransform, amount)
        };
    }
}
