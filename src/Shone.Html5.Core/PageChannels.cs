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
    private Func<string,double,Bitmap?,bool> _publish;
    internal void Retire() => _publish = static (_,_,_) => false;
    internal HtmlMediaSession(string source,bool video,Func<string,double,Bitmap?,bool> publish)
        => (Source,IsVideo,_publish)=(source,video,publish);
    public string Source { get; }
    public bool IsVideo { get; }
    public bool Metadata(double duration) => double.IsFinite(duration) && duration>=0 && _publish("loadedmetadata",duration,null);
    public bool Playing() => _publish("playing",0,null);
    public bool Position(double seconds,Bitmap? frame=null) =>
        double.IsFinite(seconds) && seconds>=0 && (frame==null || IsVideo && (long)frame.Width*frame.Height<=8_388_608) &&
        _publish("timeupdate",seconds,frame);
    public bool Ended() => _publish("ended",0,null);
    public bool Fail() => _publish("error",0,null);
}

internal sealed class PageChannels(DomTree dom,Action request,Action<int> damage) : IDisposable
{
    internal Func<HtmlSocketSession,IHtmlSocketTransport?>? Socket;
    internal Func<HtmlMediaSession,IHtmlMediaPlayer?>? Media;
    private sealed class Channel(int id,int node)
    {
        internal readonly int Id=id, Node=node;
        internal IDisposable? Adapter;
        internal Action? Disconnect;
        internal bool Open, Closing, Ended;
        internal int Sent;
        internal Bitmap? Frame;
    }
    private readonly int _owner=Environment.CurrentManagedThreadId;
    private readonly Dictionary<int,Channel> _channels=[];
    private readonly Queue<(Channel State,string Event,string Data,double Value)> _events=[];
    private int _serial;
    internal bool Pending => _events.Count!=0;
    internal Bitmap? Video(int node)
    {
        foreach (var c in _channels.Values) if (c.Node==node) return c.Frame;
        return null;
    }

    private bool Publish(Channel channel,string type,string data,double value,Bitmap? frame=null)
    {
        if (Environment.CurrentManagedThreadId!=_owner) throw new InvalidOperationException("Expected page thread.");
        if (!_channels.ContainsKey(channel.Id)||channel.Ended||_events.Count>=128 ||
            _events.Count>=112 && type is not ("close" or "error")) return false;
        if (type=="open")
        {
            if(channel.Open||channel.Closing)return false;
            channel.Open=true;
        }
        if (type=="message"&&(!channel.Open||channel.Closing))return false;
        if (type is "close" or "error")channel.Ended=true;
        if (frame!=null) { channel.Frame=frame;damage(channel.Node); }
        _events.Enqueue((channel,type,data,value));
        request();
        return true;
    }

    internal int Start(int node,string source)
    {
        if (_channels.Count>=16 || source.Length is 0 or >8192 || source.Any(char.IsControl))return 0;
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
            else if (Media!=null && dom.Tag(node) is "audio" or "video")
            {
                var session=new HtmlMediaSession(source,dom.Tag(node)=="video",(type,value,frame)=>Publish(c,type,"",value,frame));
                c.Disconnect=session.Retire;
                c.Adapter=Media(session);
            }
            if(c.Adapter!=null)return c.Id;
        }
        catch(Exception) { Retire(c); return 0; }
        Retire(c);
        return 0;
    }

    internal bool Command(int id,string command,string data,double value)
    {
        if (!_channels.TryGetValue(id,out var c))return false;
        if(command=="release"){Retire(c);return true;}
        if(c.Ended)return false;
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
                    case "play":player.Play();return true;
                    case "pause":player.Pause();return true;
                    case "seek" when double.IsFinite(value)&&value>=0:player.Seek(value);return true;
                }
            }
        }
        catch(Exception){Publish(c,"error","",0);}
        return false;
    }

    internal void Drain(Action<int,string,string,double> deliver)
    {
        int count=_events.Count;
        while(count-->0&&_events.TryDequeue(out var e))
        {
            if(!_channels.ContainsKey(e.State.Id))continue;
            if(e.Event=="drain")e.State.Sent=Math.Max(0,e.State.Sent-(int)e.Value);
            if(e.Event is "error" or "close")Retire(e.State);
            deliver(e.State.Id,e.Event,e.Data,e.Value);
        }
    }

    internal void RemoveDisconnected(int changedSource)
    {
        foreach(var c in _channels.Values)
            if(c.Node>=0 && (c.Node==changedSource || !dom.ComposedConnected(c.Node)))
            {
                // Invalidate the session before allowing another platform callback.
                if (c.Frame!=null) { c.Frame=null;damage(c.Node); }
                if(!c.Ended) Publish(c,"error","",0);
                ReleaseAdapter(c);
            }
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
        if(c.Frame!=null)damage(c.Node);
        ReleaseAdapter(c);
    }
    public void Dispose()
    {
        foreach(var c in _channels.Values)Retire(c);
        _events.Clear();
    }
}
