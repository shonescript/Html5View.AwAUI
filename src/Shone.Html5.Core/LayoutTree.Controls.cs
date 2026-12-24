using System.Globalization;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Text;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    private string InputType(int id) => _dom.Attribute(id, "type")?.ToLowerInvariant() ?? "text";

    private int SelectRows(int id) => int.TryParse(_dom.Attribute(id,"size"),out int size) && size>0
        ? Math.Min(1024,size) : _dom.Attribute(id,"multiple")!=null ? 4 : 1;

    private string OptionLabel(int option) => _dom.Attribute(option,"label") ?? _dom.TextContent(option).Trim();

    private ControlText ChoiceLabel(int id,string value,BoxStyle style)
    {
        if (_controlText.TryGetValue(id,out var entry) && entry.Value==value && entry.Style==style) return entry;
        var layout=_text.CreateLayout(value,Formatting(style with { WhiteSpace=WhiteSpace.NoWrap }),1000000);
        layout.Layout(1000000);
        _paragraphs++;
        return _controlText[id]=new(value,style,layout.Width,layout);
    }

    private void MeasureControl(int id, BoxStyle s, ref float? width, ref float? height)
    {
        string tag = _dom.Tag(id);
        if (tag == "select")
        {
            float longest = 0;
            foreach (int option in _dom.Options(id))
            {
                if (_dom.Attribute(option,"hidden") != null) continue;
                longest = Math.Max(longest,ChoiceLabel(option,OptionLabel(option),s).Width);
            }
            width ??= MathF.Ceiling(longest)+24;
            height ??= SelectRows(id)*Math.Max(16,s.LineHeight)+4;
            return;
        }
        if (tag == "progress") { width ??= 10*s.FontSize; height ??= s.FontSize; return; }
        if (tag == "input")
        {
            switch (InputType(id))
            {
                case "radio": case "checkbox": width ??= 13; height ??= 13; return;
                case "range": width ??= 129; height ??= 16; return;
                case "color": width ??= 50; height ??= 27; return;
                case "date": width ??= 9*s.FontSize; break;
                case "file": width ??= 16*s.FontSize; break;
                case "button": case "submit": case "reset":
                    width ??= ChoiceLabel(id,ButtonText(id),s).Width+16;
                    height ??= s.LineHeight+6;
                    return;
            }
        }
        bool multiline = tag == "textarea";
        float columns = Dimension(id, multiline ? "cols" : "size") is > 0 and var count ? count : 20;
        float rows = Dimension(id, "rows") is > 0 and var lines ? lines : 2;
        width ??= Dimension(id, "width") ?? Math.Min(1000000, columns * s.FontSize * .5f + 8);
        height ??= Dimension(id, "height") ?? (multiline ? Math.Min(1000000, rows * s.LineHeight) : Math.Max(20, s.LineHeight));
    }

    private string ButtonText(int id) => _dom.FormValue(id) is { Length: > 0 } value ? value :
        InputType(id) switch { "submit"=>"Submit", "reset"=>"Reset", _=>"" };

    private bool PaintChoice(DrawingContext dc,int id,Rect box,BoxStyle style)
    {
        string kind = _dom.Tag(id) == "input" ? InputType(id) : _dom.Tag(id);
        var ink = style.Foreground;
        var accent = _dom.Attribute(id,"disabled") == null ? Color.FromRgb(24,103,207) : Color.FromRgb(142,148,154);
        var track = Color.FromRgb(218,223,230);
        float x=box.Left,y=box.Top,w=box.Width,h=box.Height,cx=x+w/2,cy=y+h/2;
        switch (kind)
        {
            case "checkbox": case "radio":
                bool check = _dom.Checked(id);
                float d = Math.Min(w,h);
                if (kind=="radio")
                {
                    dc.FillCircle(new Point(cx,cy),d*.5f,check?accent:ink);
                    dc.FillCircle(new Point(cx,cy),Math.Max(0,d*.5f-1),Color.White);
                    if (check) dc.FillCircle(new Point(cx,cy),d*.28f,accent);
                }
                else
                {
                    dc.FillRect(box,check?accent:ink);
                    if (!check && d>2) dc.FillRect(new Rect(x+1,y+1,w-2,h-2),Color.White);
                    if (check)
                    {
                        var stroke = new Stroke(Math.Max(1,d*.14f));
                        var bend = new Point(cx-d*.08f,cy+d*.22f);
                        dc.DrawLine(new Point(cx-d*.31f,cy),bend,Color.White,stroke);
                        dc.DrawLine(bend,new Point(cx+d*.31f,cy-d*.23f),Color.White,stroke);
                    }
                }
                return true;
            case "range": case "progress":
                bool slider = kind=="range";
                float min=slider?Read(_dom.Attribute(id,"min"),0):0;
                float max=Read(_dom.Attribute(id,"max"),slider?100:1);
                if (!slider && max<=0) max=1;
                float value=Read(slider?_dom.FormValue(id):_dom.Attribute(id,"value"),slider?(min+max)/2:0);
                float ratio=max>min?Math.Clamp((value-min)/(max-min),0,1):0;
                float radius=slider?Math.Min(7,Math.Min(h,w)/2):0;
                float extent=(w-2*radius)*ratio;
                float thickness=Math.Min(h,slider?4:8);
                dc.FillRect(new Rect(x+radius,cy-thickness/2,w-2*radius,thickness),track);
                if (extent>0) dc.FillRect(new Rect(x+radius,cy-thickness/2,extent,thickness),accent);
                if (slider) dc.FillCircle(new Point(x+radius+extent,cy),radius,accent);
                return true;
            case "color":
                string color=_dom.FormValue(id);
                dc.FillRect(box,color.Length==7&&color[0]=='#'&&int.TryParse(color.AsSpan(1),NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture,out int rgb)?Color.FromRgb((byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb):Color.Black);
                return true;
            case "button": case "submit": case "reset": case "file":
                var label = ChoiceLabel(id,kind=="file"?"\u9009\u62e9\u6587\u4ef6    \u672a\u9009\u62e9\u6587\u4ef6":ButtonText(id),style);
                if (style.Background.IsTransparent)dc.FillRect(kind=="file"?new Rect(x,y,style.FontSize*4+12,h):box,track);
                label.Layout.Paint(dc,new Point(kind=="file"?x+5:cx-label.Width/2,cy-label.Layout.Height/2),new Paint(ink));
                return true;
            case "date":
                float side=Math.Min(16,Math.Min(w,h));
                dc.FillRect(new Rect(box.Right-side,cy-side/2,side,side),ink);
                if (side>5)dc.FillRect(new Rect(box.Right-side+1,cy-side/2+4,side-2,side-5),Color.White);
                dc.ClipRect(new Rect(x,y,w-side,h));
                return false;
            case "select":
                int rows=SelectRows(id),chosen=_dom.SelectedOption(id),index=0;
                bool multiple=_dom.Attribute(id,"multiple")!=null;
                float line=rows==1?h:Math.Max(16,style.LineHeight);
                int total=0;
                foreach (int option in _dom.Options(id))
                {
                    if (_dom.Attribute(option,"hidden")!=null) continue;
                    total++;
                    if (index>=rows || rows==1 && option!=chosen) continue;
                    float top=y+line*index++;
                    bool selected=rows>1 && (multiple?_dom.Checked(option):chosen==option);
                    if (selected) dc.FillRect(new Rect(x,top,w,line),accent);
                    var text=ChoiceLabel(option,OptionLabel(option),style);
                    text.Layout.Paint(dc,new Point(x+3,top+(line-text.Layout.Height)/2),
                        new Paint(selected?Color.White:_dom.OptionDisabled(option)?ink.WithAlpha(.5f):ink));
                }
                if (rows==1)
                {
                    for(int i=0;i<4;i++)dc.FillRect(new Rect(box.Right-13+i,cy-2+i,7-i*2,1),ink);
                }
                else if(total>rows)
                {
                    dc.FillRect(new Rect(box.Right-10,y,10,h),track);
                    dc.FillRect(new Rect(box.Right-9,y+1,8,Math.Max(4,(h-2)*rows/total)),accent);
                }
                return true;
            default: return false;
        }

        static float Read(string? text,float fallback) => float.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out float number)
            && float.IsFinite(number) ? Math.Clamp(number,-1e20f,1e20f) : fallback;
    }
}
