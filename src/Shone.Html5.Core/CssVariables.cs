using System.Text;

namespace Shone.Html5;

// Published only after resolving all local aliases. A descendant never reinterprets
// the parent's token streams in the context of its own overrides.
internal sealed class CssVariableEnvironment : IEquatable<CssVariableEnvironment>
{
    internal const int MaxVariables = 2048;
    private readonly Dictionary<string, string> _values;
    internal CssVariableEnvironment(CssVariableEnvironment? parent) =>
        _values = parent == null ? new(StringComparer.Ordinal) : new(parent._values, StringComparer.Ordinal);
    internal IEnumerable<string> Names => _values.Keys;
    internal string? Get(ReadOnlySpan<char> key) =>
        _values.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(key, out var value) ? value : null;
    internal void Set(string name, string? value)
    {
        if (value == null) _values.Remove(name);
        else if (_values.ContainsKey(name) || _values.Count < MaxVariables) _values[name] = value;
    }
    public bool Equals(CssVariableEnvironment? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other == null || other._values.Count != _values.Count) return false;
        foreach (var pair in _values) if (other.Get(pair.Key) != pair.Value) return false;
        return true;
    }
    public override bool Equals(object? obj) => Equals(obj as CssVariableEnvironment);
    public override int GetHashCode() => _values.Count;
}

internal sealed partial class CssCascade
{
    private const int MaxVariableLength = 8192;
    private readonly record struct CustomDeclaration(string Name, string Value, ulong Rank);
    private sealed record VariableBlock(CustomDeclaration[] Custom, string? Deferred);
    private VariableBlock? _inlineVariables;
    // A single-entry replay cache for adjacent siblings sharing an immutable
    // computed environment. Never cache Grid handles into its reusable buffer.
    private string? _lastDeferred;
    private CssVariableEnvironment? _lastEnvironment;
    private Declaration[]? _lastValues;
    private int _lastCount;
    // Only nodes that define variables own environments. No reference slot on
    // every layout box (including text) and no allocation for plain stylesheets.
    private Dictionary<int, CssVariableEnvironment>? _environments;
    internal CssVariableEnvironment? EnvironmentAt(int id)
    {
        if (_environments != null)
            for (int node = id; node > 0; node = _dom.Parent(node))
                if (_environments.TryGetValue(node, out var environment)) return environment;
        return HostVariables;
    }

    private bool ResolveVariables(int id, ref VariableWork work, Span<Declaration> winners)
    {
        if (_registrations == null && !work.Defines && work.Deferred == null) return _environments?.Remove(id) == true;
        var inherited = EnvironmentAt(_dom.Parent(id));
        var basis = RegisteredBase(inherited);
        var variables = work.Compute(basis);
        if (work.Defines && _registrations != null)
            foreach (var (name, rule) in _registrations)
            {
                var specified = variables!.Get(name);
                if (specified == null || !Registration.Accepts(rule.Syntax, specified))
                    variables.Set(name, basis?.Get(name));
            }
        if (work.Deferred != null) ApplyDeferred(work.Deferred, work.Rank, variables, winners);
        if (work.Extra != null)
            foreach (var (css, rank) in work.Extra) ApplyDeferred(css, rank, variables, winners);
        if (!work.Defines && ReferenceEquals(inherited, variables)) return _environments?.Remove(id) == true;
        _environments ??= [];
        if (_environments.TryGetValue(id, out var previous) && previous.Equals(variables)) return false;
        _environments[id] = variables!;
        return true;
    }

    // Keep the packed, unmanaged declarations for all blocks without substitutions.
    private int Prepare(ReadOnlySpan<char> css, Span<Declaration> buffer, out VariableBlock? block, bool inline = false)
    {
        block = null;
        if (css.Contains("--", StringComparison.Ordinal))
        {
            var rest = css;
            List<CustomDeclaration>? custom = null;
            Dictionary<string, int>? customIndex = null;
            bool defer = false;
            while (Next(ref rest, out var name, out var value))
            {
                if (!VariableName(name)) { defer |= HasVariable(value); continue; }
                ulong rank = StripPriority(ref value) ? Important : 0;
                if (value.Length > MaxVariableLength || Boundary(value, "!") != value.Length) continue;
                string key = name.ToString();
                customIndex ??= new(StringComparer.Ordinal);
                custom ??= [];
                if (customIndex.TryGetValue(key, out int index))
                {
                    if ((custom[index].Rank & Important) == 0 || rank != 0)
                        custom[index] = new(key, value.ToString(), rank);
                }
                else if (custom.Count < CssVariableEnvironment.MaxVariables)
                {
                    customIndex.Add(key, custom.Count);
                    custom.Add(new(key, value.ToString(), rank));
                }
            }
            if (custom != null || defer) block = new(custom?.ToArray() ?? [], defer ? css.ToString() : null);
            if (defer) return 0;
        }
        return Compile(css, buffer, inline);
    }

