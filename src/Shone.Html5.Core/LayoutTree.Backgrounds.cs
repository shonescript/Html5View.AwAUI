using AwAUI;
using AwAUI.Graphics;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    internal readonly HashSet<int> BackgroundOwners=[];
    internal bool BackgroundsChanged;
    internal readonly Dictionary<int,(Bitmap? Image,PageSvg? Art)> BackgroundImages=[];
    internal ImageCandidate? BackgroundSource(int id)
    {
        if(!_dom.InComposition(id))return null;
        for(int i=id;i>0;i=_dom.FlatParent(i))
            if(_boxes[i].Style.Display==BoxDisplay.None)return null;
        return _boxes[id].Style.Backdrop?.Candidate;
    }

    private void PaintBackdrop(DrawingContext dc,int id,Rect bounds,Rect clip)
    {
        if(bounds.IsEmpty || !BackgroundImages.TryGetValue(id,out var source))return;
        var style=_boxes[id].Style.Backdrop!;
        float density=style.Candidate.Density;
        Size intrinsic=source.Image is {} bmp ? new(bmp.Width/density,bmp.Height/density) :
            new(source.Art!.IntrinsicSize.Width/density,source.Art.IntrinsicSize.Height/density);
        var size=style.Size;
        if(size.Fit==ObjectFit.None)
        {
            float w=size.RelativeX?size.Width*bounds.Width/100:size.Width;
            float h=size.RelativeY?size.Height*bounds.Height/100:size.Height;
            if(w<0)w=h<0?intrinsic.Width:h*intrinsic.Width/intrinsic.Height;
            if(h<0)h=w*intrinsic.Height/intrinsic.Width;
            intrinsic=new(w,h);
        }
        if(intrinsic.IsEmpty)return;
        var dst=style.Position.Fit(bounds,intrinsic,size.Fit==ObjectFit.Fill?ObjectFit.None:size.Fit);
        var area=bounds.Intersect(clip);
        if(!dst.IsFinite||dst.IsEmpty||area.IsEmpty)return;
        bool repeatX=(style.Repeat&BackgroundRepeat.StopX)==0,repeatY=(style.Repeat&BackgroundRepeat.StopY)==0;
        float x=repeatX?dst.X+MathF.Floor((area.Left-dst.X)/dst.Width)*dst.Width:dst.X;
        float y=repeatY?dst.Y+MathF.Floor((area.Top-dst.Y)/dst.Height)*dst.Height:dst.Y;
        float cols=repeatX?MathF.Ceiling((area.Right-x)/dst.Width):1;
        float rows=repeatY?MathF.Ceiling((area.Bottom-y)/dst.Height):1;
        if(!(cols>=1 && rows>=1 && cols*rows<=(source.Image!=null?16384:256)))return;
        Flush(dc);
        _paintedBottom=Math.Max(_paintedBottom,bounds.Bottom);
        dc.Save();
        try
        {
            dc.ClipRect(bounds);
            if(source.Image!=null)Published?.Invoke(source.Image);
            for(int row=0;row<rows;row++)
                for(int col=0;col<cols;col++)
                {
                    Rect tile=new(x+col*dst.Width,y+row*dst.Height,dst.Width,dst.Height);
                    if(!tile.Intersects(area))continue;
                    if(source.Image!=null)dc.DrawImage(source.Image,tile);
                    else source.Art!.Draw(dc,tile,Color.Black);
                }
        }
        finally {dc.Restore();}
    }
}
