using System.Globalization;
using System.Text;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Text;

namespace Shone.Html5;

public sealed partial class LayoutTree
{
    private string InputType(int id) => _dom.Attribute(id, "type")?.ToLowerInvariant() ?? "text";

    private readonly Dictionary<int, int> _selectStart = [];
    private readonly Dictionary<int, List<int>> _visibleOptions = [];

    public bool ChangeChoice(int id, Point? click, string? key = null)
    {
        Ensure(true);
        if (!HasBox(id) || _dom.Disabled(id)) return false;
        if (_dom.Tag(id) == "input" && InputType(id) == "range") return ChangeRange(id, click, key);
        if (_dom.Tag(id) != "select" || !_visibleOptions.TryGetValue(id, out var options) || options.Count == 0)
            return false;
        int rows = SelectRows(id), selected = _dom.SelectedOption(id), current = options.IndexOf(selected);
        bool listBox = IsListBox(id, rows);
        int start = Math.Clamp(_selectStart.GetValueOrDefault(id), 0, Math.Max(0, options.Count - rows));
        int next;
        if (click is { } point && listBox)
        {
            if (!InversePoint(VisualMatrix(id), ref point)) return false;
            var style = _boxes[id].Style;
            float top = Bounds(id).Y + style.PaddingTop;
            int row = (int)MathF.Floor((point.Y - top) / SelectRowHeight(style));
            if (row < 0 || row >= rows) return false;
            next = start + row;
        }
        else
        {
            int direction = key is "ArrowUp" or "ArrowLeft" or "End" ? -1 : 1;
            next = key switch
            {
                "Home" => 0, "End" => options.Count - 1,
                _ => current < 0 ? (direction < 0 ? options.Count - 1 : 0) : current + direction
            };
            for (int n = 0; n < options.Count; n++, next += direction)
            {
                if (click.HasValue && next == options.Count) next = 0;
                if ((uint)next >= options.Count || !_dom.OptionDisabled(options[next])) break;
            }
        }
        if ((uint)next >= options.Count || _dom.OptionDisabled(options[next])) return false;
        int choice = options[next];
        if (_dom.Attribute(id, "multiple") != null && click.HasValue)
            _dom.SetChecked(choice, !_dom.Checked(choice));
        else
        {
            if (choice == selected) return false;
            foreach (int option in _dom.Options(id))
                if (option == choice || _dom.Checked(option)) _dom.SetChecked(option, option == choice);
        }
        if (listBox) SetChoiceStart(id, Math.Clamp(start, Math.Max(0, next - rows + 1), next));
        return true;
    }

