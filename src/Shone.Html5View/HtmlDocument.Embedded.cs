using AwAUI;
using AwAUI.Graphics;
using AwAUI.Text;

namespace Shone.Html5;

public sealed record HtmlFrameRequest(Uri Address)
{
    /// <summary>Cancelled when this frame is superseded or detached. Complete on the document owner thread.</summary>
    public CancellationToken Cancellation { get; internal init; }
}

public sealed partial class HtmlDocument
{
    private PageChannels? _channels;
    private PageChannels Channels => _channels ??= new(_dom,Request,id=>_layout?.ChangedPixels(id))
    {
        VideoSizeChanged=(id,size)=>_layout?.VideoSize(id,size)
    };
    private TextEngine? _embeddedText;
    private bool _embeddedDirty = true;
    private readonly HashSet<int> _lazyFrames = [];
    private long _frameVisibility = -1;
    private bool _sandboxForms;
    private bool _opaqueFrameOrigin;
    private string _ancestorOrigins = "";
    private int _depth;
    private readonly int _frameRoot;
    private readonly HtmlDocument? _frameParent;
    private bool _allowExternalFrames = true;
    private HtmlDocument(HtmlDocument parent, int root)
    {
        _dom = parent._dom;
        _frameParent = parent;
        _frameRoot = root;
    }

    // Same-origin blank frames use the document that the script sees. Its
    // nodes are in the parent's arena, with an independent viewport and CSS.
    private LayoutTree? BlankLayout(int root)
    {
        if (_pictureDocument?._frameRoot == root) return _pictureDocument._layout;
        int id = _dom.FrameForDocument(root);
        if (id < 0 || _embeddedText == null || _disposed) return null;
        if (!_children.TryGetValue(id,out var frame) || !CurrentFrame(id,frame))
        {
            if (frame != null) RemoveFrame(id,frame);
            _budget ??= new();
            if (_budget.Count >= 16) return null;
            frame = new(_dom.Attribute(id,"src"), null);
            _children.Add(id,frame);
            _budget.Count++;
            frame.Child = ChildDocument("",id);
        }
        var rect = Tree.FrameContentBounds(id);
        if (rect.IsEmpty || frame.Child is not { } child || child._frameRoot != root) return null;
        child.Layout(_embeddedText,rect.Size,Tree.Dpr);
        return child.Tree;
    }

    private void ChildScrolled(int id)
    {
        if (_dom.FrameForDocument(_frameRoot) < 0) return;
        _frameParent?._script?.QueueScroll(id == 0 ? _frameRoot : id);
        Request();
    }

    private void ChildSheetChanged(int root)
    {
        if (root <= 0 || _dom.Tag(root) != "#document") return;
        ChildChanged(root, DomChange.Children, null);
        Request();
    }

    private void ChildChanged(int id,DomChange kind,string? name)
    {
        if ((_children.Count == 0 && _pictureDocument == null) || _dom.Connected(id)) return;
        int root = _dom.Tag(id) == "#document" ? id : _dom.DocumentOwner(id);
        if (_pictureDocument?._frameRoot == root)
        {
            _pictureDocument._layout?.FrameChanged(id, kind, name);
            _pictureDocument.Request();
            return;
        }
        if (_children.GetValueOrDefault(_dom.FrameForDocument(root)) is { Invalid:false, Child:{ } child } &&
            child._frameRoot == root)
        {
            child._layout?.FrameChanged(id,kind,name);
            child.Request();
        }
    }
    private sealed class FrameBudget { internal int Count; }
    private FrameBudget? _budget;
    private sealed class Frame(string? source,string? inline)
    {
        internal readonly string? Source=source, Inline=inline;
        internal HtmlFrameRequest? Request;
        private CancellationTokenSource? _pending;
        internal HtmlDocument? Child;
        internal bool Invalid, Notified;

