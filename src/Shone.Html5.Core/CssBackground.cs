namespace Shone.Html5;

[Flags]
internal enum BackgroundRepeat { Both=0, StopX=1, StopY=2, None=3 }
internal readonly record struct BackgroundSize(ObjectFit Fit,float Width,float Height,bool RelativeX,bool RelativeY);
internal sealed record CssPictureLayer(ImageCandidate Candidate, CssPictureLayer? Below);
internal sealed record CssBackdrop(ImageCandidate Candidate,ObjectPlacement Position,BackgroundSize Size,BackgroundRepeat Repeat,
    CssPictureLayer? Below = null)
{
    internal string ImageText()
    {
        static string Url(string source) => "url(\"" + source.Replace("\"", "\\\"") + "\")";
        if (Candidate.Paint != null) return Candidate.Source;
        if (Below == null) return Url(Candidate.Source);
        var text = new System.Text.StringBuilder(Url(Candidate.Source));
        for (var layer = Below; layer != null; layer = layer.Below)
            text.Append(", ").Append(Url(layer.Candidate.Source));
        return text.ToString();
    }
}
internal sealed record CssPaintImage(string Name, string[] Arguments);

internal sealed partial class CssCascade
{
    // Positive image indices are gradients. Negative ones refer to a retained list
    // of candidates so a DPR change can choose again without recompiling the CSS.
    private readonly List<ImageCandidate[]> _imageSets=[];
    private readonly Dictionary<string,int> _imageSetIds=new(StringComparer.Ordinal);
    private List<int[]>? _pictureStacks;
    private int _imageSetBytes;
    internal bool InheritsBackground { get; private set; }

    private static bool IsPicture(ReadOnlySpan<char> token) =>
        token.StartsWith("url(",StringComparison.OrdinalIgnoreCase) ||
        token.StartsWith("paint(",StringComparison.OrdinalIgnoreCase) ||
        token.StartsWith("image-set(",StringComparison.OrdinalIgnoreCase) ||
        token.StartsWith("-webkit-image-set(",StringComparison.OrdinalIgnoreCase) ||
        token.StartsWith("-moz-image-set(",StringComparison.OrdinalIgnoreCase);

