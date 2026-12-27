using System.Text;

namespace Shone.Html5;

public sealed partial class CssCascade
{
    public static string? GetProperty(string? cssText, string name) => GetProperty(cssText, name, out _);

    private static bool SameProperty(ReadOnlySpan<char> key, string name)
    {
        if (VariableName(name)) return key.Equals(name, StringComparison.Ordinal);
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        return key.Equals(name, comparison) ||
            IsAppearanceName(name) && IsAppearanceName(key) ||
            name.Equals("overflow-wrap", comparison) && key.Equals("word-wrap", comparison) ||
            name.Equals("word-wrap", comparison) && key.Equals("overflow-wrap", comparison);
    }

    private static bool IsAppearanceName(ReadOnlySpan<char> name) =>
        name.Equals("appearance", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("-webkit-appearance", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("-moz-appearance", StringComparison.OrdinalIgnoreCase);

    // A CSSStyleRule may contain a longer declaration block than an element's
    // style attribute. Keep the existing inline limit for element.style.
    public static string? GetProperty(string? cssText, string name, out bool important) =>
        GetProperty(cssText, name, out important, MaxInlineLength);

    internal static string? GetProperty(string? cssText, string name, out bool important, int maxLength)
    {
        important = false;
        if (string.IsNullOrEmpty(cssText)) return null;
        Require(cssText.Length <= maxLength);
        ReadOnlySpan<char> css = WithoutComments(cssText);
        GridKey gridKey = InlineGridKey(name);
        if (gridKey != GridKey.None) return GetGrid(css, gridKey, out important);
        string? found = null;
        while (Next(ref css, out var key, out var value))
        {
            if (!SameProperty(key, name)) continue;
            bool priority = StripPriority(ref value);
            if ((value.IsEmpty && !VariableName(name)) || (important && !priority)) continue;
            found = value.ToString();
            important = priority;
        }
        return found;
    }

    public static string[] InlineNames(string? text) => DeclarationNames(text, MaxInlineLength);

    internal static string[] DeclarationNames(string? text, int maxLength)
    {
        if (string.IsNullOrEmpty(text)) return [];
        Require(text.Length <= maxLength);
        ReadOnlySpan<char> rest = WithoutComments(text);
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (Next(ref rest, out var key, out var value))
        {
            if (value.IsEmpty && !VariableName(key)) continue;
            string name = VariableName(key) ? key.ToString() : key.ToString().ToLowerInvariant();
            if (name == "word-wrap") name = "overflow-wrap";
            if (name is "-webkit-appearance" or "-moz-appearance") name = "appearance";
            if (seen.Add(name)) names.Add(name);
        }
        return names.ToArray();
    }

    public static string SetProperty(string? cssText, string name, string? value) =>
        SetProperty(cssText, name, value, MaxInlineLength);

    internal static string SetProperty(string? cssText, string name, string? value, int maxLength)
    {
        cssText ??= "";
        Require(cssText.Length <= maxLength && name.Length <= maxLength && (value?.Length ?? 0) <= maxLength);
        var replacement = value.AsSpan().Trim();
        if (name.Length == 0 || (name.StartsWith("--", StringComparison.Ordinal) ? !VariableName(name) :
            name.AsSpan().ContainsAnyExcept("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-_")) ||
            Boundary(replacement, ";{}") != replacement.Length) return cssText;

        var gridKey = InlineGridKey(name);
        bool pending = HasVariable(replacement);
        if (!pending && gridKey == GridKey.None && !replacement.IsEmpty && !ValidFlowValue(name, replacement)) return cssText;
        if (!pending && gridKey != GridKey.None && !replacement.IsEmpty)
        {
            var input = replacement;
            StripPriority(ref input);
            if (input.Length > GridTemplate.MaxLength || ParseGrid(gridKey, WithoutComments(input.ToString()).Trim()).Length == 0)
                return cssText;
        }
        ReadOnlySpan<char> css = WithoutComments(cssText);
        StringBuilder? builder = null;
        bool replaced = false;
        while (Next(ref css, out var key, out var old))
        {
            if (SameProperty(key, name))
            {
                if (!replacement.IsEmpty && !replaced)
                {
                    builder ??= new(cssText.Length + 16);
                    Add(builder, key, replacement);
                    replaced = true;
                }
                continue;
            }
            if (gridKey != GridKey.None && InlineGridKey(key) is var oldKey && Overlap(gridKey, oldKey))
            {
                // Removing one longhand must not reveal a declaration shadowed by
                // an earlier !important shorthand, or drop the unaffected parts.
                if (GridParts(oldKey).IsEmpty) continue;
                bool priority = StripPriority(ref old);
                if (old.Length > GridTemplate.MaxLength) continue;
                foreach (var part in ParseGrid(oldKey, old.ToString()))
                {
                    if (Overlap(gridKey, part.Key)) continue;
                    builder ??= new(cssText.Length + 16);
                    builder.Append(LonghandName(part.Key)).Append(':').Append(part.Text).Append(priority ? " !important;" : ";");
                }
                continue;
            }
            builder ??= new(cssText.Length + 16);
            Add(builder, key, old);
        }
        if (!replacement.IsEmpty && !replaced)
        {
            Require((builder?.Length ?? 0) + name.Length + replacement.Length + 3 <= maxLength);
            if (builder == null) return string.Concat(name, ": ", replacement, ";");
            Add(builder, name, replacement);
        }
        Require((builder?.Length ?? 0) <= maxLength);
        return builder?.ToString() ?? "";

        static void Add(StringBuilder builder, ReadOnlySpan<char> key, ReadOnlySpan<char> value)
        {
            bool important = StripPriority(ref value);
            if (builder.Length != 0) builder.Append(' ');
            builder.Append(key).Append(": ").Append(value.Trim()).Append(important ? " !important;" : ";");
        }
    }

    // A rejected CSSOM assignment must leave the previous valid declaration in place.
    private static bool ValidFlowValue(string name, ReadOnlySpan<char> text)
    {
        Span<char> key = stackalloc char[32];
        int n = name.AsSpan().ToLowerInvariant(key);
        if (n <= 0 || VisualProperty(key[..n]) == Property.Count && key[..n] is not ("float" or "clear" or "position" or "inset" or "left" or "right" or "top" or "bottom" or
            "word-break" or "word-wrap" or "overflow-wrap" or "resize" or
            "columns" or "column-count" or "column-width" or "column-fill" or "column-span" or "break-before" or "break-after" or "break-inside")) return true;
        StripPriority(ref text);
        Span<char> value = stackalloc char[512];
        int size = text.ToLowerInvariant(value);
        if (size <= 0) return false;
        Span<Declaration> values = stackalloc Declaration[(int)Property.Count];
        values.Clear();
        ParseDeclaration(key[..n], value[..size], 0, values);
        foreach (ref readonly var slot in values) if (slot.Rank != 0) return true;
        return false;
    }

    private static GridKey InlineGridKey(ReadOnlySpan<char> name)
    {
        Span<char> buffer = stackalloc char[32];
        int length = name.ToLowerInvariant(buffer);
        return length <= 0 ? GridKey.None : GridProperty(buffer[..length]);
    }

    private static string LonghandName(GridKey key) => key switch
    {
        GridKey.Rows => "grid-template-rows", GridKey.Columns => "grid-template-columns", GridKey.Areas => "grid-template-areas",
        GridKey.AutoRows => "grid-auto-rows", GridKey.AutoColumns => "grid-auto-columns", GridKey.Flow => "grid-auto-flow",
        GridKey.FlexDirection => "flex-direction", GridKey.FlexWrap => "flex-wrap",
        GridKey.FlexGrow => "flex-grow", GridKey.FlexShrink => "flex-shrink", GridKey.FlexBasis => "flex-basis",
        GridKey.RowGap => "row-gap", GridKey.ColumnGap => "column-gap",
        GridKey.RowStart => "grid-row-start", GridKey.RowEnd => "grid-row-end",
        GridKey.ColumnStart => "grid-column-start", GridKey.ColumnEnd => "grid-column-end",
        GridKey.AlignItems => "align-items", GridKey.JustifyItems => "justify-items",
        GridKey.AlignSelf => "align-self", GridKey.JustifySelf => "justify-self",
        GridKey.AlignContent => "align-content", GridKey.JustifyContent => "justify-content",
        _ => throw new InvalidOperationException("Unexpected grid shorthand component.")
    };

    private static bool Overlap(GridKey a, GridKey b)
    {
        if (a == b) return true;
        var first = GridParts(a);
        var second = GridParts(b);
        foreach (var part in first)
        {
            if (part == b) return true;
            foreach (var other in second) if (part == other) return true;
        }
        foreach (var part in second) if (part == a) return true;
        return false;
    }

    private static string? GetGrid(ReadOnlySpan<char> css, GridKey key, out bool important)
    {
        important = false;
        var winners = new GridSlot[(int)GridKey.Gap];
        while (Next(ref css, out var name, out var value))
        {
            var found = InlineGridKey(name);
            if (!Overlap(key, found)) continue;
            bool priority = StripPriority(ref value);
            if (value.Length > GridTemplate.MaxLength) continue;
            if (HasVariable(value))
            {
                string raw = value.ToString();
                var pendingParts = GridParts(found);
                if (pendingParts.IsEmpty) pendingParts = new GridKey[] { found };
                foreach (var component in pendingParts)
                {
                    ref var slot = ref winners[(int)component];
                    if (slot.Rank == 0 || priority) slot = new(new(component, raw, found), priority ? Important : 0);
                }
                continue;
            }
            foreach (var part in ParseGrid(found, value.ToString()))
            {
                ref var slot = ref winners[(int)part.Key];
                if (slot.Rank == 0 || priority) slot = new(part, priority ? Important : 0);
            }
        }
        var parts = GridParts(key);
        var first = winners[(int)(parts.IsEmpty ? key : parts[0])];
        if (first.Value.Text == null) return null;
        if (parts.IsEmpty)
        {
            if (first.Value.Data is GridKey source && source != key) return null;
            important = first.Rank != 0;
            return first.Value.Text;
        }
        foreach (var part in parts)
        {
            var winner = winners[(int)part];
            if (winner.Value.Text == null || winner.Rank != first.Rank) return null;
            if ((winner.Value.Data is GridKey || first.Value.Data is GridKey) &&
                (winner.Value.Data is not GridKey source || source != key || winner.Value.Text != first.Value.Text)) return null;
            if (winner.Value.Text != first.Value.Text && (Wide(winner.Value.Text) || Wide(first.Value.Text))) return null;
        }
        important = first.Rank != 0;
        string start = first.Value.Text;
        if (Wide(start) || first.Value.Data is GridKey) return start;
        if (key is GridKey.Template or GridKey.Grid) return SerializeGrid(winners, key == GridKey.Grid);
        string second = winners[(int)parts[1]].Value.Text;
        if (key == GridKey.Flex) return $"{start} {second} {winners[(int)parts[2]].Value.Text}";
        if (key is not (GridKey.Area or GridKey.Row or GridKey.Column)) return second == start ? start : start + " " + second;
        string omitted = DefaultEnd(first.Value);
        if (key != GridKey.Area) return second == omitted ? start : start + " / " + second;
        string third = winners[(int)parts[2]].Value.Text, fourth = winners[(int)parts[3]].Value.Text;
        if (fourth != DefaultEnd(winners[(int)parts[1]].Value)) return $"{start} / {second} / {third} / {fourth}";
        if (third != omitted) return $"{start} / {second} / {third}";
        return second == omitted ? start : start + " / " + second;

        static string DefaultEnd(GridValue item) => item.Data is GridLine { Number: 0, Name: not null } ? item.Text : "auto";
        static bool Wide(string text) => text is "initial" or "inherit" or "unset";
    }

    private static string? SerializeGrid(GridSlot[] slots, bool includeAuto)
    {
        var rows = slots[(int)GridKey.Rows].Value;
        var columns = slots[(int)GridKey.Columns].Value;
        var areas = slots[(int)GridKey.Areas].Value;
        if (includeAuto)
        {
            var autoRows = slots[(int)GridKey.AutoRows].Value;
            var autoColumns = slots[(int)GridKey.AutoColumns].Value;
            var (column, dense) = ((bool, bool))slots[(int)GridKey.Flow].Value.Data!;
            if (column || dense || autoRows.Data != null || autoColumns.Data != null)
            {
                if (areas.Data != null) return null;
                string flow = dense ? "auto-flow dense" : "auto-flow";
                if (column)
                {
                    if (columns.Data != null || autoRows.Data != null) return null;
                    return rows.Text + " / " + flow + (autoColumns.Data == null ? "" : " " + autoColumns.Text);
                }
                if (rows.Data != null || autoColumns.Data != null) return null;
                return flow + (autoRows.Data == null ? "" : " " + autoRows.Text) + " / " + columns.Text;
            }
        }
        if (areas.Data == null) return rows.Data == null && columns.Data == null ? "none" : rows.Text + " / " + columns.Text;
        if (columns.Text.Contains("repeat(", StringComparison.OrdinalIgnoreCase)) return null;
        var names = areas.Text.AsSpan();
        var sizes = rows.Text.AsSpan();
        var result = new StringBuilder();
        while (!names.IsEmpty)
        {
            if (!LineNames(ref sizes, result) || sizes.IsEmpty) return null;
            int end = names[1..].IndexOf(names[0]) + 2;
            if (result.Length > 0) result.Append(' ');
            result.Append(names[..end]);
            names = names[end..].TrimStart();
            var before = sizes;
            if (!GridTemplate.Track(ref sizes, out _)) return null;
            var track = before[..(before.Length - sizes.Length)].TrimEnd();
            if (!track.Equals("auto", StringComparison.OrdinalIgnoreCase)) result.Append(' ').Append(track);
        }
        if (!LineNames(ref sizes, result) || !sizes.IsEmpty) return null;
        if (columns.Data != null) result.Append(" / ").Append(columns.Text);
        return result.ToString();
    }

    // Skip separators inside strings, attribute selectors and function arguments.
    private static int Boundary(ReadOnlySpan<char> s, ReadOnlySpan<char> separators, bool ruleBoundary = false)
    {
        int depth = 0;
        char quote = default;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '\\') { i++; continue; }
            if (quote != 0)
            {
                if (c == quote) quote = default;
                continue;
            }
            if (depth == 0 && separators.Contains(c)) return i;
            if (c is '\'' or '"') quote = c;
            // At sheet level a malformed function must not swallow subsequent rules.
            else if (c == '{' || (!ruleBoundary && c is '(' or '[')) depth++;
            else if (depth != 0 && (c == '}' || (!ruleBoundary && c is ')' or ']'))) depth--;
        }
        return s.Length;
    }

