using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    // One immutable copy per live Blob, shared by every URL naming it. Consumers
    // can retain an already-open snapshot if the page subsequently revokes a URL.
    private sealed class ObjectUrlData(int key, string type, ReadOnlyMemory<byte> bytes)
    {
        internal readonly int Key = key;
        internal readonly string Type = type;
        internal readonly ReadOnlyMemory<byte> Bytes = bytes;
        internal int References;
    }

    private readonly Dictionary<int, ObjectUrlData> _objectUrlData = [];
    private readonly Dictionary<string, ObjectUrlData> _objectUrls = new(StringComparer.Ordinal);
    private int _objectUrlBytes;
    private long _nextObjectUrl;

    internal bool TryReadBlobUrl(string url, out ReadOnlyMemory<byte> body, out string type)
    {
        CheckOwner();
        int fragment = url.IndexOf('#');
        var key = fragment < 0 ? url.AsSpan() : url.AsSpan(0, fragment);
        if (_objectUrls.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(key, out var data))
        {
            body = data.Bytes;
            type = data.Type;
            return true;
        }
        body = default;
        type = "";
        return false;
    }

    private void BindBlobUrls(JsEngine engine)
    {
        string origin = _environment?.Invoke("origin") is { Length: > 0 } value ? value : "null";
        string prefix = "blob:" + origin + "/" + Guid.NewGuid().ToString("N") + "/";
        engine.SetFunction<string>("__page_blobPrefix", () => prefix);
        engine.SetFunction<int, bool>("__page_hasObjectUrl", _objectUrlData.ContainsKey);
        engine.SetFunction("__page_createObjectUrl", (ref JsCallContext context) =>
        {
            int key = context.GetInt32(0);
            string type = context.GetString(1)!;
            if (key is < 1 or > 256 || type.Length > 128 || _objectUrls.Count >= 256)
                throw context.TypeError("Blob URL limit exceeded.");
            if (!_objectUrlData.TryGetValue(key, out var data))
            {
                var bytes = ReadRequestBytes(ref context, 1 << 20);
                if (_objectUrlBytes + bytes.Length > 16 << 20)
                    throw context.TypeError("Blob URL byte budget exceeded.");
                data = new(key, type, bytes);
                _objectUrlData.Add(key, data);
                _objectUrlBytes += bytes.Length;
            }
            string url = prefix + checked(++_nextObjectUrl).ToString(System.Globalization.CultureInfo.InvariantCulture);
            _objectUrls.Add(url, data);
            data.References++;
            return url;
        });
        engine.SetFunction<string, bool>("__page_revokeObjectUrl", url =>
        {
            if (!_objectUrls.Remove(url, out var data)) return false;
            if (--data.References == 0)
            {
                _objectUrlData.Remove(data.Key);
                _objectUrlBytes -= data.Bytes.Length;
            }
            return true;
        });
        engine.SetFunction("__page_readObjectUrl", (ref JsCallContext context) =>
        {
            if (!TryReadBlobUrl(context.GetString(0)!, out var bytes, out var type)) return default;
            return context.CreateArray([bytes.Length, type, Convert.ToBase64String(bytes.Span)]);
        });
    }
}
