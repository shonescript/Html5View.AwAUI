using System.Globalization;

namespace Shone.Html5;

internal enum GridUnit : byte { Auto, Px, Em, Fraction, Fr, MinContent, MaxContent, MinFraction, MaxFraction }
internal enum GridAlign : byte { Normal, Start, End, Center, Stretch, SpaceBetween, SpaceAround, SpaceEvenly, Baseline, Auto, FlexStart, FlexEnd }
internal readonly record struct GridBreadth(GridUnit Unit, float Value = 0, float Limit = 0)
{
    internal GridBreadth Pixels(float em) => Unit == GridUnit.Em ? new(GridUnit.Px, Value * em) : this;
    internal bool Relative => Unit is GridUnit.Fraction or GridUnit.MinFraction or GridUnit.MaxFraction;
    internal bool Fixed => Unit is GridUnit.Px or GridUnit.Em || Relative;

    internal float Resolve(float em, float size) => Unit switch
    {
        GridUnit.Px => Value,
        GridUnit.Em => Value * em,
        GridUnit.Fraction => Value * size,
        GridUnit.MinFraction => Math.Min(Value * size, Limit),
        GridUnit.MaxFraction => Math.Max(Value * size, Limit),
        _ => 0
    };

    internal static bool Parse(ReadOnlySpan<char> text, out GridBreadth result)
    {
        result = default;
        const StringComparison ignore = StringComparison.OrdinalIgnoreCase;
        if (text.Equals("auto", ignore)) return true;
        if (text.Equals("min-content", ignore)) { result = new(GridUnit.MinContent); return true; }
        if (text.Equals("max-content", ignore)) { result = new(GridUnit.MaxContent); return true; }
        GridUnit unit;
        int suffix = 2;
        float scale = 1;
        if (text.EndsWith("px", ignore)) unit = GridUnit.Px;
        else if (text.EndsWith("rem", ignore)) { unit = GridUnit.Px; suffix = 3; scale = 16; }
        else if (text.EndsWith("pt", ignore)) { unit = GridUnit.Px; scale = 96f / 72; }
        else if (text.EndsWith("em", ignore)) unit = GridUnit.Em;
        else if (text.EndsWith("fr", ignore)) unit = GridUnit.Fr;
        else if (text.EndsWith('%')) { unit = GridUnit.Fraction; suffix = 1; }
        else { unit = GridUnit.Px; suffix = 0; }
        var number = text[..^suffix];
        if (number.IsEmpty || number[^1] == '.' || !float.TryParse(number,
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
            CultureInfo.InvariantCulture, out float n) || !(n is >= 0 and <= 16_777_216) || suffix == 0 && n != 0) return false;
        result = new(unit, unit == GridUnit.Fraction ? n / 100 : n * scale);
        return true;
    }
}

internal readonly record struct GridTrack(GridBreadth Min, GridBreadth Max, bool FitContent = false)
{
    internal GridTrack Pixels(float em) => new(Min.Pixels(em), Max.Pixels(em), FitContent);
}

// Number == 0 distinguishes a bare name (including area references) from e.g. 1 foo.
internal readonly record struct GridLine(int Number = 0, string? Name = null, bool Span = false);
internal readonly record struct GridArea(int RowStart, int ColumnStart, int RowEnd, int ColumnEnd);

internal sealed record GridStyle
{
    internal const int MaxTracks = 1024;
    internal static GridStyle Default { get; } = new();
    internal FlexStyle? Flex { get; init; }
    internal GridTemplate? Columns { get; init; }
    internal GridTemplate? Rows { get; init; }
    internal GridAreas? Areas { get; init; }
    internal GridBreadth ColumnGap { get; init; }
    internal GridBreadth RowGap { get; init; }
    internal GridLine ColumnStart { get; init; }
    internal GridLine ColumnEnd { get; init; }
    internal GridLine RowStart { get; init; }
    internal GridLine RowEnd { get; init; }
    internal GridAlign JustifyItems { get; init; }
    internal GridAlign AlignItems { get; init; }
    internal GridAlign JustifySelf { get; init; } = GridAlign.Auto;
    internal GridAlign AlignSelf { get; init; } = GridAlign.Auto;
    internal GridAlign JustifyContent { get; init; }
    internal GridAlign AlignContent { get; init; }
    internal int Order { get; init; }
    internal int? ZIndex { get; init; }
    internal bool ColumnFlow { get; init; }
    internal bool Dense { get; init; }
    internal bool ZeroMinWidth { get; init; }
    internal bool ZeroMinHeight { get; init; }

