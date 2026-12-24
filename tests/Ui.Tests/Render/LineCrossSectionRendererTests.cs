using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.Em.LineSolver;
using CircuitRF.Render;
using CircuitRF.Ui.Capture;
using CircuitRF.Engine.Mom.LineSolver;
using SkiaSharp;
using Xunit;

namespace CircuitRF.Ui.Tests.Render;

public class LineCrossSectionRendererTests
{
    /// <summary>Every dimension on the drawing measures the box of that name, and the drawing is not empty.</summary>
    [Fact]
    public void EveryCrossSection_IsDrawnWithTheDimensionsTyped()
    {
        var details = new LineBoardDetails(LineCover.SolderMask, LowerH: 0.3e-3, Etch: 10e-6);
        foreach (var e in LineCalcElements.All.Where(e => e.HasField))
        {
            var typed = e.Physical.Concat(e.Substrate).ToDictionary(b => b.Key, b => b.Default);
            var section = e.Section(new(typed), details);
            foreach (var d in section.Dimensions.Where(d => typed.ContainsKey(d.Name)))
                Assert.True(Math.Abs(d.Metres - typed[d.Name]) < 1e-9, $"{e.Label}: {d.Name} drawn as {d.Metres}, typed {typed[d.Name]}");
            Assert.Contains(section.Dimensions, d => d.Name == (section.Bore is null ? "W" : "Di"));

            using var bitmap = new SKBitmap(480, 260);
            using (var canvas = new SKCanvas(bitmap)) LineCrossSectionRenderer.Draw(canvas, new SKRect(0, 0, 480, 260), section);
            Assert.Contains(bitmap.Pixels, p => p.Alpha > 0);
        }
    }

    /// <summary>A vector copy holds no pixels, field shown or not, and draws the field in as many colours as the settings' bands; a
    /// bitmap copy is a bitmap alone.</summary>
    [Fact]
    public void AVectorCopy_HasNoPixels_AndTheBandsAskedFor()
    {
        var e = LineCalcElements.Of(LineCalcPart.Microstrip);
        var section = e.Section(new(e.Physical.Concat(e.Substrate).ToDictionary(b => b.Key, b => b.Default)), LineBoardDetails.Bare);
        LineCrossSectionRenderer.ComputeWorldBounds(section.Problem, out double x0, out double x1, out double y0, out double y1);
        var field = CrossSectionBemSolver.ComputeFieldMap(section.Problem, 1e9, x0, x1, y0, y1, 120, 60);
        CopiedPicture Picture(CrossSectionFieldMap? shown) => new((canvas, bands) => LineCrossSectionRenderer.Draw(canvas, new SKRect(0, 0, 480, 260),
            section, new LineCrossSectionRenderOptions(Field: shown, FieldBands: bands)), 480, 260);
        var settings = WindowCaptureSettings.DefaultFor(windows: false);
        string Svg(CrossSectionFieldMap? shown, int bands) => PictureCopy.Build(Picture(shown), settings with { FieldBands = bands }, []).Svg!;
        static int Fills(string svg) => System.Text.RegularExpressions.Regex.Matches(svg, "fill=\"(#[0-9A-Fa-f]{6})\"").Select(m => m.Groups[1].Value).Distinct().Count();

        var (plain, few, many) = (Svg(null, 16), Svg(field, 16), Svg(field, 64));
        foreach (string svg in new[] { plain, few, many }) Assert.DoesNotContain("<image", svg);
        Assert.InRange(Fills(few), 16, 24);
        Assert.InRange(Fills(many), 56, 72);

        foreach (var shown in new[] { null, field })
        {
            Assert.NotEmpty(PictureCopy.Bytes(Picture(shown), WindowCaptureFormat.Pdf, settings)!);
            var bitmap = PictureCopy.Build(Picture(shown), settings with { Format = WindowCaptureFormat.Bitmap }, []);
            Assert.True(bitmap is { Svg: null, Pdf: null, Png.Length: > 0 });
        }
    }
}