        internal HtmlFrameRequest Begin(Uri address)
        {
            _pending=new();
            return Request=new(address){Cancellation=_pending.Token};
        }

        internal void End(bool cancel)
        {
            Request=null;
            if (_pending is not { } pending) return;
            _pending=null;
            if (cancel) _=CancelAsync(pending);
            else pending.Dispose();
        }

        private static async Task CancelAsync(CancellationTokenSource pending)
        {
            try { await pending.CancelAsync().ConfigureAwait(false); }
            catch (AggregateException) { /* A retired frame cannot be resumed by a provider. */ }
            finally { pending.Dispose(); }
        }
    }
    private readonly Dictionary<int,Frame> _children=[];
    public event Action<HtmlFrameRequest>? FrameRequested;

    /// <summary>Restricts external iframe navigation. Inline, srcdoc and about:blank frames
    /// remain available. Trusted pages permit host-backed frames by default.</summary>
    public void DisableExternalFrames()
    {
        Check();
        if (Initialized) throw new InvalidOperationException("Configure frame permissions before first layout.");
        _allowExternalFrames = false;
    }

    /// <summary>Restores the trusted-network default for external iframe navigation.</summary>
    public void EnableExternalFrames()
    {
        Check();
        if (Initialized) throw new InvalidOperationException("Configure frame permissions before first layout.");
        _allowExternalFrames = true;
    }

    /// <summary>Explicit per-document permission. Return null to deny individual addresses.</summary>
    public void SetSocketHandler(Func<HtmlSocketSession,IHtmlSocketTransport?> handler)
    {
        Check();
        if(Initialized)throw new InvalidOperationException("Configure sockets before layout.");
        Channels.Socket=handler??throw new ArgumentNullException(nameof(handler));
    }
    /// <summary>Host approval and platform playback for each untrusted source. Return null for
    /// unapproved assets. The host enforces authorization, response and container limits, and
    /// cancellation of pending work on disposal. Never inherited by child documents.</summary>
    public void SetMediaHandler(Func<HtmlMediaSession,IHtmlMediaPlayer?> handler) => SetMediaHandler(handler, null);

    /// <summary>Optionally limit type negotiation to formats understood by the configured player.</summary>
    public void SetMediaHandler(Func<HtmlMediaSession,IHtmlMediaPlayer?> handler, Func<string,bool>? acceptsType)
    {
        Check();
        if(Initialized)throw new InvalidOperationException("Configure playback before layout.");
        Channels.Media=handler??throw new ArgumentNullException(nameof(handler));
        Channels.AcceptsType=acceptsType;
    }

    /// <summary>Borrow the current child until its source changes or its parent detaches.</summary>
    public HtmlDocument? FrameDocument(string elementId)
    {
        Check();
        return _children.GetValueOrDefault(Find(elementId)) is { Invalid:false } frame ? frame.Child : null;
    }
    public bool CompleteFrame(HtmlFrameRequest token,string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        return SettleFrame(token,html,false,null);
    }

    /// <summary>Queues host-approved HTML as a trusted child document so its scripts and
    /// subresources continue under the parent's trusted-network permissions. The optional
    /// configure callback runs on the owner thread before the child's first layout so the
    /// host can attach its transport policy. Only the host may opt a frame into trust.</summary>
    public bool CompleteTrustedFrame(HtmlFrameRequest token, string html, Action<HtmlDocument>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(html);
        return SettleFrame(token, html, true, configure);
    }

    /// <summary>Reject a pending frame on the owner thread and queue its error event.</summary>
    public bool FailFrame(HtmlFrameRequest token) => SettleFrame(token,null,false,null);