    // Style equality must survive reparsing or eviction from the inline cache.
    private readonly TrackList _autoColumns, _autoRows;
    internal GridTrack[]? AutoColumns { get => _autoColumns.Items; init => _autoColumns = new(value); }
    internal GridTrack[]? AutoRows { get => _autoRows.Items; init => _autoRows = new(value); }
    private readonly record struct TrackList(GridTrack[]? Items)
    {
        public bool Equals(TrackList other) => Items == other.Items || Items.AsSpan().SequenceEqual(other.Items);
        public override int GetHashCode() => Items?.Length ?? 0;
    }
}

internal sealed class GridAreas : IEquatable<GridAreas>
{
    private readonly string _text;
    private readonly Dictionary<string, GridArea> _areas = new(StringComparer.Ordinal);
    internal int ColumnCount { get; private set; }
    internal int RowCount { get; private set; }
    private GridAreas(string text) => _text = text;
    public bool Equals(GridAreas? other) => other != null && _text == other._text;
    public override bool Equals(object? obj) => Equals(obj as GridAreas);
    public override int GetHashCode() => _text.GetHashCode(StringComparison.Ordinal);
    internal bool TryGetValue(ReadOnlySpan<char> name, out GridArea area) =>
        _areas.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(name, out area);

    // Each row must extend precisely the same horizontal run as the preceding row.
    internal static GridAreas? Parse(string text)
    {
        if (text.Length > GridTemplate.MaxLength) return null;
        var result = new GridAreas(text);
        var areas = result._areas.GetAlternateLookup<ReadOnlySpan<char>>();
        var input = text.AsSpan().Trim();
        while (!input.IsEmpty)
        {
            int row = result.RowCount++, col = 0;
            if (row >= GridStyle.MaxTracks || input[0] is not ('\'' or '"')) return null;
            int end = input[1..].IndexOf(input[0]);
            if (end < 0) return null;
            var cells = input.Slice(1, end);
            input = input[(end + 2)..].TrimStart();
            if (cells.ContainsAny('\n', '\r', '\f')) return null;
            while (!(cells = cells.TrimStart()).IsEmpty)
            {
                if (col >= GridStyle.MaxTracks) return null;
                if (cells[0] == '.')
                {
                    cells = cells.TrimStart('.');
                    col++;
                    continue;
                }
                int length = 0;
                while (length < cells.Length && GridTemplate.NameChar(cells[length])) length++;
                if (length is 0 or > GridTemplate.MaxName) return null;
                var name = cells[..length];
                int start = col;
                do
                {
                    col++;
                    cells = cells[length..].TrimStart();
                } while (cells.StartsWith(name) && (cells.Length == length || !GridTemplate.NameChar(cells[length])));
                if (col > GridStyle.MaxTracks) return null;
                if (areas.TryGetValue(name, out var previous))
                {
                    if (previous.RowEnd != row || previous.ColumnStart != start || previous.ColumnEnd != col) return null;
                    areas[name] = previous with { RowEnd = row + 1 };
                }
                else areas[name] = new(row, start, row + 1, col);
            }
            if (col == 0 || row != 0 && result.ColumnCount != col) return null;
            result.ColumnCount = col;
        }
        return result.RowCount > 0 ? result : null;
    }
}

// Keep repetitions compact until layout supplies a definite size. Line offsets refer
// to the minimum expansion (one automatic repetition), including trailing groups.
internal sealed class GridTemplate : IEquatable<GridTemplate>
{
    internal const int MaxLength = 8192, MaxName = 128;
    private const int Fill = -1, Fit = -2;
    private readonly record struct Group(GridTrack[] Tracks, int Count);
    private readonly record struct Line(int Offset, int Step, int Count, bool AfterAuto);
    private readonly string _text;
    private readonly List<Group> _groups = [];
    private Dictionary<string, List<Line>>? _names;
    private int _minimum, _autoSize;
    private bool _usesEm;
    private float? _inheritedEm;
    private GridTemplate(string text) => _text = text;
    internal bool Subgrid { get; private init; }
    internal bool Masonry { get; private init; }
    internal string? Keyword => Subgrid || Masonry ? _text : null;
    private GridTemplate? _parent;
    private int _parentFirst, _parentCount;
    internal bool Bound => Subgrid && _minimum > 0;

