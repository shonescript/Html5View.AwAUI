using AwAUI;
using AwAUI.Graphics;

namespace Shone.Html5;

/// <summary>Host transport. Implementations must enqueue work without blocking the page thread.</summary>
public interface IHtmlSocketTransport : IDisposable
{
    void Send(string text);
    void Close(int code, string reason);
}

/// <summary>Host playback adapter. Decoding, audio output and policy belong to the host.</summary>
public interface IHtmlMediaPlayer : IDisposable
{
    void Play();
    void Pause();
    void Seek(double seconds);
    void SetVolume(double volume, bool muted) { }
    void SetPlaybackRate(double rate) { }
    void SetLooping(bool loop) { }
    /// <summary>Owner-thread bounds in CSS pixels. Empty visibleBounds hides a native overlay.</summary>
    void SetPresentation(Rect bounds, Rect visibleBounds, bool controls) { }
}

/// <summary>An optional native video window. Closing the window returns the video to its original owner.</summary>
public interface IHtmlPictureInPicturePlayer
{
    Size? OpenPictureInPicture(Action closed);
    void ClosePictureInPicture();
}

/// <summary>Report transport events on the owning page thread. False means stale or backpressured.</summary>
public sealed class HtmlSocketSession
{
    private Func<string,string,double,bool> _publish;
    internal void Retire() => _publish = static (_,_,_) => false;
    internal HtmlSocketSession(Uri address, Func<string,string,double,bool> publish) => (Address,_publish)=(address,publish);
    public Uri Address { get; }
    public bool Open() => _publish("open","",0);
    public bool Message(string text) => text.Length<=65536 && _publish("message",text,0);
    public bool Closed(int code=1000,string reason="") => reason.Length<=123 && _publish("close",reason,code);
    public bool Fail() => _publish("error","",0);
}

/// <summary>Reports from a host player. Frames remain host-owned through presentation.</summary>
public sealed class HtmlMediaSession
{
    private Func<string,double,Bitmap?,PixelSize,bool> _publish;
    internal void Retire() => _publish = static (_,_,_,_) => false;
    internal HtmlMediaSession(string source,bool video,Func<string,double,Bitmap?,PixelSize,bool> publish)
        => (Source,IsVideo,_publish)=(source,video,publish);
    /// <summary>Untrusted selector. Resolve only through the host's approved assets.
    /// This value never authorizes local files, redirects or secondary network requests.</summary>
    public string Source { get; }
    public bool IsVideo { get; }
    public bool Metadata(double duration) => Metadata(duration,0,0);
    public bool Metadata(double duration,int width,int height) =>
        double.IsFinite(duration) && duration>=0 &&
        (width==0 && height==0 || IsVideo && width is >0 and <=16384 && height is >0 and <=16384) &&
        _publish("loadedmetadata",duration,null,new(width,height));
    public bool Playing() => _publish("playing",0,null,default);
    public bool Paused() => _publish("pause",0,null,default);
    public bool Ready() => _publish("ready",0,null,default);
    public bool Progress(double fraction) => fraction is >=0 and <=1 && _publish("progress",fraction,null,default);
    public bool Buffering(bool active,double fraction) => fraction is >=0 and <=1 &&
        _publish(active?"waiting":"ready",fraction,null,default);
    /// <summary>A changed media clock sampled while a native video surface is visible.
    /// No decoded bitmap or hardware frame count is implied.</summary>
    public bool VideoPosition(double seconds,int width,int height) => IsVideo &&
        double.IsFinite(seconds) && seconds>=0 && width is >0 and <=16384 && height is >0 and <=16384 &&
        _publish("nativeposition",seconds,null,new(width,height));
    public bool Position(double seconds,Bitmap? frame=null) =>
        double.IsFinite(seconds) && seconds>=0 && (frame==null || IsVideo && !frame.IsDisposed &&
        frame.Width is >0 and <=16384 && frame.Height is >0 and <=16384 && (long)frame.Width*frame.Height<=8_388_608) &&
        _publish("timeupdate",seconds,frame,frame?.Size??default);
    public bool Ended() => _publish("ended",0,null,default);
    public bool Fail() => _publish("error",0,null,default);
}

