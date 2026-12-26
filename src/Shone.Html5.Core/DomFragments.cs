using System.Text;

namespace Shone.Html5;

internal sealed partial class DomTree
{
    private Dictionary<int, int>? _templates;
    private List<int>? _resources;
    private int _scratchFragment = -1;
    internal event Action<int>? ResourceConnected;

    internal int DocumentElement => ChildWithTag(0, "html");
    internal int Head => ChildWithTag(DocumentElement, "head");
    internal int Body => ChildWithTag(DocumentElement, "body");
    internal int Doctype => ChildWithTag(0, "#doctype");
    internal int LastChild(int id) => Exists(id) ? At(id).Last : -1;
    internal bool IsElement(int id) => Exists(id) && At(id).Tag[0] != '#';
    internal string Expose(int id)
    {
        At(id).Exposed = true;
        return Tag(id);
    }

    internal int ChildWithTag(int parent, string tag)
    {
        for (int i = FirstChild(parent); i >= 0; i = NextSibling(i))
            if (Tag(i) == tag) return i;
        return -1;
    }

    internal bool HasDefaultSummary(int id) => Tag(id) == "details" && ChildWithTag(id, "summary") < 0;

    // Connected groups use exact, non-empty names. Opening wins over an existing
    // member; insertion and renaming instead preserve the original open member.
    private Dictionary<string, int>? _openDetails;
    internal event Action<int, bool>? DisclosureChanged;

    private void LeaveGroup(int id, string? name)
    {
        if (name is { Length: > 0 } && _openDetails?.GetValueOrDefault(name) == id) _openDetails.Remove(name);
    }

    private void JoinGroup(int id, bool opening)
    {
        if (!Connected(id) || Attribute(id, "open") == null || Attribute(id, "name") is not { Length: > 0 } name) return;
        _openDetails ??= new(StringComparer.Ordinal);
        if (_openDetails.TryGetValue(name, out int other) && other != id)
        {
            if (!opening) { SetAttribute(id, "open", null); return; }
            SetAttribute(other, "open", null);
        }
        _openDetails[name] = id;
    }

    internal bool IsPrimarySummary(int id) => Tag(id) == "summary" && Tag(Parent(id)) == "details" &&
        ChildWithTag(Parent(id), "summary") == id;

    internal void ActivateSummary(int target)
    {
        for (int id = target; id > 0; id = Parent(id))
        {
            if (Tag(id) is "button" or "input" or "select" or "textarea" || Tag(id) == "a" && Attribute(id, "href") != null) return;
            if (!IsPrimarySummary(id)) continue;
            int details = Parent(id);
            SetAttribute(details, "open", Attribute(details, "open") == null ? "" : null);
            return;
        }
    }

    internal int CreateFragment() => Add("#document-fragment", null);
    internal int CreateComment(string text) => Add("#comment", text);
    internal int TemplateContent(int host)
    {
        if (Tag(host) != "template") throw new ArgumentException("Expected template.");
        _templates ??= [];
        if (!_templates.TryGetValue(host, out int content))
        {
            content = CreateFragment();
            _templates.Add(host, content);
            _templates.Add(content, host);
        }
        return content;
    }

    private int ParentIncludingHost(int id) => Tag(id) != "#document-fragment" ? Parent(id) :
        _templates != null && _templates.TryGetValue(id, out int host) ? host : ShadowHost(id);

    private void CheckAncestry(int parent, int child)
    {
        if (InsertionCycle(parent, child)) throw new InvalidOperationException("DOM cycle or depth budget exceeded.");
    }

    internal bool InsertionCycle(int parent, int child)
    {
        for (int i = parent, depth = 0; i >= 0; i = ParentIncludingHost(i))
            if (i == child || ++depth > MaxDepth) return true;
        return false;
    }

    internal void PrepareCanvas(int id)
    {
        if (Tag(id) != "canvas" || !At(id).PendingResource) return;
        At(id).PendingResource = false;
        ResourceConnected?.Invoke(id);
    }

    private void QueueResource(int id)
    {
        At(id).PendingResource = false;
        if (ResourceConnected != null) (_resources ??= []).Add(id);
    }

    private void FlushResources()
    {
        if (_resources is not { Count: > 0 } pending) return;
        try { foreach (int id in pending) ResourceConnected?.Invoke(id); }
        finally { pending.Clear(); }
    }