    // Capture only the used parent span. The parent's axis is scratch storage and can be
    // recycled as soon as the parent's layout returns.
    internal GridTemplate Bind(GridAxis axis, GridTemplate? parent, int first, int count, float gap, float before, float after)
    {
        var bound = new GridTemplate(_text)
        {
            Subgrid = true, _minimum = count, _names = _names,
            _parent = parent, _parentFirst = first - axis.Offset, _parentCount = axis.ExplicitCount
        };
        var tracks = new GridTrack[count];
        for (int i = 0; i < count; i++)
        {
            int index = first + i;
            float size = axis.Size(index, 1);
            if (i == 0) size -= before;
            else size += (axis.Start(index) - axis.Start(index - 1) - axis.Size(index - 1, 1) - gap) * .5f;
            if (i == count - 1) size -= after;
            else size += (axis.Start(index + 1) - axis.Start(index) - axis.Size(index, 1) - gap) * .5f;
            var breadth = new GridBreadth(GridUnit.Px, Math.Max(0, size));
            tracks[i] = new(breadth, breadth);
        }
        bound._groups.Add(new(tracks, 1));
        return bound;
    }
    public bool Equals(GridTemplate? other) => other != null && _text == other._text && _inheritedEm == other._inheritedEm;
    public override bool Equals(object? obj) => Equals(obj as GridTemplate);
    public override int GetHashCode() => HashCode.Combine(_text, _inheritedEm);

    // Explicit inheritance freezes em at the declaring parent's font, not the
    // child's. Groups and line maps are immutable after parsing and stay shared.
    internal GridTemplate Inherited(float em)
    {
        if (!_usesEm || _inheritedEm.HasValue) return this;
        var copy = (GridTemplate)MemberwiseClone();
        copy._inheritedEm = em;
        return copy;
    }

    internal bool HasName(int line, ReadOnlySpan<char> name, int expandedTrackCount)
    {
        int budget = int.MaxValue;
        return HasName(line, name, expandedTrackCount, ref budget);
    }

    internal bool HasName(int line, ReadOnlySpan<char> name, int expandedTrackCount, ref int budget)
    {
        if (_parent != null && _parent.HasName(_parentFirst + line, name, _parentCount, ref budget)) return true;
        if (_names == null || !_names.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(name, out var entries)) return false;
        int extra = _autoSize == 0 ? 0 : Math.Max(0, expandedTrackCount - _minimum);
        foreach (var entry in entries)
        {
            if (--budget < 0) throw new InvalidOperationException("Grid placement budget exceeded.");
            int delta = line - entry.Offset - (entry.AfterAuto ? extra : 0);
            int copies = entry.Count > 0 ? entry.Count : 1 + extra / entry.Step;
            if (delta >= 0 && delta % entry.Step == 0 && delta / entry.Step < copies) return true;
        }
        return false;
    }

    internal void Expand(float? available, float gap, float em, List<GridTrack> destination, out int fitStart, out int fitCount)
    {
        fitStart = -1;
        fitCount = 0;
        em = _inheritedEm ?? em;
        int copies = 1;
        if (_autoSize > 0 && available is float size && size > 0)
        {
            double remaining = (double)size + gap, pattern = 0;
            foreach (var group in _groups)
            {
                double cost = 0;
                foreach (var track in group.Tracks)
                {
                    float min = track.Min.Resolve(em, size), max = track.Max.Resolve(em, size);
                    cost += Math.Max(group.Count < 0 ? 1 : 0, Math.Max(min, max)) + (double)gap;
                }
                if (group.Count < 0) pattern = cost;
                else remaining -= group.Count * cost;
            }
            copies = (int)Math.Clamp(Math.Floor(remaining / pattern), 1, 1 + (GridStyle.MaxTracks - _minimum) / _autoSize);
        }
        foreach (var group in _groups)
        {
            int count = group.Count < 0 ? copies : group.Count;
            if (group.Count == Fit) { fitStart = destination.Count; fitCount = copies * group.Tracks.Length; }
            for (int i = 0; i < count; i++)
                foreach (var track in group.Tracks) destination.Add(track.Pixels(em));
        }
    }

