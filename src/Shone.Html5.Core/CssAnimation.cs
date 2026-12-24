namespace Shone.Html5;

internal readonly record struct CssFrame(float Position, float? Opacity, float? X, float? Y, float? Fx = null, float? Fy = null);

internal enum CssTiming { Ease, Linear, EaseIn, EaseOut, EaseInOut, StepStart, StepEnd }
internal enum CssDirection { Normal, Reverse, Alternate, AlternateReverse }

internal sealed record CssAnimation(string Name, CssFrame[] Frames, float Duration, float Iterations,
    int Fill, float Delay, CssDirection Direction, CssTiming Timing)
{
    internal CssEasing? Curve { get; init; }
    internal CssAnimation? Next { get; init; }
    internal bool Paused { get; init; }
    internal bool HasTranslation { get; init; }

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
            HasTransform = basis.HasTransform || HasTranslation && !basis.ImportantTransform,
            TranslateXFraction = !HasTranslation || basis.ImportantTransform ? basis.TranslateXFraction : Interpolate(3, basis.TranslateXFraction, t),
            TranslateYFraction = !HasTranslation || basis.ImportantTransform ? basis.TranslateYFraction : Interpolate(4, basis.TranslateYFraction, t),
            Opacity = basis.ImportantOpacity ? basis.Opacity : Math.Clamp(Interpolate(0, basis.Opacity, t),0,1),
            TranslateX = basis.ImportantTransform ? basis.TranslateX : Interpolate(1, basis.TranslateX, t),
            TranslateY = basis.ImportantTransform ? basis.TranslateY : Interpolate(2, basis.TranslateY, t)
        };
    }

    private float Interpolate(int channel, float basis, float t)
    {
        float start = 0, from = basis;
        foreach (var frame in Frames)
        {
            float? value = channel switch { 0 => frame.Opacity, 1 => frame.X, 2 => frame.Y, 3 => frame.Fx, _ => frame.Fy };
            if (!value.HasValue) continue;
            if (frame.Position > t) return from + (value.Value - from) * Progress((t-start)/(frame.Position-start));
            start = frame.Position;
            from = value.Value;
        }
        return start == 1 ? from : from + (basis-from)*Progress((t-start)/(1-start));
    }

    private float Progress(float t) => Curve?.Evaluate(t) ?? Ease(Timing,t);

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
            float? opacity = null, x = null, y = null, fx = null, fy = null;
            while (Next(ref declarations, out var key, out var raw))
            {
                if (StripPriority(ref raw)) continue;
                int n = raw.ToLowerInvariant(buffer);
                if (n <= 0) continue;
                var value = buffer[..n];
                if (key.Equals("opacity", StringComparison.OrdinalIgnoreCase) && Channel(value, 1, out float alpha)) opacity = alpha;
                if (key.Equals("transform", StringComparison.OrdinalIgnoreCase) && Translate(value, out float dx, out float dy, out float ax, out float ay))
                    (x,y,fx,fy) = (dx,dy,ax,ay);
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
                frames[t] = new(t, opacity ?? old.Opacity, x ?? old.X, y ?? old.Y, fx ?? old.Fx, fy ?? old.Fy);
            }
        }
        if (frames.Count > 0) _keyframes[name.ToString()] = frames.Values.ToArray();
    }

    private readonly List<CssEasing> _easings = [CssEasing.Default];
    private readonly List<float[]> _animationLists = [];
    private const int AnimationComponents = 8;

    // Keep the component lists separate until the cascade has chosen a winner
    // for each longhand. The name list sets the length, even across none slots.
    private void ParseAnimation(ReadOnlySpan<char> key, ReadOnlySpan<char> value, ulong rank, Span<Declaration> block)
    {
        int component = key switch
        {
            "animation" => -1, "animation-name" => 0, "animation-duration" => 1,
            "animation-iteration-count" => 2, "animation-fill-mode" => 3, "animation-delay" => 4,
            "animation-direction" => 5, "animation-timing-function" => 6, "animation-play-state" => 7, _ => -2
        };
        if (component == -2) return;
        Span<float> entries = stackalloc float[32 * AnimationComponents];
        int count = 0;
        while (true)
        {
            if (count == 32) return;
            int comma = FindTopLevel(value, ",");
            var row = entries.Slice(count * AnimationComponents, AnimationComponents);
            row.Clear();
            row[2] = 1;
            if (!ParseOneAnimation(value[..comma].Trim(), component, row)) return;
            count++;
            if (comma == value.Length) break;
            value = value[(comma + 1)..];
        }
        if (count > 1 && _animationLists.Count > 4096 - AnimationComponents) return;
        for (int i = 0; i < AnimationComponents; i++)
        {
            if (component >= 0 && i != component) continue;
            Declaration part = new() { Number = entries[i] };
            if (count > 1)
            {
                var list = new float[count];
                for (int j=0;j<count;j++) list[j] = entries[j * AnimationComponents + i];
                int existing = _animationLists.FindIndex(previous=>previous.AsSpan().SequenceEqual(list));
                if (existing < 0) { existing = _animationLists.Count; _animationLists.Add(list); }
                part.Y = existing + 1;
            }
            Put(block, (Property)((int)Property.AnimationName + i), rank, part);
        }
    }

    private bool ParseOneAnimation(ReadOnlySpan<char> rest, int component, Span<float> row)
    {
        if (rest.IsEmpty) return false;
        int seen = 0;
        while (!rest.IsEmpty)
        {
            int end = FindTopLevel(rest, Whitespace);
            var part = rest[..end];
            rest = rest[end..].TrimStart();
            if (component >= 0 && !rest.IsEmpty) return false;
            string token = part.ToString();
            int slot;
            float value;
            if (component is -1 or 1 or 4 && TransitionDuration(part[0]=='-' ? part[1..] : part,out float ms,86400000))
            {
                slot = component == 4 || (seen & 2) != 0 ? 4 : 1;
                if (slot == 1 && part[0]=='-') return false;
                value = part[0]=='-' ? -ms : ms;
            }
            else if (component is -1 or 2 && (token == "infinite" || Number(part,out _) ))
            {
                slot = 2;
                if (token == "infinite") value = float.PositiveInfinity;
                else if (!Number(part,out value) || value < 0) return false;
            }
            else if (component is -1 or 3 && token is "forwards" or "backwards" or "both" or "none")
            {
                slot = 3;
                value = token switch { "forwards"=>1, "backwards"=>2, "both"=>3, _=>0 };
            }
            else if (component is -1 or 5 && token is "normal" or "reverse" or "alternate" or "alternate-reverse")
            {
                slot = 5;
                value = token switch { "reverse"=>1, "alternate"=>2, "alternate-reverse"=>3, _=>0 };
            }
            else if (component is -1 or 6 && CssEasing.Parse(token,out var curve))
            {
                slot = 6;
                int index = _easings.FindIndex(item=>item.Text==token);
                if (index < 0)
                {
                    if (_easings.Count >= 1024) return false;
                    index = _easings.Count;
                    _easings.Add(curve);
                }
                value = index;
            }
            else if (component is -1 or 7 && token is "paused" or "running")
            {
                slot = 7;
                value = token == "paused" ? 1 : 0;
            }
            else if (component is -1 or 0 && token.Length <= 128 && !part.ContainsAny("(){};") && !char.IsDigit(part[0]))
            {
                slot = 0;
                int index = token == "none" ? 0 : _animationNames.IndexOf(token)+1;
                if (index == 0 && token != "none")
                {
                    if (_animationNames.Count >= 1024) return false;
                    _animationNames.Add(token);
                    index = _animationNames.Count;
                }
                value = index;
            }
            else return false;
            if ((seen & (1<<slot)) != 0) return false;
            seen |= 1<<slot;
            row[slot] = value;
        }
        return true;
    }

    private CssAnimation? Animation(ReadOnlySpan<Declaration> values)
    {
        var names = values[(int)Property.AnimationName];
        if (names.Rank == 0) return null;
        int count = names.Y == 0 ? 1 : _animationLists[(int)names.Y-1].Length;
        CssAnimation? next = null;
        Span<float> row = stackalloc float[AnimationComponents];
        for (int index=count-1;index>=0;index--)
        {
            for (int i=0;i<row.Length;i++)
            {
                var d = values[(int)Property.AnimationName+i];
                if (d.Y==0) row[i] = i==2 && d.Rank==0 ? 1 : d.Number;
                else
                {
                    var list = _animationLists[(int)d.Y-1];
                    row[i] = list[index % list.Length];
                }
            }
            if (row[0] == 0 || row[1] <= 0 || row[2] == 0) continue;
            string name = _animationNames[(int)row[0]-1];
            if (!_keyframes.TryGetValue(name,out var frames)) continue;
            next = new(name,frames,row[1],row[2],(int)row[3],row[4],(CssDirection)row[5],CssTiming.Ease)
            {
                Curve = _easings[(int)row[6]], Paused = row[7]!=0, Next = next,
                HasTranslation = Array.Exists(frames,static frame=>frame.X.HasValue)
            };
        }
        return next;
    }

}
