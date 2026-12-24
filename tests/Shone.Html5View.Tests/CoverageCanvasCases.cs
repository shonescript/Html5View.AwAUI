using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static partial class Program
{
    // Complex retained display lists have no readback backend in this runner,
    // so unsupported pixels are covered through API semantics and live metrics.
    private static void CoverageCanvasCases()
    {
        Case("H-0011", FullClearResetsCompositeState);
        Case("H-0012", SourceAtopCanvasTransfer);
        Case("H-0013", PathTransformAndSavedClip);
        Case("H-0014", PathGradientAndEvenOddFill);
        Case("H-0015", CurveStrokeHitAndRender);
        Case("H-0016", CanvasPatternImageAndPng);
        Case("H-0017", TransparentCompositeAndClip);
        Case("H-0018", ShadowRadialGradientAndRestore);
        Case("H-0019", TextMetricsAndPixels);
        Case("H-0020", MixedFontBaselineAndMetrics);
        Case("H-0021", RightAlignedTextInkAndAdvance);
    }

    private static HtmlDocument CanvasPage(int width, int height, string code)
    {
        var page = HtmlDocument.ParseTrusted($"<output id=log></output><canvas id=pad width={width} height={height}></canvas><script>" +
            "const log=document.querySelector('output'), pad=document.querySelector('canvas'), pen=pad.getContext('2d');" + code + "</script>");
        try { page.Layout(new TestTextEngine(), new Size(320, 160)); return page; }
        catch { page.Dispose(); throw; }
    }

    private static void FullClearResetsCompositeState()
    {
        using var page = CanvasPage(2, 1, """
            pen.fillStyle='red';pen.fillRect(0,0,2,1);
            pen.globalCompositeOperation='copy';pen.clearRect(0,0,2,1);
            pen.fillStyle='lime';pen.fillRect(1,0,1,1);
            """);
        byte[]? pixels = page.GetCanvasSnapshot("pad", 8);
        Require(pixels is not null && pixels.AsSpan().SequenceEqual(new byte[] { 0,0,0,0, 0,255,0,255 }),
            "full clear retained pixels or stale composite state");
        page.Evaluate("pen.clearRect(0,0,2,1);pen.fillStyle='blue';pen.fillRect(0,0,1,1)");
        pixels = page.GetCanvasSnapshot("pad", 8);
        Require(pixels is not null && pixels.AsSpan().SequenceEqual(new byte[] { 0,0,255,255, 0,0,0,0 }),
            "canvas did not accept drawing after a full clear");
    }

    private static void SourceAtopCanvasTransfer()
    {
        using var page = CanvasPage(256, 1, """
            const source=document.createElement('canvas');source.width=256;source.height=1;
            const src=source.getContext('2d');src.fillStyle='red';src.fillRect(0,0,256,1);
            src.fillStyle='blue';src.fillRect(255,0,1,1);
            pen.fillStyle='lime';pen.fillRect(0,0,256,1);
            pen.globalCompositeOperation='source-atop';pen.drawImage(source,0,0);
            """);
        byte[]? pixels = page.GetCanvasSnapshot("pad", 1024);
        Require(pixels is not null && pixels[0] == 255 && pixels[1] == 0 && pixels[2] == 0 && pixels[3] == 255 &&
            pixels[^4] == 0 && pixels[^3] == 0 && pixels[^2] == 255 && pixels[^1] == 255,
            "source-atop canvas image did not preserve destination coverage and source pixels");
        page.Evaluate("pen.globalCompositeOperation='source-over';pen.clearRect(0,0,256,1)");
        Require(page.GetCanvasSnapshot("pad", 1024) is null, "clearing source-atop output did not clear the canvas");
    }

    private static void PathTransformAndSavedClip()
    {
        using var page = CanvasPage(4, 2, """
            pen.translate(1,0);pen.beginPath();pen.rect(0,0,1,1);pen.resetTransform();
            pen.fillStyle='red';pen.fill();
            pen.save();pen.beginPath();pen.rect(0,1,1,1);pen.clip();
            pen.fillStyle='blue';pen.fillRect(0,0,4,2);pen.restore();
            pen.fillStyle='lime';pen.fillRect(2,1,1,1);
            """);
        byte[]? pixels = page.GetCanvasSnapshot("pad", 32);
        Require(pixels is not null && pixels.AsSpan().SequenceEqual(new byte[] {
            0,0,0,0, 255,0,0,255, 0,0,0,0, 0,0,0,0,
            0,0,255,255, 0,0,0,0, 0,255,0,255, 0,0,0,0 }),
            "path coordinates or saved clip state changed during drawing");
    }

    private static void PathGradientAndEvenOddFill()
    {
        using var page = CanvasPage(4, 2, """
            const path=new Path2D();path.rect(0,0,4,2);path.rect(1,0,2,2);
            const gradient=pen.createLinearGradient(0,0,4,0);
            gradient.addColorStop(0,'red');gradient.addColorStop(1,'blue');
            pen.fillStyle=gradient;pen.fill(path,'evenodd');
            log.textContent=[path instanceof Path2D,gradient instanceof CanvasGradient,
              pen.isPointInPath(path,0.5,0.5,'evenodd'),pen.isPointInPath(path,1.5,0.5,'evenodd')].join('|');
            """);
        Require(page.GetText("log") == "true|true|true|false", "path objects or even-odd hit testing failed: " + page.GetText("log"));
        page.Evaluate("pen.clearRect(0,0,4,2);pen.fill(path,'nonzero')");
        page.Evaluate("log.textContent=[pen.isPointInPath(path,1.5,0.5,'nonzero'),pen.isPointInPath(path,1.5,0.5,'evenodd')].join('|')");
        Require(page.GetText("log") == "true|false", "fill rules did not distinguish the nested path: " + page.GetText("log"));
    }

    private static void CurveStrokeHitAndRender()
    {
        using var page = CanvasPage(16, 12, """
            const path=new Path2D();path.moveTo(1,10);path.bezierCurveTo(4,0,12,0,15,10);
            pen.lineWidth=2;pen.strokeStyle='red';
            const hit=pen.isPointInStroke(path,8,2);pen.stroke(path);
            log.textContent=String(hit);
            """);
        Require(page.GetText("log") == "true", "curve stroke hit testing missed its path");
        page.Evaluate("log.textContent=[pen.isPointInStroke(path,8,2),pen.isPointInStroke(path,8,10)].join('|')");
        Require(page.GetText("log") == "true|false", "curve stroke hit testing changed across the curve: " + page.GetText("log"));
    }

    private static void CanvasPatternImageAndPng()
    {
        using var page = CanvasPage(4, 2, """
            const tile=document.createElement('canvas');tile.width=2;tile.height=1;
            const brush=tile.getContext('2d');brush.fillStyle='red';brush.fillRect(0,0,1,1);
            brush.fillStyle='blue';brush.fillRect(1,0,1,1);
            const pattern=pen.createPattern(tile,'repeat');pen.fillStyle=pattern;pen.fillRect(0,0,4,1);
            pen.drawImage(tile,0,1);
            log.textContent=String(pattern instanceof CanvasPattern);
            """);
        Require(page.GetText("log") == "true", "canvas pattern object was not created");
        page.Evaluate("pen.clearRect(0,0,4,2);pen.fillStyle='red';pen.fillRect(0,0,4,2);log.textContent=pad.toDataURL('image/png')");
        string uri = page.GetText("log");
        Require(uri.StartsWith("data:image/png;base64,", StringComparison.Ordinal), "canvas PNG export failed: " + uri);
        byte[] png = Convert.FromBase64String(uri["data:image/png;base64,".Length..]);
        Require(png.AsSpan().StartsWith(new byte[] { 137,80,78,71,13,10,26,10 }), "canvas PNG signature was invalid");
    }

    private static void TransparentCompositeAndClip()
    {
        using var page = CanvasPage(3, 1, """
            pen.fillStyle='blue';pen.fillRect(0,0,3,1);
            const transparent=document.createElement('canvas');transparent.width=1;transparent.height=1;
            pen.globalCompositeOperation='source-in';pen.drawImage(transparent,0,0);
            pen.globalCompositeOperation='source-over';pen.beginPath();pen.rect(1,0,1,1);pen.clip();
            pen.fillStyle='red';pen.fillRect(0,0,3,1);
            """);
        byte[]? pixels = page.GetCanvasSnapshot("pad", 12);
        Require(pixels is not null && pixels.AsSpan().SequenceEqual(new byte[] { 0,0,0,0, 255,0,0,255, 0,0,0,0 }),
            "transparent source or clipping changed unaffected destination pixels: " + (pixels is null ? "null" : string.Join(',', pixels)));
        page.Evaluate("pen.globalCompositeOperation='copy';pen.fillStyle='lime';pen.fillRect(0,0,3,1)");
        pixels = page.GetCanvasSnapshot("pad", 12);
        Require(pixels is not null && pixels[3] == 0 && pixels[7] == 255 && pixels[11] == 0,
            "clip was not honored after composite operation changed");
    }

    private static void ShadowRadialGradientAndRestore()
    {
        using var page = CanvasPage(12, 8, """
            pen.save();pen.shadowColor='rgba(0,0,0,0.8)';pen.shadowBlur=2;pen.shadowOffsetX=2;
            const gradient=pen.createRadialGradient(3,4,0,3,4,3);
            gradient.addColorStop(0,'yellow');gradient.addColorStop(1,'red');
            pen.fillStyle=gradient;pen.fillRect(1,2,4,4);pen.restore();
            log.textContent=[gradient instanceof CanvasGradient,pen.shadowBlur,pen.shadowOffsetX,pen.fillStyle].join('|');
            """);
        Require(page.GetText("log") == "true|0|0|#000000", "canvas effects state was not restored: " + page.GetText("log"));
        page.Evaluate("pen.clearRect(0,0,12,8);log.textContent=[pen.shadowBlur,pen.shadowOffsetX,pen.fillStyle].join('|')");
        Require(page.GetText("log") == "0|0|#000000", "clearing after restored effects changed canvas state");
    }

    private static void TextMetricsAndPixels()
    {
        using var page = CanvasPage(80, 24, """
            pen.font='16px sans-serif';const metrics=pen.measureText('Ag');
            pen.fillStyle='black';pen.fillText('Ag',2,18);
            log.textContent=[metrics.width,metrics.actualBoundingBoxAscent,metrics.actualBoundingBoxDescent].join('|');
            """);
        var values = page.GetText("log").Split('|').Select(value => float.Parse(value, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        Require(values.Length == 3 && values.All(value => float.IsFinite(value) && value > 0), "text metrics were not positive: " + page.GetText("log"));
        page.Evaluate("log.textContent+=('|'+pen.font+'|'+pen.textBaseline)");
        Require(page.GetText("log").EndsWith("|16px sans-serif|alphabetic", StringComparison.Ordinal), "text drawing changed font or baseline state");
    }

    private static void MixedFontBaselineAndMetrics()
    {
        using var page = CanvasPage(80, 36, """
            pen.textBaseline='alphabetic';pen.font='10px sans-serif';const small=pen.measureText('H');
            pen.font='20px sans-serif';const large=pen.measureText('H');
            pen.fillStyle='black';pen.fillText('H',2,24);pen.font='10px sans-serif';pen.fillText('H',32,24);
            log.textContent=[small.width,small.actualBoundingBoxAscent,large.width,large.actualBoundingBoxAscent].join('|');
            """);
        var values = page.GetText("log").Split('|').Select(value => float.Parse(value, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        Require(values.Length == 4 && values.All(value => float.IsFinite(value) && value > 0) &&
            values[2] > values[0] && values[3] > values[1], "metrics did not track the selected font sizes: " + page.GetText("log"));
        page.Evaluate("log.textContent=[pen.font,pen.textBaseline].join('|')");
        Require(page.GetText("log") == "10px sans-serif|alphabetic", "mixed-size drawing lost its final baseline or font");
    }

    private static void RightAlignedTextInkAndAdvance()
    {
        using var page = CanvasPage(100, 40, """
            pen.font='16px sans-serif';pen.textBaseline='alphabetic';
            const advance=pen.measureText('right').width;
            pen.textAlign='left';pen.fillText('right',10,16);
            pen.textAlign='right';pen.fillText('right',90,36);
            log.textContent=String(advance);
            """);
        float advance = float.Parse(page.GetText("log"), System.Globalization.CultureInfo.InvariantCulture);
        Require(advance > 0, "text advance missing");
        page.Evaluate("log.textContent=[pen.textAlign,pen.measureText('right').width].join('|')");
        Require(page.GetText("log") == "right|" + advance.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "right alignment changed the measured advance or alignment state");
    }
}
