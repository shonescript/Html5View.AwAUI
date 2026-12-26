using AwAUI.Graphics;

namespace Shone.Html5;

internal readonly record struct CssFrame(float Position, float? Opacity, CssTransform? Matrix,
    CssTransform? Scale, CssTransform? Rotate, CssTransform? Translate, CssEasing? Curve)
{
    internal Filter? Filter { get; init; }
    internal CssClip? Clip { get; init; }
    internal bool HasClip { get; init; }
    internal BoxSize? Distance { get; init; }
    internal CssFrame(float position, float? opacity, float? x, float? y, float? fx = null, float? fy = null)
        : this(position, opacity, x.HasValue || y.HasValue || fx.HasValue || fy.HasValue ?
            CssTransform.Translation(x ?? 0, y ?? 0, fx ?? 0, fy ?? 0) : null,
            null, null, null, null) { }
}

internal enum CssTiming { Ease, Linear, EaseIn, EaseOut, EaseInOut, StepStart, StepEnd }
internal enum CssDirection { Normal, Reverse, Alternate, AlternateReverse }

internal readonly record struct TransformChannels(CssTransform Matrix, CssTransform Scale, CssTransform Rotate, CssTransform Translate)
{
    internal CssTransform Compose() => Matrix.Then(Scale).Then(Rotate).Then(Translate);
}

