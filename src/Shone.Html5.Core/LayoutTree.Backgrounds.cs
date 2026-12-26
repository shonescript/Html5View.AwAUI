using AwAUI;
using AwAUI.Graphics;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    internal readonly HashSet<int> BackgroundOwners=[];
    internal bool BackgroundsChanged;
    internal readonly Dictionary<(int Id, int Layer),(Bitmap? Image,PageSvg? Art)> BackgroundImages=[];
    internal readonly Dictionary<int,(int Slot, CssPaintImage Image)> PaintTiles = [];

    internal Size PaintTileSize(int id)
    {
        var rect = id == CanvasBackground ? Screen : _boxes[id].Local;
        var size = _boxes[id].Style.Backdrop!.Size;
        if (size.Fit != ObjectFit.None) return new(rect.Width, rect.Height);
        float w = size.Width < 0 ? rect.Width : size.RelativeX ? size.Width * rect.Width / 100 : size.Width;
        float h = size.Height < 0 ? rect.Height : size.RelativeY ? size.Height * rect.Height / 100 : size.Height;
        return new(w, h);
    }

    internal void ResizePaintTile(int slot, int width, int height) => _canvas.Resize(slot, width, height);
    internal ImageCandidate? BackgroundSource(int id) => VisibleBackdrop(id)?.Candidate;
    internal CssBackdrop? VisibleBackdrop(int id)
    {
        if(!_dom.InComposition(id))return null;
        for(int i=id;i>0;i=_dom.FlatParent(i))
            if(_boxes[i].Style.Display==BoxDisplay.None)return null;
        return _boxes[id].Style.Backdrop;
    }

    internal bool HasBackgroundLayer(int id, int index)
    {
        if (!BackgroundOwners.Contains(id)) return false;
        if (index == 0) return true;
        var layer = _boxes[id].Style.Backdrop?.Below;
        while (--index > 0 && layer != null) layer = layer.Below;
        return layer != null;
    }

    private void PaintBackdrop(DrawingContext dc,int id,Rect bounds,Rect clip)
    {
        if(bounds.IsEmpty || (uint)id >= _boxes.Length || _boxes[id].Style.Backdrop is not { } style)return;
        // CSS specifies the front layer first. Draw loaded lower layers even
        // while a higher layer is pending or its request failed.
        if (style.Below != null) PaintBelow(style.Below, 1);
        PaintPicture(dc, id, bounds, clip, style, style.Candidate, 0);

        void PaintBelow(CssPictureLayer layer, int index)
        {
            if (layer.Below != null) PaintBelow(layer.Below, index + 1);
            PaintPicture(dc, id, bounds, clip, style, layer.Candidate, index);
        }
    }

    private void PaintPicture(DrawingContext dc, int id, Rect bounds, Rect clip,
        CssBackdrop style, ImageCandidate candidate, int layer)
    {
        int paintSlot = 0;
        (Bitmap? Image, PageSvg? Art) source = default;
        if (candidate.Paint is { } paint)
        {
            if (!PaintTiles.TryGetValue(id, out var worklet) || worklet.Image != paint) return;
            paintSlot = worklet.Slot;
        }
        else if (!BackgroundImages.TryGetValue((id, layer), out source)) return;
        float density=candidate.Density;
        Size intrinsic=paintSlot != 0 ? PaintTileSize(id) : source.Image is {} bmp ? new(bmp.Width/density,bmp.Height/density) :
            new(source.Art!.IntrinsicSize.Width/density,source.Art.IntrinsicSize.Height/density);
        var size=style.Size;
        var fit=size.Fit;
        if(source.Art is { HasIntrinsicDimensions: false } art)
        {
            // A viewBox-only SVG is fitted to the positioning area for auto
            // sizing. The HTML <img> fallback of 300x150 would crop small icons.
            intrinsic=art.AspectRatioSize;
            if(fit==ObjectFit.Fill || fit==ObjectFit.None && size.Width<0 && size.Height<0)
                fit=ObjectFit.Contain;
        }
        if(paintSlot==0 && fit==ObjectFit.None)
        {
            float w=size.RelativeX?size.Width*bounds.Width/100:size.Width;
            float h=size.RelativeY?size.Height*bounds.Height/100:size.Height;
            if(w<0)w=h<0?intrinsic.Width:h*intrinsic.Width/intrinsic.Height;
            if(h<0)h=w*intrinsic.Height/intrinsic.Width;
            intrinsic=new(w,h);
        }
        if(intrinsic.IsEmpty)return;
        var dst=style.Position.Fit(bounds,intrinsic,fit==ObjectFit.Fill?ObjectFit.None:fit);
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
            var visual = _boxes[id].Style.Visual;
            bool blend = visual is { Background: not BlendMode.SrcOver } && dc.Depth < 64;
            if (blend) dc.PushLayer(new LayerOptions(1, visual!.Background, area));
            if(source.Image!=null)Published?.Invoke(source.Image);
            for(int row=0;row<rows;row++)
                for(int col=0;col<cols;col++)
                {
                    Rect tile=new(x+col*dst.Width,y+row*dst.Height,dst.Width,dst.Height);
                    if(!tile.Intersects(area))continue;
                    if(paintSlot != 0) _canvas.Paint(paintSlot,dc,tile);
                    else if(source.Image!=null)dc.DrawImage(source.Image,tile,visual?.Pixelated == true ? ImageSampling.Nearest : ImageSampling.Linear);
                    else source.Art!.Draw(dc,tile,Color.Black);
                }
            if (blend) dc.PopLayer();
        }
        finally {dc.Restore();}
    }
}