    private struct VariableWork
    {
        private Dictionary<string, CustomDeclaration>? _winners;
        internal string? Deferred;
        internal ulong Rank;
        internal List<(string Css, ulong Rank)>? Extra;
        private int _work;
        internal readonly bool Defines => _winners != null;
        internal void Add(VariableBlock block, ulong rank)
        {
            const int maxWork = 2_097_152;
            if (block.Deferred != null && block.Deferred.Length <= maxWork - _work)
            {
                _work += block.Deferred.Length;
                if (Deferred == null) (Deferred, Rank) = (block.Deferred, rank);
                else (Extra ??= []).Add((block.Deferred, rank));
            }
            if (block.Custom.Length > maxWork - _work) return;
            _work += block.Custom.Length;
            foreach (var item in block.Custom)
            {
                var winners = _winners ??= new(StringComparer.Ordinal);
                ulong priority = Priority(item.Rank, rank);
                if (!winners.ContainsKey(item.Name) && winners.Count >= CssVariableEnvironment.MaxVariables) continue;
                if (!winners.TryGetValue(item.Name, out var old) || old.Rank <= priority)
                    winners[item.Name] = item with { Rank = priority };
            }
        }
        internal CssVariableEnvironment? Compute(CssVariableEnvironment? parent) =>
            _winners == null ? parent : new VariableResolver(_winners, parent).Compute();
    }

    private void ApplyDeferred(string css, ulong rank, CssVariableEnvironment? variables, Span<Declaration> winners)
    {
        _lastValues ??= new Declaration[(int)Property.Count];
        if (!ReferenceEquals(css, _lastDeferred) || !ReferenceEquals(variables, _lastEnvironment))
        {
            _lastDeferred = null;
            _lastCount = Compile(css, _lastValues, true, variables, substitute: true);
            _lastEnvironment = variables;
            _lastDeferred = css;
            for (int i = 0; i < _lastCount; i++)
                if (_lastValues[i].Key == Property.Grid) { _lastDeferred = null; break; }
        }
        Apply(_lastValues.AsSpan(0, _lastCount), rank, winners);
    }

    private sealed class VariableResolver(Dictionary<string, CustomDeclaration> local, CssVariableEnvironment? parent)
    {
        private readonly CssVariableEnvironment _result = new(parent);
        private readonly HashSet<string> _done = new(StringComparer.Ordinal);
        private readonly List<string> _path = [];
        private readonly HashSet<string> _cyclic = new(StringComparer.Ordinal);
        internal CssVariableEnvironment Compute()
        {
            foreach (var name in local.Keys) Visit(name);
            return _result;
        }
        private void Visit(string name)
        {
            if (_done.Contains(name)) return;
            int start = _path.IndexOf(name);
            if (start >= 0)
            {
                for (int i = start; i < _path.Count; i++) _cyclic.Add(_path[i]);
                return;
            }
            if (_path.Count >= 32)
            {
                foreach (var ancestor in _path) _cyclic.Add(ancestor);
                return;
            }
            _path.Add(name);
            var text = local[name].Value;
            // Even an unused fallback contributes dependency edges.
            var rest = text.AsSpan();
            while (VariableAt(rest) is int at && at >= 0)
            {
                rest = rest[(at + 4)..];
                int end = rest.IndexOfAny(',', ')');
                if (end < 0) break;
                if (local.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(rest[..end].Trim(), out var child)) Visit(child.Name);
            }
            _path.RemoveAt(_path.Count - 1);
            _done.Add(name);
            if (text.Equals("inherit", StringComparison.OrdinalIgnoreCase) || text.Equals("unset", StringComparison.OrdinalIgnoreCase)) return;
            string? value = _cyclic.Contains(name) || text.Equals("initial", StringComparison.OrdinalIgnoreCase) ? null :
                HasVariable(text) ? Expand(text, _result) : text;
            _result.Set(name, value);
        }
    }

    private static bool VariableName(ReadOnlySpan<char> name)
    {
        if (name.Length is < 3 or > 128 || !name.StartsWith("--")) return false;
        foreach (char c in name[2..]) if (!NameChar(c)) return false;
        return true;
    }
    private static bool NameChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or >= '\u0080';
    private static bool HasVariable(ReadOnlySpan<char> text) => text.Contains("var(", StringComparison.OrdinalIgnoreCase) && VariableAt(text) >= 0;
    private static int VariableAt(ReadOnlySpan<char> text)
    {
        char quote = default;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\\') { i++; continue; }
            if (quote != 0) { if (quote == c) quote = default; continue; }
            if (c is '\'' or '"') { quote = c; continue; }
            if (c is 'v' or 'V' && (i == 0 || !NameChar(text[i - 1])) && text[i..].StartsWith("var(", StringComparison.OrdinalIgnoreCase)) return i;
        }
        return -1;
    }

    private static string? Expand(ReadOnlySpan<char> text, CssVariableEnvironment? environment, int depth = 0)
    {
        if (depth > 32 || text.Length > MaxVariableLength) return null;
        var output = new StringBuilder();
        while (VariableAt(text) is int at && at >= 0)
        {
            output.Append(text[..at]);
            var args = text[(at + 4)..];
            int end = Boundary(args, ")");
            if (end == args.Length) return null;
            text = args[(end + 1)..];
            args = args[..end];
            int comma = Boundary(args, ",");
            var name = args[..comma].Trim();
            if (!VariableName(name)) return null;
            string? replacement = environment?.Get(name);
            if (replacement == null && comma < args.Length) replacement = Expand(args[(comma + 1)..].Trim(), environment, depth + 1);
            if (replacement == null || output.Length + replacement.Length > MaxVariableLength) return null;
            // Preserve token boundaries: var(--number)px is not a dimension.
            if (output.Length != 0 && NameChar(output[^1])) output.Append(' ');
            output.Append(replacement);
            if (!text.IsEmpty && (NameChar(text[0]) || text[0] == '%')) output.Append(' ');
        }
        if (output.Length + text.Length > MaxVariableLength) return null;
        return output.Append(text).ToString();
    }
}
