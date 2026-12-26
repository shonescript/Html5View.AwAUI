using AwAUI;
using AwAUI.Graphics.Text;
using AwAUI.Text;

namespace Shone.Html5;

internal sealed partial class LayoutTree
{
    // One atomic inline box. Keep base and annotation in independent rows of
    // the same fragment flow so hit testing, selection and paint use DOM ranges.
    private Size MeasureRuby(int id, float availableHeight)
    {
        var flow = StartFragments(id);
        var style = _boxes[id].Style with { Align = TextAlign.Start, WhiteSpace = WhiteSpace.NoWrap };
        float x = 0, over = 0, under = 0;
        for (int first = NextFormattingItem(id, -1, false); first >= 0;)
        {
            ChargeFlow();
            int annotation = first;
            while (annotation >= 0 && !_boxes[annotation].Style.RubyText)
                annotation = NextFormattingItem(id, annotation, false);
            int next = annotation < 0 ? -1 : NextFormattingItem(id, annotation, false);
            var text = first == annotation ? null :
                BuildRuns(id, first, annotation, 1_000_000, availableHeight, flow.Rows.Count, style);
            var note = annotation < 0 ? null : BuildRuns(id, annotation, next, 1_000_000, availableHeight,
                flow.Rows.Count + (text == null ? 0 : 1), _boxes[annotation].Style with
                {
                    Align = TextAlign.Start, WhiteSpace = WhiteSpace.NoWrap
                });
            float width = Math.Max(text?.Layout.Width ?? 0, note?.Layout.Width ?? 0);
            if (text != null)
            {
                flow.Add(new() { Node = first, Inline = text, Height = text.Height },
                    x + (width - text.Layout.Width) / 2, 0, 0);
                under = Math.Max(under, text.Height);
            }
            if (note != null)
            {
                flow.Add(new() { Node = annotation, Inline = note, Height = note.Height },
                    x + (width - note.Layout.Width) / 2, -note.Height, 0);
                over = Math.Max(over, note.Height);
            }
            x += width;
            first = next;
        }
        for (int i = 0; i < flow.Offsets.Count; i++)
        {
            var point = flow.Offsets[i];
            point.Y += over;
            flow.Offsets[i] = point;
        }
        FinishFragments(flow, over + under, over + under);
        flow.ContentWidth = x;
        return new Size(x, over + under);
    }
}