internal sealed record CssAnimation(string Name, CssFrame[] Frames, float Duration, float Iterations,
    int Fill, float Delay, CssDirection Direction, CssTiming Timing)
{
    internal CssEasing? Curve { get; init; }
    internal CssAnimation? Next { get; init; }
    internal bool Paused { get; init; }
    internal byte Tracks { get; init; } = TrackMask(Frames);
    private static byte TrackMask(CssFrame[] frames)
    {
        byte tracks = 0;
        foreach (ref readonly var frame in frames.AsSpan())
        {
            if (frame.Matrix.HasValue) tracks |= 1;
            if (frame.Scale.HasValue) tracks |= 2;
            if (frame.Rotate.HasValue) tracks |= 4;
            if (frame.Translate.HasValue) tracks |= 8;
            if (frame.Filter != null) tracks |= 16;
            if (frame.HasClip) tracks |= 32;
            if (frame.Distance.HasValue) tracks |= 64;
        }
        return tracks;
    }
    internal TransformChannels Channels { get; init; }
    internal byte ImportantChannels { get; init; }

    internal BoxStyle Sample(BoxStyle basis, double elapsed, out bool done)
    {
        var channels = new TransformChannels(basis.HasTransform ? basis.Transform : CssTransform.Identity,
            CssTransform.Identity, CssTransform.Identity, CssTransform.Identity);
        return Sample(basis, ref channels, elapsed, out done);
    }

    internal BoxStyle Sample(BoxStyle basis, ref TransformChannels channels, double elapsed, out bool done,
        float? timeline = null, string? composition = null)
    {
        elapsed -= Delay;
        double cycle = elapsed < 0 ? 0 : Duration == 0 ? float.IsFinite(Iterations) ? Iterations : 1 :
            Math.Min(Iterations, elapsed / Duration);
        done = elapsed >= 0 && (Duration == 0 || cycle >= Iterations);
        if (timeline is { } fraction)
        {
            elapsed = fraction;
            done = fraction > 1 || Iterations == 0;
            cycle = Math.Clamp(fraction, 0, 1) * (float.IsFinite(Iterations) ? Iterations : 1);
        }
        if ((done && (Fill & 1) == 0) || (elapsed < 0 && (Fill & 2) == 0)) return basis;
        float t = (float)(cycle - Math.Floor(cycle));
        double iteration = Math.Floor(cycle);
        if ((done || timeline >= 1) && cycle > 0 && t == 0) { t = 1; iteration--; }
        bool reverse = Direction is CssDirection.Reverse or CssDirection.AlternateReverse;
        if (Direction is CssDirection.Alternate or CssDirection.AlternateReverse && iteration % 2 == 1) reverse = !reverse;
        if (reverse) t = 1-t;
        int properties = Tracks & ~(ImportantChannels | (basis.ImportantTransform ? 1 : 0));
        bool additive = composition is "add" or "accumulate";
        CssTransform Compose(int channel, CssTransform current)
        {
            if ((properties & channel) == 0) return current;
            if (!additive) return SampleMatrix(channel, current, t);
            var delta = SampleMatrix(channel, CssTransform.Identity, t);
            if (composition == "accumulate" && current.Spatial == null && delta.Spatial == null &&
                current.Pixels.M12 == 0 && current.Pixels.M21 == 0 && delta.Pixels.M12 == 0 && delta.Pixels.M21 == 0)
                return new(current.Pixels + delta.Pixels - System.Numerics.Matrix3x2.Identity,
                    current.Width + delta.Width, current.Height + delta.Height);
            return delta.Then(current);
        }
        if ((properties & 15) != 0)
        {
            channels = new(Compose(1, channels.Matrix), Compose(2, channels.Scale),
                Compose(4, channels.Rotate), Compose(8, channels.Translate));
        }
        return basis with
        {
            HasTransform = basis.HasTransform || (properties & 15) != 0,
            Transform = (properties & 15) == 0 ? basis.Transform : channels.Compose(),
            Filter = (properties & 16) == 0 ? basis.Filter :
                SampleEffect(basis.Filter, t, static frame => (frame.Filter != null, frame.Filter is { IsEmpty: false } ? frame.Filter : null), CssCascade.BlendFilter),
            ClipPath = (properties & 32) == 0 ? basis.ClipPath :
                SampleEffect(basis.ClipPath, t, static frame => (frame.HasClip, frame.Clip), CssClip.Blend),
            Motion = (properties & 64) == 0 ? basis.Motion : SampleMotion(basis.Motion ?? CssMotion.Initial, t),
            Opacity = basis.ImportantOpacity ? basis.Opacity : Math.Clamp(additive ?
                basis.Opacity + Interpolate(0, t) : Interpolate(basis.Opacity, t),0,1)
        };
    }

    private CssMotion SampleMotion(CssMotion basis, float t)
    {
        float start = 0;
        BoxSize from = basis.Distance;
        CssEasing? curve = null;
        foreach (ref readonly var frame in Frames.AsSpan())
        {
            if (frame.Distance is not { } distance) continue;
            if (frame.Position > t) return Blend(distance, frame.Position);
            from = distance;
            start = frame.Position;
            curve = frame.Curve;
        }
        return start == 1 ? basis with { Distance = from } : Blend(basis.Distance, 1);

        CssMotion Blend(BoxSize to, float end)
        {
            float fraction = Progress((t - start) / (end - start), curve);
            float a = from.Unit == SizeUnit.Fraction ? from.Value : 0;
            float b = to.Unit == SizeUnit.Fraction ? to.Value : 0;
            float absolute = (from.Resolve(0) ?? 0) * (1 - fraction) + (to.Resolve(0) ?? 0) * fraction;
            return basis with { Distance = a == 0 && b == 0 ? new(absolute, SizeUnit.Pixels) :
                new(a + (b - a) * fraction, SizeUnit.Fraction, absolute) };
        }
    }

    private T? SampleEffect<T>(T? basis, float t, Func<CssFrame, (bool Defined, T? Value)> read,
        Func<T?, T?, float, T?> blend) where T : class
    {
        float start = 0;
        var from = basis;
        CssEasing? curve = null;
        foreach (ref readonly var frame in Frames.AsSpan())
        {
            var (defined, value) = read(frame);
            if (!defined) continue;
            if (frame.Position > t) return blend(from, value, Progress((t - start) / (frame.Position - start), curve));
            from = value;
            start = frame.Position;
            curve = frame.Curve;
        }
        return start == 1 ? from : blend(from, basis, Progress((t - start) / (1 - start), curve));
    }

    private CssTransform SampleMatrix(int channel, CssTransform basis, float t)
    {
        float start = 0;
        var from = basis;
        CssEasing? curve = null;
        foreach (ref readonly var frame in Frames.AsSpan())
        {
            var value = channel switch { 1 => frame.Matrix, 2 => frame.Scale, 4 => frame.Rotate, _ => frame.Translate };
            if (!value.HasValue) continue;
            if (frame.Position > t) return CssTransform.Interpolate(from, value.Value, Progress((t-start)/(frame.Position-start),curve));
            from = value.Value;
            start = frame.Position;
            curve = frame.Curve;
        }
        return start == 1 ? from : CssTransform.Interpolate(from,basis,Progress((t-start)/(1-start),curve));
    }

    private float Interpolate(float basis, float t)
    {
        float start = 0, from = basis;
        CssEasing? curve = null;
        foreach (ref readonly var frame in Frames.AsSpan())
        {
            float? value = frame.Opacity;
            if (!value.HasValue) continue;
            if (frame.Position > t) return from + (value.Value - from) * Progress((t-start)/(frame.Position-start),curve);
            start = frame.Position;
            from = value.Value;
            curve = frame.Curve;
        }
        return start == 1 ? from : from + (basis-from)*Progress((t-start)/(1-start),curve);
    }

    private float Progress(float t, CssEasing? curve) => (curve ?? Curve)?.Evaluate(t) ?? Ease(Timing,t);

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
    private sealed class FrameSource(string? tokens, CssFrame[] frames, Guard? guard, FrameSource? previous)
    {
        internal readonly Guard? Condition = guard;
        internal readonly FrameSource? Previous = previous;
        internal readonly string? Tokens = tokens;
        internal CssFrame[] Frames = frames;
        internal CssVariableEnvironment? Environment;
    }

    private readonly Dictionary<string,FrameSource> _keyframes = new(StringComparer.Ordinal);
    private int _frameSourceCount;
    private readonly List<string> _animationNames = [];

    private void ParseKeyframes(ReadOnlySpan<char> header, ReadOnlySpan<char> body)
    {
        var name = header[10..].Trim();
        if (name.IsEmpty || name.Length > 128 || _frameSourceCount >= 256) return;
        var frames = ReadFrames(body, null);
        if (frames == null) return;
        // A conditional definition supersedes the previous one only while
        // its enclosing @media rules match the current viewport.
        string key = name.ToString();
        var previous = _guard == null ? null : _keyframes.GetValueOrDefault(key);
        _keyframes[key] = new(HasVariable(body) ? body.ToString() : null, frames, _guard, previous);
        _frameSourceCount++;
    }

    private static CssFrame[]? ReadFrames(ReadOnlySpan<char> body, CssVariableEnvironment? variables)
    {
        SortedDictionary<float,CssFrame> frames = [];
        Span<char> buffer = stackalloc char[512];
        while (!(body = body.TrimStart()).IsEmpty)
        {
            int open = FindTopLevel(body, "{");
            if (open == body.Length) return null;
            var keys = body[..open];
            body = body[(open+1)..];
            int end = MatchingBrace(body);
            if (end < 0) return null;
            var declarations = body[..end];
            body = body[(end+1)..];
            float? opacity = null;
            Filter? filter = null;
            BoxSize? distance = null;
            CssClip? clip = null;
            bool hasClip = false;
            CssTransform? matrix = null, scale = null, rotate = null, translate = null;
            CssEasing? curve = null;
            while (Next(ref declarations, out var key, out var raw))
            {
                if (StripPriority(ref raw)) continue;
                if (HasVariable(raw))
                {
                    if (Expand(raw, variables) is not { } expanded) continue;
                    raw = expanded.AsSpan().Trim();
                }
                int n = raw.ToLowerInvariant(buffer);
                if (n <= 0) continue;
                var value = buffer[..n];
                if (key.Equals("offset-distance", StringComparison.OrdinalIgnoreCase) && ClipLength(value, out var offset))
                    distance = offset;
                if (key.Equals("filter", StringComparison.OrdinalIgnoreCase))
                    filter = value is "none" ? Filter.Empty : ParseDrawingFilter(value) ?? filter;
                if (key.Equals("clip-path", StringComparison.OrdinalIgnoreCase))
                {
                    if (value is "none") { hasClip = true; clip = null; }
                    else if (ClipShape(value, out var shape)) { hasClip = true; clip = shape; }
                }
                if (key.Equals("opacity", StringComparison.OrdinalIgnoreCase) && Channel(value, 1, out float alpha)) opacity = alpha;
                if (key.Equals("transform", StringComparison.OrdinalIgnoreCase) && ParseTransform(value, out var m)) matrix = m;
                if (key.Equals("translate", StringComparison.OrdinalIgnoreCase) && IndividualTransform(Property.Translate, value, out var tr)) translate = tr;
                if (key.Equals("rotate", StringComparison.OrdinalIgnoreCase) && IndividualTransform(Property.Rotate, value, out var rot)) rotate = rot;
                if (key.Equals("scale", StringComparison.OrdinalIgnoreCase) && IndividualTransform(Property.Scale, value, out var sc)) scale = sc;
                if (key.Equals("animation-timing-function", StringComparison.OrdinalIgnoreCase) && CssEasing.Parse(value.ToString(), out var easing)) curve = easing;
            }
            foreach (var range in keys.Split(','))
            {
                var key = keys[range].Trim();
                float percent;
                if (key is "from") percent = 0;
                else if (key is "to") percent = 100;
                else if (!key.EndsWith("%") || !Number(key[..^1], out percent) || percent is < 0 or > 100) continue;
                if (frames.Count >= 128) return null;
                float t = percent / 100;
                frames.TryGetValue(t, out var old);
                frames[t] = new(t, opacity ?? old.Opacity, matrix ?? old.Matrix, scale ?? old.Scale, rotate ?? old.Rotate,
                    translate ?? old.Translate, curve ?? old.Curve)
                {
                    Filter = filter ?? old.Filter, Clip = hasClip ? clip : old.Clip, HasClip = hasClip || old.HasClip,
                    Distance = distance ?? old.Distance
                };
            }
        }
        return frames.Count > 0 ? frames.Values.ToArray() : null;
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
            else if (component is -1 or 1 && token == "auto") { slot = 1; value = 0; }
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

    private CssAnimation? Animation(ReadOnlySpan<Declaration> values, in TransformChannels channels, CssVariableEnvironment? variables)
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
            if (row[0] == 0) continue;
            string name = _animationNames[(int)row[0]-1];
            if (!_keyframes.TryGetValue(name,out var source)) continue;
            while (source != null && !ConditionsMatch(source.Condition, _element)) source = source.Previous;
            if (source == null) continue;
            if (source.Tokens != null && !ReferenceEquals(source.Environment, variables ??= EnvironmentAt(_element)))
            {
                if (ReadFrames(source.Tokens, variables) is not { } resolved) continue;
                source.Environment = variables;
                source.Frames = resolved;
            }
            var frames = source.Frames;
            next = new(name,frames,row[1],row[2],(int)row[3],row[4],(CssDirection)row[5],CssTiming.Ease)
            {
                Curve = _easings[(int)row[6]], Paused = row[7]!=0, Next = next,
                Channels = channels,
                ImportantChannels = (byte)(((values[(int)Property.Transform].Rank & Important) != 0 ? 1 : 0) |
                    ((values[(int)Property.Scale].Rank & Important) != 0 ? 2 : 0) |
                    ((values[(int)Property.Rotate].Rank & Important) != 0 ? 4 : 0) |
                    ((values[(int)Property.Translate].Rank & Important) != 0 ? 8 : 0) |
                    ((values[(int)Property.Filter].Rank & Important) != 0 ? 16 : 0) |
                    ((values[(int)Property.ClipPath].Rank & Important) != 0 ? 32 : 0) |
                    ((values[(int)Property.OffsetDistance].Rank & Important) != 0 ? 64 : 0))
            };
        }
        return next;
    }

}
