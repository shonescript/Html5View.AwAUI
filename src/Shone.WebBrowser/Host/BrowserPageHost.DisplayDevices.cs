using System.Runtime.InteropServices;
using AwAUI;
using AwAUI.Platform;
using AwAUI.Threading;
using AwAUI.UI;

namespace Shone.Html5;

public sealed partial class BrowserPageHost
{
    private void ConfigureDisplayDevices(HtmlDocument document, Window owner, IDispatcher dispatcher)
    {
        bool Current() => !owner.IsClosed && IsCurrent && ReferenceEquals(document, Document);
        bool monitors = owner.Screens != null;
        document.SetDisplayDeviceHandlers(
            pickColor: OperatingSystem.IsWindows() ? token => Show<string>(true, token) : null,
            authorizeScreens: monitors ? token => Show<bool>(false, token) : null,
            readScreens: monitors ? () => Current() && owner.Screens is { } screens
                ? (screens.All, owner.CurrentScreen) : (Array.Empty<Screen>(), null) : null);

        Task<T?> Show<T>(bool color, CancellationToken token)
        {
            var answer = new TaskCompletionSource<T?>(TaskCreationOptions.RunContinuationsAsynchronously);
            dispatcher.Post(() =>
            {
                if (!Current() || token.IsCancellationRequested || !owner.IsActive) { answer.TrySetResult(default); return; }
                _ = ShowCore();
            });
            return answer.Task;

            async Task ShowCore()
            {
                try
                {
                    string origin = document.Address!.GetLeftPart(UriPartial.Authority);
                    var dialog = new Window(new WindowOptions
                    {
                        Title = color ? "屏幕取色" : "显示器信息授权",
                        Size = new Size(460, 254), Resizable = false, ShowInTaskbar = false
                    });
                    Node action = color ? ColorHandle(dialog, token, Current) :
                        new Button("允许此页面查看显示器信息") { OnClick = _ => dialog.Close(true) };
                    dialog.Content = new DialogContent(_viewer.ThemeStyle, new Div
                    {
                        Style = "padding:18px;height:100%;display:flex;flex-direction:column;gap:14px;",
                        OnKeyDown = e => { if (e.Key == "Escape") dialog.Close(); },
                        Children =
                        [
                            new Text(origin) { Class = "shone-browser-link" },
                            new Text(color
                                ? "按住下方取色柄，拖到窗口外的目标像素后松开。仅将该像素的颜色发送给此页面。按 Esc 取消。"
                                : "此页面希望读取所有显示器的名称、位置、尺寸、工作区和缩放比例。授权仅在当前页面生效。"),
                            action,
                            new Button("取消") { OnClick = _ => dialog.Close() }
                        ]
                    });
                    var result = await dialog.ShowDialogAsync<T>(owner, token).ConfigureAwait(false);
                    dispatcher.Post(() => answer.TrySetResult(Current() && !token.IsCancellationRequested ? result : default));
                }
                catch (Exception ex) when (ex is not OutOfMemoryException) { answer.TrySetResult(default); }
            }
        }
    }

    private static Div ColorHandle(Window dialog, CancellationToken token, Func<bool> current)
    {
        var drag = new PointerDragSession<bool>();
        bool sampled = false;
        dialog.Closed += _ => drag.End();
        return new Div
        {
            Class = "shone-browser-primary",
            Style = "padding:10px;border-radius:6px;cursor:crosshair;text-align:center;",
            TabIndex = 0,
            Children = [new Text("按住并拖动取色")],
            OnPointerDown = e =>
            {
                if (sampled || drag.IsActive || e.CurrentTarget == null || !e.IsPrimary ||
                    e.PointerType != PointerType.Mouse || e.Button != PointerButtons.Left) return;
                drag.Begin(e.CurrentTarget, e, true);
                e.CurrentTarget.Focus();
                e.PreventDefault();
            },
            OnPointerCancel = e => drag.EndIfMatches(e),
            OnPointerUp = e =>
            {
                if (!drag.EndIfMatches(e) || sampled || e.Button != PointerButtons.Left || token.IsCancellationRequested ||
                    !current() || !dialog.IsActive || dialog.IsClosed) return;
                if (new Rect(0,0,dialog.ClientSize.Width,dialog.ClientSize.Height).Contains(e.Position)) return;
                sampled = true;
                string? result = null;
                try { result = DesktopPixel.ReadSelection(dialog,e.Position); }
                catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { }
                dialog.Close(result);
            }
        };
    }

    private static class DesktopPixel
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct PixelPosition { internal int X, Y; }
        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern int ClientToScreen(nint window, ref PixelPosition position);
        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern nint GetDC(nint window);
        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern int ReleaseDC(nint window, nint context);
        [DllImport("gdi32.dll", ExactSpelling = true)]
        private static extern uint GetPixel(nint context, int x, int y);

        // The physical point comes from the user's release, never a page-supplied coordinate.
        // No desktop bitmap is created and there is no sampling during pointer movement.
        internal static string? ReadSelection(Window dialog, Point release)
        {
            if (!OperatingSystem.IsWindows() || dialog.TryGetPlatformHandle() is not { HandleDescriptor: "HWND" } window ||
                dialog.Host?.Window is not { } native) return null;
            var point = new PixelPosition
            {
                X = (int)Math.Round(release.X * native.RenderScale),
                Y = (int)Math.Round(release.Y * native.RenderScale)
            };
            if (ClientToScreen(window.Handle, ref point) == 0) return null;
            nint dc = GetDC(0);
            if (dc == 0) return null;
            try
            {
                uint bgr = GetPixel(dc, point.X, point.Y);
                return bgr == uint.MaxValue ? null : $"#{bgr & 255:x2}{(bgr >> 8) & 255:x2}{(bgr >> 16) & 255:x2}";
            }
            finally { ReleaseDC(0, dc); }
        }
    }
}
