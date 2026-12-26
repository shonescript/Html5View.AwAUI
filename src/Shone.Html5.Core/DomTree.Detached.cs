using System.Xml;

namespace Shone.Html5;

internal sealed partial class DomTree
{
    // Secondary documents share the arena and quotas. A blank iframe can
    // supply a viewport, but not the main ID, script or resource queues.
    private readonly Dictionary<int,string> _documents = [];
    private readonly Dictionary<int,int> _detachedOwners = [];
    private readonly Dictionary<int,(string Name,string Namespace)> _qualified = [];
    private readonly Dictionary<(int Id,string Name),string> _attributeNamespaces = [];
    private int _parserBytes = 1 << 20, _parserNodes = MaxNodes, _parserDepth = MaxDepth;
    private int _parseEnd = MaxNodes, _parseDepth = MaxDepth;

    internal void SetDomParserLimits(int maximumBytes, int maximumNodes, int maximumDepth)
    {
        if (maximumBytes is < 1 or > 4_194_304) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        if (maximumNodes is < 1 or > MaxNodes) throw new ArgumentOutOfRangeException(nameof(maximumNodes));
        if (maximumDepth is < 1 or > MaxDepth) throw new ArgumentOutOfRangeException(nameof(maximumDepth));
        (_parserBytes, _parserNodes, _parserDepth) = (maximumBytes, maximumNodes, maximumDepth);
    }

    internal int ParseFromString(string input, string contentType)
    {
        if (input.Length > _parserBytes) return -1;
        _parseEnd = Math.Min(MaxNodes, Count + _parserNodes);
        _parseDepth = _parserDepth;
        try { return ParseDetached(input, contentType, _parserBytes); }
        finally { _parseEnd = MaxNodes; _parseDepth = MaxDepth; }
    }

    internal string ContentType(int id) => _documents.GetValueOrDefault(id, "text/html");
    internal int DocumentOwner(int id)
    {
        if (Tag(id) == "#document") return -1;
        if (Connected(id)) return 0;
        while (ParentIncludingHost(id) is >= 0 and var parent) id = parent;
        return _documents.ContainsKey(id) ? id : _detachedOwners.GetValueOrDefault(id);
    }

    internal bool InDocumentTree(int id)
    {
        if (ComposedConnected(id)) return true;
        if (_documents.Count == 0) return false;
        while (true)
        {
            int parent = Parent(id);
            if (parent < 0) parent = ShadowHost(id);
            if (parent < 0) break;
            id = parent;
        }
        return _documents.ContainsKey(id);
    }

    internal int OwnNode(int owner, int id)
    {
        if (owner != 0 && !_documents.ContainsKey(owner)) throw new ArgumentException("Expected document.");
        if (Tag(id) == "#document" || ShadowHost(id) >= 0) throw new ArgumentException("Cannot adopt root.");
        if (Parent(id) >= 0) Remove(id);
        if (owner == 0) _detachedOwners.Remove(id);
        else _detachedOwners[id] = owner;
        return id;
    }

    internal bool ExactCase(int id) => IsSvg(id) || _qualified.ContainsKey(id);
    internal bool MatchesType(int id, string type)
    {
        if (!_qualified.TryGetValue(id, out var info)) return Tag(id).Equals(type, StringComparison.OrdinalIgnoreCase);
        return info.Name.AsSpan(info.Name.IndexOf(':') + 1).SequenceEqual(type);
    }
    internal string QualifiedTag(int id) => _qualified.TryGetValue(id, out var info) ? info.Name :
        IsSvg(id) || !IsElement(id) ? Tag(id) : Tag(id).ToUpperInvariant();
    internal string? NamespaceOf(int id) => _qualified.TryGetValue(id, out var info) ?
        info.Namespace.Length == 0 ? null : info.Namespace :
        IsSvg(id) ? "http://www.w3.org/2000/svg" : "http://www.w3.org/1999/xhtml";
    internal string? AttributeNamespace(int id, string name) => _attributeNamespaces.GetValueOrDefault((id,name));
    internal int QualifiedElement(string ns, string name)
    {
        XmlConvert.VerifyName(name);
        string local = name[(name.IndexOf(':') + 1)..];
        int id = CreateElement(local);
        ReserveValues(name.Length + ns.Length);
        _qualified.Add(id, (name,ns));
        At(id).Svg = ns == "http://www.w3.org/2000/svg";
        return id;
    }

    private readonly Dictionary<int,(string Name,string PublicId,string SystemId)> _doctypes = [];

    internal (string Name,string PublicId,string SystemId) DoctypeInfo(int id) =>
        _doctypes.GetValueOrDefault(id, ("html", "", ""));

    internal int NewDoctype(string name, string publicId, string systemId)
    {
        XmlConvert.VerifyName(name);
        ReserveValues(checked(name.Length + publicId.Length + systemId.Length));
        int id = Add("#doctype", null);
        _doctypes.Add(id, (name, publicId, systemId));
        return id;
    }
    internal int NewDocument(string contentType)
    {
        if (_documents.Count >= 256) throw new InvalidOperationException("Document limit exceeded.");
        int root = Add("#document",null);
        _documents.Add(root,contentType);
        return root;
    }

