using System.Globalization;
using AwAUI;

namespace Shone.Html5;

internal readonly record struct ImageCandidate(string Source, float Density, CssPaintImage? Paint = null)
{
    // A data URL's comma is part of the URL. Only trailing commas separate descriptorless entries.
    internal static ImageCandidate Select(DomTree dom, int id, MediaViewport media)
    {
        if (dom.Tag(id) == "video") return new(dom.Attribute(id,"poster")?.Trim() ?? "", 1);
        var fallback = new ImageCandidate(dom.Attribute(id, "src")?.Trim() ?? "", 1);
        int source = id;
        int parent = dom.Parent(id);
        if (dom.Tag(parent) == "picture")
        {
            for (int i = dom.FirstChild(parent); i >= 0 && i != id; i = dom.NextSibling(i))
            {
                if (dom.Tag(i) != "source" || string.IsNullOrWhiteSpace(dom.Attribute(i,"srcset"))) continue;
                if (dom.Attribute(i,"type")?.Trim().ToLowerInvariant() is not (null or "" or "image/png" or
                    "image/jpeg" or "image/webp" or "image/gif" or "image/svg+xml")) continue;
                if (dom.Attribute(i,"media") is { Length: > 0 } condition &&
                    (condition.Length > 4096 || !MediaQuery.Parse(condition).Matches(media))) continue;
                source = i;
                break;
            }
        }
        var input = dom.Attribute(source, "srcset").AsSpan();
        if (input.IsEmpty || input.Length > 2_000_000) return fallback;
        const string spaces = " \t\n\r\f";
        float slot = Slot(dom.Attribute(source, "sizes") ?? dom.Attribute(id, "sizes"), media);
        bool widths = false, hasOne = false;
        ImageCandidate best = default;
        for (int count = 0; count < 64; count++)
        {
            input = input.TrimStart("," + spaces);
            if (input.IsEmpty) break;
            int end = input.IndexOfAny(spaces);
            if (end < 0) end = input.Length;
            var url = input[..end].TrimEnd(',');
            input = input[end..];
            float density = 1;
            if (url.Length == end)
            {
                int comma = input.IndexOf(',');
                if (comma < 0) comma = input.Length;
                var descriptor = input[..comma].Trim();
                input = input[comma..];
                if (!descriptor.IsEmpty)
                {
                    if (descriptor[^1] == 'w' && int.TryParse(descriptor[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out int pixels) && pixels > 0)
                    {
                        density = pixels / slot;
                        widths = true;
                    }
                    else if (descriptor[^1] != 'x' || !float.TryParse(descriptor[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out density)) continue;
                }
            }
            if (!(density >= .01f && density <= 65536)) continue;
            hasOne |= density == 1;
            if (Better(density)) best = new(url.ToString(), density);
        }
        if (best.Density == 0 || source == id && !widths && !hasOne && fallback.Source.Length != 0 && Better(1)) return fallback;
        return best;

        bool Better(float x) => best.Density < media.Dpr ? x > best.Density : x >= media.Dpr && x < best.Density;
    }

    private static float Slot(string? sizes, MediaViewport media)
    {
        if (sizes is { Length: <= 4096 })
            foreach (var range in sizes.AsSpan().Split(','))
            {
                var value = sizes.AsSpan(range).Trim();
                int split = value.LastIndexOf(')') + 1;
                if (split > 0 && !MediaQuery.Parse(value[..split].ToString()).Matches(media)) continue;
                value = value[split..].Trim();
                if (value.Length < 3 || !float.TryParse(value[..^2], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out float n)) continue;
                float px = value[^2..] switch { "vw" => n * media.Width / 100, "px" => n, _ => 0 };
                if (px is > 0 and <= 1_000_000) return px;
            }
        return media.Width;
    }
}

internal sealed partial class DomTree
{
    internal event Action<int>? ImageDisconnected;
    internal bool IsSvg(int id) => Exists(id) && At(id).Svg;
    internal int CreateSvgElement(string tag)
    {
        int id = CreateElement(tag);
        At(id).Svg = true;
        return id;
    }

    // Only current requests and undelivered results are represented. An older batch
    // cannot fire after a callback detaches an image or changes its source.
    internal sealed class ImageState(ImageCandidate candidate)
    {
        internal ImageCandidate Candidate { get; } = candidate;
        internal Size Natural { get; set; }
        internal bool Complete { get; set; }
    }
    internal readonly Dictionary<int, ImageState> ImageStates = [];
    internal Dictionary<int, ImageState> ImageEvents = [];
    internal readonly HashSet<int> DeferredImages = [];
    internal int PendingImages;
    internal ImageState? ImageInfo(int id) => ImageStates.GetValueOrDefault(id);
}