internal sealed class PageChannels(DomTree dom,Action request,Action<int> damage) : IDisposable
{
    internal Action<int,Size>? VideoSizeChanged;
    internal Func<HtmlSocketSession,IHtmlSocketTransport?>? Socket;
    internal Func<HtmlMediaSession,IHtmlMediaPlayer?>? Media;
    internal Func<string,bool>? AcceptsType;
    internal bool AllowPictureInPicture;
    internal Size? PictureInPicture(int id,bool open)
    {
        if (!AllowPictureInPicture || !_channels.TryGetValue(id,out var channel) || channel.Invalid || channel.Ended ||
            dom.Tag(channel.Node)!="video" || channel.Adapter is not IHtmlPictureInPicturePlayer player) return null;
        if (!open) { player.ClosePictureInPicture(); return null; }
        return player.OpenPictureInPicture(() => Publish(channel,"leavepictureinpicture","",0));
    }
    private sealed class Channel(int id,int node)
    {
        internal readonly int Id=id, Node=node;
        internal IDisposable? Adapter;
        internal Action? Disconnect;
        internal bool Open, Closing, Ended, Invalid, WasConnected, NewFrame;
        internal int Sent;
        internal Bitmap? Frame;
        internal long FrameVersion;
        internal int Presented;
        internal int CallbackThrough;
        internal double MediaTime, Duration, Buffered;
        internal bool Playing, Muted;
        internal PixelSize Size;
        internal (Rect Bounds,Rect Visible,bool Controls)? Presentation;
    }
    private readonly int _owner=Environment.CurrentManagedThreadId;
    private readonly Dictionary<int,Channel> _channels=[];
    private readonly Queue<(Channel State,string Event,string Data,double Value,PixelSize Size)> _events=[];
    private int _serial;
    internal bool Pending => _events.Count!=0;
    internal bool IsActive(int id) => _channels.TryGetValue(id,out var channel) && !channel.Invalid && !channel.Ended;

    internal (bool Playing, bool Muted, float Position, float Buffered) ControlState(int node)
    {
        foreach (var c in _channels.Values)
            if (c.Node == node && !c.Invalid && !c.Ended)
                return (c.Playing, c.Muted, c.Duration > 0 ? (float)Math.Clamp(c.MediaTime / c.Duration, 0, 1) : 0, (float)c.Buffered);
        return default;
    }

    // Platform calls may cause source changes. Snapshot the bounded set without a heap allocation.
    private int Snapshot(Span<int> ids)
    {
        int count=0;
        foreach (int id in _channels.Keys) ids[count++]=id;
        return count;
    }

    internal void UpdatePresentation(LayoutTree layout)
    {
        if (_channels.Count==0) return;
        Span<int> ids=stackalloc int[16];
        foreach (int id in ids[..Snapshot(ids)])
        {
            if (!_channels.TryGetValue(id,out var channel)) continue;
            if (channel.Invalid || channel.Ended || channel.Adapter is not IHtmlMediaPlayer player) continue;
            Rect bounds=default,visible=default;
            bool controls=dom.Attribute(channel.Node,"controls")!=null;
            if (dom.ComposedConnected(channel.Node))
                layout.MediaBounds(channel.Node,out bounds,out visible);
            if (channel.Presentation==(bounds,visible,controls)) continue;
            channel.Presentation=(bounds,visible,controls);
            try { player.SetPresentation(bounds,visible,controls); }
            catch(Exception) { Publish(channel,"error","",0); }
        }
    }
    internal Bitmap? PresentVideo(int node)
    {
        foreach (var c in _channels.Values)
        {
            if (c.Node!=node || c.Ended || c.Frame is not {IsDisposed:false} frame) continue;
            if (c.NewFrame)
            {
                c.NewFrame=false;
                Presented(c, frame.Size);
            }
            return frame;
        }
        return null;
    }

    private void Presented(Channel channel, PixelSize size)
    {
        channel.Presented++;
        if (channel.CallbackThrough<=0 || _events.Count>=112) return;
        _events.Enqueue((channel,"videoframe",FormattableString.Invariant($"{channel.Presented},{channel.CallbackThrough}"),channel.MediaTime,size));
        channel.CallbackThrough=0;
        request();
    }

