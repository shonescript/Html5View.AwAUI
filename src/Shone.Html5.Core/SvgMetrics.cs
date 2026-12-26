using System.Globalization;
using System.Numerics;

namespace Shone.Html5;

// Geometry in the queried element's user space. Descendant transforms are
// applied before measuring. No rendering, layout or external resource lookup.
internal sealed class SvgMetrics(DomTree? dom, double distance)
{
    private CssTrajectory? _trajectory;
    internal static bool TraceMotion(ReadOnlySpan<char> data, CssTrajectory trajectory)
    {
        var parser = new SvgMetrics(null, 0) { _trajectory = trajectory, _remaining = 1024 };
        return parser.Path(data, Matrix3x2.Identity) && trajectory.Valid;
    }

    private PagePath? _pathOutput;
    internal static void CopyPathData(DomTree dom,string input,PagePath target)
    {
        if (input.Length>131072) throw new InvalidOperationException("Path data budget exceeded.");
        var parser=new SvgMetrics(dom,0) { _pathOutput=target };
        parser.Path(input,Matrix3x2.Identity);
        if(parser._commands<0 || parser._remaining<0) throw new InvalidOperationException("Path complexity budget exceeded.");
    }
    private const int MaxPoints = 32768;
    private int _nodes = 512, _commands = 4096, _characters = 131072, _remaining = MaxPoints;
    private Vector2 _min = new(float.PositiveInfinity), _max = new(float.NegativeInfinity);
    private Vector2 _last, _sample;
    private bool _found;
    internal double Length { get; private set; }
    internal Vector2 Sample => _found ? _sample : _last;
    internal Vector2 Origin => _min.X > _max.X ? default : _min;
    internal Vector2 Size => _min.X > _max.X ? default : _max - _min;

    internal void Measure(int root) => Visit(root, Matrix3x2.Identity, 0);

    private void Visit(int id, Matrix3x2 matrix, int depth)
    {
        if (dom == null || --_nodes < 0 || depth > 32 || !dom.IsSvg(id)) return;
        string tag = dom.Tag(id);
        if (depth != 0)
        {
            if (tag is "defs" or "symbol" or "clippath" or "mask" || dom.Attribute(id, "display") == "none") return;
            if (dom.Attribute(id, "transform") is { } transform && Spend(transform.Length))
                matrix = Transform(transform) * matrix;
        }
        float Read(string name, float fallback = 0)
        {
            var value = dom.Attribute(id, name).AsSpan().Trim();
            if (value.EndsWith("px", StringComparison.OrdinalIgnoreCase)) value = value[..^2];
            return value.Length <= 64 && float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
                && float.IsFinite(n) ? Math.Clamp(n, -1e8f, 1e8f) : fallback;
        }
        Vector2 Map(float x, float y) => Vector2.Transform(new(x, y), matrix);
        switch (tag)
        {
            case "svg": case "g": case "a": case "switch": case "symbol": case "defs":
                if (depth > 0 && tag == "svg") matrix = Matrix3x2.CreateTranslation(Read("x"), Read("y")) * matrix;
                for (int child = dom.FirstChild(id); child >= 0 && _nodes > 0; child = dom.NextSibling(child))
                    Visit(child, matrix, depth + 1);
                break;
            case "line":
                Move(Map(Read("x1"), Read("y1")));
                Line(Map(Read("x2"), Read("y2")));
                break;
            case "rect": case "image": case "foreignobject":
            {
                float x = Read("x"), y = Read("y"), w = Read("width"), h = Read("height");
                if (w <= 0 || h <= 0) break;
                float rx = Math.Clamp(Read("rx", Read("ry")), 0, w / 2);
                float ry = Math.Clamp(Read("ry", Read("rx")), 0, h / 2);
                if (rx == 0 || ry == 0) rx = ry = 0;
                Move(Map(x + rx, y));
                Line(Map(x + w - rx, y));
                Corner(x + w - rx, y + ry, -1);
                Line(Map(x + w, y + h - ry));
                Corner(x + w - rx, y + h - ry, 0);
                Line(Map(x + rx, y + h));
                Corner(x + rx, y + h - ry, 1);
                Line(Map(x, y + ry));
                Corner(x + rx, y + ry, 2);
                void Corner(float cx, float cy, int quadrant)
                {
                    if (rx != 0) Ellipse(new(cx, cy), rx, ry, quadrant * Math.PI / 2, Math.PI / 2, matrix);
                }
                break;
            }
            case "circle": case "ellipse":
            {
                float rx = Read(tag == "circle" ? "r" : "rx"), ry = tag == "circle" ? rx : Read("ry");
                if (rx <= 0 || ry <= 0) break;
                float x = Read("cx"), y = Read("cy");
                Move(Map(x + rx, y));
                Ellipse(new(x, y), rx, ry, 0, Math.Tau, matrix);
                if (rx == ry && depth == 0) Length = Math.Tau * rx;
                break;
            }
            case "polyline": case "polygon":
            {
                var points = dom.Attribute(id, "points").AsSpan();
                if (!Spend(points.Length) || !Pair(ref points, out var first)) return;
                Move(Vector2.Transform(first, matrix));
                while (--_commands >= 0 && Pair(ref points, out var p)) Line(Vector2.Transform(p, matrix));
                if (tag == "polygon") Line(Vector2.Transform(first, matrix));
                break;
            }
            case "path":
                var data = dom.Attribute(id, "d").AsSpan();
                if (Spend(data.Length)) Path(data, matrix);
                break;
        }
    }

