using System.Text;

namespace Shone.Html5;

internal sealed partial class DomTree
{
    // CSSOM edits change the sheet, leaving the owner's text nodes intact.
    private readonly Dictionary<int, string> _ruleText = [], _adopted = [];
    private readonly HashSet<int> _disabledSheets = [];
    private readonly Dictionary<int, int> _scopeBytes = [];
    internal event Action<int>? ScopeSheetsChanged;
    internal event Action<int>? StyleLinkChanged;
    private readonly Dictionary<int, (int Generation, Uri Address, bool Opaque)> _linkSheets = [];

    internal int SheetGeneration(int id) => _linkSheets.GetValueOrDefault(id).Generation;
    internal bool SheetOpaque(int id) => _linkSheets.GetValueOrDefault(id).Opaque;
    internal string? SheetAddress(int id) => _linkSheets.GetValueOrDefault(id).Address?.AbsoluteUri;
    private bool SheetOwner(int id) => Tag(id) == "style" && !IsSvg(id) || _linkSheets.ContainsKey(id);

    private void ResetStyleLink(int id)
    {
        if (_linkSheets.Remove(id))
        {
            if (_ruleText.Remove(id, out var old)) ReserveValues(-old.Length);
            _disabledSheets.Remove(id);
            _scopeBytes.Remove(0);
            ScopeSheetsChanged?.Invoke(0);
        }
        StyleLinkChanged?.Invoke(id);
    }

    internal void InstallStyleLink(int id, int generation, Uri address, string css, bool opaque)
    {
        _linkSheets.Add(id, (generation, address, opaque));
        _scopeBytes.Remove(0);
        try { PublishSheet(id, css, false); }
        catch
        {
            _linkSheets.Remove(id);
            _scopeBytes.Remove(0);
            throw;
        }
    }

    private static int ByteCount(string text) => Encoding.UTF8.GetByteCount(text);

