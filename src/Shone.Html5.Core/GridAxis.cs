using System.Runtime.InteropServices;
using AwAUI.Text;

namespace Shone.Html5;

// Scratch only. The DOM node remains the owner of style, geometry and paint state.
internal struct GridItem
{
    internal int Id, Sequence, Column, Row, ColumnSpan, RowSpan;
    internal GridStyle Style;
    internal GridStyle? Subgrid;
    internal float StackOffset;
    internal float Width, MinContent, MaxContent, Baseline;
    internal TextLayout? Text;
    internal bool Anonymous;
}

// One track sizing implementation for both axes. Explicit tracks are expanded before
// placement, then implicit tracks on either side repeat the auto-track list outwards.
internal sealed class GridAxis
{
    private struct Track
    {
        internal GridUnit Min, Max;
        internal float Base, Limit, Cap, Flex, Start, Baseline;
        internal bool Collapsed;
    }

    private readonly List<GridTrack> _explicit = [];
    private readonly List<(float Threshold, int Index)> _breakpoints = [];
    private Track[] _tracks = [];
    private int _count, _fitStart, _fitCount;
    private float? _available;
    private float _gap, _em;
    private GridAlign _alignment;
    internal bool NeedsContent { get; private set; }
    internal bool CyclicPercentage { get; private set; }
    internal float Extent { get; private set; }
    internal int ExplicitCount => _explicit.Count;
    internal float Gap => _gap;
    internal int Offset { get; private set; }
    internal float Start(int index) => _tracks[index].Start;
    internal float Size(int index, int span)
    {
        ref readonly var last = ref _tracks[index + span - 1];
        return last.Start + last.Base - _tracks[index].Start;
    }
    internal float Baseline(int index) => _tracks[index].Baseline;
    internal void RaiseBaseline(int index, float value) => _tracks[index].Baseline = Math.Max(value, _tracks[index].Baseline);

    internal void Expand(GridTemplate? template, float? available, GridBreadth gap, float em, GridAlign alignment)
    {
        _explicit.Clear();
        _available = available;
        _alignment = alignment;
        _em = em;
        _gap = Length(gap);
        CyclicPercentage = gap.Unit == GridUnit.Fraction;
        _fitStart = -1;
        _fitCount = 0;
        template?.Expand(available, _gap, em, _explicit, out _fitStart, out _fitCount);
    }

    internal void Rebase(float available, GridBreadth gap)
    {
        _available = available;
        _gap = Length(gap);
    }

    private float Length(GridBreadth size) => size.Unit switch
    {
        GridUnit.Em => size.Value * _em,
        GridUnit.Fraction => size.Value * (_available ?? 0),
        GridUnit.Px => size.Value,
        _ => 0
    };

    private GridUnit Unit(GridBreadth size) => size.Unit == GridUnit.Fraction && !_available.HasValue ? GridUnit.Auto : size.Unit;
    private static bool Fixed(GridUnit unit) => unit is GridUnit.Px or GridUnit.Fraction or GridUnit.Em;

    internal void Initialize(int count, int offset, GridTrack[]? implicitTracks, ReadOnlySpan<GridItem> items, bool columns)
    {
        Offset = offset;
        _count = count;
        if (_tracks.Length < count) Array.Resize(ref _tracks, Math.Max(count, _tracks.Length * 2));
        var specs = CollectionsMarshal.AsSpan(_explicit);
        NeedsContent = false;
        for (int i = 0; i < count; i++)
        {
            int index = i - offset;
            GridTrack spec = default;
            if ((uint)index < specs.Length) spec = specs[index];
            else if (implicitTracks is { Length: > 0 })
            {
                int cycle = index < 0 ? index : index - specs.Length;
                spec = implicitTracks[(cycle % implicitTracks.Length + implicitTracks.Length) % implicitTracks.Length];
            }
            CyclicPercentage |= spec.Min.Unit == GridUnit.Fraction || spec.Max.Unit == GridUnit.Fraction;
            var min = Unit(spec.Min);
            var max = spec.FitContent ? GridUnit.MaxContent : Unit(spec.Max);
            float start = Length(spec.Min);
            _tracks[i] = new Track
            {
                Min = min, Max = max, Base = start,
                Limit = Fixed(max) ? Math.Max(start, Length(spec.Max)) : start,
                Cap = spec.FitContent && Fixed(Unit(spec.Max)) ? Length(spec.Max) : float.PositiveInfinity,
                Flex = max == GridUnit.Fr ? spec.Max.Value : 0,
                Collapsed = index >= _fitStart && index < _fitStart + _fitCount
            };
            NeedsContent |= !Fixed(min) || (!Fixed(max) && (max != GridUnit.Fr || !_available.HasValue));
        }
        if (_fitCount == 0) return;
        foreach (ref readonly var item in items)
        {
            int first = columns ? item.Column : item.Row;
            int span = columns ? item.ColumnSpan : item.RowSpan;
            foreach (ref var track in _tracks.AsSpan(first, span)) track.Collapsed = false;
        }
        for (int i = offset + _fitStart; i < offset + _fitStart + _fitCount; i++)
            if (_tracks[i].Collapsed) _tracks[i] = new Track { Collapsed = true };
    }

    internal bool RequiresIntrinsic(int index, int span, bool zeroMin)
    {
        if (!NeedsContent) return false;
        // A clipped tile in a definite flex track has neither an intrinsic minimum
        // nor a max-content growth limit. Defer shaping until it enters the viewport.
        if (span != 1) return true;
        ref readonly var track = ref _tracks[index];
        bool intrinsicMin = !Fixed(track.Min) && !(zeroMin && track.Min == GridUnit.Auto);
        return intrinsicMin || !Fixed(track.Max) && (track.Max != GridUnit.Fr || !_available.HasValue);
    }

