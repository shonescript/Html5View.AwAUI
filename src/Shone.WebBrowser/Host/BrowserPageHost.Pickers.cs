using AwAUI;
using AwAUI.Platform;
using AwAUI.Threading;
using AwAUI.UI;
using System.Globalization;

namespace Shone.Html5;

public sealed partial class BrowserPageHost
{
    // Each modal window has its own UI root and stylesheet registry.
    private sealed partial class DialogContent(string? themeStyle, Node content) : Component
    {
        protected override string GlobalStyleSheet => BrowserStyles.Controls;

        protected override Node Build() => new Div
        {
            Class = "shone-browser-ui shone-browser-dialog",
            Style = "height:100%;" + themeStyle,
            Children = [content]
        };
    }

    private void ConfigureInputPickers(HtmlDocument document, Window owner, IDispatcher dispatcher)
    {
        // Start a modal surface after the trusted click has left the script engine.
        document.InputPickerOpening += request => dispatcher.Post(() =>
        {
            if (Current(request)) _ = PickAsync(request);
        });

        bool Current(HtmlInputPickerRequest request) =>
            !owner.IsClosed && IsCurrent && ReferenceEquals(Document, document) &&
            document.IsInputPickerCurrent(request);

        async Task PickAsync(HtmlInputPickerRequest request)
        {
            HtmlInputPickerResult? selection = null;
            string? message = null;
            try
            {
                string origin = document.Address?.GetLeftPart(UriPartial.Authority) ?? "Html5View";
                if (request.Type != "file")
                {
                    var dialog = new Window(new WindowOptions
                    {
                        Title = "选择输入值 · " + origin, ShowInTaskbar = false, Size = new Size(420, 540)
                    });
                    dialog.Content = new DialogContent(_viewer.ThemeStyle, new ValuePicker(request, dialog));
                    selection = await dialog.ShowDialogAsync<HtmlInputPickerResult>(owner, request.Cancellation).ConfigureAwait(false);
                }
                else
                {
                    var options = new FilePickerOptions
                    {
                        Title = (request.Directory ? "选择要分享其中所有文件的文件夹 · " : "选择要分享的文件 · ") + origin,
                        AllowMultiple = request.Multiple
                    };
                    var files = owner.Platform.Files;
                    if (!files.IsSupported) throw new NotSupportedException();
                    List<FileInfo> selected;
                    DirectoryInfo? directory = null;
                    if (request.Directory)
                    {
                        var folder = await files.OpenFolderAsync(options).WaitAsync(request.Cancellation).ConfigureAwait(false);
                        if (folder == null) return;
                        directory = new DirectoryInfo(folder.Path);
                        selected = await Task.Run(() => CollectFolder(directory, request.Cancellation), request.Cancellation).ConfigureAwait(false);
                    }
                    else
                    {
                        SetFileTypes(options, request.Accept);
                        var result = await files.OpenFilesAsync(options).WaitAsync(request.Cancellation).ConfigureAwait(false);
                        if (result.Count > 128 || !request.Multiple && result.Count > 1) throw new InvalidDataException();
                        selected = result.Select(file => new FileInfo(file.Path)).ToList();
                    }
                    if (selected.Count == 0) return;

                    // Check the original document and control again before reading a byte. A folder
                    // needs explicit upload confirmation because its contents were not individually picked.
                    var allowed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    dispatcher.Post(() =>
                    {
                        if (!Current(request)) { allowed.TrySetResult(false); return; }
                        if (directory == null) { allowed.TrySetResult(true); return; }
                        try
                        {
                            var confirm = new Window(new WindowOptions
                            {
                                Title = "确认分享文件", ShowInTaskbar = false, Size = new Size(440, 230)
                            });
                            confirm.Content = new DialogContent(_viewer.ThemeStyle, new Div
                            {
                                Style = "padding:20px;gap:14px;display:flex;flex-direction:column;height:100%;",
                                Children =
                                [
                                    new Text($"将文件夹“{directory.Name}”里的 {selected.Count} 个文件分享给以下网站？"),
                                    new Text(origin) { Class = "shone-browser-link" },
                                    new Div
                                    {
                                        Style = "display:flex;gap:10px;justify-content:flex-end;",
                                        Children =
                                        [
                                            new Button("取消") { OnClick = _ => confirm.Close() },
                                            new Button("分享文件") { OnClick = _ => confirm.Close(true) }
                                        ]
                                    }
                                ]
                            });
                            _ = ConfirmAsync(confirm);
                        }
                        catch (Exception e) { allowed.TrySetException(e); }
                    });
                    async Task ConfirmAsync(Window confirm)
                    {
                        try { allowed.TrySetResult(await confirm.ShowDialogAsync<bool>(owner, request.Cancellation).ConfigureAwait(false)); }
                        catch (Exception e) { allowed.TrySetException(e); }
                    }
                    if (!await allowed.Task.WaitAsync(request.Cancellation).ConfigureAwait(false)) return;
                    using var read = CancellationTokenSource.CreateLinkedTokenSource(request.Cancellation);
                    read.CancelAfter(TimeSpan.FromSeconds(15));
                    selection = await Task.Run(() => ReadSelectionAsync(selected, directory, read.Token), read.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (request.Cancellation.IsCancellationRequested) { }
            catch (InvalidDataException) { message = "所选文件超过限制。最多 128 个文件，每个 1 MiB，合计 4 MiB。"; }
            catch (Exception error) when (error is not OutOfMemoryException) { message = "无法完成选择，请检查文件类型和读取权限。"; }
            finally
            {
                if (!request.Cancellation.IsCancellationRequested)
                    dispatcher.Post(() =>
                    {
                        if (!Current(request)) return;
                        if (!document.CompleteInputPicker(request, selection)) document.CompleteInputPicker(request, null);
                        if (message != null) SetNavigationStatus(message);
                    });
            }
        }
    }

    private static readonly Dictionary<string,string> PickerTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"]="image/jpeg", [".jpeg"]="image/jpeg", [".png"]="image/png", [".gif"]="image/gif", [".webp"]="image/webp",
        [".bmp"]="image/bmp", [".avif"]="image/avif", [".svg"]="image/svg+xml", [".ico"]="image/x-icon",
        [".mp3"]="audio/mpeg", [".wav"]="audio/wav", [".ogg"]="audio/ogg", [".m4a"]="audio/mp4", [".flac"]="audio/flac",
        [".mp4"]="video/mp4", [".webm"]="video/webm", [".mov"]="video/quicktime", [".txt"]="text/plain",
        [".html"]="text/html", [".csv"]="text/csv", [".json"]="application/json", [".pdf"]="application/pdf",
        [".zip"]="application/zip", [".xml"]="application/xml"
    };

    private static void SetFileTypes(FilePickerOptions options, string accept)
    {
        var patterns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var token in accept.AsSpan(0, Math.Min(4096, accept.Length)).ToString().Split(','))
        {
            string item = token.Trim().ToLowerInvariant();
            if (item.Length is < 2 or > 64) continue;
            if (item[0] == '.' && item.Skip(1).All(static c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
                patterns.Add("*" + item);
            else foreach (var (extension, type) in PickerTypes)
                if (item == type || item.EndsWith("/*", StringComparison.Ordinal) && type.StartsWith(item[..^1], StringComparison.Ordinal))
                    patterns.Add("*" + extension);
            if (patterns.Count >= 64) break;
        }
        if (patterns.Count == 0) return;
        var filter = new FilePickerFileType("建议的文件类型");
        foreach (string pattern in patterns) filter.Patterns.Add(pattern);
        options.FileTypes.Add(filter);
        options.FileTypes.Add(new FilePickerFileType("所有文件") { Patterns = { "*.*" } });
    }

    private static List<FileInfo> CollectFolder(DirectoryInfo root, CancellationToken token)
    {
        if (root.Parent == null || root.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException();
        List<FileInfo> files = [];
        int remaining = 512;
        Visit(root, 0);
        return files;

        void Visit(DirectoryInfo folder, int depth)
        {
            token.ThrowIfCancellationRequested();
            if (depth > 16) throw new InvalidDataException();
            foreach (var child in folder.EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                if (--remaining < 0) throw new InvalidDataException();
                if ((child.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System | FileAttributes.Device)) != 0)
                    continue;
                if (child is DirectoryInfo subfolder) Visit(subfolder, depth + 1);
                else if (child is FileInfo file)
                {
                    if (files.Count >= 128) throw new InvalidDataException();
                    files.Add(file);
                }
            }
        }
    }

    private static async Task<HtmlInputPickerResult> ReadSelectionAsync(List<FileInfo> selected, DirectoryInfo? folder, CancellationToken token)
    {
        List<HtmlInputFile> files = [];
        int remaining = 4 << 20;
        foreach (var info in selected)
        {
            token.ThrowIfCancellationRequested();
            info.Refresh();
            if (!info.Exists || (info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0) throw new IOException();
            string relative = "";
            if (folder != null)
            {
                for (var parent = info.Directory; ; parent = parent.Parent)
                {
                    if (parent == null || parent.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException();
                    if (parent.FullName.Equals(folder.FullName, StringComparison.OrdinalIgnoreCase)) break;
                }
                relative = folder.Name + "/" + Path.GetRelativePath(folder.FullName, info.FullName).Replace('\\', '/');
            }
            await using var stream = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.Read,
                8192, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (!stream.CanSeek || stream.Length > 1 << 20 || stream.Length > remaining) throw new InvalidDataException();
            byte[] bytes = new byte[(int)stream.Length];
            await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
            remaining -= bytes.Length;
            files.Add(new HtmlInputFile(info.Name, bytes, PickerTypes.GetValueOrDefault(info.Extension, ""), info.LastWriteTimeUtc, relative));
        }
        return new HtmlInputPickerResult(Files: files);
    }

    private sealed partial class ValuePicker(HtmlInputPickerRequest request, Window dialog) : Component
    {
        private readonly State<string> _value = new(request.Value);
        private readonly State<DateTime> _month = new(InitialMonth(request));
        private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;
        private const string Row = "display:flex;flex-direction:row;align-items:center;gap:4px;flex-shrink:0;";
        private const string Cell = "flex:1;min-width:0;height:30px;padding:3px;text-align:center;border-radius:4px;";

        private static DateTime InitialMonth(HtmlInputPickerRequest request)
        {
            double n = HtmlInputValue.Number(request.Type, request.Value);
            if (!double.IsFinite(n)) n = HtmlInputValue.Number(request.Type, request.Min);
            var date = !double.IsFinite(n) ? DateTime.Today :
                request.Type == "month" ? DateTime.UnixEpoch.AddMonths((int)n) :
                request.Type is "date" or "week" or "datetime-local" ? DateTime.UnixEpoch.AddMilliseconds(n) : DateTime.Today;
            return new DateTime(date.Year, date.Month, 1);
        }

        private bool Valid(string value)
        {
            if (value.Length > 65536) return false;
            if (request.Type == "color") return value.Length == 7 && value[0] == '#' && value.Skip(1).All(char.IsAsciiHexDigit);
            if (value.Length == 0 || request.Type is not ("date" or "time" or "week" or "datetime-local" or "month" or "number" or "range")) return true;
            double n = HtmlInputValue.Number(request.Type, value);
            if (!double.IsFinite(n)) return false;
            double min = HtmlInputValue.Number(request.Type, request.Min), max = HtmlInputValue.Number(request.Type, request.Max);
            return request.Type == "time" && min > max ? n >= min || n <= max : !(n < min || n > max);
        }

        private void Submit(string value)
        {
            if (Valid(value)) dialog.Close(new HtmlInputPickerResult(value));
        }

        protected override Node Build()
        {
            string value = _value.Value;
            string format = request.Type switch
            {
                "date" => "YYYY-MM-DD", "datetime-local" => "YYYY-MM-DDTHH:mm", "time" => "HH:mm",
                "month" => "YYYY-MM", "week" => "YYYY-Www", "color" => "#RRGGBB", _ => "搜索或输入值"
            };
            var rows = new NodeList();
            if (request.Type is "date" or "month" or "week" or "datetime-local") Calendar(rows, value);
            if (request.Type is "time" or "datetime-local") Time(rows, value);
            if (request.Type == "color") Palette(rows, value);
            bool filter = request.Type is not ("date" or "time" or "month" or "week" or "datetime-local" or "color");
            foreach (var item in request.Suggestions)
            {
                if (filter && value != request.Value && !item.Value.Contains(value, StringComparison.OrdinalIgnoreCase) &&
                    !item.Label.Contains(value, StringComparison.OrdinalIgnoreCase)) continue;
                string text = item.Label.Length != 0 && item.Label != item.Value ? item.Value + "   " + item.Label : item.Value;
                rows.Add(new Button(text)
                {
                    Class = value == item.Value ? "shone-browser-primary" : null,
                    Style = "width:100%;flex-shrink:0;padding:7px;text-align:left;",
                    Disabled = !Valid(item.Value), OnClick = _ => Submit(item.Value)
                });
            }
            return new Div
            {
                Style = "height:100%;display:flex;flex-direction:column;gap:10px;padding:16px;",
                OnKeyDown = e => { if (e.Key == "Escape") dialog.Close(); },
                Children =
                [
                    new Text(Valid(value) ? format : "请检查输入格式和范围  " + format)
                    {
                        Class = Valid(value) ? "shone-browser-muted" : "shone-browser-error",
                        Style = "font-size:13px;"
                    },
                    new Input
                    {
                        Value = value, Placeholder = format, AriaLabel = format, OnInput = e => _value.Value = e.Value ?? "",
                        OnSubmit = _ => Submit(_value.Peek()), Style = "width:100%;padding:8px;flex-shrink:0;"
                    },
                    new Div
                    {
                        Style = "display:flex;flex-direction:column;flex:1;min-height:0;gap:5px;overflow:auto;",
                        Children = rows
                    },
                    new Div
                    {
                        Style = Row + "justify-content:flex-end;gap:8px;",
                        Children =
                        [
                            new Button("清空") { Disabled = request.Type == "color", OnClick = _ => Submit("") },
                            new Button("取消") { OnClick = _ => dialog.Close() },
                            new Button("确定") { Disabled = !Valid(value), OnClick = _ => Submit(value), Class = "shone-browser-primary" }
                        ]
                    }
                ]
            };
        }

        private void Calendar(NodeList rows, string value)
        {
            var month = _month.Value;
            bool months = request.Type == "month";
            int step = months ? 12 : 1;
            var header = new NodeList();
            void Move(string caption, int offset)
            {
                int index = (month.Year - 1) * 12 + month.Month - 1 + offset;
                header.Add(new Button(caption)
                {
                    Disabled = index is < 0 or >= 119988, OnClick = _ => _month.Value = month.AddMonths(offset)
                });
            }
            if (!months) Move("«", -12);
            Move("‹", -step);
            header.Add(new Text(month.ToString(months ? "yyyy" : "yyyy-MM", Culture)) { Style = "flex:1;text-align:center;" });
            Move("›", step);
            if (!months) Move("»", 12);
            rows.Add(new Div { Style = Row, Children = header });
            int columns = months ? 3 : 7, offset = months ? 0 : ((int)month.DayOfWeek + 6) % 7;
            int days = months ? 12 : DateTime.DaysInMonth(month.Year, month.Month);
            if (!months)
            {
                var labels = new NodeList();
                foreach (char day in "一二三四五六日") labels.Add(new Text(day.ToString()) { Style = Cell });
                rows.Add(new Div { Style = Row, Children = labels });
            }
            for (int line = 0; line < days + offset; line += columns)
            {
                var cells = new NodeList();
                for (int i = 0; i < columns; i++)
                {
                    int day = line + i + 1 - offset;
                    if (day < 1 || day > days) { cells.Add(new Div { Style = Cell }); continue; }
                    var date = months ? new DateTime(month.Year, day, 1) : month.AddDays(day - 1);
                    string selected = months ? date.ToString("yyyy-MM", Culture) :
                        request.Type == "week" ? HtmlInputValue.Format("week", (date - DateTime.UnixEpoch).TotalMilliseconds) :
                        date.ToString("yyyy-MM-dd", Culture);
                    if (request.Type == "datetime-local") selected += "T" + (value.Length >= 16 ? value[11..] : "00:00");
                    cells.Add(new Button(day.ToString(Culture) + (months ? " 月" : ""))
                    {
                        Class = selected == value ? "shone-browser-primary" : null,
                        Style = Cell, OnClick = _ => _value.Value = selected,
                        Disabled = request.Type != "datetime-local" && !Valid(selected)
                    });
                }
                rows.Add(new Div { Style = Row, Children = cells });
            }
        }

        private void Time(NodeList rows, string value)
        {
            string prefix = request.Type == "time" ? "" :
                (value.Length >= 10 ? value[..10] : _month.Peek().ToString("yyyy-MM-dd", Culture)) + "T";
            double millis = HtmlInputValue.Number("time", value.Length > prefix.Length ? value[prefix.Length..] : "");
            if (!double.IsFinite(millis)) millis = 0;
            var cells = new NodeList();
            foreach (int minutes in new[] { -60, -1, 0, 1, 60 })
            {
                string caption = minutes == 0 ? "现在" : minutes > 0 ? "+" + minutes : minutes.ToString(Culture);
                cells.Add(new Button(caption)
                {
                    Style = Cell, OnClick = _ => _value.Value = prefix + (minutes == 0 ? DateTime.Now.ToString("HH:mm", Culture) :
                        HtmlInputValue.Format("time", (millis + minutes * 60000 + 86400000) % 86400000))
                });
            }
            rows.Add(new Text("调整分钟") { Class = "shone-browser-muted", Style = "font-size:13px;" });
            rows.Add(new Div { Style = Row, Children = cells });
        }

        private void Palette(NodeList rows, string value)
        {
            if (Valid(value)) rows.Add(new Div { Class = "shone-browser-swatch", Style = $"height:58px;flex-shrink:0;background:{value};" });
            foreach (string row in new[] { "fff1f2 ffedd5 fef9c3 dcfce7 cffafe dbeafe ede9fe fce7f3",
                "fb7185 fb923c facc15 4ade80 22d3ee 60a5fa a78bfa f472b6",
                "e11d48 ea580c ca8a04 16a34a 0891b2 2563eb 7c3aed db2777",
                "881337 9a3412 854d0e 166534 155e75 1e3a8a 4c1d95 831843",
                "ffffff e5e7eb d1d5db 9ca3af 6b7280 374151 111827 000000" })
            {
                var cells = new NodeList();
                foreach (string color in row.Split(' '))
                    cells.Add(new Button
                    {
                        Class = "shone-browser-swatch", AriaLabel = "#" + color, Style = Cell + $"background:#{color};",
                        OnClick = _ => _value.Value = "#" + color
                    });
                rows.Add(new Div { Style = Row, Children = cells });
            }
        }
    }
}
