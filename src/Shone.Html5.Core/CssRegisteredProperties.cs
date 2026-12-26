using AwAUI;

namespace Shone.Html5;

internal sealed partial class DomTree
{
    internal Dictionary<string,CssCascade.Registration>? RegisteredProperties { get; private set; }

    internal int RegisterProperty(string name, string syntax, string initial, bool inherits)
    {
        if (!CssCascade.Registration.Valid(name, syntax, initial)) return 1;
        RegisteredProperties ??= new(StringComparer.Ordinal);
        if (RegisteredProperties.ContainsKey(name)) return 2;
        if (RegisteredProperties.Count >= 128) return 3;
        RegisteredProperties.Add(name, new(syntax, initial, inherits));
        StyleSheetsChanged?.Invoke();
        return 0;
    }
}

internal sealed partial class CssCascade
{
    internal sealed record Registration(string Syntax, string Initial, bool Inherits)
    {
        internal static bool Valid(string name, string syntax, string initial)
        {
            if (!VariableName(name) || syntax.Length is 0 or > 128 || initial.Length > 512 || HasVariable(initial)) return false;
            if (syntax == "*") return true;
            return initial.Length > 0 && Accepts(syntax, initial);
        }

        internal static bool Accepts(string syntax, string value)
        {
            if (syntax == "*") return true;
            if (value.Length > 512) return false;
            var text = value.Trim().ToLowerInvariant().AsSpan();
            foreach (var range in syntax.AsSpan().Split('|'))
            {
                var type = syntax.AsSpan(range).Trim();
                bool valid = type switch
                {
                    "<color>" => TryColor(text, out _),
                    "<length>" => Length(text, Property.Left, out var l) && l.Unit is not (Unit.Fraction or Unit.Auto),
                    "<length-percentage>" => Length(text, Property.Left, out var size) && size.Unit != Unit.Auto,
                    "<percentage>" => text.EndsWith("%") && Number(text[..^1], out _),
                    "<integer>" => int.TryParse(text, out _),
                    "<number>" => Number(text, out _),
                    "<angle>" => RotationAngle(text, out _),
                    "<transform-list>" or "<transform-function>" => ParseTransform(text, out _),
                    "<custom-ident>" => !text.IsEmpty && !text.ContainsAny(Whitespace) && !char.IsDigit(text[0]),
                    _ => !type.IsEmpty && type[0] != '<' && type.SequenceEqual(text)
                };
                if (valid) return true;
            }
            return false;
        }
    }

    private Dictionary<string,Registration>? _registrations;
    private readonly Dictionary<string,Color> _highlights = new(StringComparer.Ordinal);
    internal Color HighlightColor(string name) => _highlights.GetValueOrDefault(name, Color.FromRgb(255,235,95));

    private bool ReadDescriptor(ReadOnlySpan<char> header, ReadOnlySpan<char> body)
    {
        if (header.StartsWith("@property ", StringComparison.OrdinalIgnoreCase))
        {
            if (body.Length > 2048 || _registrations?.Count >= 128) return true;
            string name = header[10..].Trim().ToString();
            if (_dom.RegisteredProperties?.ContainsKey(name) == true) return true;
            string text = body.ToString();
            string syntax = GetProperty(text, "syntax")?.Trim().Trim('"', '\'') ?? "";
            var initial = GetProperty(text, "initial-value")?.Trim() ?? "";
            if (bool.TryParse(GetProperty(text, "inherits"), out bool inherits) && Registration.Valid(name, syntax, initial))
                (_registrations ??= new(StringComparer.Ordinal))[name] = new(syntax, initial, inherits);
            return true;
        }
        if (!header.StartsWith("::highlight(") || !header.EndsWith(")")) return false;
        if (header.Length > 141 || body.Length > 2048 || _highlights.Count >= 64) return true;
        var css = body.ToString();
        var value = GetProperty(css, "background-color") ?? GetProperty(css, "background");
        if (value != null && TryColor(value, out var color)) _highlights[header[12..^1].Trim().ToString()] = color;
        return true;
    }

    private CssVariableEnvironment? _previousBase, _previousReset;
    private CssVariableEnvironment? RegisteredBase(CssVariableEnvironment? inherited)
    {
        if (_registrations == null) return inherited;
        if (_previousReset != null && ReferenceEquals(inherited, _previousBase)) return _previousReset;
        CssVariableEnvironment? reset = null;
        foreach (var (name, rule) in _registrations)
        {
            string? old = inherited?.Get(name);
            if (old != null && rule.Inherits || old == rule.Initial || old == null && rule.Initial.Length == 0) continue;
            (reset ??= new(inherited)).Set(name, rule.Initial.Length == 0 ? null : rule.Initial);
        }
        _previousBase = inherited;
        return _previousReset = reset ?? inherited;
    }
}
