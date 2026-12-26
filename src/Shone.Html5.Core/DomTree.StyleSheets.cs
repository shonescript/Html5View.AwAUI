using System.Text;

namespace Shone.Html5;

internal sealed partial class DomTree
{
    internal const int MaxStyleSheetBytes = 4 * 1024 * 1024;

    // CSSOM edits change the sheet, leaving the owner's text nodes intact.
    private readonly Dictionary<int, string> _ruleText = [], _adopted = [];
    private readonly HashSet<int> _disabledSheets = [];
    private readonly Dictionary<int, int> _scopeBytes = [];
    internal event Action<int>? ScopeSheetsChanged;
    internal event Action<int>? StyleLinkChanged;
    private readonly Dictionary<int, (int Generation, Uri Address, bool Opaque)> _linkSheets = [];
    // Keep references only to installed, active sheets. The raw source is still
    // authoritative for CSSOM. Resolve URLs once, not once per later arrival.
    private readonly Dictionary<int, string> _resolvedSheets = [];
    private int _resolvedSheetChars;
    private List<int>? _documentSheetCandidates = [];
    private int _documentSheetCount;
    private bool _pendingLinkedStyles;
    private Dictionary<int, MediaQuery>? _inactiveLinks;

    // Cache DOM order independently of transfer order. The list includes links
    // still in flight, so completing a download never walks the document.
    private List<int> DocumentSheetCandidates()
    {
        if (_documentSheetCandidates != null) return _documentSheetCandidates;
        List<int> candidates = [];
        for (int id = FirstChild(0); id >= 0; id = NextWithin(0, id))
            if (Tag(id) is "style" or "link" && !IsSvg(id)) candidates.Add(id);
        return _documentSheetCandidates = candidates;
    }

    private void SheetOrderChanged()
    {
        _documentSheetCandidates = null;
        _scopeBytes.Remove(0);
    }

    private void SheetAppended(int id)
    {
        _scopeBytes.Remove(0);
        if (_documentSheetCandidates == null) return;
        // The streaming parser normally appends at the document's end. Foster
        // insertions and parsing into an earlier subtree need a fresh ordering.
        for (int ancestor = id; ancestor > 0; ancestor = Parent(ancestor))
        {
            if (NextSibling(ancestor) < 0) continue;
            _documentSheetCandidates = null;
            return;
        }
        _documentSheetCandidates.Add(id);
    }

    internal IEnumerable<int> DocumentLinks()
    {
        foreach (int id in DocumentSheetCandidates())
            if (Tag(id) == "link") yield return id;
    }

    // A bad media attribute can exclude a sheet from the combined CSS budget.
    // Bound the retained URL expansions independently, even in that case.
    private void CacheResolvedSheet(int id, string? resolved)
    {
        if (_resolvedSheets.Remove(id, out var previous)) _resolvedSheetChars -= previous.Length;
        if (resolved == null || resolved.Length > MaxStyleSheetBytes - _resolvedSheetChars) return;
        _resolvedSheets[id] = resolved;
        _resolvedSheetChars += resolved.Length;
    }

    // A linked style becomes observable to CSSOM at delivery. Cascade invalidation
    // waits until the next layout barrier, including synchronous script reads.
    internal void FlushLinkedStyles()
    {
        if (!_pendingLinkedStyles) return;
        _pendingLinkedStyles = false;
        ScopeSheetsChanged?.Invoke(0);
    }

    internal void ActivateLinkedStyles(MediaViewport viewport)
    {
        if (_inactiveLinks is not { Count: > 0 }) return;
        foreach (var query in _inactiveLinks.Values)
        {
            if (!query.Matches(viewport)) continue;
            _pendingLinkedStyles = true;
            break;
        }
    }

    internal int SheetGeneration(int id) => _linkSheets.GetValueOrDefault(id).Generation;
    internal bool SheetOpaque(int id) => _linkSheets.GetValueOrDefault(id).Opaque;
    internal string? SheetAddress(int id) => _linkSheets.GetValueOrDefault(id).Address?.AbsoluteUri;
    private bool SheetOwner(int id) => Tag(id) == "style" && !IsSvg(id) || _linkSheets.ContainsKey(id);

    private void ResetStyleLink(int id)
    {
        if (_linkSheets.Remove(id))
        {
            CacheResolvedSheet(id, null);
            bool inactive = _inactiveLinks?.Remove(id) == true;
            bool disabled = _disabledSheets.Remove(id);
            if (_ruleText.Remove(id, out var old))
            {
                ReserveValues(-old.Length);
                if (!disabled && !inactive && !string.IsNullOrWhiteSpace(old)) _pendingLinkedStyles = true;
            }
            _scopeBytes.Remove(0);
        }
        StyleLinkChanged?.Invoke(id);
    }