    // Fresh parser slots have no old parent, descendants or public identity. Install links,
    // complete attributes and the ID index before publishing one structural change.
    private void AppendParsed(int parent, int id, int before = -1)
    {
        ref var target = ref At(parent);
        if (target.Depth >= _parseDepth) throw new InvalidOperationException("DOM depth budget exceeded.");
        ref var node = ref At(id);
        node.Depth = target.Depth + 1;
        node.Parent = parent;
        LinkChild(parent, id, before);
        ChangedList(parent);
        node.Connected = target.Connected;
        if (Mutations?.TracksChildren(parent) == true) Mutations.Children(parent, [id], [], node.Previous, node.Next);
        if (!node.Connected)
        {
            if (HasShadow && ShadowScope(parent) >= 0)
            {
                InvalidateSlots();
                Changed?.Invoke(parent, DomChange.Children, null);
            }
            return;
        }
        if (node.Attributes != null) Index(id, Attribute(id, "id"));
        if (node.Tag is "style" or "link" && !node.Svg) SheetAppended(id);
        if (Scripting) TrackNamedElement(id, true);
        if (node.Tag == "link" && !node.Svg) ResetStyleLink(id);
        if (node.Tag == "details") JoinGroup(id, opening: false);
        Attached?.Invoke(id);
        Changed?.Invoke(parent, DomChange.Children, null);
        if (node.PendingResource)
        {
            node.PendingResource = false;
            ResourceConnected?.Invoke(id);
        }
    }

    internal void SetInnerHtml(int context, string markup)
    {
        if (!IsElement(context) && ShadowHost(context)<0) throw new ArgumentException("Expected element.");
        string tag = Tag(context);
        int parent = tag == "template" ? TemplateContent(context) : context;
        markup = NormalizeInput(markup);
        if (IsRaw(tag) || tag != "colgroup" && !markup.AsSpan().ContainsAny('<', '&')) { SetText(parent, markup); return; }
        ParseAndInsert(parent, tag, markup, replace: true, before: -1);
    }

    internal void SetOuterHtml(int id, string markup)
    {
        int parent = Parent(id);
        if (parent < 0) return;
        if (parent == 0) throw new InvalidOperationException("Cannot replace the document element.");
        string context = Tag(parent) == "#document-fragment" ? "body" : Tag(parent);
        ParseAndInsert(parent, context, NormalizeInput(markup), replace: false, before: id, replaceOne: true);
    }

    internal void InsertMarkup(int parent, int before, string markup)
    {
        if (parent <= 0 || before >= 0 && Parent(before) != parent) throw new ArgumentException("Invalid insertion point.");
        string context = Tag(parent) == "#document-fragment" ? "body" : Tag(parent);
        ParseAndInsert(parent, context, NormalizeInput(markup), false, before);
    }

    private void ParseAndInsert(int parent, string tag, string markup, bool replace, int before, bool replaceOne = false)
    {
        // Build under a detached root in this same arena. Never schedule fragment scripts,
        // collect styles or initialize resources before the entire insertion is validated.
        var checkpoint = BeginSpeculativeParse();
        int fragment = _scratchFragment;
        _scratchFragment = -1;
        try
        {
            if (fragment < 0) fragment = CreateFragment();
            new HtmlParser(this, markup, root: fragment, context: tag, svgContext: IsSvg(parent)).Read(false);
            ValidateTransfer(parent, fragment);
        }
        catch
        {
            // No notifications or handles can escape speculative parsing. Discard just
            // those unpublished slots; published handles are never recycled.
            if (fragment >= 0 && fragment < checkpoint.Nodes)
            {
                At(fragment).First = At(fragment).Last = -1;
                _scratchFragment = fragment;
            }
            DiscardParse(checkpoint);
            throw;
        }
        finally { _provisionalNames = null; }
        try { Transfer(parent, fragment, replace, before, replaceOne); }
        finally { if (FirstChild(fragment) < 0) _scratchFragment = fragment; }
    }

    private void ValidateTransfer(int parent, int fragment)
    {
        CheckAncestry(parent, fragment);
        int delta = At(parent).Depth;
        for (int i = FirstChild(fragment); i >= 0; i = NextWithin(fragment, i))
            if (At(i).Depth + delta > MaxDepth) throw new InvalidOperationException("DOM depth budget exceeded.");
    }

