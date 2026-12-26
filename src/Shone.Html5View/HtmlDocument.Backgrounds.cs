using System.Text;
using AwAUI.Graphics;

namespace Shone.Html5;

public sealed partial class HtmlDocument
{
    // Negative resource IDs are document-local. They share the image version,
    // playback and host loader limits without creating synthetic DOM nodes.
    private sealed class BackgroundAsset(int id,string source)
    {
        internal readonly int Id=id;
        internal readonly string Source=source;
        internal readonly HashSet<int> Owners=[];
        internal Bitmap? Picture;
        internal PageSvg? Vector;
        internal HtmlHostRequestToken? Request;
        internal bool Started;
    }
    private readonly Dictionary<string,BackgroundAsset> _backgrounds=new(StringComparer.Ordinal);
    private readonly Dictionary<int,BackgroundAsset> _backgroundIds=[];
    private int _backgroundSerial,_backgroundRequests,_backgroundBytes;
    private bool _scheduleBackgrounds;

    private void UpdateBackgrounds()
    {
        if (Tree.BackgroundsChanged)
        {
            Tree.BackgroundsChanged = false;
            ReconcileBackgroundOwners();
            _scheduleBackgrounds = true;
        }
        if (!_scheduleBackgrounds) return;
        _scheduleBackgrounds = false;
        SendBackgroundRequests();
    }

    private static bool LocalImageSource(string source) => source.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
        source.StartsWith("asset:", StringComparison.Ordinal) || source.StartsWith("blob:", StringComparison.OrdinalIgnoreCase);

    private void ReconcileBackgroundOwners()
    {
        foreach(var resource in _backgrounds.Values)resource.Owners.Clear();
        Tree.BackgroundOwners.RemoveWhere(id=>!_dom.ComposedConnected(id));
        foreach(int id in Tree.BackgroundImages.Keys)
            if(!Tree.BackgroundOwners.Contains(id))Tree.BackgroundImages.Remove(id);
        Dictionary<int,string>? deferred=null;
        foreach(int id in Tree.BackgroundOwners)
        {
            if(Tree.BackgroundSource(id) is not { Paint: null } candidate){Clear(id);continue;}
            string source=candidate.Source;
            if(!LocalImageSource(source))
            {
                if(!_allowStyleResources || !StyleAddress(source,out string url)){Clear(id);continue;}
                source=url;
            }
            if(!_backgrounds.TryGetValue(source,out var resource))
            {
                Clear(id);
                if(_backgrounds.Count>=256)
                {
                    (deferred??=[])[id]=source;
                    continue;
                }
                resource=new(checked(--_backgroundSerial),source);
                _backgrounds.Add(source,resource);
                _backgroundIds.Add(resource.Id,resource);
            }
            resource.Owners.Add(id);
            if(resource.Picture!=null||resource.Vector!=null)
            {
                var current=(resource.Picture,resource.Vector);
                if(Tree.BackgroundImages.GetValueOrDefault(id)==current)continue;
                Tree.BackgroundImages[id]=current;
                Tree.ChangedPixels(id);
            }
            else Clear(id);
        }
        void Clear(int id)
        {
            if(Tree.BackgroundImages.Remove(id))Tree.ChangedPixels(id);
        }
        foreach(var asset in _backgrounds.Values)
            if(asset.Owners.Count==0)ReleaseBackground(asset);
        // A single DPR change may replace every previously active source.
        if(deferred!=null)
            foreach(var (id,source) in deferred)
            {
                if(!_backgrounds.TryGetValue(source,out var resource))
                {
                    if(_backgrounds.Count>=256)continue;
                    resource=new(checked(--_backgroundSerial),source);
                    _backgrounds.Add(source,resource);
                    _backgroundIds.Add(resource.Id,resource);
                }
                resource.Owners.Add(id);
            }
    }

