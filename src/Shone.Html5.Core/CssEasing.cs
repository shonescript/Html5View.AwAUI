using System.Globalization;

namespace Shone.Html5;

// CSS and script timing functions share the same evaluator and input limits.
internal sealed record CssEasing(string Text, float[] Parameters)
{
    internal static readonly CssEasing Default = new("ease", []);
    internal static bool Parse(string text, out CssEasing result)
    {
        result = Default;
        if (text.Length > 1024) return false;
        text = text.Trim().ToLowerInvariant();
        if (text.Length == 0) return false;
        if (text is "linear" or "ease" or "ease-in" or "ease-out" or "ease-in-out" or "step-start" or "step-end")
        {
            result = new(text, []);
            return true;
        }
        int open = text.IndexOf('(');
        if (open <= 0 || !text.EndsWith(')')) return false;
        var args = text[(open + 1)..^1].Split(',', StringSplitOptions.TrimEntries);
        static bool Read(string token, out float n) =>
            float.TryParse(token,NumberStyles.Float,CultureInfo.InvariantCulture,out n) && float.IsFinite(n) && Math.Abs(n) <= 1000000;
        switch (text[..open])
        {
            case "cubic-bezier" when args.Length == 4:
                var values = new float[4];
                for (int i=0;i<4;i++) if (!Read(args[i],out values[i])) return false;
                if (values[0] is < 0 or > 1 || values[2] is < 0 or > 1) return false;
                result = new(text,values);
                return true;
            case "steps" when args.Length is 1 or 2:
                if (!int.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out int count) ||
                    count is < 1 or > 1000000) return false;
                int mode = (args.Length == 1 ? "end" : args[1]) switch
                {
                    "start" or "jump-start" => 1, "end" or "jump-end" => 0,
                    "jump-none" when count > 1 => 2, "jump-both" => 3, _ => -1
                };
                if (mode < 0) return false;
                result = new(text,[count,mode]);
                return true;
            case "linear" when args.Length is >= 2 and <= 128:
                List<float> points=[];
                float previous = float.NegativeInfinity;
                foreach (string arg in args)
                {
                    var parts = arg.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length is < 1 or > 3 || !Read(parts[0],out float y)) return false;
                    if (parts.Length == 1)
                    {
                        if (points.Count == 0) previous = 0;
                        points.Add(points.Count == 0 ? 0 : float.NaN);
                        points.Add(y);
                    }
                    for (int i=1;i<parts.Length;i++)
                    {
                        if (!parts[i].EndsWith('%') || !Read(parts[i][..^1],out float percent)) return false;
                        previous = Math.Max(previous,percent / 100);
                        points.Add(previous);
                        points.Add(y);
                    }
                }
                if (float.IsNaN(points[^2])) points[^2] = Math.Max(previous,1);
                int start=0;
                for (int i=2;i<points.Count;i+=2)
                {
                    if (float.IsNaN(points[i])) continue;
                    for (int k=start+2;k<i;k+=2)
                        points[k]=points[start]+(points[i]-points[start])*(k-start)/(i-start);
                    start=i;
                }
                result = new(text,points.ToArray());
                return true;
            default: return false;
        }
    }

    internal float Evaluate(float t)
    {
        var p = Parameters;
        if (p.Length == 0)
            return CssAnimation.Ease(Text switch
            {
                "linear"=>CssTiming.Linear, "ease-in"=>CssTiming.EaseIn, "ease-out"=>CssTiming.EaseOut,
                "ease-in-out"=>CssTiming.EaseInOut, "step-start"=>CssTiming.StepStart,
                "step-end"=>CssTiming.StepEnd, _=>CssTiming.Ease
            },t);
        if (Text.StartsWith("steps(",StringComparison.Ordinal))
        {
            float jumps=p[0]+(p[1]==2 ? -1 : p[1]==3 ? 1 : 0);
            return Math.Clamp((MathF.Floor(t*p[0])+(p[1] is 1 or 3 ? 1 : 0))/jumps,0,1);
        }
        if (Text.StartsWith("linear(",StringComparison.Ordinal))
        {
            int i=0;
            while (i+2<p.Length && p[i+2]<=t) i+=2;
            if (i+2==p.Length || t<=p[i]) return p[i+1];
            return p[i+1]+(p[i+3]-p[i+1])*(t-p[i])/(p[i+2]-p[i]);
        }
        static float Cubic(float u,float a,float b) => u*(3*(1-u)*((1-u)*a+u*b)+u*u);
        if (t is 0 or 1) return t;
        float lo=0,hi=1;
        for (int j=0;j<20;j++)
        {
            float mid=(lo+hi)*.5f;
            if (Cubic(mid,p[0],p[2]) < t) lo=mid; else hi=mid;
        }
        return Cubic((lo+hi)*.5f,p[1],p[3]);
    }
}
