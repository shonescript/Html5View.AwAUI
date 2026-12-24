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
        while (Parent(id) >= 0) id = Parent(id);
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
        input = NormalizeInput(input);
        if (input.Length > 1048576) throw new ArgumentException("Document input limit exceeded.");
        if (contentType == "text/html")
        {
            int html = NewDocument(contentType);
            new HtmlParser(this, input, document:true, root:html).Read(false);
            return html;
        }
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
            MaxCharactersInDocument = 1048576, MaxCharactersFromEntities = 4096
        };
        int root = NewDocument(contentType);
        try
        {
            // Validate before allocating nodes in the shared, append-only arena.
            using (var validation = XmlReader.Create(new StringReader(input), settings))
            {
                while (validation.Read())
                    if (validation.Depth >= MaxDepth && validation.NodeType is not XmlNodeType.EndElement)
                        throw new XmlException("Document nesting limit exceeded.");
            }
        }
        catch (XmlException)
        {
            int error = QualifiedElement("http://www.mozilla.org/newlayout/xml/parsererror.xml","parsererror");
            AppendParsed(root,error);
            AppendParsed(error,CreateText("Invalid XML document"));
            return root;
        }
        using var reader = XmlReader.Create(new StringReader(input),settings);
        int parent = root;
        while (reader.Read())
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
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
        return root;
    }
}