    private void SendBackgroundRequests()
    {
        int active=0;
        foreach(var asset in _backgrounds.Values)if(asset.Request!=null)active++;
        if(_backgrounds.Count==0)return;
        foreach(var asset in _backgrounds.Values.ToArray())
        {
            if(asset.Started || !_backgroundIds.ContainsKey(asset.Id))continue;
            string source=asset.Source;
            if(LocalImageSource(source))
            {
                asset.Started=true;
                LoadImageSource(asset.Id,source);
                continue;
            }
            if(active>=4 || !_allowStyleResources || _backgroundBytes>=16777216 || _backgroundRequests>=128)continue;
            asset.Started=true;
            _backgroundRequests++;
            try
            {
                var token=StartScriptFetch("GET",source,default,[new("Accept","image/png,image/jpeg,image/gif,image/webp,image/svg+xml")],
                    new(false,false,"strict-origin-when-cross-origin","same-origin"),(response,_)=>CompleteBackground(asset,response));
                if(!_backgroundIds.ContainsKey(asset.Id))CancelHostRequest(token);
                else {asset.Request=token;active++;}
            }
            catch(Exception e) when(e is not OutOfMemoryException) { CompleteBackground(asset,null); }
        }
    }

    private void CompleteBackground(BackgroundAsset asset,HtmlHostResponse? response)
    {
        // A response may already have entered the document queue when the
        // final owner is removed. Account for those bytes before discarding it.
        if(response!=null)_backgroundBytes+=response.Body.Length;
        if(_disposed || !_backgroundIds.ContainsKey(asset.Id))return;
        asset.Request=null;
        // PublishBackground updates only this asset's owners. A free transfer
        // slot does not require resolving every owner's CSS and URL again.
        _scheduleBackgrounds = true;
        Request();
        if(response==null || _backgroundBytes>16777216 ||
            response is not {StatusCode:>=200 and <300,Body.Length:>0 and <=MaxBytes})return;
        string? mime=null;
        foreach(var header in response.Headers)
        {
            if(!header.Name.Equals("content-type",StringComparison.OrdinalIgnoreCase))continue;
            if(mime!=null)return;
            mime=header.Value.Split(';',2)[0].Trim().ToLowerInvariant();
        }
        if(mime=="image/svg+xml")
        {
            if(response.Body.Length>131072)return;
            try { FinishBackground(asset.Id,null,new UTF8Encoding(false,true).GetString(response.Body.Span)); }
            catch(DecoderFallbackException) { }
            return;
        }
        if (mime == null || MatchesMedia(response.Body.Span, mime)) FinishBackground(asset.Id, response.BodyBytes, null);
    }

    private void FinishBackground(int id,byte[]? bytes,string? svg)
    {
        if(!_backgroundIds.TryGetValue(id,out var asset))return;
        if(svg!=null && ReserveVersion(0) && _vectorSources.Count<64)
        {
            asset.Vector=SvgImage.LoadImage(svg,_embeddedText!);
            if(asset.Vector!=null)_vectorSources.Add(id);
        }
        if(bytes!=null && DecodeAsset(id,bytes,asset.Source) is {} image)
        {
            asset.Picture=image;
            if(!_animatedSources.ContainsKey(id))
            {
                _images[id]=image;
                _pixels+=(long)image.Width*image.Height;
            }
        }
        PublishBackground(asset);
    }

    private void PublishBackground(BackgroundAsset asset)
    {
        if(asset.Picture==null && asset.Vector==null)return;
        foreach(int id in asset.Owners)
        {
            Tree.BackgroundImages[id]=(asset.Picture,asset.Vector);
            Tree.ChangedPixels(id);
        }
    }

    private void ReleaseBackground(BackgroundAsset asset)
    {
        int id=asset.Id;
        _backgroundIds.Remove(id);
        _backgrounds.Remove(asset.Source);
        _vectorSources.Remove(id);
        _unsent.Remove(id);
        if(_requests.Remove(id,out var request))request.Finish(cancel:true);
        if(asset.Request!=null)CancelHostRequest(asset.Request);
        StopAnimation(id);
        if(_images.Remove(id,out var image))Release(image);
    }

    private void SuspendBackgrounds()
    {
        if(_backgrounds.Count==0)return;
        _layout?.BackgroundImages.Clear();
        foreach(var asset in _backgrounds.Values)ReleaseBackground(asset);
        if(_layout!=null)_layout.BackgroundsChanged=true;
    }
}
