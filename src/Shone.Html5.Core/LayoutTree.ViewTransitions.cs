using System.Numerics;
using AwAUI;
using AwAUI.Graphics;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    // Display lists retain their published image versions in the same way as a
    // normal page frame. No GPU readback, DOM clone or second layout is needed.
    private sealed record ViewPiece(Rect Bounds, DisplayList Commands);
    private sealed class ViewSnapshot
    {
        internal DisplayList Root = null!;
        internal readonly Dictionary<string, ViewPiece> Parts = new(StringComparer.Ordinal);
        internal bool HasContent, Invalid;
        private int _bytes = 8 * 1024 * 1024, _commands = 131_072, _resources = 32_768;

        internal void Charge(DisplayList list, int depth = 0)
        {
            if (Invalid) return;
            if (depth > 32 || (_bytes -= list.CommandBytes.Length) < 0 ||
                (_commands -= list.CommandCount) < 0 || (_resources -= list.Resources.Count) < 0)
            {
                Invalid = true;
                return;
            }
            foreach (var resource in list.Resources)
                if (resource is DisplayList child) Charge(child, depth + 1);
        }
    }

    private sealed class ViewPlayback(int serial, ViewSnapshot before, Size viewport, float dpr)
    {
        internal readonly int Serial = serial;
        internal readonly ViewSnapshot Before = before;
        internal readonly Size Viewport = viewport;
        internal readonly float Dpr = dpr;
        internal ViewSnapshot? After;
        internal bool Requested;
        internal double Start;
        internal float Fraction;
    }

    private ViewSnapshot? _viewCapture;
    private ViewPlayback? _viewTransition;
    private int _viewSerial;
    internal bool CapturingView => _viewCapture != null;
    internal bool HasViewTransition => _viewTransition != null;

    internal int BeginViewTransition()
    {
        EndViewTransition();
        if (_reducedMotion) return 0;
        double width = Math.Ceiling(Screen.Width * Dpr), height = Math.Ceiling(Screen.Height * Dpr);
        if (width > 8192 || height > 8192 || width * height > 8_388_608) return -1;
        Ensure(true);
        if (CaptureView() is not { } before) return -1;
        _viewSerial = _viewSerial == int.MaxValue ? 1 : _viewSerial + 1;
        _viewTransition = new(_viewSerial, before, _viewport, Dpr);
        _fullDamage = true;
        return _viewSerial;
    }

    internal bool RequestUpdatedView(int serial)
    {
        if (_viewTransition is not { } view || view.Serial != serial) return false;
        view.Requested = true;
        return true;
    }

    // The new recording must include canvas changes made by the update callback.
    // Only the owner calls this after its normal canvas commit.
    internal void CommitViewTransition(double now)
    {
        if (_viewTransition is not { } view) return;
        if (view.Viewport != _viewport || view.Dpr != Dpr || _reducedMotion)
        {
            EndViewTransition();
            return;
        }
        if (!view.Requested || view.After != null) return;
        Ensure(true);
        view.After = CaptureView();
        if (view.After == null) { EndViewTransition(); return; }
        view.Start = now;
        _fullDamage = true;
    }

    // -1 was cancelled, 0 is waiting on the updated frame, 1 active, 2 finished.
    internal int AdvanceViewTransition(int serial, double now)
    {
        if (_viewTransition is not { } view || view.Serial != serial) return -1;
        if (view.After == null) return 0;
        float progress = (float)Math.Clamp((now - view.Start) / 250, 0, 1);
        if (progress >= 1) { EndViewTransition(); return 2; }
        view.Fraction = CssEasing.Default.Evaluate(progress);
        _fullDamage = true;
        return 1;
    }

    internal void EndViewTransition(int serial = 0)
    {
        if (_viewTransition == null || serial != 0 && serial != _viewTransition.Serial) return;
        _viewTransition = null;
        _fullDamage = true;
    }

    private ViewSnapshot? CaptureView()
    {
        using var root = new DrawingContext();
        var snapshot = _viewCapture = new ViewSnapshot();
        try
        {
            PaintScene(root, Screen);
            snapshot.HasContent = _paintContent;
            if (snapshot.Invalid || root.CommandByteLength > 8 * 1024 * 1024) return null;
            snapshot.Root = root.Finish();
            snapshot.Charge(snapshot.Root);
            return snapshot.Invalid ? null : snapshot;
        }
        finally { _viewCapture = null; _rectCount = 0; }
    }

    private bool CaptureViewBox(DrawingContext dc, int id, Rect rect, Rect clip)
    {
        var snapshot = _viewCapture!;
        ref readonly var style = ref _boxes[id].Style;
        if (snapshot.Invalid || id == _html || id == _documentRoot || rect.IsEmpty || style.Invisible ||
            style.Opacity <= 0 || style.Options?.Get("view-transition-name") is not { } name || name == "none") return false;
        var matrix = dc.CurrentTransform;
        var bounds = rect.TransformBounds(style.MatrixRequired ? LocalMatrix(id, rect) * matrix : matrix);
        if (!bounds.IsFinite || bounds.IsEmpty || !bounds.Intersects(Screen)) return false;
        if (name == "match-element") name = "#" + id;
        // Reserve the paint-order slot before visiting nested named children.
        if (snapshot.Parts.Count >= 32 || !snapshot.Parts.TryAdd(name, null!))
        {
            snapshot.Invalid = true;
            return false;
        }
        Flush(dc);
        using var target = new DrawingContext();
        target.Save();
        target.Transform(matrix);
        target.ClipRect(clip, false);
        PaintPlacedBox(target, id, rect, clip);
        Flush(target);
        target.Restore();
        if (target.CommandByteLength > 8 * 1024 * 1024) { snapshot.Invalid = true; return true; }
        var list = target.Finish();
        snapshot.Charge(list);
        snapshot.Parts[name] = new(bounds, list);
        return true;
    }

    private bool PaintTransition(DrawingContext dc, Rect clip)
    {
        var view = _viewTransition!;
        if (view.Viewport != _viewport || view.Dpr != Dpr || dc.Depth >= 60) return false;
        var old = view.Before;
        var next = view.After;
        float fraction = view.Fraction;
        var area = Screen.Intersect(clip);
        if (area.IsEmpty) return true;
        bool layer = false;
        if (_html > 0 && _css.HasPseudo(CssCascade.PseudoTarget.ViewTransition))
        {
            var data = _css.ResolvePseudo(_html, CssCascade.PseudoTarget.ViewTransition, _boxes[_html].Style);
            if (data.Style.Invisible || data.Style.Display == BoxDisplay.None || data.Style.Opacity == 0) return false;
            if (data.Style.Opacity < 1 || data.Style.Filter != null)
            {
                dc.PushLayer(new LayerOptions(data.Style.Opacity, BlendMode.SrcOver, area, data.Style.Filter));
                layer = true;
            }
            if (data.BackgroundSet) dc.FillRect(area, data.Style.Background);
        }
        _paints++;
        dc.Save();
        try
        {
            dc.ClipRect(area, false);
            Composite(old.Root, next?.Root, Matrix3x2.Identity, Matrix3x2.Identity, area);
            foreach (var (name, part) in old.Parts)
                if (next == null || !next.Parts.ContainsKey(name))
                    Composite(part.Commands, null, Matrix3x2.Identity, Matrix3x2.Identity, part.Commands.Bounds.Intersect(area));
            if (next != null)
                foreach (var (name, part) in next.Parts)
                {
                    if (!old.Parts.TryGetValue(name, out var from))
                    {
                        Composite(null, part.Commands, Matrix3x2.Identity, Matrix3x2.Identity, part.Commands.Bounds.Intersect(area));
                        continue;
                    }
                    var a = from.Bounds;
                    var b = part.Bounds;
                    var current = new Rect(Lerp(a.X,b.X), Lerp(a.Y,b.Y), Lerp(a.Width,b.Width), Lerp(a.Height,b.Height));
                    var outgoing = Map(a, current);
                    var incoming = Map(b, current);
                    var coverage = from.Commands.Bounds.TransformBounds(outgoing).Union(part.Commands.Bounds.TransformBounds(incoming));
                    Composite(from.Commands, part.Commands, outgoing, incoming, coverage.Intersect(area));
                }
        }
        finally { dc.Restore(); if (layer) dc.PopLayer(); }
        ObservePaint?.Invoke(old.HasContent || fraction > 0 && next?.HasContent == true);
        return true;

        float Lerp(float a, float b) => a + (b - a) * fraction;
        static Matrix3x2 Map(Rect from, Rect to) =>
            Matrix3x2.CreateTranslation(-from.X, -from.Y) *
            Matrix3x2.CreateScale(to.Width / from.Width, to.Height / from.Height) *
            Matrix3x2.CreateTranslation(to.X, to.Y);

        // Add premultiplied samples inside an isolated group. This avoids
        // showing the underlying page through two half-opaque solid images.
        void Composite(DisplayList? before, DisplayList? after, Matrix3x2 outMatrix, Matrix3x2 inMatrix, Rect bounds)
        {
            if (!bounds.IsFinite || bounds.IsEmpty) return;
            bool mix = before != null && after != null && fraction > 0 && fraction < 1;
            if (mix) dc.PushLayer(new LayerOptions(1, bounds: bounds));
            if (before != null) Draw(before, outMatrix, 1 - fraction, BlendMode.SrcOver, bounds);
            if (after != null) Draw(after, inMatrix, fraction, mix ? BlendMode.Plus : BlendMode.SrcOver, bounds);
            if (mix) dc.PopLayer();
        }
        void Draw(DisplayList commands, Matrix3x2 matrix, float opacity, BlendMode blend, Rect bounds)
        {
            if (opacity <= 0 || commands.IsEmpty) return;
            if (opacity < 1) dc.PushLayer(new LayerOptions(opacity, blend, bounds));
            dc.Save();
            dc.Transform(matrix);
            dc.DrawDisplayList(commands);
            dc.Restore();
            if (opacity < 1) dc.PopLayer();
        }
    }
}
