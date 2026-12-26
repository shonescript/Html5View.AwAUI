using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using AwAUI;
using AwAUI.Desktop;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
using AwAUI.Graphics.Interop;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.D3D11;
using AwAUI.UI;

namespace Shone.Html5;

/// <summary>Optional acceleration for large runs of transformed Canvas 2D images.</summary>
public static class WindowsCanvas
{
    /// <summary>Register with AwAppBuilder.ConfigureHost. Software hosts use ordinary display lists.</summary>
    public static void ConfigureHost(UIHost host, DesktopHostContext context)
    {
        if (!OperatingSystem.IsWindows() || context.Renderer is not D3D11RenderBackend renderer) return;
        int thread = Environment.CurrentManagedThreadId;
        var batches = new HashSet<Batch>();
        bool closed = false;
        CanvasImageBatch.Register(host, () =>
        {
            if (closed || thread != Environment.CurrentManagedThreadId || batches.Count >= 4 ||
                renderer.IsSoftwareFallback || host.Root.GpuInterop is not { IsAvailable: true } interop ||
                !interop.SupportedHandleKinds.Contains(ExternalGpuHandleKind.DxgiGlobalHandle))
                return null;
            var batch = new Batch(renderer, interop, batches, thread);
            batches.Add(batch);
            return batch;
        });
        host.Closed += _ =>
        {
            closed = true;
            foreach (var batch in batches.ToArray()) batch.Dispose();
        };
    }