    private bool Spend(int n) => (_characters -= n) >= 0;

    private void Include(Vector2 p)
    {
        _min = Vector2.Min(_min, p);
        _max = Vector2.Max(_max, p);
    }

    private void Move(Vector2 p)
    {
        _trajectory?.AddPoint(p, true);
        _last=p;
        _pathOutput?.Command(CanvasAction.MoveTo,[p.X,p.Y]);
    }

    private void Line(Vector2 p)
    {
        if (_remaining-- <= 0 || !float.IsFinite(p.X + p.Y) || !float.IsFinite(_last.X + _last.Y)) return;
        _trajectory?.AddPoint(p, false);
        if (_pathOutput!=null)
        {
            _pathOutput.Command(CanvasAction.LineTo,[p.X,p.Y]);
            _last=p;
            return;
        }
        Include(_last);
        Include(p);
        double length = double.Hypot((double)p.X - _last.X, (double)p.Y - _last.Y);
        if (!_found && distance <= Length + length)
        {
            _sample = length == 0 ? _last : Vector2.Lerp(_last, p, (float)Math.Max(0, (distance - Length) / length));
            _found = true;
        }
        Length += length;
        _last = p;
    }

    private void Cubic(Vector2 a, Vector2 b, Vector2 c, Vector2 d, int depth)
    {
        if (_pathOutput!=null)
        {
            _pathOutput.Command(CanvasAction.BezierCurveTo,[b.X,b.Y,c.X,c.Y,d.X,d.Y]);
            _last=d;
            return;
        }
        if (_remaining <= 0) return;
        float polygon = Vector2.Distance(a,b) + Vector2.Distance(b,c) + Vector2.Distance(c,d);
        if (depth >= 12 || polygon - Vector2.Distance(a,d) <= .0001f)
        {
            Line(d);
            return;
        }
        var ab = (a+b)/2;
        var bc = (b+c)/2;
        var cd = (c+d)/2;
        var left = (ab+bc)/2;
        var right = (bc+cd)/2;
        var mid = (left+right)/2;
        Cubic(a,ab,left,mid,depth+1);
        Cubic(mid,right,cd,d,depth+1);
    }