    internal static GridTemplate? Parse(string text)
    {
        if (text.Length > MaxLength) return null;
        var result = new GridTemplate(text);
        var input = text.AsSpan().Trim();
        if (input.Equals("masonry", StringComparison.OrdinalIgnoreCase)) return new GridTemplate("masonry") { Masonry = true };
        if (input.StartsWith("subgrid", StringComparison.OrdinalIgnoreCase))
        {
            input = input[7..].TrimStart();
            var subgrid = new GridTemplate("subgrid" + (input.IsEmpty ? "" : " " + input.ToString())) { Subgrid = true };
            int line = 0;
            while (!input.IsEmpty)
            {
                int close = input.IndexOf(']');
                if (line > GridStyle.MaxTracks || input[0] != '[' || close < 0) return null;
                var names = input[1..close];
                foreach (var range in names.SplitAny(" \t\r\n\f"))
                {
                    if (names[range].IsEmpty) continue;
                    if (!ValidName(names[range])) return null;
                    string key = names[range].ToString();
                    subgrid._names ??= new(StringComparer.Ordinal);
                    if (!subgrid._names.TryGetValue(key, out var entries)) subgrid._names[key] = entries = [];
                    entries.Add(new(line, 1, 1, false));
                }
                input = input[(close+1)..].TrimStart();
                line++;
            }
            return subgrid;
        }
        bool fixedSizes = true;
        while (!input.IsEmpty)
        {
            int count = 1;
            if (input.StartsWith("repeat(", StringComparison.OrdinalIgnoreCase))
            {
                if (!Function(ref input, 7, out var body)) return null;
                int comma = body.IndexOf(',');
                if (comma <= 0) return null;
                var times = body[..comma].Trim();
                if (times.Equals("auto-fill", StringComparison.OrdinalIgnoreCase)) count = Fill;
                else if (times.Equals("auto-fit", StringComparison.OrdinalIgnoreCase)) count = Fit;
                else if (!int.TryParse(times, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out count) ||
                    count is < 1 or > GridStyle.MaxTracks) return null;
                if (count < 0 && result._autoSize != 0) return null;
                body = body[(comma + 1)..].Trim();
                if (!result.GroupBody(ref body, count, false, ref fixedSizes) || !body.IsEmpty) return null;
            }
            else if (!result.GroupBody(ref input, count, true, ref fixedSizes)) return null;
        }
        return result._minimum == 0 || result._autoSize != 0 && !fixedSizes ? null : result;
    }

    private bool GroupBody(ref ReadOnlySpan<char> body, int count, bool outer, ref bool fixedSizes)
    {
        List<GridTrack> tracks = [];
        List<(int Offset, string Name)>? names = null;
        bool previousNames = false;
        while (!body.IsEmpty)
        {
            if (body[0] == '[')
            {
                int close = body.IndexOf(']');
                if (close < 0 || previousNames) return false;
                previousNames = true;
                var list = body[1..close];
                foreach (var range in list.SplitAny(" \t\r\n\f"))
                {
                    var name = list[range];
                    if (name.IsEmpty) continue;
                    if (!ValidName(name)) return false;
                    (names ??= []).Add((_minimum + tracks.Count, name.ToString()));
                }
                body = body[(close + 1)..].TrimStart();
                continue;
            }
            if (outer && body.StartsWith("repeat(", StringComparison.OrdinalIgnoreCase)) break;
            previousNames = false;
            if (!Track(ref body, out var track)) return false;
            tracks.Add(track);
            _usesEm |= track.Min.Unit == GridUnit.Em || track.Max.Unit == GridUnit.Em;
            fixedSizes &= !track.FitContent && (track.Min.Fixed || track.Max.Fixed);
            if (_minimum + tracks.Count * Math.Max(1, count) > GridStyle.MaxTracks) return false;
        }
        if (!outer && tracks.Count == 0) return false;
        if (names != null)
        {
            _names ??= new(StringComparer.Ordinal);
            foreach (var (offset, name) in names)
            {
                if (!_names.TryGetValue(name, out var lines)) _names.Add(name, lines = []);
                lines.Add(new(offset, Math.Max(1, tracks.Count), count, _autoSize > 0));
            }
        }
        if (tracks.Count > 0)
        {
            if (count < 0) _autoSize = tracks.Count;
            _minimum += tracks.Count * Math.Max(1, count);
            _groups.Add(new(tracks.ToArray(), count));
        }
        return true;
    }

