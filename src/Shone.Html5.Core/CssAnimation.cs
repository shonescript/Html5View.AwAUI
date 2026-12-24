namespace Shone.Html5;

internal readonly record struct CssFrame(float Position, float? Opacity, float? X, float? Y);

internal enum CssTiming { Ease, Linear, EaseIn, EaseOut, EaseInOut, StepStart, StepEnd }
internal enum CssDirection { Normal, Reverse, Alternate, AlternateReverse }

internal sealed record CssAnimation(string Name, CssFrame[] Frames, float Duration, float Iterations,
    int Fill, float Delay, CssDirection Direction, CssTiming Timing)
{
    internal BoxStyle Sample(BoxStyle basis, double elapsed, out bool done)
    {
        elapsed -= Delay;
        double cycle = Math.Min(Iterations, Math.Max(0, elapsed / Duration));
        done = cycle >= Iterations;
        if ((done && (Fill & 1) == 0) || (elapsed < 0 && (Fill & 2) == 0)) return basis;
        float t = (float)(cycle - Math.Floor(cycle));
        double iteration = Math.Floor(cycle);
        if (done && t == 0) { t = 1; iteration--; }
        bool reverse = Direction is CssDirection.Reverse or CssDirection.AlternateReverse;
        if (Direction is CssDirection.Alternate or CssDirection.AlternateReverse && iteration % 2 == 1) reverse = !reverse;
        if (reverse) t = 1-t;
        return basis with
        {
            Opacity = Interpolate(0, basis.Opacity, t),
            TranslateX = Interpolate(1, basis.TranslateX, t),
            TranslateY = Interpolate(2, basis.TranslateY, t)
        };
    }

    private float Interpolate(int channel, float basis, float t)
    {
        float start = 0, from = basis;
        foreach (var frame in Frames)
        {
            float? value = channel switch { 0 => frame.Opacity, 1 => frame.X, _ => frame.Y };
            if (!value.HasValue) continue;
            if (frame.Position == t && Timing!=CssTiming.StepStart) return value.Value;
            if (frame.Position > t) return from + (value.Value - from) * Ease(Timing,(t-start)/(frame.Position-start));
            start = frame.Position;
            from = value.Value;
        }
        return start == 1 ? from : from + (basis-from)*Ease(Timing,(t-start)/(1-start));
    }

    internal static float Ease(CssTiming timing,float t)
    {
        if (timing == CssTiming.Linear || t == 1) return t;
        if (timing == CssTiming.StepStart) return 1;
        if (timing == CssTiming.StepEnd || t == 0) return 0;
        var (x1,y1,x2) = timing switch
        {
            CssTiming.EaseIn => (.42f,0f,1f),
            CssTiming.EaseOut => (0f,0f,.58f),
            CssTiming.EaseInOut => (.42f,0f,.58f),
            _ => (.25f,.1f,.25f)
        };
        static float Curve(float u,float a,float b) => u*(3*(1-u)*((1-u)*a+u*b)+u*u);
        float lo = 0, hi = 1;
        for (int i = 0; i < 16; i++)
        {
            float mid = (lo+hi)/2;
            if (Curve(mid,x1,x2)<t) lo=mid; else hi=mid;
        }
        return Curve((lo+hi)/2,y1,1);
    }
}

internal sealed partial class CssCascade
{
    private readonly Dictionary<string,CssFrame[]> _keyframes = new(StringComparer.Ordinal);
    private readonly List<string> _animationNames = [];

    private void ParseKeyframes(ReadOnlySpan<char> header, ReadOnlySpan<char> body)
    {
        var name = header[10..].Trim();
        if (name.IsEmpty || name.Length > 128 || _keyframes.Count >= 256) return;
        SortedDictionary<float,CssFrame> frames = [];
        Span<char> buffer = stackalloc char[512];
        while (!(body = body.TrimStart()).IsEmpty)
        {
            int open = FindTopLevel(body, "{");
            if (open == body.Length) return;
            var keys = body[..open];
            body = body[(open+1)..];
            int end = MatchingBrace(body);
            if (end < 0) return;
            var declarations = body[..end];
            body = body[(end+1)..];
            float? opacity = null, x = null, y = null;
            while (Next(ref declarations, out var key, out var raw))
            {
                int n = raw.ToLowerInvariant(buffer);
                if (n <= 0) continue;
                var value = buffer[..n];
                if (key.Equals("opacity", StringComparison.OrdinalIgnoreCase) && Channel(value, 1, out float alpha)) opacity = alpha;
                if (key.Equals("transform", StringComparison.OrdinalIgnoreCase) && Translate(value, out float dx, out float dy, out _, out _))
                    (x,y) = (dx,dy);
            }
            foreach (var range in keys.Split(','))
            {
                var key = keys[range].Trim();
                float percent;
                if (key is "from") percent = 0;
                else if (key is "to") percent = 100;
                else if (!key.EndsWith("%") || !Number(key[..^1], out percent) || percent is < 0 or > 100) continue;
                if (frames.Count >= 128) return;
                float t = percent / 100;
                frames.TryGetValue(t, out var old);
                frames[t] = new(t, opacity ?? old.Opacity, x ?? old.X, y ?? old.Y);
            }
        }
        if (frames.Count > 0) _keyframes[name.ToString()] = frames.Values.ToArray();
    }