    private bool SettleFrame(HtmlFrameRequest token,string? html,bool trusted,Action<HtmlDocument>? configure)
    {
        if(_disposed)return false;
        Check();
        ArgumentNullException.ThrowIfNull(token);
        foreach(var (id,frame) in _children)
        {
            if(!ReferenceEquals(token,frame.Request)||!CurrentFrame(id,frame))continue;
            frame.End(cancel:false);
            if(html is {Length:<=262144})
            {
                try
                {
                    frame.Child=ChildDocument(html,id,trusted&&_trusted);
                    frame.Child.Address=token.Address;
                    configure?.Invoke(frame.Child);
                    ApplyFrameRestrictions(frame.Child, id);
                }
                catch(InvalidOperationException)
                {
                    frame.Child?.Dispose();
                    frame.Child=null;
                }
                catch(Exception error) when(error is not OutOfMemoryException && error is not OperationCanceledException)
                {
                    // A host configuration callback cannot leave a half-configured child attached.
                    frame.Child?.Dispose();
                    frame.Child=null;
                }
            }
            if(frame.Child==null)_script?.FrameEvent(id,false);
            Tree.ChangedPixels(id);
            Request();
            return html==null||frame.Child!=null;
        }
        return false;
    }

    private HtmlDocument ChildDocument(string html,int id,bool trusted=false)
    {
        var child = _trusted && _dom.IsBlankFrame(id) && _dom.FrameRoot(id) is > 0 and var root
            ? new HtmlDocument(this,root) : trusted && _trusted ? new HtmlDocument(html,true,_inlineModules) : ParseUntrusted(html);
        if(trusted && _trusted && child._frameParent == null && child._frameRoot == 0)
        {
            // A host-approved trusted child cannot be more permissive than its parent.
            child._scriptsDisabled=_scriptsDisabled;
            child._allowNavigation=_allowNavigation;
            child._allowStyleResources=_allowStyleResources;
            child._allowCrossOriginRequests=_allowCrossOriginRequests;
            child._allowExternalFrames=_allowExternalFrames;
        }
        child._depth=_depth+1;
        // Snapshot origins, nearest first. Referrers can be omitted or contain
        // a path and must not be used to construct this list.
        var origin = _opaqueFrameOrigin ? "null" : _address?.GetLeftPart(UriPartial.Authority) ?? "null";
        child._ancestorOrigins = _ancestorOrigins.Length == 0 ? origin : origin + "\n" + _ancestorOrigins;
        child._budget=_budget;
        child._isOnline=_isOnline;
        child.ScriptError += (source, error) =>
        {
            if (_children.TryGetValue(id, out var current) && !current.Invalid && current.Child == child)
                ReportScriptError($"iframe {child._address?.AbsolutePath ?? "about:blank"} · {source}", error);
        };
        ApplyFrameRestrictions(child, id);
        child.Attach(
            () => { Tree.ChangedPixels(id); Request(); },
            due => _taskNotify?.Invoke(EarliestTask(_script?.NextTaskDue, child, due)),
            _clock);
        return child;
    }

    private void ApplyFrameRestrictions(HtmlDocument child, int id)
    {
        child._sandboxForms |= _sandboxForms;
        if (_dom.Attribute(id, "sandbox") is not { } sandbox) return;
        var tokens = sandbox.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        bool Allows(string name) => tokens.Contains(name, StringComparer.OrdinalIgnoreCase);
        child._scriptsDisabled |= !Allows("allow-scripts");
        child._sandboxForms |= !Allows("allow-forms");
        if (!Allows("allow-same-origin"))
        {
            child._opaqueFrameOrigin = true;
            child._cookiesEnabled = false;
            child._allowCrossOriginRequests = false;
        }
        if (!Allows("allow-top-navigation") && !Allows("allow-top-navigation-by-user-activation"))
            child._allowNavigation = false;
    }

