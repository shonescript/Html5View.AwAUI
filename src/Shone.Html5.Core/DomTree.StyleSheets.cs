using System.Text;

namespace Shone.Html5;

internal sealed partial class DomTree
{
    // CSSOM edits change the sheet, leaving the owner's text nodes intact.
    private readonly Dictionary<int, string> _ruleText = [], _adopted = [];
    private readonly HashSet<int> _disabledSheets = [];
    internal event Action<int>? ScopeSheetsChanged;

    internal string SheetText(int owner) => _ruleText.TryGetValue(owner, out var css) ? css : TextContent(owner);

    private void TrackSheetSource(int id, DomChange kind, string? name)
    {
        int owner = kind == DomChange.Text ? Parent(id) : id;
        if (Tag(owner) != "style") return;
        if (kind == DomChange.Attribute)
        {
            if (name is not ("media" or "type")) return;
        }
        else _ruleText.Remove(owner);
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
        int limit = id == 0 || !scope && ShadowScope(id) < 0 ? 2097152 : 131072;
        if (Encoding.UTF8.GetByteCount(css) > limit) throw new InvalidOperationException("Stylesheet budget exceeded.");
        if (!table.ContainsKey(id) && table.Count >= 4096) throw new InvalidOperationException("Stylesheet count exceeded.");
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
        if (_adopted.TryGetValue(root, out var text)) target.AppendLine().Append(text);
        if (target.Length > (root == 0 ? 2097152 : 131072))
            throw new InvalidOperationException("Stylesheet budget exceeded.");
    }
}