    private bool ChangeRange(int id, Point? click, string? key)
    {
        static double Number(string? value, double fallback) =>
            double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) && double.IsFinite(n)
                ? Math.Clamp(n, -1e20, 1e20) : fallback;
        double min = Number(_dom.Attribute(id, "min"), 0), max = Number(_dom.Attribute(id, "max"), 100);
        if (max <= min) return false;
        double old = Number(_dom.FormValue(id), (min + max) / 2);
        string? stepText = _dom.Attribute(id, "step");
        double step = Number(stepText, 1);
        if (step <= 0) step = 1;
        double value;
        if (click is { } point)
        {
            if (!InversePoint(VisualMatrix(id), ref point)) return false;
            var bounds = Bounds(id);
            var style = _boxes[id].Style;
            double width = bounds.Width - style.PaddingLeft - style.PaddingRight;
            double height = bounds.Height - style.PaddingTop - style.PaddingBottom;
            double radius = Math.Min(7, Math.Min(width, height) / 2);
            if (width <= radius * 2) return false;
            value = min + (max - min) * (point.X - bounds.Left - style.PaddingLeft - radius) / (width - 2 * radius);
        }
        else value = key switch
        {
            "Home" => min, "End" => max, "ArrowLeft" or "ArrowDown" => old - step, _ => old + step
        };
        if (!string.Equals(stepText, "any", StringComparison.OrdinalIgnoreCase))
        {
            double steps = (Math.Clamp(value, min, max) - min) / step;
            if (!double.IsFinite(steps)) return false;
            value = min + Math.Min(Math.Floor((max - min) / step + 1e-10), Math.Floor(steps + .5)) * step;
        }
        value = Math.Clamp(value, min, max);
        if (value == old) return false;
        _dom.SetFormValue(id, value.ToString("G15", CultureInfo.InvariantCulture));
        return true;
    }

    public bool ScrollChoices(int id, float delta, bool pages)
    {
        if (id <= 0 || delta == 0 || !float.IsFinite(delta) || !_visibleOptions.TryGetValue(id, out var options)) return false;
        int rows = SelectRows(id);
        if (!IsListBox(id, rows) || options.Count <= rows || _dom.Disabled(id)) return false;
        int first = Math.Clamp(_selectStart.GetValueOrDefault(id), 0, options.Count - rows);
        float lines = pages ? delta * rows : delta / SelectRowHeight(_boxes[id].Style);
        int next = (int)Math.Clamp(first + Math.Sign(delta) * Math.Max(1, MathF.Round(Math.Abs(lines))), 0, options.Count - rows);
        return SetChoiceStart(id, next);
    }

    private bool SetChoiceStart(int id, int next)
    {
        if (_selectStart.GetValueOrDefault(id) == next) return false;
        _selectStart[id] = next;
        ChangedPixels(id);
        Scrolled?.Invoke(id);
        return true;
    }

    private int SelectRows(int id) => int.TryParse(_dom.Attribute(id,"size"),out int size) && size>0
        ? Math.Min(1024,size) : _dom.Attribute(id,"multiple")!=null ? 4 : 1;

    private bool IsListBox(int id, int rows) => rows > 1 || _dom.Attribute(id, "multiple") != null;

    // A list option accommodates the taller fallback font and one pixel
    // of bottom padding. Use the same pitch for paint, scroll and hit tests.
    private static float SelectRowHeight(in BoxStyle style) => Math.Max(style.LineHeight, style.FontSize * 1.37f) + 1;

    private float ControlBaseline(int id, string tag, in BoxStyle style, float height)
    {
        if (tag == "select" && IsListBox(id, SelectRows(id)))
            return Math.Max(0, height - style.PaddingBottom - InlineMetrics(style).Below);
        string type = tag == "input" ? InputType(id) : "";
        if (tag == "input")
        {
            switch (type)
            {
                case "radio": case "checkbox": return float.NaN;
                case "range": return height;
                case "color": return Math.Max(0, height - 6); // bottom of the inset swatch
            }
        }
        float mid = (height + style.PaddingTop - style.PaddingBottom) / 2;
        float offset = style.FontSize * .35f;
        if (tag == "input" && type is not ("button" or "submit" or "reset" or "file") &&
            _controlText.TryGetValue(id, out var entry) && entry.Layout.LineCount > 0)
        {
            var line = entry.Layout.GetLine(0);
            // The native editor aligns its baseline to a device pixel even
            // when the centered line box has a fractional CSS height.
            float scale = Dpr > 0 ? Dpr : 1;
            offset = MathF.Round(line.Baseline * scale) / scale - line.Height / 2;
            // The editor's value can use a taller fallback face than its UA
            // font. A placeholder is painted separately from the empty value.
            int index = entry.Value.AsSpan().IndexOfAnyExceptInRange('\0', '\x7f');
            if (index >= 0 && _dom.FormValue(id).Length > 0 && Rune.TryGetRuneAt(entry.Value, index, out var scalar))
            {
                var font = Font(style);
                var names = font.FontFamilies.Count == 0 ? _text.DefaultFontFamilies : font.FontFamilies;
                var query = new FontQuery(names, font.FontWeight, font.FontStyle);
                if (_text.Fonts.Match(query)?.TryGetGlyph(scalar.Value, out _) != true &&
                    _text.Fonts.Fallback(scalar.Value, query, font.Locale) is { } fallback)
                {
                    var metrics = fallback.Metrics;
                    offset = Math.Max(offset, (metrics.Ascender + metrics.Descender) * metrics.GetScale(font.FontSize) / 2);
                }
            }
        }
        return Math.Clamp(mid + offset, 0, height);
    }

    private string OptionLabel(int option) => _dom.Attribute(option,"label") ?? _dom.TextContent(option).Trim();

    private ControlText ChoiceLabel(int id, string value, BoxStyle style, Dictionary<int, ControlText>? cache = null)
    {
        cache ??= _controlText;
        if (cache.TryGetValue(id, out var entry) && entry.Value == value && entry.Style == style) return entry;
        var layout = LayoutText(value, style with { WhiteSpace = WhiteSpace.NoWrap }, 1_000_000);
        _paragraphs++;
        return cache[id] = new(value, style, layout.Width, layout);
    }

    private void MeasureControl(int id, BoxStyle s, ref float? width, ref float? height)
    {
        string tag = _dom.Tag(id);
        if (tag == "select")
        {
            float longest = 0;
            int selectRows = SelectRows(id);
            bool listBox = IsListBox(id, selectRows);
            bool fitSelection = !listBox && s.Options?.Get("field-sizing") == "content";
            int selected = fitSelection ? _dom.SelectedOption(id) : -1;
            if (!_visibleOptions.TryGetValue(id, out var options)) _visibleOptions[id] = options = [];
            options.Clear();
            foreach (int option in _dom.Options(id))
            {
                int group = _dom.Parent(option);
                if (_dom.Attribute(option,"hidden") != null ||
                    _dom.Tag(group) == "optgroup" && _dom.Attribute(group,"hidden") != null) continue;
                options.Add(option);
                if (!fitSelection || option == selected)
                    longest = Math.Max(longest,ChoiceLabel(option,OptionLabel(option),s).Width);
            }
            if (_selectStart.TryGetValue(id, out int start))
                _selectStart[id] = listBox ? Math.Min(start, Math.Max(0, options.Count - selectRows)) : 0;
            width ??= longest + (listBox ? 4 + ListScrollBarWidth(s) : s.Options?.Get("appearance") == "none" ? 6 : 22);
            height ??= listBox ? selectRows * SelectRowHeight(s) : Math.Max(s.LineHeight, s.FontSize * 1.23f);
            return;
        }
        if (tag is "progress" or "meter") { width ??= (tag == "meter" ? 5 : 10)*s.FontSize; height ??= s.FontSize; return; }
        if (tag == "input")
        {
            switch (InputType(id))
            {
                case "radio": case "checkbox": width ??= 13; height ??= 13; return;
                case "range": width ??= 129; height ??= 16; return;
                case "color": width ??= 50; height ??= 27; return;
                case "date": width ??= 9*s.FontSize; break;
                case "file":
                    width ??= 19 * s.FontSize;
                    // The file selector contains a native button, including
                    // its two-pixel vertical padding and border on each side.
                    height ??= Math.Max(s.LineHeight, s.FontSize * 1.17f) + 8;
                    return;
                case "button": case "submit": case "reset":
                    width ??= ChoiceLabel(id,ButtonText(id),s).Width;
                    height ??= s.LineHeight;
                    return;
            }
        }
        bool multiline = tag == "textarea";
        float columns = Dimension(id, multiline ? "cols" : "size") is > 0 and var count ? count : 20;
        if (s.Options?.Get("field-sizing") == "content" && (!width.HasValue || multiline && !height.HasValue))
        {
            string value = _dom.FormValue(id);
            if (!multiline && InputType(id) == "password") value = new string('\u2022', value.Length);
            if (value.Length == 0) value = _dom.Attribute(id, "placeholder") ?? "";
            if (multiline)
            {
                float padding = s.PaddingLeft + s.PaddingRight;
                float available = _boxes[id].Available;
                float lineWidth = width.HasValue ? width.Value - (s.BorderBox ? padding : 0) :
                    available - s.MarginLeft - s.MarginRight - padding;
                lineWidth = ClampSize(lineWidth, available, s.MinWidthSize, s.MaxWidthSize, s.BorderBox ? padding : 0);
                bool wrap = !string.Equals(_dom.Attribute(id, "wrap"), "off", StringComparison.OrdinalIgnoreCase);
                var layout = LayoutText(value, s with { WhiteSpace = wrap ? WhiteSpace.PreWrap : WhiteSpace.Pre },
                    Math.Max(1, lineWidth));
                _paragraphs++;
                width ??= Math.Max(1, MathF.Ceiling(layout.Width));
                height ??= Math.Max(s.LineHeight, layout.Height);
            }
            else width ??= Math.Max(1, MathF.Ceiling(ChoiceLabel(id, value, s).Width));
        }
        float rows = Dimension(id, "rows") is > 0 and var lines ? lines : 2;
        width ??= Dimension(id, "width") ?? TextFieldWidth(s, columns, multiline);
        height ??= Dimension(id, "height") ?? Math.Min(1000000, (multiline ? rows : 1) * s.LineHeight);
    }

    private float TextFieldWidth(in BoxStyle style, float columns, bool multiline)
    {
        // Size describes character slots, independent of the current value. Reserve
        // room for a wider final glyph or the vertical scrollbar only once per field.
        var font = Font(style);
        var names = font.FontFamilies.Count == 0 ? _text.DefaultFontFamilies : font.FontFamilies;
        var query = new FontQuery(names, font.FontWeight, font.FontStyle);
        float advance = font.FontSize * .5f, extra = 0;
        if (_text.Fonts.Match(query) is { } face && face.TryGetGlyph('0', out var zero))
        {
            float scale = face.Metrics.GetScale(font.FontSize);
            float measured = face.GetAdvance(zero) * scale;
            if (measured > 0) advance = measured;
            extra = Math.Max(0, face.Metrics.AdvanceWidthMax * scale - advance);
        }
        if (multiline) extra = ListScrollBarWidth(style);
        return Math.Min(1_000_000, MathF.Ceiling(columns * advance + extra));
    }

    private string ButtonText(int id) => _dom.FormValue(id) is { Length: > 0 } value ? value :
        InputType(id) switch { "submit"=>"Submit", "reset"=>"Reset", _=>"" };

    private bool PaintChoice(DrawingContext dc,int id,Rect box,BoxStyle style)
    {
        string kind = _dom.Tag(id) == "input" ? InputType(id) : _dom.Tag(id);
        var ink = style.Foreground;
        if (style.Options?.Get("appearance") == "none" && kind is "radio" or "checkbox" or "range" or "progress" or "meter") return true;
        var accent = !_dom.Disabled(id) ? style.Options?.Ink("accent-color") ?? Color.FromRgb(24,103,207) : Color.FromRgb(142,148,154);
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
                    bool mixed = _dom.Indeterminate(id);
                    dc.FillRect(box,check||mixed?accent:ink);
                    if (mixed)
                        dc.DrawLine(new Point(cx-d*.3f,cy),new Point(cx+d*.3f,cy),Color.White,new Stroke(Math.Max(1,d*.14f)));
                    else if (!check && d>2) dc.FillRect(new Rect(x+1,y+1,w-2,h-2),Color.White);
                    else if (check)
                    {
                        var stroke = new Stroke(Math.Max(1,d*.14f));
                        var bend = new Point(cx-d*.08f,cy+d*.22f);
                        dc.DrawLine(new Point(cx-d*.31f,cy),bend,Color.White,stroke);
                        dc.DrawLine(bend,new Point(cx+d*.31f,cy-d*.23f),Color.White,stroke);
                    }
                }
                return true;
            case "range": case "progress": case "meter":
                bool slider = kind=="range";
                float min=kind!="progress"?Read(_dom.Attribute(id,"min"),0):0;
                float max=Read(_dom.Attribute(id,"max"),slider?100:1);
                if (kind=="progress" && max<=0) max=1;
                float value=Read(slider?_dom.FormValue(id):_dom.Attribute(id,"value"),slider?(min+max)/2:0);
                if (kind=="meter")
                {
                    max = Math.Max(min, max);
                    float low = Math.Clamp(Read(_dom.Attribute(id,"low"),min),min,max);
                    float high = Math.Clamp(Read(_dom.Attribute(id,"high"),max),low,max);
                    float optimum = Math.Clamp(Read(_dom.Attribute(id,"optimum"),min/2+max/2),min,max);
                    int Band(float v) => v < low ? -1 : v > high ? 1 : 0;
                    accent = Math.Abs(Band(Math.Clamp(value,min,max))-Band(optimum)) switch
                    {
                        0 => Color.FromRgb(28,145,60), 1 => Color.FromRgb(224,167,21), _ => Color.FromRgb(197,50,45)
                    };
                }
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
            case "file":
                PaintFileButton(dc, id, box, style, track);
                return true;
            case "button": case "submit": case "reset":
                var label = ChoiceLabel(id,ButtonText(id),style);
                if (style.Background.IsTransparent)dc.FillRect(box,track);
                label.Layout.Paint(dc,new Point(cx-label.Width/2,cy-label.Layout.Height/2),new Paint(ink));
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
                bool listBox=rows>1 || multiple;
                float line=listBox?SelectRowHeight(style):h;
                if (!_visibleOptions.TryGetValue(id, out var options)) return true;
                int total = options.Count;
                int first = listBox ? Math.Clamp(_selectStart.GetValueOrDefault(id), 0, Math.Max(0, total - rows)) : 0;
                for (int i = first; i < total && index < rows; i++)
                {
                    int option = options[i];
                    if (!listBox && option != chosen) continue;
                    float top=y+line*index++;
                    bool selected=listBox && (multiple?_dom.Checked(option):chosen==option);
                    if (selected) dc.FillRect(new Rect(x,top,w,line),accent);
                    var text = _controlText.TryGetValue(option, out var cached) && cached.Style == style
                        ? cached : ChoiceLabel(option, OptionLabel(option), style);
                    text.Layout.Paint(dc,new Point(x+(listBox ? 2 : 3),top+(line-text.Layout.Height)/2),
                        new Paint(selected?Color.White:_dom.OptionDisabled(option)?ink.WithAlpha(.5f):ink));
                }
                if (listBox) PaintVerticalScrollBar(dc, id, box, box);
                else if (style.Options?.Get("appearance") != "none")
                {
                    for(int i=0;i<4;i++)dc.FillRect(new Rect(box.Right-13+i,cy-2+i,7-i*2,1),ink);
                }
                return true;
            default:
                if (style.Options?.Get("appearance") != "none" && SuggestionList(id) >= 0)
                {
                    for (int i = 0; i < 4; i++) dc.FillRect(new Rect(box.Right - 11 + i, cy - 2 + i, 7 - i * 2, 1), ink);
                    dc.ClipRect(new Rect(x, y, Math.Max(0, w - 15), h));
                }
                return false;
        }

        static float Read(string? text,float fallback) => float.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out float number)
            && float.IsFinite(number) ? Math.Clamp(number,-1e20f,1e20f) : fallback;
    }
}