    // Recount lazily after tree mutations. Repeated CSSOM rule edits only
    // replace one contribution, including wrappers and sheet separators.
    private int SheetCost(int id, string text, bool disabled)
    {
        if (disabled || Attribute(id, "type")?.Trim() is { Length: > 0 } type &&
            !type.Equals("text/css", StringComparison.OrdinalIgnoreCase)) return 0;
        if (_linkSheets.TryGetValue(id, out var link)) text = CssCascade.ResolveSheetUrls(text, link.Address);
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
            if (!SheetOwner(i)) continue;
            if (count++ > 0) bytes++;
            bytes += SheetCost(i, SheetText(i), _disabledSheets.Contains(i));
        }
        if (_adopted.TryGetValue(root, out var css)) bytes += 1 + ByteCount(css);
        return _scopeBytes[root] = bytes;
    }

    private int ProjectedSize(int id, string css, bool disabled, out int root)
    {
        bool scope = id == 0 || ShadowHost(id) >= 0;
        root = scope ? id : SheetRoot(id);
        if (root < 0) return ByteCount(css);
        int size = ScopeBytes(root);
        if (scope)
        {
            if (_adopted.TryGetValue(root, out var previous)) size -= ByteCount(previous) + 1;
            return css.Length == 0 ? size : size + 1 + ByteCount(css);
        }
        return size - SheetCost(id, SheetText(id), _disabledSheets.Contains(id)) + SheetCost(id, css, disabled);
    }

    // A constructed sheet may be shared by the document and many shadow roots.
    // Charge all replacements together before making any one of them visible.
    internal bool PublishScopes(Dictionary<int, string> updates)
    {
        if (updates.Count == 0) return true;
        int count = _adopted.Count;
        long chars = 0;
        var sizes = new Dictionary<int, int>(updates.Count);
        foreach (var (id, css) in updates)
        {
            if (id != 0 && ShadowHost(id) < 0) return false;
            int size = ProjectedSize(id, css, false, out _);
            if (size > (id == 0 ? 2097152 : 1048576)) return false;
            sizes.Add(id, size);
            if (_adopted.TryGetValue(id, out var previous))
            {
                chars -= previous.Length;
                count--;
            }
            if (css.Length > 0) count++;
            chars += css.Length;
        }
        if (chars > MaxValueChars - _valueChars || count > 4096) return false;
        ReserveValues((int)chars);
        foreach (var (id, css) in updates)
        {
            _scopeBytes[id] = sizes[id];
            if (css.Length == 0) _adopted.Remove(id);
            else _adopted[id] = css;
        }
        foreach (int id in updates.Keys) ScopeSheetsChanged?.Invoke(id);
        return true;
    }

    internal string SheetText(int owner) => _ruleText.TryGetValue(owner, out var css) ? css : TextContent(owner);

    private void TrackSheetSource(int id, DomChange kind, string? name)
    {
        if (kind == DomChange.Children && _scopeBytes.Count != 0) _scopeBytes.Clear();
        int owner = kind == DomChange.Text ? Parent(id) : id;
        if (kind == DomChange.Attribute && Tag(id) == "link" && Connected(id) && !IsSvg(id))
        {
            if (name is "href" or "rel" or "type" or "disabled" or "referrerpolicy") ResetStyleLink(id);
            else if (name == "media" && _linkSheets.ContainsKey(id))
            {
                _scopeBytes.Remove(0);
                InvalidateSheet(id);
            }
            return;
        }
        if (Tag(owner) != "style") return;
        if (kind == DomChange.Attribute)
        {
            if (name is not ("media" or "type")) return;
        }
        else if (_ruleText.Remove(owner, out var old)) ReserveValues(-old.Length);
        _scopeBytes.Remove(SheetRoot(owner));
        InvalidateSheet(owner);
    }

    private int SheetRoot(int id)
    {
        if (Connected(id)) return 0;
        if (ShadowScope(id) is >= 0 and var root) return root;
        return InDocumentTree(id) ? DocumentOwner(id) : -1;
    }

    private void InvalidateSheet(int id)
    {
        int root = SheetRoot(id);
        if (root >= 0) ScopeSheetsChanged?.Invoke(root);
    }

    internal void PublishSheet(int id, string css, bool disabled)
    {
        bool scope = id == 0 || ShadowHost(id) >= 0;
        if (!scope && !SheetOwner(id)) throw new ArgumentException("Invalid stylesheet owner.");
        var table = scope ? _adopted : _ruleText;
        int bytes = ProjectedSize(id, css, disabled, out int root);
        int limit = root > 0 ? 1048576 : 2097152;
        if (bytes > limit || ByteCount(css) > limit) throw new InvalidOperationException("Stylesheet budget exceeded.");
        if ((!scope || css.Length != 0) && !table.ContainsKey(id) && table.Count >= 4096) throw new InvalidOperationException("Stylesheet count exceeded.");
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
        if (_linkSheets.TryGetValue(id, out var link)) text = CssCascade.ResolveSheetUrls(text, link.Address);
        if (Attribute(id, "media")?.Trim() is { Length: > 0 } media)
        {
            if (media.AsSpan().ContainsAny("{};")) return;
            target.Append("@media ").Append(media).Append(" {").Append(text).AppendLine("}");
        }
        else target.Append(text);
    }

    private string FinishStyleText(StringBuilder target, int root)
    {
        if (_adopted.TryGetValue(root, out var text)) target.Append('\n').Append(text);
        // Text and media attribute mutations can rebuild the sheet directly,
        // without passing through the CSSOM byte projection.
        int limit=root==0 ? 2097152 : 1048576;
        if(target.Length>limit)throw new InvalidOperationException("Stylesheet budget exceeded.");
        string result=target.ToString();
        if(ByteCount(result)>limit)throw new InvalidOperationException("Stylesheet budget exceeded.");
        return result;
    }
}
