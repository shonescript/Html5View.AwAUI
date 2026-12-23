using AwAUI;
using AwAUI.Graphics;
using AwAUI.Text;

namespace Shone.Html5;

public sealed record HtmlFrameRequest(Uri Address);

public sealed partial class HtmlDocument
{
    private PageChannels? _channels;
    private PageChannels Channels => _channels ??= new(_dom,Request,id=>_layout?.ChangedPixels(id));
    private TextEngine? _embeddedText;
    private bool _embeddedDirty = true;
    private int _depth;
    private sealed class FrameBudget { internal int Count; }
    private FrameBudget? _budget;
    private sealed class Frame(string? source,string? inline)
    {
        internal readonly string? Source=source, Inline=inline;
        internal HtmlFrameRequest? Request;
        internal HtmlDocument? Child;
        internal bool Invalid, Notified;
    }
    private readonly Dictionary<int,Frame> _children=[];
    public event Action<HtmlFrameRequest>? FrameRequested;

    /// <summary>Explicit per-document permission. Return null to deny individual addresses.</summary>
    public void SetSocketHandler(Func<HtmlSocketSession,IHtmlSocketTransport?> handler)
    {
        Check();
        if(Initialized)throw new InvalidOperationException("Configure sockets before layout.");
        Channels.Socket=handler??throw new ArgumentNullException(nameof(handler));
    }
    /// <summary>Host approval and platform playback for each source. Never inherited by child documents.</summary>
    public void SetMediaHandler(Func<HtmlMediaSession,IHtmlMediaPlayer?> handler)
    {
        Check();
        if(Initialized)throw new InvalidOperationException("Configure playback before layout.");
        Channels.Media=handler??throw new ArgumentNullException(nameof(handler));
    }

    /// <summary>Borrow the current child until its source changes or its parent detaches.</summary>
    public HtmlDocument? FrameDocument(string elementId)
    {
        Check();
        return _children.GetValueOrDefault(Find(elementId))?.Child;
    }
    public bool CompleteFrame(HtmlFrameRequest token,string html)
    {
        if(_disposed)return false;
        Check();
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(html);
        foreach(var (id,frame) in _children)
        {
            if(!ReferenceEquals(token,frame.Request)||!CurrentFrame(id,frame))continue;
            frame.Request=null;
            if(html.Length>262144)return false;
            frame.Child=ChildDocument(html,id);
            Tree.ChangedPixels(id);
            Request();
            return true;
        }
        return false;
    }

    private HtmlDocument ChildDocument(string html,int id)
    {
        var child=Parse(html);
        child._depth=_depth+1;
        child._budget=_budget;
        child.Attach(()=>{ Tree.ChangedPixels(id); Request(); });
        return child;
    }
    private bool CurrentFrame(int id,Frame frame) => !frame.Invalid&&_dom.ComposedConnected(id)&&
        _dom.Attribute(id,"srcdoc")==frame.Inline&&_dom.Attribute(id,"src")==frame.Source;
    private void RemoveFrame(int id,Frame frame)
    {
        _script?.FrameEvent(id,null);
        _children.Remove(id);
        _budget!.Count--;
        frame.Child?.Dispose();
    }
    private void InvalidateFrames(int id,string? name)
    {
        if(!_dom.HasFrames)return;
        _embeddedDirty=true;
        foreach(var (node,frame) in _children)
        {
            if(name!=null && id!=node)continue;
            if(CurrentFrame(node,frame))continue;
            frame.Invalid=true;
            frame.Request=null;
            _script?.FrameEvent(node,null);
        }
    }
    private bool ChildrenNeedFrame()
    {
        foreach(var entry in _children.Values)
            if(!entry.Invalid && entry.Child is {Initialized:true,NeedsFrame:true})return true;
        return false;
    }
    private void UpdateEmbedded(TextEngine text)
    {
        _embeddedText=text;
        if(_depth>=4||!_dom.HasFrames)return;
        if(_embeddedDirty)
        {
            _embeddedDirty=false;
            foreach(var (id,frame) in _children)
                if(!CurrentFrame(id,frame)) { RemoveFrame(id,frame);Tree.ChangedPixels(id); }
            _budget??=new();
            for(int id=1;id<_dom.Count&&_budget.Count<16;id++)
            {
                if(_dom.Tag(id)!="iframe"||_dom.IsSvg(id)||!_dom.ComposedConnected(id)||_children.ContainsKey(id))continue;
                var frame=new Frame(_dom.Attribute(id,"src"),_dom.Attribute(id,"srcdoc"));
                _children.Add(id,frame);
                _budget.Count++;
                if(frame.Inline!=null||string.IsNullOrEmpty(frame.Source)||frame.Source=="about:blank")
                {
                    if(frame.Inline is not {Length:>262144})frame.Child=ChildDocument(frame.Inline??"",id);
                }
                else if(FrameRequested!=null && frame.Source.Length<=8192 && !frame.Source.Any(char.IsControl) &&
                    Uri.TryCreate(frame.Source,UriKind.Absolute,out var address)&&address.Scheme is "http" or "https"&&
                    address.UserInfo.Length==0&&address.Host.Length>0)
                    FrameRequested(frame.Request=new(address));
                if(frame.Child==null&&frame.Request==null)_script?.FrameEvent(id,false);
            }
        }
        foreach(var (id,frame) in _children)
        {
            if(frame.Invalid||frame.Child is not {} child)continue;
            var rect=Tree.Geometry(id);
            if(rect.IsEmpty)continue;
            child.Layout(text,rect.Size,Tree.Dpr);
            if(!frame.Notified)
            {
                frame.Notified=true;
                _script?.FrameEvent(id,true);
            }
            if(child.NeedsFrame)
            {
                child.AdvanceFrame(PageTime);
                child.ConsumeDamage();
                Tree.ChangedPixels(id);
            }
        }
    }

    private void PaintEmbedded(int id,DrawingContext dc,Rect bounds)
    {
        if(bounds.IsEmpty)return;
        if(_dom.Tag(id)=="video")
        {
            if(_channels?.Video(id) is {} image)dc.DrawImage(image,bounds);
            return;
        }
        if(_children.GetValueOrDefault(id) is not {Invalid:false,Child:{Initialized:true} child})return;
        dc.Save();
        try
        {
            dc.ClipRect(bounds);
            dc.Translate(bounds.X,bounds.Y);
            child.Paint(dc,new Rect(0,0,bounds.Width,bounds.Height));
        }
        finally { dc.Restore(); }
    }
    private void ReleaseEmbedded()
    {
        foreach(var (id,frame) in _children)RemoveFrame(id,frame);
        _embeddedDirty=true;
        _channels?.Dispose();
        if(_disposed){_channels=null;FrameRequested=null;_embeddedText=null;}
    }
}