    private bool NearFrame(int id)
    {
        var rect = Tree.Geometry(id);
        var viewport = Tree.Viewport;
        return !rect.IsEmpty && rect.Intersects(new Rect(-viewport.Width, -viewport.Height,
            viewport.Width * 3, viewport.Height * 3));
    }
    private bool CurrentFrame(int id,Frame frame) => !frame.Invalid&&_dom.ComposedConnected(id)&&
        _dom.Attribute(id,"srcdoc")==frame.Inline&&_dom.Attribute(id,"src")==frame.Source;
    private void RemoveFrame(int id,Frame frame)
    {
        frame.End(cancel:true);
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
            if(name!="sandbox" && CurrentFrame(node,frame))continue;
            frame.Invalid=true;
            frame.End(cancel:true);
            _script?.FrameEvent(node,null);
        }
    }
    private bool ChildrenNeedFrame()
    {
        foreach(var entry in _children.Values)
            if (!entry.Invalid && entry.Child is { } child &&
                (!child.Initialized || child.NeedsFrame || child.TaskDueAt(PageTime))) return true;
        return false;
    }
    private void UpdateEmbedded(TextEngine text)
    {
        _embeddedText=text;
        _channels?.UpdatePresentation(Tree);
        if(_depth>=4||!_dom.HasFrames)return;
        if (!_embeddedDirty && _lazyFrames.Count > 0 && (_budget?.Count ?? 0) < 16 &&
            _frameVisibility != Tree.VisibilityRevision)
        {
            _frameVisibility = Tree.VisibilityRevision;
            foreach (int pending in _lazyFrames)
                if (NearFrame(pending)) { _embeddedDirty = true; break; }
        }
        if(_embeddedDirty)
        {
            _embeddedDirty=false;
            _frameVisibility = Tree.VisibilityRevision;
            _lazyFrames.Clear();
            foreach(var (id,frame) in _children)
                if(!CurrentFrame(id,frame)) { RemoveFrame(id,frame);Tree.ChangedPixels(id); }
            _budget??=new();
            var candidates = _dom.FrameNodes;
            for (int i = 0; i < candidates.Count && _budget.Count < 16; i++)
            {
                int id = candidates[i];
                if(_dom.IsSvg(id)||!_dom.ComposedConnected(id)||_children.ContainsKey(id))continue;
                if (_trusted && !_scriptsDisabled && _lazyFrames.Count < 256 &&
                    string.Equals(_dom.Attribute(id,"loading"), "lazy", StringComparison.OrdinalIgnoreCase) &&
                    !_dom.IsBlankFrame(id) && !NearFrame(id))
                {
                    _lazyFrames.Add(id);
                    continue;
                }
                var frame=new Frame(_dom.Attribute(id,"src"),_dom.Attribute(id,"srcdoc"));
                _children.Add(id,frame);
                _budget.Count++;
                if(frame.Inline!=null||string.IsNullOrWhiteSpace(frame.Source)||string.Equals(frame.Source.Trim(),"about:blank",StringComparison.OrdinalIgnoreCase))
                {
                    if(frame.Inline is not {Length:>262144})
                    {
                        try{frame.Child=ChildDocument(frame.Inline??"",id);}
                        catch(InvalidOperationException){ /* Invalid child markup must not retire its parent. */ }
                    }
                }
                else if(_allowExternalFrames && FrameRequested!=null && frame.Source.Length<=8192 && !frame.Source.Any(char.IsControl) &&
                    TryLinkAddress(frame.Source,out var address))
                {
                    _script?.FrameLoading(id);
                    var request=frame.Begin(address);
                    try{FrameRequested(request);}
                    catch(Exception error) when(error is not OutOfMemoryException)
                    {
                        if(ReferenceEquals(frame.Request,request))FailFrame(request);
                    }
                    if(frame.Invalid)continue;
                }
                if(frame.Child==null&&frame.Request==null)_script?.FrameEvent(id,false);
            }
        }
        if (_budget?.Count >= 16) _frameVisibility = -1; // Retry when another frame releases a slot.
        foreach(var (id,frame) in _children)
        {
            if(frame.Invalid||frame.Child is not {} child)continue;
            var rect=Tree.FrameContentBounds(id);
            child.SetMediaPreferences(_reducedMotion, _darkScheme, _forcedColors);
            // Even a display:none frame can have a parser and pending downloads.
            // Use a minimal viewport until a real content box becomes available.
            var viewport = rect.IsEmpty ? new Size(1,1) : rect.Size;
            if (child.Initialized) child.PrepareFrame(text,viewport,Tree.Dpr);
            else child.Layout(text,viewport,Tree.Dpr);
            if(child.NeedsFrame || child.TaskDueAt(PageTime))
            {
                child.AdvanceFrame(PageTime);
                var damage = child.ConsumeDamage();
                if (!rect.IsEmpty && !damage.IsEmpty) Tree.ChangedPixels(id);
            }
            if(!frame.Notified && (child.WindowLoaded || child._script == null && child._dom.ParserComplete))
            {
                frame.Notified=true;
                _script?.FrameEvent(id,true);
            }
        }
    }

    private void PaintEmbedded(int id,DrawingContext dc,Rect bounds)
    {
        if(bounds.IsEmpty)return;
        if(_dom.Tag(id) is "video" or "audio")
        {
            if (_dom.Tag(id)=="video") Tree.PaintVideo(id,dc,bounds,Tree.CapturingView ? null : _channels?.PresentVideo(id));
            if (_dom.Attribute(id,"controls")!=null) PaintMediaControls(id,dc,bounds);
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

    private void PaintMediaControls(int id, DrawingContext dc, Rect bounds)
    {
        var state = _channels?.ControlState(id) ?? default;
        var bar = new Rect(bounds.Left, Math.Max(bounds.Top,bounds.Bottom-32), bounds.Width, Math.Min(32,bounds.Height));
        float x = bounds.Left + 16, y = bar.Top + bar.Height / 2;
        dc.Save();
        try
        {
            dc.ClipRect(bar);
            dc.FillRect(bar, Color.FromRgb(36,39,44));
            void Mark(float left,float top,float width,float height) =>
                dc.FillRect(new Rect(left,top,width,height),Color.White);
            if (state.Playing)
            {
                Mark(x-5,y-7,4,14);
                Mark(x+1,y-7,4,14);
            }
            else for (int i=0;i<11;i++) Mark(x-4+i,y-6+i*.5f,1,12-i);
            if (bounds.Width < 96) return;
            float start = bar.Left+32, width = bar.Width-64;
            dc.FillRect(new Rect(start,y-2,width,4),Color.FromRgb(85,92,102));
            if (state.Buffered>0) dc.FillRect(new Rect(start,y-2,width*state.Buffered,4),Color.FromRgb(146,153,163));
            if (state.Position>0) dc.FillRect(new Rect(start,y-2,width*state.Position,4),Color.FromRgb(92,185,243));
            Mark(start+width*state.Position-2,y-5,4,10);
            x = bar.Right-16;
            Mark(x-7,y-3,4,6);
            for (int i=0;i<5;i++) Mark(x-3+i,y-3-i,1,6+2*i);
            if (state.Muted)
            {
                dc.DrawLine(new Point(x+4,y-3),new Point(x+10,y+3),Color.White,new Stroke(1.5f));
                dc.DrawLine(new Point(x+4,y+3),new Point(x+10,y-3),Color.White,new Stroke(1.5f));
            }
            else { Mark(x+4,y-3,1.5f,6); Mark(x+8,y-5,1.5f,10); }
        }
        finally { dc.Restore(); }
    }
    private void ReleaseEmbedded()
    {
        _lazyFrames.Clear();
        foreach(var (id,frame) in _children)RemoveFrame(id,frame);
        if (_frameRoot == 0) _dom.RetireAllFrames();
        _embeddedDirty=true;
        if(_disposed)_channels?.Dispose();
        else _channels?.Suspend();
        if(_disposed){_channels=null;FrameRequested=null;_embeddedText=null;}
    }
}