    // A null owner validates CSS.supports without retaining an image slot.
    private static int Picture(ReadOnlySpan<char> token, CssCascade? owner)
    {
        if (!token.EndsWith(")") || token.Length>524288) return 0;
        string key=token.ToString();
        if (owner != null && owner._imageSetIds.TryGetValue(key,out int slot)) return slot;
        int bytes=System.Text.Encoding.UTF8.GetByteCount(key);
        if (owner != null && (owner._imageSets.Count>=1024 || bytes>2097152-owner._imageSetBytes)) return 0;
        if (token.StartsWith("paint(", StringComparison.OrdinalIgnoreCase))
        {
            if (token.Length > 8192) return 0;
            var input = token[6..^1].Trim();
            int cut = FindTopLevel(input, ",");
            var name = input[..cut].Trim();
            if (name.IsEmpty || name.Length > 128 || char.IsAsciiDigit(name[0]) || name.SequenceEqual("-") ||
                name.Length > 1 && name[0] == '-' && char.IsAsciiDigit(name[1])) return 0;
            foreach (char c in name)
                if (!char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-') && c < 128) return 0;
            if (name.ToString().ToLowerInvariant() is "none" or "default" or "initial" or "inherit" or "unset" or "revert" or "revert-layer") return 0;
            List<string> args = [];
            while (cut < input.Length)
            {
                input = input[(cut+1)..].Trim();
                cut = FindTopLevel(input, ",");
                var part = input[..cut].Trim();
                if (part.IsEmpty || args.Count >= 32) return 0;
                args.Add(part.ToString());
            }
            if (owner == null) return -1;
            owner._imageSets.Add([new ImageCandidate(key, 1, new(name.ToString(), args.ToArray()))]);
            owner._imageSetBytes += bytes;
            return owner._imageSetIds[key] = -owner._imageSets.Count;
        }
        bool single=token.StartsWith("url(",StringComparison.OrdinalIgnoreCase);
        var items=single ? token : token[(token.IndexOf('(')+1)..^1];
        List<ImageCandidate> options=[];
        for(int n=0;n<64 && !items.IsEmpty;n++)
        {
            int split=FindTopLevel(items,",");
            if(single && split!=items.Length)return 0;
            var item=items[..split].Trim();
            items=split==items.Length?default:items[(split+1)..];
            int end=FindTopLevel(item,Whitespace);
            var src=item[..end];
            if(src.StartsWith("url(",StringComparison.OrdinalIgnoreCase) && src.EndsWith(")"))
                src=src[4..^1].Trim();
            else if(src.IsEmpty || src[0] is not ('\'' or '"'))continue;
            if(src.Length>1 && src[0] is '\'' or '"' && src[^1]==src[0])
            {
                if(src[1..^1].Contains(src[0]))continue;
                src=src[1..^1];
            }
            else if(src.ContainsAny(Whitespace) || src.ContainsAny("'\"()"))continue;
            if(src.IsEmpty || src.TrimStart().StartsWith("#") || src.Contains('\\') || src.ContainsAny("\r\n\f"))continue;
            var descriptors=item[end..].Trim();
            if(single && !descriptors.IsEmpty)return 0;
            float density=1;
            bool typed=false,scaled=false,valid=true;
            while(!descriptors.IsEmpty)
            {
                int len=FindTopLevel(descriptors,Whitespace);
                if(len>128){valid=false;break;}
                var d=descriptors[..len].ToString().ToLowerInvariant().AsSpan();
                descriptors=descriptors[len..].TrimStart();
                if(!typed && d.StartsWith("type(") && d.EndsWith(")"))
                {
                    typed=true;
                    if(d[5..^1].Trim().Trim("'\"") is "image/png" or "image/gif" or "image/jpeg" or "image/webp" or "image/svg+xml") continue;
                }
                else if(!scaled)
                {
                    scaled=true;
                    int suffix=d.EndsWith("dppx") || d.EndsWith("dpcm")?4:d.EndsWith("dpi")?3:d.EndsWith("x")?1:0;
                    if(suffix>0 && Number(d[..^suffix],out density))
                    {
                        density*=d.EndsWith("dpcm")?2.54f/96:d.EndsWith("dpi")?1f/96:1;
                        if(density is >0 and <=1024 && float.IsFinite(1_000_000f/density))continue;
                    }
                }
                valid=false;break;
            }
            if(valid) options.Add(new(src.ToString(),density));
        }
        if(options.Count==0)return 0;
        if (owner == null) return -1;
        owner._imageSets.Add(options.ToArray());
        owner._imageSetBytes+=bytes;
        return owner._imageSetIds[key]=-owner._imageSets.Count;
    }

    // A top-level comma separates layers. Commas within a data URL or an
    // image-set belong to a single layer and must survive until Picture().
    private static void ParsePictureStack(ReadOnlySpan<char> value, bool shorthand, ulong rank,
        Span<Declaration> block, CssCascade? owner)
    {
        Span<int> indices = stackalloc int[16];
        int count = 0;
        while (true)
        {
            int end = FindTopLevel(value, ",");
            var item = value[..end].Trim();
            if (count == indices.Length || !IsPicture(item) || item.StartsWith("paint(", StringComparison.OrdinalIgnoreCase))
                return;
            int index = Picture(item, owner);
            if (index == 0) return;
            indices[count++] = index;
            if (end == value.Length) break;
            value = value[(end + 1)..];
        }

        int stack = 0;
        if (owner != null)
        {
            var stacks = owner._pictureStacks ??= [];
            while (stack < stacks.Count && !indices[..count].SequenceEqual(stacks[stack])) stack++;
            if (stack >= 256) return;
            if (stack == stacks.Count) stacks.Add(indices[..count].ToArray());
        }
        if (shorthand)
        {
            ResetBackground(Unit.Initial, rank, block);
            ParseDeclaration("background-color", "transparent", rank, block, owner);
        }
        Put(block, Property.Image, rank, new() { Number = indices[0] });
        // As with Image, negative layer indices address pictures, positive gradients.
        Put(block, Property.ImageLayers, rank, new() { Number = -stack - 1 });
    }

    private static bool ParseBackground(ReadOnlySpan<char> key,ReadOnlySpan<char> value,ulong rank,Span<Declaration> block,CssCascade? owner)
    {
        if(owner != null && value.Equals("inherit",StringComparison.OrdinalIgnoreCase))owner.InheritsBackground=true;
        if (key is "background" or "background-image" && value.Length <= 524288 &&
            IsPicture(value) && value.Contains(',') && FindTopLevel(value, ",") < value.Length)
        {
            ParsePictureStack(value, key is "background", rank, block, owner);
            return true;
        }
        if(key is "background-image")
        {
            if(!IsPicture(value))return false;
            int index=Picture(value,owner);
            if(index!=0)
            {
                Put(block,Property.Image,rank,new(){Number=index});
                Put(block,Property.ImageLayers,rank,default);
            }
            return true;
        }
        if(key is "background")
        {
            if(value.Length<=512 && !value.Contains("url(",StringComparison.OrdinalIgnoreCase) &&
                !value.Contains("paint(",StringComparison.OrdinalIgnoreCase) &&
                !value.Contains("image-set(",StringComparison.OrdinalIgnoreCase))
            {
                var text=value.ToString().ToLowerInvariant().AsSpan();
                if(text is "inherit" or "unset" or "none" or "initial" || text.Contains("gradient(",StringComparison.Ordinal) ||
                    TryColor(text,out _,current:AwAUI.Color.Black))
                {
                    ResetBackground(text is "inherit"?Unit.Inherit:Unit.Initial,rank,block);
                    return false;
                }
            }
            if(value.Length>524288)return true;
            string position="",size="",repeat="",color="transparent";
            bool sizing=false,hasImage=false;
            int index=0;
            for(int n=0;!value.IsEmpty;n++)
            {
                if(n==12)return true;
                if(value[0]=='/')
                {
                    if(sizing||position=="")return true;
                    sizing=true;value=value[1..].TrimStart();continue;
                }
                int end=FindTopLevel(value,"/ \t\n\r\f");
                var item=value[..end];
                value=value[end..].TrimStart();
                if(IsPicture(item))
                {
                    if(hasImage || (index=Picture(item,owner))==0)return true;
                    hasImage=true;continue;
                }
                if(item.Length>512)return true;
                string word=item.ToString().ToLowerInvariant();
                if(word=="none"&&!hasImage){hasImage=true;continue;}
                if(word is "repeat" or "no-repeat" or "repeat-x" or "repeat-y")
                    repeat=JoinWord(repeat,word);
                else if(TryColor(word,out _,current:AwAUI.Color.Black))color=word;
                else if(sizing)size=JoinWord(size,word);
                else position=JoinWord(position,word);
            }
            Declaration pos=default,dimensions=new(){Unit=Unit.Initial},tile=default;
            if(sizing&&size.Length==0)return true;
            if(sizing)dimensions.Unit=Unit.Px;
            if(position!=""&&!ParseObjectPosition(position,ref pos) ||
                sizing&&!BackgroundDimensions(size,ref dimensions) ||
                repeat!=""&&!BackgroundTiling(repeat,ref tile))return true;
            Put(block,Property.Image,rank,new(){Number=index});
            Put(block,Property.ImageLayers,rank,default);
            Put(block,Property.BackgroundX,rank,pos);
            Put(block,Property.BackgroundY,rank,pos);
            Put(block,Property.BackgroundSize,rank,dimensions);
            Put(block,Property.BackgroundRepeat,rank,tile);
            ParseDeclaration("background-color",color,rank,block,owner);
            return true;
        }
        if(key is not ("background-position" or "background-position-x" or "background-position-y" or
            "background-repeat" or "background-size") || value.Length>128)return false;
        string lower=value.ToString().ToLowerInvariant();
        Declaration result=new(){Unit=lower switch{"inherit"=>Unit.Inherit,"initial" or "unset"=>Unit.Initial,_=>Unit.Px}};
        bool wide=result.Unit!=Unit.Px;
        if(key is "background-repeat")
        {
            if(wide||BackgroundTiling(lower,ref result))Put(block,Property.BackgroundRepeat,rank,result);
        }
        else if(key is "background-size")
        {
            if(wide||BackgroundDimensions(lower,ref result))Put(block,Property.BackgroundSize,rank,result);
        }
        else
        {
            if(key is "background-position-y")lower="center "+lower;
            if(wide||ParseObjectPosition(lower,ref result))
            {
                if(key is not "background-position-y")Put(block,Property.BackgroundX,rank,result);
                if(key is not "background-position-x")Put(block,Property.BackgroundY,rank,result);
            }
        }
        return true;
        static string JoinWord(string start,string next)=>start.Length==0?next:start+" "+next;
    }

    private static void ResetBackground(Unit unit,ulong rank,Span<Declaration> block)
    {
        Put(block,Property.Image,rank,new(){Unit=unit});
        Put(block,Property.ImageLayers,rank,new(){Unit=unit});
        for(Property p=Property.BackgroundX;p<=Property.BackgroundSize;p++)Put(block,p,rank,new(){Unit=unit});
    }
    private static bool BackgroundTiling(string value,ref Declaration tile)
    {
        tile.Number=value switch
        {
            "repeat" or "repeat repeat"=>0,"no-repeat repeat" or "repeat-y"=>1,
            "repeat no-repeat" or "repeat-x"=>2,"no-repeat" or "no-repeat no-repeat"=>3,_=>-1
        };
        return tile.Number>=0;
    }
    private static bool BackgroundDimensions(ReadOnlySpan<char> value,ref Declaration size)
    {
        if(value is "cover" or "contain"){size.Unit=value is "cover"?Unit.MaxContent:Unit.MinContent;return true;}
        int i=FindTopLevel(value,Whitespace);
        return Part(value[..i],out size.Number,out size.FractionX)&&Part(value[i..].Trim(),out size.Y,out size.FractionY);
        static bool Part(ReadOnlySpan<char> s,out float n,out float relative)
        {
            relative=0;n=-1;
            if(s.IsEmpty||s is "auto")return true;
            if(s.EndsWith("%")){relative=1;s=s[..^1];}
            else if(s.EndsWith("px"))s=s[..^2];
            else if(s is not "0")return false;
            return Number(s,out n)&&n>=0;
        }
    }

    private ImageCandidate SelectPicture(int index)
    {
        ImageCandidate selected = default;
        foreach (var option in _imageSets[-index - 1])
            if (selected.Density == 0 || (selected.Density < _dpr ? option.Density > selected.Density :
                option.Density >= _dpr && option.Density < selected.Density)) selected = option;
        return selected;
    }

    private CssBackdrop? ComputeBackdrop(ReadOnlySpan<Declaration> values,CssBackdrop? parent)
    {
        var image=values[(int)Property.Image];
        ImageCandidate selected;
        CssPictureLayer? below = null;
        if(image.Unit==Unit.Inherit && parent!=null)
        {
            selected = parent.Candidate;
            below = parent.Below;
        }
        else if(image.Number<0 && -image.Number<=_imageSets.Count)
        {
            selected = SelectPicture((int)image.Number);
            int stack = -(int)values[(int)Property.ImageLayers].Number;
            if (_pictureStacks != null && stack > 0 && stack <= _pictureStacks.Count)
            {
                int[] indices = _pictureStacks[stack - 1];
                for (int i = indices.Length - 1; i > 0; i--)
                    below = new(SelectPicture(indices[i]), below);
            }
        }
        else return null;
        var x=values[(int)Property.BackgroundX];var y=values[(int)Property.BackgroundY];
        var s=values[(int)Property.BackgroundSize];var r=values[(int)Property.BackgroundRepeat];
        var pos=parent?.Position??default;
        var size=s.Unit switch
        {
            Unit.MinContent=>new BackgroundSize(ObjectFit.Contain,0,0,false,false),
            Unit.MaxContent=>new BackgroundSize(ObjectFit.Cover,0,0,false,false),
            Unit.Inherit=>parent?.Size??default,
            _=>s.Rank==0||s.Unit==Unit.Initial?default:new BackgroundSize(ObjectFit.None,s.Number,s.Y,s.FractionX!=0,s.FractionY!=0)
        };
        return new(selected,new(x.Unit==Unit.Inherit?pos.Fx:x.FractionX,y.Unit==Unit.Inherit?pos.Fy:y.FractionY,
            x.Unit==Unit.Inherit?pos.X:x.Number,y.Unit==Unit.Inherit?pos.Y:y.Y),size,
            r.Unit==Unit.Inherit?parent?.Repeat??default:(BackgroundRepeat)r.Number, below);
    }
}
