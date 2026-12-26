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

    /// <summary>A long number beside the board is not cut at the drawing's edge: the margin fits it.</summary>
    [Fact]
    public void ALongHeight_IsDrawnInsideTheDrawing()
    {
        var e = LineCalcElements.Of(LineCalcPart.Stripline);
        var typed = e.Physical.Concat(e.Substrate).ToDictionary(b => b.Key, b => b.Default);
        (typed["H"], typed["T"]) = (2.4691e-6, 0.2e-6);   // "Hb 0.001135 mm"
        using var bitmap = new SKBitmap(560, 320);
        using (var canvas = new SKCanvas(bitmap))
            LineCrossSectionRenderer.Draw(canvas, new SKRect(0, 0, 560, 320), e.Section(new(typed), LineBoardDetails.Bare));
        for (int y = 0; y < bitmap.Height; y++)
            foreach (int x in new[] { 0, 1, 558, 559 })
                Assert.True(bitmap.GetPixel(x, y).Alpha == 0, $"drawn at x = {x}, y = {y}");
    }

    /// <summary>Round a coax's pin E points away from it and H goes round it, right-handed for a current out of the page; both fall as 1/r, and
    /// H not by εr.</summary>
    [Fact]
    public void ACoaxsFields_AreRadialAndRound()
    {
        var e = LineCalcElements.Of(LineCalcPart.Coaxial);
        var section = e.Section(new(e.Physical.Concat(e.Substrate).ToDictionary(b => b.Key, b => b.Default)), LineBoardDetails.Bare);
        double r = section.Bore!.Radius;
        foreach (bool magnetic in new[] { false, true })
        {
            var map = CrossSectionBemSolver.ComputeFieldMap(section.Problem, 1e9, -r, r, -r, r, 41, 41, magnetic: magnetic);
            double? constant = null;
            foreach (var (row, col) in new[] { (20, 33), (32, 28), (8, 12), (20, 5) })
            {
                double x = map.XMin + 2 * r * col / 40, y = map.YMin + 2 * r * row / 40, at = Math.Sqrt(x * x + y * y);
                int k = row * 41 + col;
                double outward = (map.Fx[k] * x + map.Fy[k] * y) / at / map.EMagnitude[k], round = (map.Fy[k] * x - map.Fx[k] * y) / at / map.EMagnitude[k];
                Assert.True((magnetic ? round : outward) > 0.999, $"{(magnetic ? "H" : "E")} at {x:G3}, {y:G3}: outward {outward:F4}, round {round:F4}");
                Assert.Equal(1, map.EMagnitude[k] * at / (constant ??= map.EMagnitude[k] * at), 0.01);
            }
        }
    }

    /// <summary>The 0 inside a metal is not drawn beside it: a field equal everywhere outside the metal looks like one equal everywhere.</summary>
    [Theory]
    [InlineData(LineCalcPart.Stripline)]
    [InlineData(LineCalcPart.CoupledGroundedCoplanar)]
    [InlineData(LineCalcPart.Coaxial)]
    public void TheFieldMeetsTheMetal_WithNoWeakerColourBetween(LineCalcPart part)
    {
        var e = LineCalcElements.Of(part);
        var section = e.Section(new(e.Physical.Concat(e.Substrate).ToDictionary(b => b.Key, b => b.Default)), LineBoardDetails.Bare);
        LineCrossSectionRenderer.ComputeWorldBounds(section, out double x0, out double x1, out double y0, out double y1);
        var solved = CrossSectionBemSolver.ComputeFieldMap(section.Problem, 1e9, x0, x1, y0, y1, 97, 61);
        Assert.Contains(true, solved.InMetal);
        var outside = solved with { EScale = 1, EMagnitude = [.. solved.InMetal.Select(m => m ? 0.0 : 1)] };
        var everywhere = outside with { EMagnitude = [.. solved.InMetal.Select(_ => 1.0)] };

        foreach (int? bands in new int?[] { null, 16 })
            Assert.Equal(0, Pixels(everywhere, bands).Zip(Pixels(outside, bands)).Count(p => Apart(p.First, p.Second) > 3));   // rounding, under a metal's soft edge

        static int Apart(SKColor a, SKColor b) =>
            Math.Max(Math.Abs(a.Red - b.Red), Math.Max(Math.Abs(a.Green - b.Green), Math.Abs(a.Blue - b.Blue)));

        SKColor[] Pixels(CrossSectionFieldMap field, int? bands)
        {
            using var bitmap = new SKBitmap(1200, 700);
            using (var canvas = new SKCanvas(bitmap))
                LineCrossSectionRenderer.Draw(canvas, new SKRect(0, 0, 1200, 700), section, new(Field: field, FieldBands: bands));
            return bitmap.Pixels;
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