    // In a multi-track area spanning a flexible track, automatic minimum is zero.
    // Explicit minimums still contribute. Resolve single-track contributions first.
    internal void Contribute(int index, int span, float minimum, float maximum, bool zeroMin)
    {
        var area = _tracks.AsSpan(index, span);
        if (span == 1)
        {
            ref var track = ref area[0];
            float min = track.Min switch
            {
                GridUnit.MinContent => minimum, GridUnit.MaxContent => maximum,
                GridUnit.Auto when !zeroMin => minimum, _ => 0
            };
            if (track.Min == GridUnit.Auto && Fixed(track.Max)) min = Math.Min(min, track.Limit);
            track.Base = Math.Max(track.Base, min);
            float max = track.Max switch
            {
                GridUnit.MinContent => minimum,
                GridUnit.MaxContent or GridUnit.Auto => maximum,
                GridUnit.Fr when !_available.HasValue => maximum,
                _ => 0
            };
            track.Limit = Math.Max(track.Base, Math.Max(track.Limit, Math.Min(track.Cap, max)));
            return;
        }
        float taken = (span - 1) * _gap, preferred = taken, flex = 0;
        int minima = 0, limits = 0;
        foreach (ref readonly var t in area)
        {
            taken += t.Base;
            preferred += t.Limit;
            flex += t.Flex;
            if (!Fixed(t.Min)) minima++;
            if (!Fixed(t.Max)) limits++;
        }
        float minExtra = minima == 0 || zeroMin || flex > 0 ? 0 : Math.Max(0, minimum - taken) / minima;
        // With an indefinite axis, distribute a spanning item's remaining
        // max-content contribution in proportion to the flexible tracks.
        bool fractional = flex > 0 && !_available.HasValue;
        float maxExtra = limits == 0 ? 0 : Math.Max(0, maximum - preferred) / (fractional ? flex : limits);
        foreach (ref var track in area)
        {
            if (!Fixed(track.Min)) track.Base += minExtra;
            if (!Fixed(track.Max)) track.Limit += fractional ? maxExtra * track.Flex : maxExtra;
            track.Limit = Math.Max(track.Base, Math.Min(track.Cap, track.Limit));
        }
    }

    internal void Resolve()
    {
        var tracks = _tracks.AsSpan(0, _count);
        int visible = 0, stretch = 0;
        float total = 0, fr = 0, intrinsicFr = 0;
        _breakpoints.Clear();
        for (int i = 0; i < tracks.Length; i++)
        {
            ref var track = ref tracks[i];
            if (track.Collapsed) continue;
            visible++;
            if (track.Max == GridUnit.Auto) stretch++;
            if (track.Flex > 0)
            {
                fr += track.Flex;
                intrinsicFr = Math.Max(intrinsicFr, track.Limit / Math.Max(1, track.Flex));
            }
            else if (!_available.HasValue) track.Base = track.Limit;
            else if (track.Limit > track.Base) _breakpoints.Add((track.Limit - track.Base, i));
            total += track.Base;
        }
        total += Math.Max(0, visible - 1) * _gap;
        float free = Math.Max(0, (_available ?? total) - total);
        // Grow non-flexible tracks evenly to their limits. Sorting thresholds avoids
        // a quadratic sequence of passes when every growth limit is different.
        if (free > 0 && _breakpoints.Count > 0)
        {
            _breakpoints.Sort();
            int n = _breakpoints.Count;
            foreach (var (limit, i) in _breakpoints)
            {
                float add = Math.Min(limit, free / n--);
                tracks[i].Base += add;
                free -= add;
            }
        }
        if (fr > 0)
        {
            float fraction = intrinsicFr;
            if (_available.HasValue)
            {
                float pool = free;
                _breakpoints.Clear();
                for (int i = 0; i < tracks.Length; i++)
                {
                    ref readonly var t = ref tracks[i];
                    if (t.Flex <= 0 || t.Base <= 0) continue;
                    pool += t.Base;
                    _breakpoints.Add((t.Base / t.Flex, i));
                }
                _breakpoints.Sort();
                fraction = pool / Math.Max(1, fr);
                for (int p = _breakpoints.Count - 1; p >= 0 && _breakpoints[p].Threshold > fraction; p--)
                {
                    ref readonly var frozen = ref tracks[_breakpoints[p].Index];
                    pool -= frozen.Base;
                    fr -= frozen.Flex;
                    fraction = pool / Math.Max(1, fr);
                }
            }
            foreach (ref var track in tracks)
            {
                if (track.Flex <= 0) continue;
                float delta = Math.Max(0, fraction * track.Flex - track.Base);
                free -= delta;
                track.Base += delta;
            }
        }
        float extra = Math.Max(0, free);
        float share = stretch > 0 && _alignment is GridAlign.Normal or GridAlign.Stretch ? extra / stretch : 0;
        float gap = _gap, pos = 0;
        switch (_alignment)
        {
            case GridAlign.Center: pos = extra / 2; break;
            case GridAlign.End or GridAlign.FlexEnd: pos = extra; break;
            case GridAlign.SpaceBetween when visible > 1: gap += extra / (visible - 1); break;
            case GridAlign.SpaceAround when visible > 0: gap += extra / visible; pos = extra / (2 * visible); break;
            case GridAlign.SpaceEvenly: pos = extra / (visible + 1); gap += pos; break;
        }
        bool started = false;
        foreach (ref var track in tracks)
        {
            if (track.Collapsed) { track.Start = pos; continue; }
            if (started) pos += gap;
            started = true;
            track.Start = pos;
            if (track.Max == GridUnit.Auto) track.Base += share;
            pos += track.Base;
        }
        Extent = started ? pos : 0;
    }
}