    private sealed class Batch(D3D11RenderBackend renderer, GpuInteropFeature interop,
        HashSet<Batch> batches, int thread) : CanvasImageBatch
    {
        private const int AtlasSize = 1024;
        private readonly record struct Tile(PixelRect Texture, Rect Content);
        private readonly Dictionary<(PixelRect, int), Tile> _tiles = [];
        private readonly List<GpuQuadInstance> _quads = [];
        private readonly GpuSurface _surface = new();
        private GpuTexture? _atlas, _target, _copy;
        private ImportedGpuTexture? _sample;
        private int _x, _y, _rowHeight, _buildPixels;
        private Bitmap? _source;
        private long _version, _drawPixels;
        private DisplayList? _last, _presentation;
        private uint _lastRevision;
        private bool _failed;

        protected override DisplayList? Draw(DisplayList segment, PixelSize size)
        {
            if (_failed || thread != Environment.CurrentManagedThreadId) return null;
            if (renderer.IsSoftwareFallback || !interop.IsAvailable)
            {
                Dispose();
                return null;
            }
            // A device reset invalidates the import even if the host and canvas
            // survived. Recreate all device resources on the rendering thread.
            if (_sample is { IsValid: false })
            {
                _surface.Clear();
                ReleaseTextures();
            }
            // Several document bands can paint the same canvas in a single frame.
            if (ReferenceEquals(segment, _last) && segment.CommandRevision == _lastRevision) return _presentation;
            _last = segment;
            _lastRevision = segment.CommandRevision;
            _presentation = null;
            try
            {
                return _presentation = Record(segment, size);
            }
            catch (Exception e) when (e is GpuException or GpuInteropException or ExternalException or
                InvalidOperationException or ArgumentException or NotSupportedException)
            {
                Dispose();
                return null;
            }
        }

        // Accept only one contiguous top-level run of save/transform/image/restore.
        // Never move a draw past a clip, a layer or a draw using another blend mode.
        private DisplayList? Record(DisplayList list, PixelSize size)
        {
            using var dc = new DrawingContext();
            var reader = list.GetReader();
            int depth = 0, rotated = 0;
            bool emitted = false, submitted = false;
            _quads.Clear();
            _buildPixels = 0;
            _drawPixels = 0;
            GpuCommandList? commands = null;
            try
            {
                while (reader.MoveNext())
                {
                    if (reader.Op == DrawOp.Save)
                    {
                        if (emitted || depth != 0 || !reader.MoveNext() || reader.Op != DrawOp.Transform) return null;
                        var transform = reader.Read<TransformCmd>().Matrix;
                        if (!reader.MoveNext() || reader.Op != DrawOp.DrawImage) return null;
                        var draw = reader.Read<DrawImageCmd>();
                        var image = reader.GetImage(draw);
                        if (!reader.MoveNext() || reader.Op != DrawOp.Restore) return null;
                        if (transform.M12 != 0 || transform.M21 != 0) rotated++;
                        if (commands == null)
                        {
                            if (!ReferenceEquals(image, _source) || image.Version != _version)
                            {
                                _source = image;
                                _version = image.Version;
                                _tiles.Clear();
                                _x = _y = _rowHeight = 0;
                            }
                            _atlas ??= renderer.Device.CreateTexture(new(AtlasSize, AtlasSize,
                                GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled));
                            commands = renderer.Device.BeginCommands();
                        }
                        if (image != _source || !Add(commands, image, draw, transform, size)) return null;
                        continue;
                    }
                    if (commands != null && !emitted)
                    {
                        dc.DrawGpuSurface(_surface, new Rect(0, 0, size.Width, size.Height));
                        emitted = true;
                    }
                    switch (reader.Op)
                    {
                        case DrawOp.DrawImage:
                            var imageDraw = reader.Read<DrawImageCmd>();
                            dc.DrawImage(reader.GetImage(imageDraw), imageDraw.Src, imageDraw.Dst, imageDraw.Sampling, imageDraw.Opacity);
                            break;
                        case DrawOp.PushLayer:
                            var layer = reader.Read<PushLayerCmd>();
                            if (layer.HasFilter != 0) return null;
                            dc.PushLayer(new LayerOptions(layer.Opacity, layer.BlendMode, layer.HasBounds != 0 ? layer.Bounds : null));
                            depth++;
                            break;
                        case DrawOp.PopLayer:
                            dc.PopLayer();
                            depth--;
                            break;
                        default: return null;
                    }
                }
                if (commands == null || rotated < 128 || _quads.Count == 0) return null;
                Submit(commands, size);
                submitted = true;
                if (!emitted) dc.DrawGpuSurface(_surface, new Rect(0, 0, size.Width, size.Height));
                return dc.Finish();
            }
            finally
            {
                // A later unsupported draw can discard the entire command list,
                // including uploads already recorded for new atlas entries.
                if (!submitted && _buildPixels != 0)
                {
                    _tiles.Clear();
                    _x = _y = _rowHeight = 0;
                }
                commands?.Dispose();
            }
        }

        private bool Add(GpuCommandList commands, Bitmap image, in DrawImageCmd draw, Matrix3x2 transform, PixelSize size)
        {
            if (draw.Sampling != ImageSampling.Linear || !Matrix3x2.Invert(transform, out var inverse)) return false;
            var crop = PixelRect.RoundOut(draw.Src);
            if (crop.ToRect() != draw.Src || crop.X < 0 || crop.Y < 0 || crop.Right > image.Width ||
                crop.Bottom > image.Height || (long)crop.Width * crop.Height > 1_048_576) return false;
            var m = inverse * Matrix3x2.CreateTranslation(-draw.Dst.X, -draw.Dst.Y) *
                Matrix3x2.CreateScale(draw.Src.Width / draw.Dst.Width, draw.Src.Height / draw.Dst.Height);
            float rho2 = MathF.Max(m.M11 * m.M11 + m.M12 * m.M12, m.M21 * m.M21 + m.M22 * m.M22);
            if (!(rho2 is > 0 and < 65536)) return false;
            // Rounded log2 of the scale changes at odd powers of two in rho².
            int block = 1 << Math.Max(0, (MathF.ILogB(rho2) + 1) >> 1);
            if (!_tiles.TryGetValue((crop, block), out var tile))
            {
                if (!BuildTile(commands, image, crop, block, out tile)) return false;
                _tiles.Add((crop, block), tile);
            }
            if (tile.Content.IsEmpty || tile.Content.Right * block > crop.Width ||
                tile.Content.Bottom * block > crop.Height) return false;
            m *= Matrix3x2.CreateScale(1f / block);
            // Map tile pixels back through the original destination, avoiding
            // a second inversion for every instance.
            var forward = new Matrix3x2(block * draw.Dst.Width / crop.Width, 0,
                0, block * draw.Dst.Height / crop.Height, draw.Dst.X, draw.Dst.Y) * transform;
            var visible = tile.Content.TransformBounds(forward);
            if (!visible.IsFinite) return false;
            var area = PixelRect.RoundOut(visible).Intersect(new PixelRect(0, 0, size.Width, size.Height));
            if (area.IsEmpty) return true;
            if ((_drawPixels += (long)area.Width * area.Height) > 64L << 20) return false;
            var box = new Vector4(area.X, area.Y, area.Right, area.Bottom);
            var t = tile.Texture;
            _quads.Add(new GpuQuadInstance
            {
                Bounds = box, Shape = box,
                Paint0 = new(m.M11, m.M21, m.M31 + t.X, 0),
                Paint1 = new(m.M12, m.M22, m.M32 + t.Y, draw.Opacity),
                Extra = new(t.X, t.Y, t.Right - 1, t.Bottom - 1),
                Kinds = new QuadKinds { Shape = QuadShape.Rect, Paint = QuadPaint.Image | (1u << QuadPaint.SpreadShift) }
            });
            return true;
        }

        // Build each crop's box-filtered mip independently. A fully transparent
        // rim makes clamped sampling outside the rotated rectangle transparent,
        // so its axis-aligned bounds need no per-instance coverage mask.
        private bool BuildTile(GpuCommandList commands, Bitmap image, PixelRect crop, int block, out Tile tile)
        {
            tile = default;
            int w = (crop.Width + block - 1) / block, h = (crop.Height + block - 1) / block;
            if (w is < 3 or > AtlasSize || h is < 3 or > AtlasSize || _tiles.Count >= 256) return false;
            if ((_buildPixels += crop.Width * crop.Height) > 8_388_608) return false;
            if (_x + w > AtlasSize) { _y += _rowHeight; _x = _rowHeight = 0; }
            if (_y + h > AtlasSize) return false;
            var rented = ArrayPool<uint>.Shared.Rent(w * h);
            try
            {
                var pixels = rented.AsSpan(0, w * h);
                int left = w, top = h, right = 0, bottom = 0;
                for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int a = 0, r = 0, g = 0, b = 0;
                    int nx = Math.Min(block, crop.Width - x * block), ny = Math.Min(block, crop.Height - y * block);
                    for (int i = 0; i < ny; i++)
                    {
                        var row = MemoryMarshal.Cast<byte, uint>(image.GetRow(crop.Y + y * block + i));
                        foreach (uint c in row.Slice(crop.X + x * block, nx))
                        {
                            r += (byte)c;
                            g += (byte)(c >> 8);
                            b += (byte)(c >> 16);
                            a += (int)(c >> 24);
                        }
                    }
                    int n = nx * ny, round = n / 2;
                    if (image.Format == PixelFormat.Bgra8888) (r, b) = (b, r);
                    pixels[y * w + x] = (uint)(((a + round) / n << 24) | ((b + round) / n << 16) |
                        ((g + round) / n << 8) | ((r + round) / n));
                    if (a == 0) continue;
                    left = Math.Min(left, x);
                    top = Math.Min(top, y);
                    right = Math.Max(right, x + 1);
                    bottom = Math.Max(bottom, y + 1);
                }
                if (left == 0 || top == 0 || right == w || bottom == h || right == 0) return true;
                var texture = new PixelRect(_x, _y, w, h);
                commands.UploadTexture(_atlas!, texture, MemoryMarshal.AsBytes(pixels), w * 4);
                tile = new(texture, Rect.FromLTRB(left - .5f, top - .5f, right + .5f, bottom + .5f));
                _x += w;
                _rowHeight = Math.Max(_rowHeight, h);
                return true;
            }
            finally { ArrayPool<uint>.Shared.Return(rented); }
        }

