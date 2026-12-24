namespace Shone.Html5;

internal sealed partial class DomTree
{
    private readonly Dictionary<int,int> _blankDocuments = [];
    private readonly Dictionary<int,int> _frameOwners = [];
    private readonly Dictionary<int,int> _frameGenerations = [];
    private int _nextFrameGeneration;

    internal bool IsBlankFrame(int id) => Tag(id) == "iframe" && !IsSvg(id) && Connected(id) &&
        Attribute(id,"sandbox") == null && Attribute(id,"srcdoc") == null &&
        (string.IsNullOrWhiteSpace(Attribute(id,"src")) ||
         string.Equals(Attribute(id,"src")?.Trim(),"about:blank",StringComparison.OrdinalIgnoreCase));

    internal int FrameGeneration(int id)
    {
        if (Tag(id) != "iframe" || !Connected(id) || IsSvg(id)) return 0;
        if (!_frameGenerations.TryGetValue(id,out int generation))
            _frameGenerations[id] = generation = checked(++_nextFrameGeneration);
        return generation;
    }

    internal int FrameRoot(int id)
    {
        if (!IsBlankFrame(id)) return -1;
        if (_blankDocuments.TryGetValue(id,out int root)) return root;
        if (_blankDocuments.Count >= 16) return -1;
        root = ParseDetached("", "text/html");
        if (root < 0) return -1;
        _blankDocuments.Add(id,root);
        _frameOwners.Add(root,id);
        return root;
    }

    internal int FrameForDocument(int root) => _frameOwners.GetValueOrDefault(root,-1);

    internal void RetireFrame(int id)
    {
        _frameGenerations.Remove(id);
        if (_blankDocuments.Remove(id,out int root)) _frameOwners.Remove(root);
    }

    internal void RetireAllFrames()
    {
        _frameGenerations.Clear();
        _frameOwners.Clear();
        _blankDocuments.Clear();
    }

    internal void ResetHtmlDocument(int root)
    {
        if (!_documents.TryGetValue(root,out string? type) || type != "text/html")
            throw new InvalidOperationException("Expected an inert HTML document.");
        int fragment = CreateFragment();
        new HtmlParser(this, "", document:true, root:fragment).Read(false);
        ValidateTransfer(root,fragment);
        Transfer(root,fragment,true,-1);
    }
}