    private bool Publish(Channel channel,string type,string data,double value,Bitmap? frame=null,PixelSize size=default)
    {
        if (Environment.CurrentManagedThreadId!=_owner) throw new InvalidOperationException("Expected page thread.");
        if (!_channels.ContainsKey(channel.Id)||channel.Ended||channel.Invalid && type!="error") return false;
        // A replaced source can leave stale terminal events in a full queue. Reclaim
        // them before using one of the sixteen slots reserved for live channels.
        if (_events.Count>=112)
            for (int i=_events.Count;i>0;i--)
            {
                var item=_events.Dequeue();
                if (_channels.ContainsKey(item.State.Id)) _events.Enqueue(item);
            }
        if (_events.Count>=128 ||
            _events.Count>=112 && type is not ("close" or "error")) return false;
        if (type=="open")
        {
            if(channel.Open||channel.Closing)return false;
            channel.Open=true;
        }
        if (type=="message"&&(!channel.Open||channel.Closing))return false;
        if (type is "close" or "error")channel.Ended=true;
        bool nativePosition=type=="nativeposition";
        if (nativePosition) type="timeupdate";
        if (channel.Node>=0)
        {
            switch(type)
            {
                case "loadedmetadata":channel.Duration=value;break;
                case "playing":channel.Playing=true;break;
                case "pause" or "ended" or "error":channel.Playing=false;break;
                case "timeupdate":channel.MediaTime=value;break;
                case "progress":channel.Buffered=value;break;
            }
            if (dom.Attribute(channel.Node,"controls")!=null) damage(channel.Node);
        }
        if (frame!=null && (channel.Frame!=frame || channel.FrameVersion!=frame.Version))
        {
            channel.Frame=frame;
            channel.FrameVersion=frame.Version;
            channel.MediaTime=value;
            channel.NewFrame=true;
            damage(channel.Node);
        }
        _events.Enqueue((channel,type,data,value,size));
        if (nativePosition) Presented(channel,size);
        request();
        return true;
    }

    internal int Start(int node,string source)
    {
        if (_channels.Count>=16 || source.Length is 0 or >8192 || source.Any(char.IsControl))return 0;
        if (node>=0 && !AcceptsMediaSource(source))return 0;
        var c=new Channel(checked(++_serial),node);
        _channels.Add(c.Id,c);
        try
        {
            if (node<0)
            {
                if (Socket!=null && Uri.TryCreate(source,UriKind.Absolute,out var address) &&
                    address.Scheme is "ws" or "wss" && address.Host.Length>0 && address.UserInfo.Length==0 && !source.Contains('#'))
                {
                    var session=new HtmlSocketSession(address,(type,text,value)=>Publish(c,type,text,value));
                    c.Disconnect=session.Retire;
                    c.Adapter=Socket(session);
                }
            }
            else if (Media!=null && !dom.IsSvg(node) && dom.Tag(node) is "audio" or "video")
            {
                c.WasConnected=dom.ComposedConnected(node);
                var session=new HtmlMediaSession(source,dom.Tag(node)=="video",(type,value,frame,size)=>Publish(c,type,"",value,frame,size));
                c.Disconnect=session.Retire;
                c.Adapter=Media(session);
            }
            if(c.Adapter!=null && !c.Invalid && _channels.ContainsKey(c.Id))return c.Id;
            if (!_channels.ContainsKey(c.Id)) ReleaseAdapter(c);
        }
        catch(Exception) { Retire(c); return 0; }
        Retire(c);
        return 0;
    }

    private static bool AcceptsMediaSource(string source)
    {
        // Keep simple asset names and explicit host selectors. Page content must not
        // cause an adapter to auto-open a local file, script URL or external playlist.
        if (source.Contains('\\') || source.StartsWith("//",StringComparison.Ordinal)) return false;
        if (Uri.TryCreate(source,UriKind.Absolute,out var address) &&
            (address.Scheme is "file" or "javascript" or "vbscript" or "ftp" || address.UserInfo.Length!=0)) return false;
        int suffix=source.IndexOfAny(['?','#']);
        var path=source.AsSpan(0,suffix<0 ? source.Length : suffix);
        return !path.EndsWith(".m3u8",StringComparison.OrdinalIgnoreCase) &&
            !path.EndsWith(".m3u",StringComparison.OrdinalIgnoreCase) &&
            !path.EndsWith(".mpd",StringComparison.OrdinalIgnoreCase) &&
            !path.EndsWith(".pls",StringComparison.OrdinalIgnoreCase);
    }

