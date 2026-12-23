using System.Globalization;

namespace Shone.Html5;

public sealed partial class HtmlDocument
{
    private sealed record SvgTrack(int Root,int Target,string Attribute,string? Transform,double Begin,
        double Duration,double Count,bool Freeze,float[] From,float[] To);
    private List<SvgTrack>? _svgTracks;
    private Dictionary<(int,string),string>? _animatedAttributes;
    private bool _svgDirty=true,_svgPlaying;

    private static bool SvgTime(string? text,out double value)
    {
        value=0;
        if(string.IsNullOrWhiteSpace(text))return false;
        var s=text.AsSpan().Trim();
        bool ms=s.EndsWith("ms");
        if(ms)s=s[..^2];
        else if(s.EndsWith("s"))s=s[..^1];
        if(!double.TryParse(s,NumberStyles.Float,CultureInfo.InvariantCulture,out value))return false;
        if(!ms)value*=1000;
        return double.IsFinite(value)&&Math.Abs(value)<=86400000;
    }

    private static float[]? Coordinates(string? text)
    {
        if(text is not {Length:>0 and <=128})return null;
        var tokens=text.Split([' ', ',', '\t'],StringSplitOptions.RemoveEmptyEntries);
        if(tokens.Length is <1 or >3)return null;
        float[] values=new float[tokens.Length];
        for(int i=0;i<tokens.Length;i++)
            if(!float.TryParse(tokens[i],NumberStyles.Float,CultureInfo.InvariantCulture,out values[i])||
                !float.IsFinite(values[i])||Math.Abs(values[i])>1000000)return null;
        return values;
    }

    private SvgTrack? ReadTrack(int id)
    {
        int target=_dom.Parent(id),root=target;
        while(_dom.IsSvg(_dom.Parent(root)))root=_dom.Parent(root);
        if(_dom.Tag(root)!="svg"||_dom.Attribute(id,"href")!=null||_dom.Attribute(id,"xlink:href")!=null)return null;
        string? attribute=_dom.Attribute(id,"attributeName")??_dom.Attribute(id,"attributename");
        string? transform=null;
        if(_dom.Tag(id)=="animatetransform")
        {
            transform=_dom.Attribute(id,"type");
            if(transform is not ("translate" or "rotate" or "scale"))return null;
            attribute="transform";
        }
        else if(attribute is not ("x" or "y" or "cx" or "cy" or "r" or "rx" or "ry" or "width" or "height" or
            "x1" or "x2" or "y1" or "y2" or "fill-opacity" or "stroke-opacity" or "stroke-width" or "opacity"))return null;
        if(!SvgTime(_dom.Attribute(id,"dur"),out double duration)||duration<=0)return null;
        double begin=0,count=1;
        if(_dom.Attribute(id,"begin") is {} start&&!SvgTime(start,out begin))return null;
        if((_dom.Attribute(id,"repeatCount")??_dom.Attribute(id,"repeatcount")) is {} repeat)
        {
            if(repeat=="indefinite")count=double.PositiveInfinity;
            else if(!double.TryParse(repeat,NumberStyles.Float,CultureInfo.InvariantCulture,out count)||!double.IsFinite(count)||count<=0)return null;
        }
        var from=Coordinates(_dom.Attribute(id,"from")??_dom.Attribute(target,attribute)??"0");
        var to=Coordinates(_dom.Attribute(id,"to"));
        if(from==null||to==null||from.Length!=to.Length||transform==null&&from.Length!=1||
            transform=="rotate"&&from.Length==2||transform is "scale" or "translate"&&from.Length>2)return null;
        return new(root,target,attribute,transform,begin,duration,count,_dom.Attribute(id,"fill")=="freeze",from,to);
    }

    private bool SampleSvg()
    {
        if(!_dom.HasSvgAnimations||!_svgDirty&&!_svgPlaying)return false;
        bool changed=false;
        if(_svgDirty)
        {
            _svgDirty=false;
            _svgTracks??=[];
            _animatedAttributes??=[];
            foreach(var track in _svgTracks)
                if(_dom.ComposedConnected(track.Root))Tree.RefreshVector(track.Root);
            changed=_svgTracks.Count!=0;
            _svgTracks.Clear();
            _animatedAttributes.Clear();
            for(int i=1;i<_dom.Count && _svgTracks.Count<64;i++)
                if(_dom.IsSvg(i)&&_dom.Tag(i) is "animate" or "animatetransform"&&_dom.ComposedConnected(i)&&ReadTrack(i) is {} track)
                    _svgTracks.Add(track);
        }
        _svgPlaying=false;
        foreach(var track in _svgTracks!)
        {
            double cycle=(PageTime-track.Begin)/track.Duration;
            bool ended=cycle>=track.Count;
            _svgPlaying|=!ended;
            var key=(track.Target,track.Attribute);
            if(cycle<0||ended&&!track.Freeze)
            {
                if(!_animatedAttributes!.Remove(key))continue;
            }
            else
            {
                if(ended)cycle=track.Count;
                double t=cycle-Math.Floor(cycle);
                if(ended&&t==0)t=1;
                string value="";
                for(int i=0;i<track.From.Length;i++)
                {
                    if(i>0)value+=" ";
                    value+=(track.From[i]+(track.To[i]-track.From[i])*t).ToString("0.######",CultureInfo.InvariantCulture);
                }
                if(track.Transform!=null)value=track.Transform+"("+value+")";
                if(_animatedAttributes!.GetValueOrDefault(key)==value)continue;
                _animatedAttributes[key]=value;
            }
            Tree.RefreshVector(track.Root);
            changed=true;
        }
        return changed;
    }
}