    internal static GridTrack[]? ParseAuto(ReadOnlySpan<char> body)
    {
        if (body.Length > MaxLength) return null;
        List<GridTrack> tracks = [];
        while (!body.IsEmpty)
        {
            if (tracks.Count >= GridStyle.MaxTracks || !Track(ref body, out var track)) return null;
            tracks.Add(track);
        }
        return tracks.Count > 0 ? tracks.ToArray() : null;
    }

    internal static bool Track(ref ReadOnlySpan<char> body, out GridTrack track)
    {
        track = default;
        if (body.StartsWith("fit-content(", StringComparison.OrdinalIgnoreCase))
        {
            if (!Function(ref body, 12, out var limit) || !GridBreadth.Parse(limit, out var max) || !max.Fixed) return false;
            track = new(default, max, FitContent: true);
            return true;
        }
        if (body.StartsWith("minmax(", StringComparison.OrdinalIgnoreCase))
        {
            if (!Function(ref body, 7, out var args)) return false;
            int comma = CssCascade.FindTopLevel(args, ",");
            if (comma == 0 || comma == args.Length || !TrackBreadth(args[..comma].Trim(), out var min) ||
                min.Unit == GridUnit.Fr || !TrackBreadth(args[(comma + 1)..].Trim(), out var max)) return false;
            track = new(min, max);
            return true;
        }
        int end = body.IndexOfAny(" \t\n\r\f[");
        if (end < 0) end = body.Length;
        if (!GridBreadth.Parse(body[..end], out var size)) return false;
        track = new(size.Unit == GridUnit.Fr ? default : size, size);
        body = body[end..].TrimStart();
        return true;
    }

    // Responsive auto-repeat tracks commonly cap their minimum at 100% of
    // the grid. Keep the percentage until the axis gets a definite size.
    private static bool TrackBreadth(ReadOnlySpan<char> text, out GridBreadth value)
    {
        bool min = text.StartsWith("min(", StringComparison.OrdinalIgnoreCase);
        if (!min && !text.StartsWith("max(", StringComparison.OrdinalIgnoreCase))
            return GridBreadth.Parse(text, out value);
        value = default;
        if (!Function(ref text, 4, out var args) || !text.IsEmpty) return false;
        int comma = args.IndexOf(',');
        if (comma <= 0 || !GridBreadth.Parse(args[..comma].Trim(), out var a) ||
            !GridBreadth.Parse(args[(comma + 1)..].Trim(), out var b) || !a.Fixed || !b.Fixed) return false;
        if (a.Unit == b.Unit)
        {
            value = new(a.Unit, min ? Math.Min(a.Value, b.Value) : Math.Max(a.Value, b.Value));
            return true;
        }
        if (b.Unit == GridUnit.Fraction) (a, b) = (b, a);
        if (a.Unit != GridUnit.Fraction || b.Unit != GridUnit.Px) return false;
        value = new(min ? GridUnit.MinFraction : GridUnit.MaxFraction, a.Value, b.Value);
        return true;
    }

    private static bool Function(ref ReadOnlySpan<char> body, int prefix, out ReadOnlySpan<char> args)
    {
        int depth = 1;
        for (int i = prefix; i < body.Length; i++)
        {
            if (body[i] == '(') depth++;
            else if (body[i] == ')' && --depth == 0)
            {
                args = body[prefix..i];
                body = body[(i + 1)..].TrimStart();
                return true;
            }
        }
        args = default;
        return false;
    }

    internal static bool NameChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or >= '\u0080';
    internal static bool ValidName(ReadOnlySpan<char> name)
    {
        if (name.IsEmpty || name.Length > MaxName || char.IsAsciiDigit(name[0]) ||
            name[0] == '-' && (name.Length == 1 || char.IsAsciiDigit(name[1]))) return false;
        foreach (char c in name) if (!NameChar(c)) return false;
        const StringComparison ignore = StringComparison.OrdinalIgnoreCase;
        return !name.Equals("auto", ignore) && !name.Equals("span", ignore) && !name.Equals("default", ignore) &&
            !name.Equals("initial", ignore) && !name.Equals("inherit", ignore) && !name.Equals("unset", ignore) &&
            !name.Equals("revert", ignore) && !name.Equals("revert-layer", ignore);
    }
}