    internal bool Command(int id,string command,string data,double value)
    {
        if (!_channels.TryGetValue(id,out var c))return false;
        if(command=="release"){Retire(c);return true;}
        if(c.Ended || c.Invalid)return false;
        try
        {
            if(c.Adapter is IHtmlSocketTransport socket)
            {
                if(command=="send"&&c.Open&&!c.Closing&&data.Length<=65536&&_events.Count<111)
                {
                    int bytes=System.Text.Encoding.UTF8.GetByteCount(data);
                    if(c.Sent+bytes>262144)return false;
                    c.Sent+=bytes;
                    socket.Send(data);
                    return Publish(c,"drain","",bytes);
                }
                if(command=="close"&&!c.Closing)
                {
                    c.Closing=true;
                    socket.Close((int)value,data);
                    return true;
                }
            }
            if(c.Adapter is IHtmlMediaPlayer player)
            {
                switch(command)
                {
                    case "frames" when value is >=0 and <=int.MaxValue:c.CallbackThrough=(int)value;return true;
                    case "play":player.Play();return true;
                    case "pause":player.Pause();return true;
                    case "seek" when double.IsFinite(value)&&value>=0:player.Seek(value);return true;
                    case "volume" when value is >=0 and <=1:
                        player.SetVolume(value,data=="muted");c.Muted=data=="muted"||value==0;
                        if(dom.Attribute(c.Node,"controls")!=null)damage(c.Node);
                        return true;
                    case "loop":player.SetLooping(value!=0);return true;
                    case "rate" when value is >=.0625 and <=16:player.SetPlaybackRate(value);return true;
                }
            }
        }
        catch(Exception){Publish(c,"error","",0);}
        return false;
    }

    internal void Drain(Action<int,string,string,double,PixelSize> deliver)
    {
        int count=_events.Count;
        while(count-->0&&_events.TryDequeue(out var e))
        {
            if(!_channels.ContainsKey(e.State.Id))continue;
            if(e.State.Invalid && e.Event!="error")continue;
            if(e.Event=="drain")e.State.Sent=Math.Max(0,e.State.Sent-(int)e.Value);
            if(e.Event is "error" or "close")Retire(e.State);
            else if(e.Size.Width>0 && e.Event!="videoframe" && e.State.Size!=e.Size)
            {
                e.State.Size=e.Size;
                VideoSizeChanged?.Invoke(e.State.Node,new Size(e.Size.Width,e.Size.Height));
            }
            deliver(e.State.Id,e.State.Invalid?"abort":e.Event,e.Data,e.Value,e.Size);
        }
    }

    internal void RemoveDisconnected(int changedSource)
    {
        if (_channels.Count==0) return;
        Span<int> ids=stackalloc int[16];
        foreach(int id in ids[..Snapshot(ids)])
            if(_channels.TryGetValue(id,out var c) && c.Node>=0 && !c.Invalid)
            {
                bool connected=dom.ComposedConnected(c.Node);
                c.WasConnected|=connected;
                if(c.Node!=changedSource && (connected || !c.WasConnected))continue;
                // Invalidate the session before allowing another platform callback.
                c.Invalid=true;
                ClearVideoSize(c);
                if (c.Frame!=null) { c.Frame=null;damage(c.Node); }
                if(!c.Ended) Publish(c,"error","",0);
                ReleaseAdapter(c);
            }
    }

    private void ClearVideoSize(Channel c)
    {
        if(c.Size.Width>0)VideoSizeChanged?.Invoke(c.Node,default);
        c.Size=default;
    }

    private static void ReleaseAdapter(Channel c)
    {
        c.Disconnect?.Invoke();
        c.Disconnect=null;
        var adapter=c.Adapter;
        c.Adapter=null;
        c.Frame=null;
        try { adapter?.Dispose(); }
        catch(Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }

    private void Retire(Channel c)
    {
        if(!_channels.Remove(c.Id))return;
        ClearVideoSize(c);
        if(c.Frame!=null)damage(c.Node);
        ReleaseAdapter(c);
    }
    internal void Suspend()
    {
        Span<int> ids=stackalloc int[16];
        foreach(int id in ids[..Snapshot(ids)])
        {
            if(!_channels.TryGetValue(id,out var c))continue;
            if (c.Node<0) { Retire(c);continue; }
            c.Invalid=true;
            ClearVideoSize(c);
            if (!c.Ended) Publish(c,"error","",0);
            ReleaseAdapter(c);
        }
    }
    public void Dispose()
    {
        Span<int> ids=stackalloc int[16];
        foreach(int id in ids[..Snapshot(ids)])
            if(_channels.TryGetValue(id,out var c))Retire(c);
        _events.Clear();
    }
}
