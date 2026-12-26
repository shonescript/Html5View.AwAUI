using AwAUI;
using AwAUI.Graphics;
using AwAUI.Text;
using Target = Shone.Html5.CssCascade.PseudoTarget;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    // Keep virtual style data off ordinary boxes. Summary stays a sibling of
    // the details-content box, including when a UA summary is synthesized.
    private sealed class DetailsStyle(BoxStyle style)
    {
        internal readonly BoxStyle Style = style;
    }
    private Dictionary<int, DetailsStyle>? _detailsStyles;

    private bool ResolveDetails(int id, CssCascade cascade, in BoxStyle owner)
    {
        if (cascade.HasPseudo(Target.DetailsContent))
        {
            var data = cascade.ResolvePseudo(id, Target.DetailsContent, owner);
            if (data.Matched)
            {
                if (_detailsStyles?.TryGetValue(id, out var previous) == true && previous.Style == data.Style) return false;
                (_detailsStyles ??= [])[id] = new(data.Style);
                return true;
            }
        }
        return _detailsStyles?.Remove(id) == true;
    }

    private void PaintDetailsContent(DrawingContext dc, int id, Rect rect, in BoxStyle owner, FlowIndex flow)
    {
        if (_detailsStyles == null || !_detailsStyles.TryGetValue(id, out var pseudo) || _dom.Attribute(id, "open") == null) return;
        ref readonly var style = ref pseudo.Style;
        if (style.Display == BoxDisplay.None || style.Invisible || style.Opacity <= 0) return;
        float start = rect.Y + owner.PaddingTop;
        if (flow.Rows.Count > 0 && _dom.IsPrimarySummary(flow.Rows[0].Node)) start += flow.Rows[0].Height;
        float h = rect.Bottom - owner.PaddingBottom - start;
        if (h <= 0) return;
        var area = new Rect(rect.X + owner.PaddingLeft, start, Math.Max(0, rect.Width - owner.PaddingLeft - owner.PaddingRight), h);
        if (!style.Background.IsTransparent) Fill(dc, area, style.Background.WithAlpha(style.Background.A * style.Opacity));
        if (style.Flow?.Edges is { } edges) PaintStyledBorder(dc, area, style, edges);
    }

    private void InvalidatePseudoStyles(CssCascade cascade, int id)
    {
        string tag = _dom.Tag(id);
        if (tag == "li" && cascade.HasPseudo(Target.Marker))
        {
            _refreshVisible = true;
            DamageSubtree(id);
        }
        if (tag is "input" or "textarea" && (cascade.HasPseudo(Target.Placeholder) || cascade.HasPseudo(Target.FileButton)))
        {
            _controlText.Remove(id);
            Invalidate(id);
        }
        if (cascade.HasPseudo(Target.FirstLetter) && _boxes[id].Flow != null) Invalidate(id);
        if (cascade.HasPseudo(Target.Backdrop) && (_dom.Modal(id) || _dom.PopoverOpen(id) || _dom.FullscreenElement == id))
            _fullDamage = true;
        if (_dom.Selected is { Collapsed: false } && cascade.HasPseudo(Target.Selection) ||
            _textFragment != null && cascade.HasPseudo(Target.TargetText) || _customHighlights.Count > 0)
            ChangedPixels(id);
    }

    private void PaintFileButton(DrawingContext dc, int id, Rect bounds, in BoxStyle owner, Color track)
    {
        var cascade = CascadeAt(id);
        var data = cascade.HasPseudo(Target.FileButton) ? cascade.ResolvePseudo(id, Target.FileButton, owner) : default;
        var style = data.Matched ? data.Style : owner;
        float next = bounds.X;
        if (!data.Matched)
        {
            var label = ChoiceLabel(id, "选择文件", owner);
            float width = Math.Min(bounds.Width, label.Width + 14);
            var button = new Rect(bounds.X, bounds.Y, width, bounds.Height);
            dc.FillRoundRect(new RoundRect(button, 2), Color.FromRgb(118, 118, 118));
            if (width > 2 && bounds.Height > 2)
                dc.FillRoundRect(new RoundRect(button.Inflate(-1), 1), Color.FromRgb(239, 239, 239));
            label.Layout.Paint(dc, new Point(bounds.Left + 7, bounds.Y + (bounds.Height - label.Layout.Height) / 2),
                new Paint(_dom.Disabled(id) ? Color.FromRgb(117, 117, 117) : Color.Black));
            next = button.Right + 5;
        }
        else if (style.Display != BoxDisplay.None)
        {
            var label = ChoiceLabel(id, "选择文件", style);
            float h = Math.Min(bounds.Height, style.HeightSize.Resolve(bounds.Height) ?? bounds.Height);
            float w = Math.Min(bounds.Width, style.WidthSize.Resolve(bounds.Width) ??
                label.Width + Math.Max(10, style.PaddingLeft + style.PaddingRight));
            var area = new Rect(bounds.X, bounds.Y + (bounds.Height - h) / 2, w, h);
            if (!style.Invisible && style.Opacity > 0)
            {
                Color background = data.BackgroundSet ? style.Background : track;
                dc.FillRect(area, background.WithAlpha(background.A * style.Opacity));
                if (style.Flow?.Edges is { } edges) PaintStyledBorder(dc, area, style, edges);
                label.Layout.Paint(dc, new Point(area.X + (w - label.Width) / 2, area.Y + (h - label.Layout.Height) / 2),
                    new Paint(style.Foreground.WithAlpha(style.Foreground.A * style.Opacity)));
            }
            next = area.Right + style.MarginRight + 5;
        }
        // Never expose the local path of a file selected by a host.
        string value = _dom.FormValue(id);
        int start = Math.Max(value.LastIndexOf('/'), value.LastIndexOf('\\')) + 1;
        string text = start < value.Length ? value[start..] : "未选择文件";
        if (next >= bounds.Right) return;
        var caption = LayoutText(text, owner with { WhiteSpace = WhiteSpace.NoWrap }, Math.Max(1, bounds.Right - next));
        caption.Paint(dc, new Point(next, bounds.Y + (bounds.Height - caption.Height) / 2), new Paint(owner.Foreground));
    }

    private void PaintTopLayerBackdrop(DrawingContext dc, int id, Rect clip)
    {
        var cascade = CascadeAt(id);
        if (!cascade.HasPseudo(Target.Backdrop) ||
            !(_dom.Modal(id) || _dom.PopoverOpen(id) || _dom.FullscreenElement == id)) return;
        var data = cascade.ResolvePseudo(id, Target.Backdrop, new BoxStyle());
        var style = data.Style;
        if (!data.Matched || style.Display == BoxDisplay.None || style.Invisible || style.Opacity <= 0) return;
        var bounds = clip.Intersect(Screen);
        if (bounds.IsEmpty) return;
        Flush(dc);
        if (style.BackdropFilter != null) PaintBackdropFilter(dc, style, Screen, bounds);
        if (!style.Background.IsTransparent) dc.FillRect(bounds, style.Background.WithAlpha(style.Background.A * style.Opacity));
        if (style.Image != null) dc.FillRect(Screen, new Paint(style.Image.BrushFor(Screen)));
    }
}
