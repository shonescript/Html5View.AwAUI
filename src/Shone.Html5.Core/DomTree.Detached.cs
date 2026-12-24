using System.Xml;

namespace Shone.Html5;

internal sealed partial class DomTree
{
    // Secondary documents share the arena and quotas. They have no browsing
    // context and never enter the active ID, script or resource queues.
    private readonly Dictionary<int,string> _documents = [];
    private readonly Dictionary<int,int> _detachedOwners = [];
    private readonly Dictionary<int,(string Name,string Namespace)> _qualified = [];
    private readonly Dictionary<(int Id,string Name),string> _attributeNamespaces = [];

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
    internal void SetNamespace(int id, string name, string? ns)
    {
        if (string.IsNullOrEmpty(ns)) _attributeNamespaces.Remove((id,name));
        else if (Attribute(id,name) != null) _attributeNamespaces[(id,name)] = ns;
    }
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

    internal int ParseDetached(string input, string contentType)
    {
        if (input.Length > 1048576 || System.Text.Encoding.UTF8.GetByteCount(input) > 1048576) return -1;
        int checkpoint = Count, values = _valueChars, attrs = _attributeCount, names = _nameChars;
        _provisionalNames = [];
        try
        {
            int root = NewDocument(contentType);
            ReadDetached(input, contentType, root);
            return root;
        }
        catch (Exception error) when (error is XmlException or InvalidOperationException or ArgumentException)
        {
            // No node handles escape this inert parse. Return unpublished slots
            // and their metadata before publishing an error document.
            while (Count > checkpoint)
            {
                int id = --Count;
                if (At(id).Attributes is { } attributes)
                    foreach (var attr in attributes) _attributeNamespaces.Remove((id,attr.Name));
                _templates?.Remove(id);
                _qualified.Remove(id);
                _documents.Remove(id);
                At(id) = default;
            }
            int pages = (Count + PageSize - 1) >> PageBits;
            if (_pages.Count > pages) _pages.RemoveRange(pages, _pages.Count - pages);
            _valueChars = values;
            _attributeCount = attrs;
            foreach (string name in _provisionalNames) _names.Remove(name);
            _nameChars = names;
            if (error is not XmlException) return -1;
            int root = NewDocument(contentType);
            int parserError = QualifiedElement("http://www.mozilla.org/newlayout/xml/parsererror.xml","parsererror");
            AppendParsed(root,parserError);
            AppendParsed(parserError,CreateText("Invalid XML document"));
            return root;
        }
        finally { _provisionalNames = null; }
    }

    private void ReadDetached(string input, string contentType, int root)
    {
        if (contentType == "text/html")
        {
            new HtmlParser(this, NormalizeInput(input), document:true, root:root).Read(false);
            return;
        }
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
            MaxCharactersInDocument = 1048576, MaxCharactersFromEntities = 4096
        };
        using var reader = XmlReader.Create(new StringReader(input),settings);
        int parent = root;
        while (reader.Read())
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                    if (reader.AttributeCount > MaxAttributesPerElement)
                        throw new InvalidOperationException("DOM attribute budget exceeded.");
                    int element = QualifiedElement(reader.NamespaceURI,reader.Name);
                    if (reader.MoveToFirstAttribute())
                    {
                        do
                        {
                            SetAttribute(element,reader.Name,reader.Value);
                            SetNamespace(element,reader.Name,reader.NamespaceURI);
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
