using System.Text;

namespace Shone.Html5;

internal sealed partial class DomTree
{
    private const int PageBits = 9, PageSize = 1 << PageBits;
    private const int MaxNodes = 1_000_000, MaxDepth = 256;
    private const int MaxAttributes = 1_000_000, MaxAttributesPerElement = 128;
    private const int MaxNameChars = 1 << 20, MaxValueChars = 32 << 20;

    private readonly record struct Attr(string Name, string Value);

    // Pages never move or recycle slots: detached handles still identify the same node.
    private struct Node(string tag, string? text)
    {
        internal readonly string Tag = tag;
        internal string? Text = text;
        internal Attr[]? Attributes;
        internal int Parent = -1, First = -1, Last = -1, Previous = -1, Next = -1;
        internal int PreviousId = -1, NextId = -1;
        internal long AppendOrder;
        internal int Depth;
        internal bool Connected, Exposed, PendingResource, Svg;
        internal bool CanStartScript, ForceAsync;
        internal string? FormValue;
        internal bool? Checked;
        internal int FormSelectionStart = -1, FormSelectionEnd = -1;
    }

    private readonly List<Node[]> _pages = [];
    private readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);
    private List<string>? _provisionalNames;
    private readonly Dictionary<string, int> _ids = new(StringComparer.Ordinal);
    private long _order, _attributeRevision;
    internal double QueryRevision => _order + _attributeRevision;
    internal long TreeRevision => _order;
    private (int Parent, int Child, long Revision) _tailRemoval;
    internal int RemovedTail(int parent) =>
        _tailRemoval.Parent == parent && _tailRemoval.Revision == _order ? _tailRemoval.Child : -1;
    private readonly Dictionary<int, long> _popovers = [];
    internal bool PopoverOpen(int id) => _popovers.ContainsKey(id);
    internal long PopoverOrder(int id) => _popovers.GetValueOrDefault(id);
    internal void SetPopover(int id, bool open)
    {
        if (open && (!ComposedConnected(id) || Attribute(id, "popover") == null)) return;
        if (!(open ? _popovers.TryAdd(id, _attributeRevision + 1) : _popovers.Remove(id))) return;
        _attributeRevision++;
        Changed?.Invoke(id, DomChange.Attribute, "popover");
    }
    // Only parents with a materialized live collection need a version. Descendant
    // edits must not invalidate a list of otherwise unchanged direct children.
    private Dictionary<int, long>? _childVersions;
    internal double ChildVersion(int parent)
    {
        _childVersions ??= [];
        if (!_childVersions.TryGetValue(parent, out long version)) _childVersions.Add(parent, version = _order);
        return version;
    }

    private void ChangedList(int parent, int child)
    {
        if (_childVersions?.ContainsKey(parent) == true) _childVersions[parent] = _order;
        if (HasShadow) ShadowChildrenChanged(parent, child);
    }
    private int _nameChars, _valueChars, _attributeCount, _formValueChars;

    private DomTree()
    {
        Add("#document", null);
        At(0).Connected = true;
        Changed += TrackSheetSource;
    }

    internal event Action<int, DomChange, string?>? Changed;
    internal event Action<int>? Attached;
    internal event Action<int>? ControlDetached;
    internal event Action<int>? FormValueChanged;
    internal event Action? StyleSheetsChanged;

    internal void CollectStyleSheets()
    {
        var result = new StringBuilder();
        foreach (int id in DocumentSheetCandidates())
        {
            if (!SheetOwner(id)) continue;
            int p = Parent(id);
            while (p > 0 && Tag(p) != "template") p = Parent(p);
            if (p > 0) continue;
            if (result.Length > 0) result.Append('\n');
            AppendSheet(result, id, SheetText(id));
            if (result.Length > MaxStyleSheetBytes) throw new InvalidOperationException("Stylesheet budget exceeded.");
        }
        StyleText = FinishStyleText(result, 0);
        // The newly compiled cascade now tracks these @media conditions itself.
        _inactiveLinks?.Clear();
        _pendingLinkedStyles = false;
    }
    internal int Count { get; private set; }
    // Inline handlers are compiled lazily on the first dispatch. Include detached
    // candidates so that attaching a subtree never has to scan it for handlers.
    private HashSet<int>? _inlineWheel;
    internal bool HasInlineWheel => _inlineWheel is { Count: > 0 };
    private void TrackInlineWheel(int id) => (_inlineWheel ??= []).Add(id);
    // Element names and arena handles are stable, even for detached nodes.
    // Resource discovery can visit just candidates, then check connectivity.
    private List<int>? _initialResources = [];
    private readonly List<int> _frameNodes = [], _svgAnimations = [], _svgUses = [];
    internal IReadOnlyList<int> FrameNodes => _frameNodes;
    internal IReadOnlyList<int> SvgAnimations => _svgAnimations;
    internal IReadOnlyList<int> SvgUses => _svgUses;
    internal bool HasFrames => _frameNodes.Count > 0;
    internal bool HasSvgAnimations => _svgAnimations.Count > 0;
    internal IReadOnlyList<int> TakeInitialResources()
    {
        var resources = _initialResources;
        _initialResources = null; // Later insertions use ResourceConnected.
        return resources ?? [];
    }
    internal IReadOnlyList<ParserScript> Scripts { get; private set; } = [];
    internal List<string>? InlineImportMaps { get; set; }
    internal List<int>? SpeculationRules { get; set; }
    internal string StyleText { get; private set; } = string.Empty;

    private ref Node At(int id) => ref _pages[id >> PageBits][id & (PageSize - 1)];
    private bool Exists(int id) => (uint)id < (uint)Count;
    internal int Parent(int id) => Exists(id) ? At(id).Parent : -1;
    internal int FirstChild(int id) => Exists(id) ? At(id).First : -1;
    internal int NextSibling(int id) => Exists(id) ? At(id).Next : -1;
    internal int PreviousSibling(int id) => Exists(id) ? At(id).Previous : -1;
    internal string Tag(int id) => Exists(id) ? At(id).Tag : string.Empty;
    internal bool Connected(int id) => Exists(id) && At(id).Connected;

    private int Add(string tag, string? text)
    {
        if (Count >= _parseEnd) throw new InvalidOperationException("DOM node budget exceeded.");
        ReserveValues(text?.Length ?? 0);
        if ((Count & (PageSize - 1)) == 0) _pages.Add(new Node[PageSize]);
        At(Count) = new Node(tag, text);
        switch (tag)
        {
            case "img" or "canvas" or "video" or "audio": _initialResources?.Add(Count); break;
            case "iframe": _frameNodes.Add(Count); break;
            case "animate" or "animatetransform": _svgAnimations.Add(Count); break;
            case "use": _svgUses.Add(Count); break;
        }
        return Count++;
    }

    private void ReserveValues(int delta)
    {
        if (delta > MaxValueChars - _valueChars) throw new InvalidOperationException("DOM value budget exceeded.");
        _valueChars += delta;
    }

    private string Name(ReadOnlySpan<char> name)
    {
        if (_names.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(name, out var known)) return known;
        if (name.Length > MaxNameChars - _nameChars) throw new InvalidOperationException("DOM name budget exceeded.");
        var lower = name.ToString().ToLowerInvariant();
        _names.Add(lower, lower);
        _provisionalNames?.Add(lower);
        _nameChars += lower.Length;
        return lower;
    }

    internal int CreateElement(string tag)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        if (tag[0] == '#' || tag.AsSpan().ContainsAny(" \t\n\r\f<>/")) throw new ArgumentException("Invalid tag.", nameof(tag));
        int id = Add(Name(tag), null);
        // Parser-created scripts (including innerHTML) use Add directly. Only
        // DOM-created script elements enter the dynamic preparation path.
        if (Tag(id) == "script") At(id).CanStartScript = At(id).ForceAsync = true;
        return id;
    }

    internal bool CanStartScript(int id) => Connected(id) && At(id).CanStartScript && !IsSvg(id) &&
        NamespaceOf(id) == "http://www.w3.org/1999/xhtml";
    internal void MarkScriptStarted(int id) => At(id).CanStartScript = false;
    internal bool ScriptAsync(int id) => At(id).ForceAsync || Attribute(id, "async") != null;
    internal void SetScriptAsync(int id, bool value)
    {
        At(id).ForceAsync = false;
        SetAttribute(id, "async", value ? "" : null);
    }

    internal int CreateText(string text) => Add("#text", text ?? throw new ArgumentNullException(nameof(text)));

    internal string? Attribute(int id, string name)
    {
        if (!Exists(id)) return null;
        ref readonly var node = ref At(id);
        if (node.Attributes is not { } attributes) return null;
        foreach (var attr in attributes)
            if (attr.Name == name || !ExactCase(id) && string.Equals(attr.Name, name, StringComparison.OrdinalIgnoreCase)) return attr.Value;
        return null;
    }

    internal int AttributeCount(int id) => At(id).Attributes?.Length ?? 0;
    internal string AttributeName(int id, int index) => At(id).Attributes is { } attributes &&
        (uint)index < attributes.Length ? attributes[index].Name : "";

    internal bool EqualNode(int left, int right)
    {
        if (left == right) return true;
        if (!Exists(left) || !Exists(right)) return false;
        int a = left, b = right;
        while (a >= 0 && b >= 0)
        {
            ref var x = ref At(a);
            ref var y = ref At(b);
            if (x.Tag != y.Tag || x.Svg != y.Svg || x.Text != y.Text ||
                _qualified.GetValueOrDefault(a) != _qualified.GetValueOrDefault(b) ||
                Tag(a) == "#doctype" && DoctypeInfo(a) != DoctypeInfo(b) ||
                x.Depth - At(left).Depth != y.Depth - At(right).Depth ||
                (x.Attributes?.Length ?? 0) != (y.Attributes?.Length ?? 0)) return false;
            if (x.Attributes != null)
                foreach (var attr in x.Attributes)
                    if (Attribute(b, attr.Name) != attr.Value ||
                        AttributeNamespace(a,attr.Name) != AttributeNamespace(b,attr.Name)) return false;
            a = NextWithin(left, a);
            b = NextWithin(right, b);
        }
        return a < 0 && b < 0;
    }

    internal void SetAttribute(int id, string name, string? value, string? attributeNamespace = null)
    {
        if (!IsElement(id)) throw new ArgumentException("Expected an element.", nameof(id));
        ArgumentException.ThrowIfNullOrEmpty(name);
        ref var node = ref At(id);
        var attributes = node.Attributes ?? [];
        int index = 0;
        var comparison = ExactCase(id) ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        while (index < attributes.Length && !string.Equals(attributes[index].Name, name, comparison)) index++;
        bool adding = index == attributes.Length;
        string? previous = adding ? null : attributes[index].Value;
        if (!adding && attributeNamespace == null && _attributeNamespaces.Count != 0)
            attributeNamespace = AttributeNamespace(id, attributes[index].Name);
        if (value == previous)
        {
            if (!adding)
            {
                if (attributeNamespace != null) _attributeNamespaces[(id,attributes[index].Name)] = attributeNamespace;
                Mutations?.Attribute(id, attributes[index].Name, previous, attributeNamespace);
            }
            // Writing either canvas dimension resets its bitmap, even without a size change.
            if (!adding && node.Tag == "canvas" && attributes[index].Name is "width" or "height")
            {
                if (!node.Connected) node.PendingResource = true;
                Changed?.Invoke(id, DomChange.Attribute, attributes[index].Name);
            }
            return;
        }
        if (adding && (attributes.Length >= MaxAttributesPerElement || _attributeCount >= MaxAttributes))
            throw new InvalidOperationException("DOM attribute budget exceeded.");
        if (adding && ExactCase(id))
        {
            if (name.Length > MaxNameChars - _nameChars) throw new InvalidOperationException("DOM name budget exceeded.");
            _nameChars += name.Length;
        }
        else name = adding ? Name(name) : attributes[index].Name;
        ReserveValues((value?.Length ?? 0) - (previous?.Length ?? 0));
        if (value is null)
        {
            _attributeNamespaces.Remove((id,name));
            Array.Copy(attributes, index + 1, attributes, index, attributes.Length - index - 1);
            Array.Resize(ref attributes, attributes.Length - 1);
            _attributeCount--;
        }
        else
        {
            if (adding)
            {
                Array.Resize(ref attributes, attributes.Length + 1);
                _attributeCount++;
            }
            attributes[index] = new Attr(name, value);
            if (attributeNamespace != null) _attributeNamespaces[(id,name)] = attributeNamespace;
        }
        node.Attributes = attributes.Length == 0 ? null : attributes;
        if (HasShadow && name is "slot" or "name") ShadowAttributeChanged(id, name);
        if (name == "async" && node.Tag == "script") node.ForceAsync = false;
        if (name == "onwheel")
        {
            if (value == null) _inlineWheel?.Remove(id);
            else TrackInlineWheel(id);
        }
        _attributeRevision++;
        Mutations?.Attribute(id, name, previous, attributeNamespace);
        if (node.Tag == "input" && name == "type" && attributeNamespace == null) ChangeInputType(id, previous);
        if (node.Tag == "iframe" && name is "src" or "srcdoc" or "sandbox") RetireFrame(id);
        if (!node.Connected && !node.Svg && (node.Tag == "img" && name is "src" or "srcset" or "sizes" ||
            node.Tag == "video" && name == "poster" || node.Tag == "canvas" && name is "width" or "height"))
            node.PendingResource = true;
        if (Scripting && node.Connected && name == "name" && NamedTag(id))
        {
            TrackName(id, previous, false);
            TrackName(id, value, true);
        }
        if (name == "id" && node.Connected)
        {
            Unindex(id, previous);
            Index(id, value);
        }
        if (node.Tag == "details")
        {
            if (name == "open" && (previous == null || value == null))
            {
                DisclosureChanged?.Invoke(id, previous != null);
                if (value == null) LeaveGroup(id, Attribute(id, "name"));
                else JoinGroup(id, opening: true);
            }
            else if (name == "name")
            {
                LeaveGroup(id, previous);
                JoinGroup(id, opening: false);
            }
        }
        if (name == "popover" && value == null) _popovers.Remove(id);
        Changed?.Invoke(id, DomChange.Attribute, name);
    }

    // Only connected elements participate. Duplicate IDs form an intrusive list;
    // their tree order is decided on lookup, not by touching unrelated siblings.
    private void Index(int id, string? key)
    {
        if (string.IsNullOrEmpty(key)) return;
        if (Scripting) QueueWindowKey(key);
        if (_ids.TryGetValue(key, out int head))
        {
            At(head).PreviousId = id;
            At(id).NextId = head;
        }
        _ids[key] = id;
    }

    private void Unindex(int id, string? key)
    {
        if (string.IsNullOrEmpty(key)) return;
        if (Scripting) QueueWindowKey(key);
        ref var node = ref At(id);
        if (node.NextId >= 0) At(node.NextId).PreviousId = node.PreviousId;
        if (node.PreviousId >= 0) At(node.PreviousId).NextId = node.NextId;
        else if (node.NextId >= 0) _ids[key] = node.NextId;
        else _ids.Remove(key);
        node.PreviousId = node.NextId = -1;
    }

    internal int ById(string id) => FindId(id);

    private int FindId(ReadOnlySpan<char> id)
    {
        if (!_ids.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(id, out int first)) return -1;
        for (int other = At(first).NextId; other >= 0; other = At(other).NextId)
            if (Precedes(other, first)) first = other;
        return first;
    }

    private bool Precedes(int a, int b)
    {
        int original = a;
        while (At(a).Depth > At(b).Depth) a = At(a).Parent;
        while (At(b).Depth > At(a).Depth) b = At(b).Parent;
        if (a == b) return original == a;
        while (At(a).Parent != At(b).Parent)
        {
            a = At(a).Parent;
            b = At(b).Parent;
        }
        return At(a).AppendOrder < At(b).AppendOrder;
    }

    private const string Space = " \t\n\r\f";

    internal int Query(string selector)
    {
        var token = selector.AsSpan().Trim(Space);
        if (token.IsEmpty || token.ContainsAny(Space)) return -1;
        if (token[0] == '#') return FindId(token[1..]);
        bool byClass = token[0] == '.';
        if (byClass) token = token[1..];
        if (token.IsEmpty) return -1;
        for (int i = FirstChild(0); i >= 0; i = NextWithin(0, i))
        {
            if (!IsElement(i)) continue;
            if (!byClass)
            {
                if (token.Equals(At(i).Tag, StringComparison.OrdinalIgnoreCase)) return i;
            }
            else if (Attribute(i, "class") is { } classes)
            {
                foreach (var range in classes.AsSpan().SplitAny(Space))
                    if (token.SequenceEqual(classes.AsSpan(range))) return i;
            }
        }
        return -1;
    }

    private int NextWithin(int root, int id)
    {
        if (At(id).First >= 0) return At(id).First;
        while (id != root)
        {
            if (At(id).Next >= 0) return At(id).Next;
            id = At(id).Parent;
        }
        return -1;
    }

    internal string TextContent(int id)
    {
        if (!Exists(id)) return string.Empty;
        if (At(id).Text is { } text) return text;
        int first = At(id).First;
        if (first < 0) return string.Empty;
        if (first == At(id).Last && Tag(first) == "#text") return At(first).Text!;
        var builder = new StringBuilder();
        for (int i = first; i >= 0; i = NextWithin(id, i))
            if (Tag(i) == "#text") builder.Append(At(i).Text);
        return builder.ToString();
    }

    internal void SetText(int id, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!Exists(id) || id == 0) throw new ArgumentOutOfRangeException(nameof(id));
        ref var node = ref At(id);
        if (node.Text is { } previous)
        {
            if (previous == text) { Mutations?.Character(id, previous); return; }
            ReserveValues(text.Length - previous.Length);
            if (_ranges != null || Selected != null) AdjustRanges(id);
            node.Text = text;
            Mutations?.Character(id, previous);
            Changed?.Invoke(id, DomChange.Text, null);
            return;
        }
        if (node.First < 0 && text.Length == 0) return;
        if (text.Length > 0 && node.First >= 0 && node.First == node.Last && Tag(node.First) == "#text" &&
            !At(node.First).Exposed && Mutations?.TracksChildren(id) != true)
        {
            // Reusing an unexposed slot must still relocate live endpoints as a child replacement.
            if (_ranges != null || Selected != null)
            {
                if (text.Length - At(node.First).Text!.Length > MaxValueChars - _valueChars)
                    throw new InvalidOperationException("DOM value budget exceeded.");
                AdjustRanges(id, removed: node.First);
            }
            SetText(node.First, text);
            return;
        }
        // Check the replacement before detaching any existing children.
        if (text.Length > 0 && node.Depth >= MaxDepth) throw new InvalidOperationException("DOM depth budget exceeded.");
        int replacement = text.Length == 0 ? -1 : CreateText(text);
        Mutations?.ReplaceText(id, replacement);
        while (node.First >= 0) Move(node.First, -1);
        if (replacement >= 0)
        {
            Move(replacement, id);
            Attached?.Invoke(replacement);
        }
        Changed?.Invoke(id, DomChange.Children, null);
    }

    internal void Append(int parent, int child) => InsertBefore(parent, child, -1);

    internal void InsertBefore(int parent, int child, int before)
    {
        if (!Exists(parent) || At(parent).Text != null || Tag(parent) == "#doctype" || !Exists(child) || Tag(child) == "#document")
            throw new ArgumentException("Invalid parent or child.");
        if (before != -1 && Parent(before) != parent) throw new ArgumentException("Invalid reference child.");
        if (HasShadow) ValidateShadowInsertion(parent,child);
        if (Tag(child) == "#document-fragment")
        {
            Transfer(parent, child, replace: false, before);
            return;
        }
        if (Tag(child) == "#doctype" && Tag(parent) != "#document")
            throw new InvalidOperationException("Invalid document type placement.");
        if (_templates != null) CheckAncestry(parent, child);
        int old = At(child).Parent;
        if (child == before || old == parent && NextSibling(child) == before)
        {
            Mutations?.Children(parent, [], [child], PreviousSibling(child), NextSibling(child));
            Mutations?.Children(parent, [child], [], PreviousSibling(child), NextSibling(child));
            return;
        }
        int delta = At(parent).Depth + 1 - At(child).Depth;
        if (delta > 0)
        {
            for (int i = child; i >= 0; i = NextWithin(child, i))
            {
                if (i == parent) throw new InvalidOperationException("DOM cycle.");
                if (At(i).Depth + delta > MaxDepth) throw new InvalidOperationException("DOM depth budget exceeded.");
            }
        }
        if (old >= 0) Mutations?.Children(old, [], [child], PreviousSibling(child), NextSibling(child));
        Move(child, parent, before);
        Mutations?.Children(parent, [child], [], PreviousSibling(child), NextSibling(child));
        Attached?.Invoke(child);
        if (old >= 0 && old != parent) Changed?.Invoke(old, DomChange.Children, null);
        Changed?.Invoke(parent, DomChange.Children, null);
        FlushResources();
    }

    internal void Remove(int child)
    {
        int parent = Parent(child);
        if (parent < 0) return;
        Mutations?.Children(parent, [], [child], PreviousSibling(child), NextSibling(child));
        // Only a single removal from the end can be paired with an append.
        // Any intervening tree edit, including a reentrant one, advances _order.
        if (NextSibling(child) < 0 && IsElement(child)) _tailRemoval = (parent, child, _order + 1);
        Move(child, -1);
        Changed?.Invoke(parent, DomChange.Children, null);
    }

    // Space sibling order keys by the node budget. A run of foster insertions
    // before one table never has to walk the table's following siblings, even
    // if a blocking script moved the table. ChildVersion uses the unscaled clock.
    private void LinkChild(int parent, int child, int before)
    {
        if (before >= 0 && (_ranges != null || Selected != null)) AdjustRanges(parent, before: before);
        ref var target = ref At(parent);
        ref var node = ref At(child);
        int previous = before < 0 ? target.Last : At(before).Previous;
        node.Previous = previous;
        node.Next = before;
        if (previous < 0) target.First = child;
        else At(previous).Next = child;
        ++_order;
        if (before < 0)
        {
            target.Last = child;
            node.AppendOrder = _order * MaxNodes;
            return;
        }
        ref var next = ref At(before);
        next.Previous = child;
        node.AppendOrder = previous < 0 ? next.AppendOrder - MaxNodes : At(previous).AppendOrder + 1;
        // Dynamic inserts can subdivide a gap repeatedly. Re-space only an
        // exhausted suffix; neither DOM order nor sibling identities change.
        if (node.AppendOrder >= next.AppendOrder)
            for (int i = before; i >= 0; i = At(i).Next) At(i).AppendOrder = ++_order * MaxNodes;
    }

    private void Move(int child, int parent, int before = -1)
    {
        ref var node = ref At(child);
        int previousParent = node.Parent;
        if (_documents.Count != 0)
        {
            if (parent < 0 && DocumentOwner(child) is > 0 and var owner) _detachedOwners[child] = owner;
            else _detachedOwners.Remove(child);
        }
        if (node.Parent >= 0)
        {
            if (_ranges != null || Selected != null) AdjustRanges(node.Parent, removed: child);
            if (node.Previous < 0) At(node.Parent).First = node.Next;
            else At(node.Previous).Next = node.Next;
            if (node.Next < 0) At(node.Parent).Last = node.Previous;
            else At(node.Next).Previous = node.Previous;
        }
        node.Parent = parent;
        node.Previous = node.Next = -1;
        if (parent >= 0) LinkChild(parent, child, before);
        else _order++;
        if (previousParent >= 0 && previousParent != parent) ChangedList(previousParent, child);
        if (parent >= 0) ChangedList(parent, child);
        bool connected = Connected(parent);
        int delta = (parent < 0 ? 0 : At(parent).Depth + 1) - node.Depth;
        if ((StyleSheetsChanged != null || _documentSheetCandidates != null) && (node.Connected || connected))
        {
            for (int i = child; i >= 0; i = NextWithin(child, i))
            {
                if (At(i).Tag is not ("style" or "link") || IsSvg(i)) continue;
                SheetOrderChanged();
                if (SheetOwner(i)) { StyleSheetsChanged?.Invoke(); break; }
            }
        }
        if (delta == 0 && node.Connected == connected) return;
        for (int i = child; i >= 0; i = NextWithin(child, i))
        {
            ref var current = ref At(i);
            current.Depth += delta;
            if (current.Connected == connected) continue;
            current.Connected = connected;
            if (!connected)
            {
                _popovers.Remove(i);
                if (_fullscreenElement == i) _fullscreenElement = -1;
                if (_pictureInPictureElement == i) _pictureInPictureElement = -1;
                if (current.Tag == "dialog") SetSelectorState(i, SelectorState.Modal, false);
            }
            if (current.Tag == "link" && !current.Svg) ResetStyleLink(i);
            if (current.Tag == "iframe" && !connected) RetireFrame(i);
            if (Scripting) TrackNamedElement(i, connected);
            if (!connected && current.Tag is "input" or "textarea" or "option" or "select") ControlDetached?.Invoke(i);
            if (current.Tag == "details")
            {
                if (connected) JoinGroup(i, opening: false);
                else LeaveGroup(i, Attribute(i, "name"));
            }
            if (!connected && (current.Tag is "img" or "video" && !current.Svg || current.Tag == "svg" && current.Svg))
            {
                current.PendingResource = !current.Svg;
                ImageDisconnected?.Invoke(i);
            }
            if (connected && (current.PendingResource || current.CanStartScript)) QueueResource(i);
            if (current.Attributes == null) continue;
            if (connected) Index(i, Attribute(i, "id"));
            else Unindex(i, Attribute(i, "id"));
        }
    }
}