    private void Ellipse(Vector2 center, float rx, float ry, double start, double sweep, Matrix3x2 matrix)
    {
        int n = 4 * Math.Clamp((int)Math.Ceiling(Math.Abs(sweep) * Math.Sqrt(Math.Max(rx,ry)) / 2), 8, 256);
        for (int i = 1; i <= n && _remaining > 0; i++)
        {
            (double sin, double cos) = Math.SinCos(start + i * sweep / n);
            var p = new Vector2(rx * (float)cos, ry * (float)sin);
            Line(Vector2.Transform(center + p, matrix));
        }
    }

    private void Arc(Vector2 from, Vector2 to, ReadOnlySpan<float> args, Matrix3x2 matrix)
    {
        double rx = Math.Abs(args[0]), ry = Math.Abs(args[1]);
        if (from == to) return;
        if (rx == 0 || ry == 0) { Line(Vector2.Transform(to, matrix)); return; }
        bool large = args[3] != 0, positive = args[4] != 0;
        var rotation = Matrix3x2.CreateRotation(args[2] * MathF.PI / 180);
        var half = Vector2.Transform((from - to)/2, Matrix3x2.CreateRotation(-args[2] * MathF.PI / 180));
        double u = half.X/rx, v = half.Y/ry, scale = Math.Max(1, double.Hypot(u,v));
        rx *= scale; ry *= scale; u /= scale; v /= scale;
        double k = Math.Sqrt(Math.Max(0, 1/(u*u+v*v) - 1)) * (large == positive ? -1 : 1);
        double x = k*v, y = -k*u;
        var center = (from+to)/2 + Vector2.Transform(new((float)(x*rx),(float)(y*ry)), rotation);
        double start = Math.Atan2(v-y,u-x);
        double delta = Math.Atan2(-v-y,-u-x) - start;
        if (positive && delta < 0) delta += Math.Tau;
        if (!positive && delta > 0) delta -= Math.Tau;
        if (_pathOutput!=null)
            _pathOutput.Command(CanvasAction.Ellipse,[center.X,center.Y,(float)rx,(float)ry,
                args[2]*MathF.PI/180,(float)start,(float)(start+delta),positive?0:1]);
        else Ellipse(default, (float)rx, (float)ry, start, delta, rotation * Matrix3x2.CreateTranslation(center) * matrix);
        _last = Vector2.Transform(to, matrix);
    }

    private bool Path(ReadOnlySpan<char> data, Matrix3x2 matrix)
    {
        char command = ' ', last = ' ';
        Vector2 current = default, first = default, control = default;
        Span<float> args = stackalloc float[7];
        while (!(data = data.TrimStart()).IsEmpty && --_commands >= 0 && _remaining > 0)
        {
            if (char.IsAsciiLetter(data[0])) { command = data[0]; data = data[1..]; }
            char code = char.ToUpperInvariant(command);
            if (last == ' ' && code != 'M') return false;
            int count = code switch
            {
                'M' or 'L' or 'T' => 2, 'H' or 'V' => 1, 'S' or 'Q' => 4,
                'C' => 6, 'Z' => 0, 'A' => 7, _ => -1
            };
            if (count < 0) return false;
            for (int i=0; i<count; i++)
            {
                if (code == 'A' && i is 3 or 4)
                {
                    data = data.TrimStart(" ,\r\n\t");
                    if (data.IsEmpty || data[0] is not ('0' or '1')) return false;
                    args[i] = data[0] - '0';
                    data = data[1..];
                }
                else if (!Number(ref data, out args[i])) return false;
            }
            Vector2 origin = char.IsAsciiLetterLower(command) ? current : default;
            Vector2 next = code switch
            {
                'Z' => first,
                'H' => new(origin.X + args[0], current.Y),
                'V' => new(current.X, origin.Y + args[0]),
                _ => origin + new Vector2(args[count-2], args[count-1])
            };
            var end = Vector2.Transform(next, matrix);
            switch (code)
            {
                case 'M':
                    Move(end); first = next;
                    command = command == 'M' ? 'L' : 'l';
                    break;
                case 'Z':
                    if (_pathOutput==null) Line(end);
                    else { _pathOutput.Command(CanvasAction.ClosePath,[]);_last=end; }
                    command = ' '; break;
                case 'C': case 'S':
                {
                    var b = code == 'C' ? origin + new Vector2(args[0],args[1]) :
                        last is 'C' or 'S' ? 2*current - control : current;
                    control = origin + new Vector2(args[count-4],args[count-3]);
                    Cubic(_last, Vector2.Transform(b,matrix), Vector2.Transform(control,matrix), end, 0);
                    break;
                }
                case 'Q': case 'T':
                {
                    control = code == 'Q' ? origin + new Vector2(args[0],args[1]) :
                        last is 'Q' or 'T' ? 2*current - control : current;
                    var b = Vector2.Transform(control,matrix);
                    Cubic(_last, (_last+2*b)/3, (end+2*b)/3, end, 0);
                    break;
                }
                case 'A': Arc(current,next,args,matrix); break;
                default: Line(end); break;
            }
            last = code;
            current = next;
        }
        return data.IsEmpty && _remaining > 0;
    }