    private void Transfer(int parent, int fragment, bool replace, int before = -1, bool replaceOne = false)
    {
        if (!replace && !replaceOne) ValidateTransfer(parent, fragment);
        if (!replaceOne && FirstChild(fragment) < 0 && (!replace || FirstChild(parent) < 0)) return;
        if (replaceOne)
        {
            // Publish one childList change. No observer or resource callback should
            // see both the old and new nodes connected, even with duplicate IDs.
            Mutations?.ReplaceChild(parent, fragment, before);
            int old = before;
            before = NextSibling(old);
            Move(old, -1);
        }
        else Mutations?.Transfer(parent, fragment, replace, before);
        if (replace) while (FirstChild(parent) >= 0) Move(FirstChild(parent), -1);
        while (FirstChild(fragment) >= 0)
        {
            int child = FirstChild(fragment);
            Move(child, parent, before);
            Attached?.Invoke(child);
        }
        if (!replace && !replaceOne) Changed?.Invoke(fragment, DomChange.Children, null);
        Changed?.Invoke(parent, DomChange.Children, null);
        FlushResources();
    }

    internal string InnerHtml(int id) => Serialize(id, false);
    internal string OuterHtml(int id) => Serialize(id, true);

    internal string Serialize(int id, bool outer, bool serializable = false, HashSet<int>? roots = null)
    {
        var output = new StringBuilder();
        WriteChildren(outer ? Parent(id) : id, 0, outer ? id : -1);
        return output.ToString();

        void WriteChildren(int parent, int depth, int only = -1)
        {
            if (depth > MaxDepth) throw new InvalidOperationException("Serialization depth exceeded.");
            string context = parent < 0 ? "" : Tag(parent);
            if (only < 0 && (serializable || roots != null) && ShadowRootOf(parent) is >= 0 and var shadow)
            {
                var options = ShadowFlags(shadow);
                if (serializable && (options & ShadowOptions.Serializable) != 0 || roots?.Contains(shadow) == true)
                {
                    output.Append("<template shadowrootmode=\"")
                        .Append((options & ShadowOptions.Closed) != 0 ? "closed" : "open").Append('"');
                    if ((options & ShadowOptions.DelegatesFocus) != 0) output.Append(" shadowrootdelegatesfocus=\"\"");
                    if ((options & ShadowOptions.Clonable) != 0) output.Append(" shadowrootclonable=\"\"");
                    if ((options & ShadowOptions.Serializable) != 0) output.Append(" shadowrootserializable=\"\"");
                    output.Append('>');
                    WriteChildren(shadow, depth + 1);
                    output.Append("</template>");
                }
            }
            if (context == "template") parent = TemplateContent(parent);
            for (int i = only >= 0 ? only : FirstChild(parent); i >= 0; i = only >= 0 ? -1 : NextSibling(i))
            {
                string tag = Tag(i);
                if (tag == "#text")
                {
                    if (IsRaw(context)) output.Append(At(i).Text);
                    else Escape(At(i).Text!, false);
                }
                else if (tag == "#comment") output.Append("<!--").Append(At(i).Text).Append("-->");
                else
                {
                    string spelling = _qualified.TryGetValue(i, out var info) ? info.Name : tag;
                    output.Append('<').Append(spelling);
                    if (At(i).Attributes is { } attrs)
                        foreach (var attr in attrs)
                        {
                            output.Append(' ').Append(attr.Name).Append("=\"");
                            Escape(attr.Value, true);
                            output.Append('"');
                        }
                    output.Append('>');
                    if (_qualified.ContainsKey(i) || !IsVoid(tag))
                    {
                        WriteChildren(i, depth + 1);
                        output.Append("</").Append(spelling).Append('>');
                    }
                }
                if (output.Length > 16 << 20) throw new InvalidOperationException("Serialization budget exceeded.");
            }
        }

        void Escape(string text, bool attribute)
        {
            int start = 0;
            for (int i = 0; i < text.Length; ++i)
            {
                string? entity = text[i] switch
                {
                    '&' => "&amp;", '\u00a0' => "&nbsp;", '<' => "&lt;", '>' => "&gt;",
                    '"' when attribute => "&quot;", _ => null
                };
                if (entity == null) continue;
                output.Append(text, start, i - start).Append(entity);
                start = i + 1;
            }
            output.Append(text, start, text.Length - start);
        }
    }
}