        private void Submit(GpuCommandList commands, PixelSize size)
        {
            var device = renderer.Device;
            if (_target == null)
            {
                _target = device.CreateTexture(new(size.Width, size.Height, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.RenderTarget));
                (_copy, _sample) = SharedTexture.Create(device, interop, size);
            }
            var buffer = commands.Upload(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(_quads)));
            var pass = commands.BeginRenderPass(new(_target, GpuLoadAction.Clear, Color.Transparent));
            try
            {
                pass.SetBuffer(GpuQuadUniforms.InstanceSlot, buffer);
                pass.SetBuffer(GpuQuadUniforms.ClipShapeSlot, buffer);
                pass.SetPipeline(device.Capabilities.SupportsSpecializedPipelines ? GpuPipelineKind.QuadFast : GpuPipelineKind.Quad,
                    GpuBlendState.PremultipliedOver);
                for (int slot = 0; slot <= GpuQuadUniforms.DstTextureSlot; slot++) pass.SetTexture(slot, _atlas!);
                var uniforms = new GpuQuadUniforms { Target = new(0, 0, 2f / size.Width, 2f / size.Height) };
                pass.SetUniforms(GpuQuadUniforms.Slot, MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(in uniforms, 1)));
                pass.DrawInstanced(GpuQuadUniforms.VertexCount, _quads.Count, 0);
            }
            finally { pass.End(); }
            // Both imports and the window use the same immediate context. No
            // CPU readback, cross-device fence or additional presentation.
            commands.CopyTexture(_target, new PixelRect(0, 0, size.Width, size.Height), _copy!, 0, 0);
            commands.Submit();
            _surface.Present(_sample!, new ExternalGpuFrameSync { Kind = ExternalGpuSyncKind.ImplicitSameQueue });
        }

        public override void Dispose()
        {
            if (!batches.Remove(this)) return;
            _failed = true;
            _surface.Dispose();
            ReleaseTextures();
        }

        private void ReleaseTextures()
        {
            _last = _presentation = null;
            _source = null;
            _tiles.Clear();
            _sample?.Dispose();
            _copy?.Dispose();
            _target?.Dispose();
            _atlas?.Dispose();
            _sample = null;
            _copy = _target = _atlas = null;
        }
    }

    private static class SharedTexture
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Texture2DDesc
        {
            public int Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality;
            public int Usage, BindFlags, CpuAccessFlags, MiscFlags;
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CreateTexture2D(nint device, ref Texture2DDesc desc, nint initialData, out nint texture);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetSharedHandle(nint resource, out nint sharedHandle);

        // AwAUI imports DXGI handles but doesn't export its own render targets.
        // Only create the shared texture here. Both views are owned by AwAUI.
        internal static (GpuTexture, ImportedGpuTexture) Create(D3D11Device device, GpuInteropFeature interop, PixelSize size)
        {
            const int rgba8 = 28, shaderResource = 8, renderTarget = 32, shared = 2;
            var desc = new Texture2DDesc
            {
                Width = size.Width, Height = size.Height, MipLevels = 1, ArraySize = 1,
                SampleCount = 1, Format = rgba8, BindFlags = shaderResource | renderTarget, MiscFlags = shared
            };
            nint pointer = device.Handle;
            if (pointer == 0 || interop.NativeDeviceHandle != pointer) throw new GpuException("Canvas GPU device unavailable.");
            // ID3D11Device::CreateTexture2D (vtable slot 5)
            var create = Marshal.GetDelegateForFunctionPointer<CreateTexture2D>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(pointer), 5 * IntPtr.Size));
            Marshal.ThrowExceptionForHR(create(pointer, ref desc, 0, out nint image));
            try
            {
                Guid iid = new("035f3ab4-482e-4e50-b41f-8a7f8bd8960b");
                Marshal.ThrowExceptionForHR(Marshal.QueryInterface(image, in iid, out nint resource));
                try
                {
                    // IDXGIResource::GetSharedHandle (slot 8). The handle is
                    // owned by the resource, never passed to CloseHandle.
                    var get = Marshal.GetDelegateForFunctionPointer<GetSharedHandle>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(resource), 8 * IntPtr.Size));
                    Marshal.ThrowExceptionForHR(get(resource, out nint handle));
                    var external = new ExternalGpuTextureDesc
                    {
                        Handle = handle, HandleKind = ExternalGpuHandleKind.DxgiGlobalHandle,
                        Width = size.Width, Height = size.Height, Format = ExternalGpuPixelFormat.Rgba8Unorm,
                        TopLeftOrigin = true, IsPremultiplied = true
                    };
                    var copy = device.ImportExternalTexture(external);
                    try { return (copy, interop.ImportTexture(external)); }
                    catch { copy.Dispose(); throw; }
                }
                finally { Marshal.Release(resource); }
            }
            finally { Marshal.Release(image); }
        }
    }
}