    private static Matrix3x2 Transform(ReadOnlySpan<char> text)
    {
        var result = Matrix3x2.Identity;
        Span<float> args = stackalloc float[6];
        for (int i=0; i<32 && !(text = text.TrimStart(" ,\r\n\t")).IsEmpty; i++)
        {
            int open = text.IndexOf('('), close = text.IndexOf(')');
            if (open < 1 || close <= open) break;
            var data = text[(open+1)..close];
            int n = 0;
            while (n<6 && Number(ref data,out args[n])) n++;
            Matrix3x2 step = text[..open].Trim() switch
            {
                "translate" when n is 1 or 2 => Matrix3x2.CreateTranslation(args[0], n == 2 ? args[1] : 0),
                "scale" when n is 1 or 2 => Matrix3x2.CreateScale(args[0], n == 2 ? args[1] : args[0]),
                "rotate" when n is 1 or 3 => Matrix3x2.CreateRotation(args[0] * MathF.PI / 180,
                    n == 3 ? new(args[1], args[2]) : default),
                "skewX" when n == 1 => Matrix3x2.CreateSkew(args[0] * MathF.PI / 180, 0),
                "skewY" when n == 1 => Matrix3x2.CreateSkew(0, args[0] * MathF.PI / 180),
                "matrix" when n == 6 => new(args[0],args[1],args[2],args[3],args[4],args[5]),
                _ => Matrix3x2.Identity
            };
            result = step * result;
            text = text[(close+1)..];
        }
        return result;
    }

    private static bool Pair(ref ReadOnlySpan<char> text, out Vector2 point)
    {
        point = default;
        return Number(ref text, out point.X) && Number(ref text, out point.Y);
    }

    private static bool Number(ref ReadOnlySpan<char> text, out float value)
    {
        value = 0;
        text = text.TrimStart(" ,\r\n\t");
        if (text.IsEmpty) return false;
        int i = text[0] is '+' or '-' ? 1 : 0;
        while (i<text.Length && char.IsAsciiDigit(text[i])) i++;
        if (i<text.Length && text[i]=='.')
        {
            i++;
            while (i<text.Length && char.IsAsciiDigit(text[i])) i++;
        }
        if (i<text.Length && text[i] is 'e' or 'E')
        {
            i++;
            if (i<text.Length && text[i] is '+' or '-') i++;
            while (i<text.Length && char.IsAsciiDigit(text[i])) i++;
        }
        if (i is 0 or > 64 || !float.TryParse(text[..i], NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            || !float.IsFinite(value) || Math.Abs(value) > 1e8f) return false;
        text = text[i..];
        return true;
    }
}
