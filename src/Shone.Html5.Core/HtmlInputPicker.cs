using Jaunt;

namespace Shone.Html5;

public readonly record struct HtmlInputSuggestion(string Value, string Label);

/// <summary>Snapshot supplied to a host picker. Complete the same request object on the document owner thread.</summary>
public sealed record HtmlInputPickerRequest(string Type, string Value, string Min, string Max, string Step,
    string Accept, string Capture, bool Multiple, bool Directory, IReadOnlyList<HtmlInputSuggestion> Suggestions)
{
    internal int Control { get; init; }
    internal int Revision { get; init; }
    /// <summary>Cancelled on replacement or document detachment.</summary>
    public CancellationToken Cancellation { get; internal init; }
}

/// <summary>Only the selected bytes, base name and optional directory-relative path are visible to scripts.</summary>
public sealed record HtmlInputFile(string Name, ReadOnlyMemory<byte> Bytes, string Type = "",
    DateTimeOffset? LastModified = null, string RelativePath = "");

/// <summary>Use Value for scalar controls and Files for a file control. Null completion means cancelled.</summary>
public sealed record HtmlInputPickerResult(string Value = "", IReadOnlyList<HtmlInputFile>? Files = null);

internal sealed partial class PageScript
{
    private HtmlInputPickerRequest? _pickerControl;
    private HtmlInputPickerResult? _pickerResult;

    internal bool QueueInputPicker(HtmlInputPickerRequest request, HtmlInputPickerResult? result)
    {
        CheckOwner();
        if (_pickerControl != null || _engine == null) return false;
        if (result != null)
        {
            if (request.Type != "file")
            {
                if (result.Value.Length > 65536 || result.Files is { Count: > 0 }) return false;
            }
            else if (result.Files is not { Count: > 0 } files) result = null;
            else
            {
                if (files.Count > 128 || files.Count > 1 && !request.Multiple && !request.Directory) return false;
                var snapshot = new HtmlInputFile[files.Count];
                int remaining = 4 << 20;
                for (int i = 0; i < snapshot.Length; i++)
                {
                    var file = files[i];
                    if (file.Name.Length is 0 or > 255 || file.Name is "." or ".." || file.Name.Any(char.IsControl) ||
                        file.Name.AsSpan().ContainsAny('\\', '/', ':') || file.Type.Length > 128 ||
                        file.Type.Any(static c => c is < ' ' or > '~') || file.Bytes.Length > 1 << 20 ||
                        file.Bytes.Length > remaining) return false;
                    string path = file.RelativePath;
                    if (path.Length > 0 && (!request.Directory || path.Length > 4096 || path.AsSpan().ContainsAny('\\', ':') ||
                        path.Any(char.IsControl) || !path.EndsWith("/" + file.Name, StringComparison.Ordinal) ||
                        path.Split('/').Any(static part => part is "" or "." or ".."))) return false;
                    remaining -= file.Bytes.Length;
                    snapshot[i] = file with { Bytes = file.Bytes.ToArray() };
                }
                result = new(Files: snapshot);
            }
        }
        _pickerControl = request;
        _pickerResult = result;
        _requestFrame!();
        return true;
    }

    private void DeliverInputPicker(JsEngine engine, DomTree dom)
    {
        if (_pickerControl is not { } request) return;
        try
        {
            int id = request.Control;
            if (dom.ComposedConnected(id) && dom.InputType(id) == request.Type && !dom.Disabled(id) &&
                dom.InputRevision(id) == request.Revision)
                DispatchEvent(engine, "@picker", id);
        }
        finally
        {
            _pickerResult = null;
            _pickerControl = null;
        }
    }

    private JsValue TakePickerResult(ref JsCallContext c)
    {
        if (_pickerResult is not { } result) return JsValue.Null;
        if (result.Files is not { } files) return result.Value;
        var values = new JsValue[files.Count];
        for (int i = 0; i < files.Count; i++)
        {
            var file = files[i];
            var chunks = new JsValue[(file.Bytes.Length + ChunkSize - 1) / ChunkSize];
            for (int j = 0; j < chunks.Length; j++)
            {
                int offset = j * ChunkSize;
                chunks[j] = Convert.ToBase64String(file.Bytes.Span.Slice(offset, Math.Min(ChunkSize, file.Bytes.Length - offset)));
            }
            values[i] = c.CreateArray([file.Name, file.Type, (double)(file.LastModified ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds(),
                file.RelativePath, c.CreateArray(chunks)]);
        }
        return c.CreateArray(values);
    }
}