    private void ParseAnimation(ReadOnlySpan<char> key, ReadOnlySpan<char> value, ulong rank, Span<Declaration> block)
    {
        bool shorthand = key is "animation";
        float duration = 0, iterations = 1, fill = 0, delay = 0;
        bool hasDuration = false, hasDelay = false;
        CssDirection direction = default;
        CssTiming timing = default;
        string? name = null;
        foreach (var range in value.SplitAny(" \t\n\r"))
        {
            var token = value[range];
            if (token.IsEmpty) continue;
            if ((shorthand || key is "animation-duration" or "animation-delay") &&
                TransitionDuration(token[0]=='-' ? token[1..] : token, out float ms, 86_400_000))
            {
                if (key is "animation-delay" || hasDuration)
                {
                    if (hasDelay || key is "animation-duration") return;
                    delay = token[0]=='-' ? -ms : ms;
                    hasDelay = true;
                }
                else
                {
                    if (token[0]=='-') return;
                    duration = ms;
                    hasDuration = true;
                }
            }
            else if ((shorthand || key is "animation-iteration-count") && token is "infinite") iterations = float.PositiveInfinity;
            else if ((shorthand || key is "animation-iteration-count") && Number(token, out float count) && count >= 0) iterations = count;
            else if ((shorthand || key is "animation-fill-mode") && token is "forwards" or "backwards" or "both" or "none")
                fill = token switch { "forwards"=>1, "backwards"=>2, "both"=>3, _=>0 };
            else if ((shorthand || key is "animation-direction") && token is "normal" or "reverse" or "alternate" or "alternate-reverse")
                direction = token switch { "reverse"=>CssDirection.Reverse, "alternate"=>CssDirection.Alternate,
                    "alternate-reverse"=>CssDirection.AlternateReverse, _=>CssDirection.Normal };
            else if ((shorthand || key is "animation-timing-function") && token is "ease" or "linear" or "ease-in" or "ease-out" or "ease-in-out" or "step-start" or "step-end")
                timing = token switch { "linear"=>CssTiming.Linear, "ease-in"=>CssTiming.EaseIn, "ease-out"=>CssTiming.EaseOut,
                    "ease-in-out"=>CssTiming.EaseInOut, "step-start"=>CssTiming.StepStart, "step-end"=>CssTiming.StepEnd, _=>CssTiming.Ease };
            else if (shorthand && token is "running") continue;
            else if ((shorthand || key is "animation-name") && name == null && token.Length <= 128) name = token.ToString();
            else return;
        }
        if (shorthand || key is "animation-name")
        {
            int index = 0;
            if (name is not (null or "none"))
            {
                index = _animationNames.IndexOf(name)+1;
                if (index == 0)
                {
                    if (_animationNames.Count >= 1024) return;
                    _animationNames.Add(name);
                    index = _animationNames.Count;
                }
            }
            Put(block, Property.AnimationName, rank, new() { Number = index });
        }
        if (shorthand || key is "animation-duration") Put(block, Property.AnimationDuration, rank, new() { Number = duration });
        if (shorthand || key is "animation-iteration-count") Put(block, Property.AnimationIterations, rank, new() { Number = iterations });
        if (shorthand || key is "animation-fill-mode") Put(block, Property.AnimationFill, rank, new() { Number = fill });
        if (shorthand || key is "animation-delay") Put(block, Property.AnimationDelay, rank, new() { Number = delay });
        if (shorthand || key is "animation-direction") Put(block, Property.AnimationDirection, rank, new() { Number = (int)direction });
        if (shorthand || key is "animation-timing-function") Put(block, Property.AnimationTiming, rank, new() { Number = (int)timing });
    }

    private CssAnimation? Animation(ReadOnlySpan<Declaration> values)
    {
        int id = (int)values[(int)Property.AnimationName].Number;
        float duration = values[(int)Property.AnimationDuration].Number;
        var count = values[(int)Property.AnimationIterations];
        if (id == 0 || duration <= 0 || count.Rank != 0 && count.Number == 0) return null;
        string name = _animationNames[id-1];
        return _keyframes.TryGetValue(name, out var frames)
            ? new(name, frames, duration, count.Rank == 0 ? 1 : count.Number, (int)values[(int)Property.AnimationFill].Number,
                values[(int)Property.AnimationDelay].Number, (CssDirection)values[(int)Property.AnimationDirection].Number,
                (CssTiming)values[(int)Property.AnimationTiming].Number)
            : null;
    }
}