    private static string WithoutComments(string s)
    {
        if (!s.Contains("/*", StringComparison.Ordinal)) return s;
        var result = new StringBuilder(s.Length);
        char quote = default;
        int start = 0;
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '\\') { i++; continue; }
            if (quote != 0)
            {
                if (s[i] == quote) quote = default;
            }
            else if (s[i] is '\'' or '"') quote = s[i];
            else if (s[i] == '/' && i + 1 < s.Length && s[i + 1] == '*')
            {
                result.Append(s.AsSpan(start, i - start));
                int end = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0) return result.ToString();
                start = end + 2;
                i = end + 1;
            }
        }
        return result.Append(s.AsSpan(start)).ToString();
    }

    private static bool Next(ref ReadOnlySpan<char> css, out ReadOnlySpan<char> name, out ReadOnlySpan<char> value)
    {
        while (!css.IsEmpty)
        {
            int end = Boundary(css, ";");
            var item = css[..end];
            css = end == css.Length ? default : css[(end + 1)..];
            int colon = item.IndexOf(':');
            if (colon <= 0) continue;
            name = item[..colon].Trim();
            value = item[(colon + 1)..].Trim();
            if (!name.IsEmpty && (!value.IsEmpty || VariableName(name))) return true;
        }
        name = value = default;
        return false;
    }

    private static bool StripPriority(ref ReadOnlySpan<char> value)
    {
        int bang = value.LastIndexOf('!');
        if (bang < 0 || !value[(bang + 1)..].Trim().Equals("important", StringComparison.OrdinalIgnoreCase)) return false;
        value = value[..bang].TrimEnd();
        return true;
    }

    // Expand shorthands before comparing priority. Collapse repeats to a single
    // winner per longhand, then pack the occupied slots for cheap rule replay.
    private readonly Dictionary<string, int> _familyIndex = new(StringComparer.Ordinal);
    private readonly List<FontFamilyList> _families = [];

    private int RememberFamilies(ReadOnlySpan<char> value)
    {
        string source = value.ToString();
        if (_familyIndex.TryGetValue(source, out int index)) return index;
        Require(_families.Count < 4096);
        List<string> names = [];
        while (!value.IsEmpty)
        {
            int comma = FindTopLevel(value, ",");
            var family = value[..comma].Trim();
            if (family.Length > 1 && family[0] is '\'' or '"' && family[^1] == family[0]) family = family[1..^1];
            if (!family.IsEmpty) names.Add(family.ToString());
            value = comma == value.Length ? default : value[(comma + 1)..];
        }
        _families.Add(new(source, names.ToArray()));
        return _familyIndex[source] = _families.Count;
    }

    private int Compile(ReadOnlySpan<char> css, Span<Declaration> buffer, bool inline,
        CssVariableEnvironment? environment = null, bool substitute = false)
    {
        buffer.Clear();
        Span<char> keyBuffer = stackalloc char[32];
        Span<char> valueBuffer = stackalloc char[512];
        bool hasGrid = false;
        while (Next(ref css, out var name, out var value))
        {
            ulong rank = StripPriority(ref value) ? Important : 0;
            if (value.IsEmpty || name.Length > keyBuffer.Length || name.StartsWith("--")) continue;
            int nk = name.ToLowerInvariant(keyBuffer);
            if (nk < 0) continue;
            var key = keyBuffer[..nk];
            var gridKey = GridProperty(key);
            bool pending = substitute && HasVariable(value);
            if (pending)
            {
                if(key is "background" or "background-image")
                {
                    Put(buffer,Property.Image,rank,new(){Unit=Unit.Initial});
                    Put(buffer,Property.ImageLayers,rank,new(){Unit=Unit.Initial});
                    if(key is "background")ResetBackground(Unit.Initial,rank,buffer);
                }
                // A substitution failure computes to unset, not to an earlier declaration.
                if (gridKey is GridKey.None or GridKey.MinWidth or GridKey.MinHeight) ParseDeclaration(key, "unset", rank, buffer);
                if (gridKey != GridKey.None) hasGrid |= (_grid ??= new(this)).Compile(gridKey, "unset", rank, !hasGrid);
                value = Expand(value, environment).AsSpan().Trim();
                if (value.IsEmpty) continue;
            }
            if (gridKey != GridKey.None)
            {
                if (value.Length <= GridTemplate.MaxLength)
                    hasGrid |= (_grid ??= new(this)).Compile(gridKey, value, rank, !hasGrid);
                if (gridKey is not (GridKey.MinWidth or GridKey.MinHeight)) continue;
            }
            if (key.StartsWith("background") && ParseBackground(key,value,rank,buffer,this)) continue;
            if (value.Length > valueBuffer.Length) continue;
            if (key.StartsWith("animation") && key is not ("animation-timeline" or "animation-range" or "animation-composition"))
            {
                ParseAnimation(key, value, rank, buffer);
                continue;
            }
            if (key is "fill" or "stroke" or "stroke-width" or "stroke-dasharray" or "stroke-dashoffset" or
                "stroke-linecap" or "stroke-linejoin" or "stroke-miterlimit" or "fill-rule" or "fill-opacity" or "stroke-opacity")
            {
                var property = key switch
                {
                    "fill" => Property.SvgFill, "stroke" => Property.SvgStroke, "stroke-width" => Property.SvgStrokeWidth,
                    "stroke-dasharray" => Property.SvgDashArray, "stroke-dashoffset" => Property.SvgDashOffset,
                    "stroke-linecap" => Property.SvgCap, "stroke-linejoin" => Property.SvgJoin,
                    "stroke-miterlimit" => Property.SvgMiterLimit,
                    "fill-rule" => Property.SvgFillRule, "fill-opacity" => Property.SvgFillOpacity,
                    _ => Property.SvgStrokeOpacity
                };
                _svgPaintValues ??= new(StringComparer.Ordinal);
                string paint = value.ToString();
                if (!_svgPaintValues.TryGetValue(paint, out int index))
                {
                    Require(_svgPaintValues.Count < 16384);
                    _svgPaintValues.Add(paint, index = _svgPaintValues.Count + 1);
                    (_svgPaints ??= []).Add(paint);
                }
                Put(buffer, property, rank, new() { Number = index });
                continue;
            }
            if (key is "container" or "container-name")
            {
                int slash = value.IndexOf('/');
                var names = (slash < 0 ? value : value[..slash]).Trim();
                var type = slash < 0 ? "normal".AsSpan() : value[(slash + 1)..].Trim();
                if (names.IsEmpty || type is not ("normal" or "inline-size" or "size")) continue;
                if (key is "container") ParseDeclaration("container-type", type, rank, buffer);
                _containerNames ??= [];
                string label = names.ToString();
                int index = _containerNames.IndexOf(label);
                if (index < 0)
                {
                    Require(_containerNames.Count < 4096);
                    index = _containerNames.Count;
                    _containerNames.Add(label);
                }
                Put(buffer, Property.ContainerName, rank, new() { Number = names is "none" ? 0 : index + 1 });
                continue;
            }
            int nv = value.ToLowerInvariant(valueBuffer);
            if (nv == value.Length && (key is "anchor-name" or "position-anchor" or "top" or "right" or "bottom" or "left" ||
                key.StartsWith("inset-")))
            {
                // Dashed identifiers retain case even inside an anchor() function.
                for (int i = 0; i + 1 < nv; i++)
                {
                    if (value[i] != '-' || value[i + 1] != '-') continue;
                    while (i < nv && !char.IsWhiteSpace(value[i]) && value[i] is not (',' or ')'))
                    {
                        valueBuffer[i] = value[i];
                        i++;
                    }
                }
            }
            if (nv > 0 && key is "offset-path" && valueBuffer[..nv].Contains("path(", StringComparison.Ordinal))
            {
                // SVG command case distinguishes absolute and relative coordinates.
                ParseDeclaration(key, value, rank, buffer, this);
                continue;
            }
            if (nv > 0 && key is "filter" or "backdrop-filter")
            {
                ParseFilter(valueBuffer[..nv], rank, buffer, key.SequenceEqual("backdrop-filter") ? Property.BackdropFilter : Property.Filter);
                continue;
            }
            if (nv > 0 && key is "mask" or "mask-image") { ParseImage(valueBuffer[..nv],rank,buffer,this,Property.Mask); continue; }
            if (nv > 0 && key is "background" or "background-image")
            {
                var text = valueBuffer[..nv];
                // A color-only final layer belongs to the shorthand, not to
                // background-image. Keep function arguments (e.g. rgb) intact.
                if (key is "background" && text.Contains("gradient(", StringComparison.Ordinal))
                {
                    int last = 0;
                    while (last < text.Length)
                    {
                        int comma = last + FindTopLevel(text[last..], ",");
                        if (comma >= text.Length) break;
                        last = comma + 1;
                    }
                    if (last > 0 && TryColor(text[last..].Trim(), out _, current: AwAUI.Color.Black) &&
                        ParseImage(text[..(last - 1)].TrimEnd(), rank, buffer, this))
                    {
                        ParseDeclaration("background-color", text[last..].Trim(), rank, buffer, this);
                        continue;
                    }
                }
                if (ParseImage(text, rank, buffer, this))
                {
                    if (key is "background") ParseDeclaration(key, text is "inherit" ? text : "transparent", rank, buffer);
                    continue;
                }
                if (key is "background-image") continue;
                if (TryColor(text, out _, current: AwAUI.Color.Black))
                {
                    Put(buffer, Property.Image, rank, default);
                    Put(buffer, Property.ImageLayers, rank, default);
                }
            }
            if (nv < 0) continue;
            if (key is "font" or "font-family")
            {
                ref var family = ref buffer[(int)Property.Family];
                var previous = family;
                family = default;
                ParseDeclaration(key, valueBuffer[..nv], rank, buffer, this);
                if (family.Rank == 0 || family.Rank < previous.Rank) family = previous;
                else if (family.Unit == Unit.Px)
                    family.Y = RememberFamilies(key is "font" ? value[^(int)family.Y..] : value);
            }
            else ParseDeclaration(key, valueBuffer[..nv], rank, buffer, this);
        }
        if (hasGrid)
        {
            if (substitute) _lastInline = null; // deferred blocks use Grid's single reusable inline buffer
            Put(buffer, Property.Grid, 0, new() { Number = _grid!.Finish(inline) });
        }
        int count = 0;
        for (int i = 0; i < buffer.Length; i++)
        {
            if (buffer[i].Rank == 0) continue;
            if (buffer[i].Unit >= Unit.Rem) _relativeLengths = true;
            if (buffer[i].Unit == Unit.Cqi) UsesContainers = _usesViewport = true;
            if (buffer[i].Unit is >= Unit.Vw and <= Unit.Vmax) _usesViewport = true;
            // Record optional features once per compiled block, not per matched box.
            if (buffer[i].Key >= Property.Float) _mayHaveFlow = true;
            if (buffer[i].Key >= Property.BorderTop || buffer[i].Unit == Unit.Fraction &&
                buffer[i].Key is >= Property.PaddingTop and <= Property.MarginLeft) _mayHaveEdges = true;
            buffer[count++] = buffer[i];
        }
        return count;
    }
}
