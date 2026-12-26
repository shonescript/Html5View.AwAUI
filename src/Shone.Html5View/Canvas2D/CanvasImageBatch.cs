using System.Runtime.CompilerServices;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
using AwAUI.UI;

namespace Shone.Html5;

// An optional, presentation-only optimization. Copies, pixel reads and exports
// always consume the original immutable canvas segments.
internal abstract class CanvasImageBatch : IDisposable
{
    private static readonly ConditionalWeakTable<UIHost, Func<CanvasImageBatch?>> Hosts = new();
    [ThreadStatic] private static Func<CanvasImageBatch?>? _current;
    private Func<CanvasImageBatch?>? _owner;

    internal static void Register(UIHost host, Func<CanvasImageBatch?> create) => Hosts.AddOrUpdate(host, create);

    internal readonly struct Scope(Func<CanvasImageBatch?>? previous) : IDisposable
    {
        public void Dispose() => _current = previous;
    }

    internal static Scope Enter(UIHost? host)
    {
        var previous = _current;
        _current = host != null && Hosts.TryGetValue(host, out var create) ? create : null;
        return new(previous);
    }

    internal static bool Candidate(List<DisplayList> segments, PixelSize size)
    {
        if (segments.Count != 1 || segments[0].CommandCount is < 512 or > 32768 ||
            (long)size.Width * size.Height is <= 0 or > 2_097_152) return false;
        var reader = segments[0].GetReader();
        while (reader.MoveNext())
        {
            if (reader.Op == DrawOp.Save)
                return reader.MoveNext() && reader.Op == DrawOp.Transform &&
                    reader.MoveNext() && reader.Op == DrawOp.DrawImage;
            if (reader.Op is not (DrawOp.DrawImage or DrawOp.PushLayer or DrawOp.PopLayer)) return false;
        }
        return false;
    }

    internal static DisplayList? TryDraw(List<DisplayList> segments, PixelSize size, ref CanvasImageBatch? batch)
    {
        if (_current == null || !Candidate(segments, size)) return null;
        if (batch?._owner != _current)
        {
            batch?.Dispose();
            batch = _current();
            if (batch == null) return null;
            batch._owner = _current;
        }
        return batch.Draw(segments[0], size);
    }

    protected abstract DisplayList? Draw(DisplayList segment, PixelSize size);
    public abstract void Dispose();
}