    private readonly record struct ParseCheckpoint(int Nodes, int Values, int Attributes, int Names);

    private ParseCheckpoint BeginSpeculativeParse()
    {
        _provisionalNames = [];
        return new(Count, _valueChars, _attributeCount, _nameChars);
    }

    // Only handles created since this checkpoint are unpublished and reusable.
    private void DiscardParse(ParseCheckpoint start)
    {
        while (Count > start.Nodes)
        {
            int id = --Count;
            _inlineWheel?.Remove(id);
            if (_attributeNamespaces.Count != 0 && At(id).Attributes is { } attributes)
                foreach (var attr in attributes) _attributeNamespaces.Remove((id,attr.Name));
            _templates?.Remove(id);
            _qualified.Remove(id);
            _documents.Remove(id);
            At(id) = default;
        }
        int pages = (Count + PageSize - 1) >> PageBits;
        if (_pages.Count > pages) _pages.RemoveRange(pages, _pages.Count - pages);
        _valueChars = start.Values;
        _attributeCount = start.Attributes;
        foreach (string name in _provisionalNames!) _names.Remove(name);
        _provisionalNames!.Clear();
        _nameChars = start.Names;
        if (_initialResources != null) TrimCandidates(_initialResources);
        TrimCandidates(_frameNodes);
        TrimCandidates(_svgAnimations);
        TrimCandidates(_svgUses);

        void TrimCandidates(List<int> candidates)
        {
            while (candidates.Count != 0 && candidates[^1] >= Count) candidates.RemoveAt(candidates.Count - 1);
        }
    }

    internal int ParseDetached(string input, string contentType, int maxBytes = 1_048_576)
    {
        if (input.Length > maxBytes || System.Text.Encoding.UTF8.GetByteCount(input) > maxBytes) return -1;
        var start = BeginSpeculativeParse();
        try
        {
            int root = NewDocument(contentType);
            ReadDetached(input, contentType, root, maxBytes);
            return root;
        }
        catch (Exception error) when (error is XmlException or InvalidOperationException or ArgumentException)
        {
            DiscardParse(start);
            if (error is not XmlException) return -1;
            try
            {
                int root = NewDocument(contentType);
                int parserError = QualifiedElement("http://www.mozilla.org/newlayout/xml/parsererror.xml","parsererror");
                AppendParsed(root,parserError);
                AppendParsed(parserError,CreateText("Invalid XML document"));
                return root;
            }
            catch (InvalidOperationException)
            {
                DiscardParse(start);
                return -1;
            }
        }
        finally { _provisionalNames = null; }
    }

    private void ReadDetached(string input, string contentType, int root, int maxBytes)
    {
        if (contentType == "text/html")
        {
            new HtmlParser(this, NormalizeInput(input), document:true, root:root).Read(false);
            return;
        }
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
            MaxCharactersInDocument = maxBytes, MaxCharactersFromEntities = 4096
        };
        using var reader = XmlReader.Create(new StringReader(input),settings);
        int parent = root;
        while (reader.Read())
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                    if (reader.AttributeCount > MaxAttributesPerElement || reader.AttributeCount > MaxAttributes - _attributeCount)
                        throw new InvalidOperationException("DOM attribute budget exceeded.");
                    int element = QualifiedElement(reader.NamespaceURI,reader.Name);
                    if (reader.MoveToFirstAttribute())
                    {
                        // Publish no attribute mutations, resource callbacks or
                        // disclosure events from a still speculative XML tree.
                        var attrs = At(element).Attributes = new Attr[reader.AttributeCount];
                        _attributeCount += attrs.Length;
                        int index = 0;
                        do
                        {
                            if (reader.Name.Length > MaxNameChars - _nameChars)
                                throw new InvalidOperationException("DOM name budget exceeded.");
                            _nameChars += reader.Name.Length;
                            ReserveValues(reader.Value.Length);
                            attrs[index++] = new(reader.Name, reader.Value);
                            if (reader.Name == "onwheel") TrackInlineWheel(element);
                            if (reader.NamespaceURI.Length != 0)
                                _attributeNamespaces.Add((element,reader.Name),reader.NamespaceURI);
                        } while (reader.MoveToNextAttribute());
                        reader.MoveToElement();
                    }
                    AppendParsed(parent, element);
                    if (!reader.IsEmptyElement) parent = element;
                    break;
                case XmlNodeType.EndElement:
                    parent = Parent(parent);
                    break;
                case XmlNodeType.Comment:
                    AppendParsed(parent,CreateComment(reader.Value));
                    break;
                case XmlNodeType.CDATA or XmlNodeType.Text or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace:
                    if (parent != root) AppendParsed(parent,CreateText(reader.Value));
                    break;
            }
        }
    }
}