    internal void InstallStyleLink(int id, int generation, Uri address, string css, string resolved, bool opaque, MediaViewport viewport)
    {
        // Project one new contribution before publishing any of it. Requests
        // sharing one response still own separate generations and CSSOM state.
        int previous = ScopeBytes(0);
        int bytes = previous + (_documentSheetCount == 0 ? 0 : 1) + SheetCost(id, resolved, false);
        if (bytes > MaxStyleSheetBytes || ByteCount(css) > MaxStyleSheetBytes) throw new InvalidOperationException("Stylesheet budget exceeded.");
        if (_ruleText.Count >= 4096) throw new InvalidOperationException("Stylesheet count exceeded.");
        ReserveValues(css.Length);
        _linkSheets.Add(id, (generation, address, opaque));
        _scopeBytes[0] = bytes;
        _documentSheetCount++;
        _ruleText[id] = css;
        CacheResolvedSheet(id, resolved);
        if (string.IsNullOrWhiteSpace(resolved)) return;
        if (Attribute(id, "media")?.Trim() is { Length: > 0 } media)
        {
            var query = MediaQuery.Parse(media);
            if (!query.Matches(viewport))
            {
                (_inactiveLinks ??= [])[id] = query;
                return;
            }
        }
        _pendingLinkedStyles = true;
    }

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
        if (root == 0)
        {
            foreach (int i in DocumentSheetCandidates())
            {
                if (!SheetOwner(i)) continue;
                if (count++ > 0) bytes++;
                bytes += SheetCost(i, EffectiveSheetText(i), _disabledSheets.Contains(i));
            }
            _documentSheetCount = count;
        }
        else
        {
            for (int i = FirstChild(root); i >= 0; i = NextWithin(root, i))
            {
                if (!SheetOwner(i)) continue;
                if (count++ > 0) bytes++;
                bytes += SheetCost(i, EffectiveSheetText(i), _disabledSheets.Contains(i));
            }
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
        return size - SheetCost(id, EffectiveSheetText(id), _disabledSheets.Contains(id)) + SheetCost(id, css, disabled);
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
            if ((_adopted.GetValueOrDefault(id) ?? string.Empty) == css) continue;
            int size = ProjectedSize(id, css, false, out _);
            if (size > MaxStyleSheetBytes) return false;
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
        foreach (var (id, size) in sizes)
        {
            string css = updates[id];
            _scopeBytes[id] = size;
            if (css.Length == 0) _adopted.Remove(id);
            else _adopted[id] = css;
        }
        foreach (int id in sizes.Keys) ScopeSheetsChanged?.Invoke(id);
        return true;
    }

    internal string SheetText(int owner) => _ruleText.TryGetValue(owner, out var css) ? css : TextContent(owner);
    private string EffectiveSheetText(int id, string? source = null)
    {
        if (_resolvedSheets.TryGetValue(id, out var resolved)) return resolved;
        if (!_ruleText.TryGetValue(id, out var css)) return source ?? TextContent(id);
        return _linkSheets.TryGetValue(id, out var link) && !_disabledSheets.Contains(id)
            ? CssCascade.ResolveSheetUrls(css, link.Address) : css;
    }

    private void TrackSheetSource(int id, DomChange kind, string? name)
    {
        // The main document and shadow roots invalidate their own sizes when
        // style nodes move. Detached template edits affect neither of them.
        if (kind == DomChange.Children && _scopeBytes.Count != 0 && _documents.Count != 0 && !Connected(id))
        {
            int root = Tag(id) == "#document" ? id : DocumentOwner(id);
            if (root > 0) _scopeBytes.Remove(root);
        }
        int owner = kind == DomChange.Text ? Parent(id) : id;
        if (kind == DomChange.Attribute && Tag(id) == "link" && Connected(id) && !IsSvg(id))
        {
            if (name is "href" or "rel" or "type" or "disabled" or "referrerpolicy") ResetStyleLink(id);
            else if (name is "as" or "media" &&
                string.Equals(Attribute(id, "rel")?.Trim(), "preload", StringComparison.OrdinalIgnoreCase))
                ResetStyleLink(id);
            else if (name == "media" && _linkSheets.ContainsKey(id))
            {
                _inactiveLinks?.Remove(id);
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
        if (table.TryGetValue(id, out var current) && css == current && (scope || disabled == _disabledSheets.Contains(id))) return;
        if (scope && css.Length == 0 && current == null) return;
        bool linked = _linkSheets.TryGetValue(id, out var link);
        string resolved = linked && !disabled ? CssCascade.ResolveSheetUrls(css, link.Address) : css;
        int bytes = ProjectedSize(id, resolved, disabled, out int root);
        if (bytes > MaxStyleSheetBytes || ByteCount(css) > MaxStyleSheetBytes)
            throw new InvalidOperationException("Stylesheet budget exceeded.");
        if ((!scope || css.Length != 0) && !table.ContainsKey(id) && table.Count >= 4096) throw new InvalidOperationException("Stylesheet count exceeded.");
        ReserveValues(css.Length - (table.GetValueOrDefault(id)?.Length ?? 0));
        if (root >= 0) _scopeBytes[root] = bytes;
        if (scope && css.Length == 0) table.Remove(id);
        else table[id] = css;
        if (!scope && disabled) _disabledSheets.Add(id);
        else _disabledSheets.Remove(id);
        if (linked)
        {
            CacheResolvedSheet(id, disabled ? null : resolved);
            _inactiveLinks?.Remove(id);
        }
        if (scope) ScopeSheetsChanged?.Invoke(id);
        else InvalidateSheet(id);
    }

    private void AppendSheet(StringBuilder target, int id, string source)
    {
        if (_disabledSheets.Contains(id) || Attribute(id, "type")?.Trim() is { Length: > 0 } type &&
            !type.Equals("text/css", StringComparison.OrdinalIgnoreCase)) return;
        string text = EffectiveSheetText(id, source);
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
        if (target.Length > MaxStyleSheetBytes) throw new InvalidOperationException("Stylesheet budget exceeded.");
        string result = target.ToString();
        if (ByteCount(result) > MaxStyleSheetBytes) throw new InvalidOperationException("Stylesheet budget exceeded.");
        return result;
    }
}
