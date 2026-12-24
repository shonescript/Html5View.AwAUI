using System.Text;

namespace Shone.Html5;

internal sealed partial class DomTree
{
    // CSSOM edits change the sheet, leaving the owner's text nodes intact.
    private readonly Dictionary<int, string> _ruleText = [], _adopted = [];
    private readonly HashSet<int> _disabledSheets = [];
    private readonly Dictionary<int, int> _scopeBytes = [];
    internal event Action<int>? ScopeSheetsChanged;

    private static int ByteCount(string text) => Encoding.UTF8.GetByteCount(text);

    // Recount lazily after tree mutations. Repeated CSSOM rule edits only
    // replace one contribution, including wrappers and sheet separators.
    private int SheetCost(int id, string text, bool disabled)
    {
        if (disabled || Attribute(id, "type")?.Trim() is { Length: > 0 } type &&
            !type.Equals("text/css", StringComparison.OrdinalIgnoreCase)) return 0;
        int bytes = ByteCount(text);
        if (Attribute(id, "media")?.Trim() is { Length: > 0 } media)
        {
            if (media.AsSpan().ContainsAny("{};")) return 0;
            bytes += ByteCount(media) + 10 + Environment.NewLine.Length;
        }
        return bytes;
    }

    private int ScopeBytes(int root)
    {
        if (_scopeBytes.TryGetValue(root, out int bytes)) return bytes;
        int count = 0;
        for (int i = FirstChild(root); i >= 0; i = NextWithin(root, i))
        {
            if (Tag(i) != "style" || IsSvg(i)) continue;
            if (count++ > 0) bytes++;
            bytes += SheetCost(i, SheetText(i), _disabledSheets.Contains(i));
        }
        if (_adopted.TryGetValue(root, out var css)) bytes += 1 + ByteCount(css);
        return _scopeBytes[root] = bytes;
    }

    private int ProjectedSize(int id, string css, bool disabled, out int root)
    {
        bool scope = id == 0 || ShadowHost(id) >= 0;
        root = scope ? id : Connected(id) ? 0 : ShadowScope(id);
        if (root < 0) return ByteCount(css);
        int size = ScopeBytes(root);
        if (scope)
        {
            if (_adopted.TryGetValue(root, out var previous)) size -= ByteCount(previous) + 1;
            return css.Length == 0 ? size : size + 1 + ByteCount(css);
        }
        return size - SheetCost(id, SheetText(id), _disabledSheets.Contains(id)) + SheetCost(id, css, disabled);
    }

    internal bool SheetFits(int id, string css)
    {
        int bytes = ProjectedSize(id, css, false, out int root);
        return bytes <= (root > 0 ? 131072 : 2097152);
    }

    internal string SheetText(int owner) => _ruleText.TryGetValue(owner, out var css) ? css : TextContent(owner);

    private void TrackSheetSource(int id, DomChange kind, string? name)
    {
        if (kind == DomChange.Children && _scopeBytes.Count != 0) _scopeBytes.Clear();
        int owner = kind == DomChange.Text ? Parent(id) : id;
        if (Tag(owner) != "style") return;
        if (kind == DomChange.Attribute)
        {
            if (name is not ("media" or "type")) return;
        }
        else if (_ruleText.Remove(owner, out var old)) ReserveValues(-old.Length);
        _scopeBytes.Remove(Connected(owner) ? 0 : ShadowScope(owner));
        InvalidateSheet(owner);
    }

    private void InvalidateSheet(int id)
    {
        if (Connected(id)) ScopeSheetsChanged?.Invoke(0);
        else if (ShadowScope(id) is >= 0 and var root) ScopeSheetsChanged?.Invoke(root);
    }

    internal void PublishSheet(int id, string css, bool disabled)
    {
        bool scope = id == 0 || ShadowHost(id) >= 0;
        if (!scope && Tag(id) != "style") throw new ArgumentException("Invalid stylesheet owner.");
        var table = scope ? _adopted : _ruleText;
        int bytes = ProjectedSize(id, css, disabled, out int root);
        int limit = root > 0 ? 131072 : 2097152;
        if (bytes > limit || ByteCount(css) > limit) throw new InvalidOperationException("Stylesheet budget exceeded.");
        if (!table.ContainsKey(id) && table.Count >= 4096) throw new InvalidOperationException("Stylesheet count exceeded.");
        ReserveValues(css.Length - (table.GetValueOrDefault(id)?.Length ?? 0));
        if (root >= 0) _scopeBytes[root] = bytes;
        if (scope && css.Length == 0) table.Remove(id);
        else table[id] = css;
        if (!scope && disabled) _disabledSheets.Add(id);
        else _disabledSheets.Remove(id);
        if (scope) ScopeSheetsChanged?.Invoke(id);
        else InvalidateSheet(id);
    }

    private void AppendSheet(StringBuilder target, int id, string source)
    {
        if (_disabledSheets.Contains(id) || Attribute(id, "type")?.Trim() is { Length: > 0 } type &&
            !type.Equals("text/css", StringComparison.OrdinalIgnoreCase)) return;
        string text = _ruleText.GetValueOrDefault(id, source);
        if (Attribute(id, "media")?.Trim() is { Length: > 0 } media)
        {
            if (media.AsSpan().ContainsAny("{};")) return;
            target.Append("@media ").Append(media).Append(" {").Append(text).AppendLine("}");
        }
        else target.Append(text);
    }

    private void AppendAdopted(StringBuilder target, int root)
    {
        if (_adopted.TryGetValue(root, out var text)) target.Append('\n').Append(text);
        if (target.Length > (root == 0 ? 2097152 : 131072))
            throw new InvalidOperationException("Stylesheet budget exceeded.");
    }
}
