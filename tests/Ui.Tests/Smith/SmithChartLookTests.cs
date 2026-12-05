using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CircuitRF.Design.Smith;
using CircuitRF.Design.Theming;
using CircuitRF.Render;
using CircuitRF.Render.DataDisplay;
using CircuitRF.Render.Smith;
using CircuitRF.Ui.Matching;
using CircuitRF.Ui.Smith;
using SkiaSharp;
using Sch = CircuitRF.Design.Schematic;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Smith;

/// <summary>
/// The Smith chart's look (<see cref="SmithChartLook"/>, docs/design/smith-chart.md §5.4a): grid
/// density, Z/Y/ZY, rim rings, rulers, the compressed chart, the λ rays, and that a chart nobody set
/// any of these on draws exactly what it drew before they existed.
/// </summary>
[Collection(SkiaFontsTypefaceCollection.Name)]   // compares rendered text bytes; see that type
public sealed class SmithChartLookTests(ITestOutputHelper output)
{
    private static readonly (double W, double H) Canvas = (520.0, 520.0);

    /// <summary>
    /// SHA-256 of the SVG the tree BEFORE this change drew for each default chart (520 × 520, light
    /// unless named dark, watermark off), clip ids renumbered as <see cref="Normalised"/> does — Skia
    /// numbers them from a process-wide counter, so the same picture gets different ids in a different
    /// test order. Recorded by rendering on the unmodified tree; a hash rather than four 100–200 kB files.
    /// </summary>
    private static readonly Dictionary<string, string> BaseSvgSha256 = new()
    {
        ["default-z"]       = "84eec6c19fbf84141e4b9b737f18455fb0db0298b0b699568025a43d428ad47a",
        ["default-zy"]      = "b3fa61ff4aef512f7677e3ca6fd431eae283b7dc4f96740d852777c8f0d1b6fd",
        ["zoomed-out-z"]    = "53bf7c52e454350e201bd7c25a799a5e91338f511c34d6c01da2763c9cfa8ca0",
        ["default-zy-dark"] = "066264260ca831b8b54286960cce27d089a798835418a8cb3209d26f32e1e652",
    };

    /// <summary>The SVG with its clip ids renumbered in order of first appearance.</summary>
    private static string Normalised(string svg)
    {
        var ids = new Dictionary<string, string>();
        return Regex.Replace(svg, "cl_[0-9a-f]+", m =>
            ids.TryGetValue(m.Value, out var id) ? id : ids[m.Value] = "cl_" + ids.Count);
    }

    private static string Sha256(string svg)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Normalised(svg))));

    private static Plot SmithPlot(double half = 1.0, SmithChartLook? look = null)
    {
        var plot = new Plot(PlotType.Smith, FreqUnit.GHz);
        plot.Axes.Window = new PlotRect(-half, -half, 2 * half, 2 * half);
        if (look is not null) plot.SmithLook = look;
        return plot;
    }

    private static string Svg(Plot plot, RenderTheme theme, (double W, double H)? size = null)
    {
        var (w, h) = size ?? Canvas;
        using var stream = new SKDynamicMemoryWStream();
        using (var canvas = SKSvgCanvas.Create(SKRect.Create(0, 0, (float)w, (float)h), stream))
            PlotRenderer.Draw(canvas, (w, h), plot, PlotDetail.Full, theme, watermarkOpacity: 0f);
        using var data = stream.DetachAsData();
        return Encoding.UTF8.GetString(data.ToArray());
    }

    // ═════════════════════════════════════════════════════════════════════════
    //  C1 — Normal is the grid every chart drew before; the other densities
    // ═════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// <b>A chart with the default look renders byte for byte what the code before this change
    /// rendered</b> (<see cref="BaseSvgSha256"/>). The admittance grid is set the old way, through
    /// <see cref="Plot.ShowSmithAdmittanceGrid"/>, and again as the new ZY grid.
    /// </summary>
    [Theory]
    [InlineData("default-z",       1.0, false, false)]
    [InlineData("default-zy",      1.0, true,  false)]
    [InlineData("zoomed-out-z",    2.0, false, false)]
    [InlineData("default-zy-dark", 1.0, true,  true)]
    public void TheDefaultLookDrawsExactlyTheGridItDrewBefore(string golden, double half, bool admittance, bool dark)
    {
        var theme = dark ? RenderTheme.Dark : RenderTheme.Light;

        var oldWay = SmithPlot(half);
        oldWay.ShowSmithAdmittanceGrid = admittance;
        Assert.Equal(BaseSvgSha256[golden], Sha256(Svg(oldWay, theme)));

        var newWay = SmithPlot(half, SmithChartLook.Default with
        {
            Grid = admittance ? SmithGridFamily.ZY : SmithGridFamily.Z, Density = SmithGridDensity.Normal,
        });
        Assert.Equal(BaseSvgSha256[golden], Sha256(Svg(newWay, theme)));
    }

    [Fact]
    public void CoarseIsThreeLinesEachWayTheWholeWay()
    {
        var lines = SmithChartPaper.Lines(SmithGridDensity.Coarse);
        Assert.Equal([0.5, 1.0, 2.0], lines.Select(l => l.Value));
        Assert.All(lines, l => Assert.True(double.IsPositiveInfinity(l.To) && l.From == 0));
    }

    /// <summary>
    /// <b>Paper's line set, counted by hand from the regional rule</b>: regions bounded at 0, 0.2,
    /// 0.5, 1, 2, 5, 10, 20, 50 with steps 0.01, 0.02, 0.05, 0.1, 0.2, 1, 2, 10. A value runs on into
    /// the next region while it is a multiple of that region's (coarser) step; the bounds are majors
    /// and run the whole way.
    /// </summary>
    [Fact]
    public void PaperIsTheRegionalGrid()
    {
        var lines = SmithChartPaper.Lines(SmithGridDensity.Paper);

        // 19 + 15 + 10 + 10 + 15 + 5 + 5 + 3 in the eight regions, and the outer bound 50.
        Assert.Equal(83, lines.Count);
        Assert.Equal([0.2, 0.5, 1, 2, 5, 10, 20, 50], lines.Where(l => l.Major).Select(l => l.Value));
        Assert.All(lines.Where(l => l.Major), l => Assert.True(double.IsPositiveInfinity(l.To)));

        double To(double v) => lines.Single(l => Math.Abs(l.Value - v) < 1e-9).To;
        Assert.Equal(0.2, To(0.01));   // 0.01 is not a multiple of 0.02
        Assert.Equal(2.0, To(0.1));    // a multiple of 0.02, 0.05 and 0.1 but not of 0.2
        Assert.Equal(2.0, To(0.3));
        Assert.Equal(5.0, To(0.4));    // …and 0.4 is a multiple of 0.2 but not of 1
        Assert.Equal(10.0, To(3));     // a multiple of 1, not of 2
        Assert.Equal(20.0, To(4));     // a multiple of 2, not of 10
        Assert.Equal(50.0, To(30));
    }

    [Fact]
    public void FineSitsBetweenNormalAndPaper()
    {
        var fine = SmithChartPaper.Lines(SmithGridDensity.Fine);
        // 0.05 0.1 0.15 | 0.2 0.3 0.4 | 0.5 … 0.9 | 1 1.2 … 1.8 | 2 3 4 | 5 | 10 | 20 | 50
        Assert.Equal(23, fine.Count);
        Assert.Equal([0.2, 0.5, 1, 2, 5, 10, 20, 50], fine.Where(l => l.Major).Select(l => l.Value));
    }

    /// <summary>
    /// <b>Auto follows the zoom</b>: the level is decided by how large the unit disc is drawn, so the
    /// default window on an ordinary canvas is the Normal grid — the same picture as Normal — and
    /// zooming in by four brings in the Paper grid.
    /// </summary>
    [Fact]
    public void AutoChangesLevelWithTheZoom()
    {
        Assert.Equal(SmithGridDensity.Coarse, SmithChartPaper.Resolve(SmithGridDensity.Auto, 80));
        Assert.Equal(SmithGridDensity.Normal, SmithChartPaper.Resolve(SmithGridDensity.Auto, 250));
        Assert.Equal(SmithGridDensity.Fine,   SmithChartPaper.Resolve(SmithGridDensity.Auto, 600));
        Assert.Equal(SmithGridDensity.Paper,  SmithChartPaper.Resolve(SmithGridDensity.Auto, 1000));
        Assert.Equal(SmithGridDensity.Fine,   SmithChartPaper.Resolve(SmithGridDensity.Fine, 80));

        var auto = SmithChartLook.Default with { Density = SmithGridDensity.Auto };
        Assert.Equal(BaseSvgSha256["default-z"], Sha256(Svg(SmithPlot(1.0, auto), RenderTheme.Light)));

        string zoomedAuto  = Sha256(Svg(SmithPlot(0.25, auto), RenderTheme.Light));
        string zoomedPaper = Sha256(Svg(SmithPlot(0.25, auto with { Density = SmithGridDensity.Paper }), RenderTheme.Light));
        Assert.Equal(zoomedPaper, zoomedAuto);
        Assert.NotEqual(Sha256(Svg(SmithPlot(0.25), RenderTheme.Light)), zoomedAuto);
    }

    // ═════════════════════════════════════════════════════════════════════════
    //  C2 — Z, Y, ZY and their colour roles
    // ═════════════════════════════════════════════════════════════════════════

    /// <summary>A grid family's arcs in an SVG: a stroke of that colour drawn TRANSLUCENT, which the
    /// outline and the real axis (full strength, the theme's grid colour) are not.</summary>
    private static bool HasFamily(string svg, SKColor c)
        => Regex.IsMatch(svg, $"stroke=\"#{c.Red:X2}{c.Green:X2}{c.Blue:X2}\"[^>]*stroke-opacity=");

    [Theory]
    [InlineData(SmithGridDensity.Normal)]
    [InlineData(SmithGridDensity.Paper)]
    public void EachGridFamilyIsDrawnInItsOwnRole(SmithGridDensity density)
    {
        var theme = RenderTheme.Light;
        var z = theme.SmithImpedanceGridColor;
        var y = theme.SmithAdmittanceGridColor;

        string Of(SmithGridFamily g) => Svg(SmithPlot(1.0, SmithChartLook.Default with { Grid = g, Density = density }), theme);
        string zSvg = Of(SmithGridFamily.Z), ySvg = Of(SmithGridFamily.Y), zySvg = Of(SmithGridFamily.ZY);

        Assert.True(HasFamily(zSvg, z));  Assert.False(HasFamily(zSvg, y));
        Assert.False(HasFamily(ySvg, z)); Assert.True(HasFamily(ySvg, y));
        Assert.True(HasFamily(zySvg, z)); Assert.True(HasFamily(zySvg, y));
    }

    /// <summary>The two roles resolve from the colour theme, and the built-in values are the colours
    /// the grid was drawn in before they were roles — the theme's grid grey and the faded red.</summary>
    [Fact]
    public void TheGridColoursAreThemeRolesWithTheOldColoursAsDefaults()
    {
        Assert.Equal(RenderTheme.Light.GridColor, RenderTheme.SmithGridColor(ColorTheme.BuiltIn, ColorRole.SmithImpedanceGrid, dark: false));
        Assert.Equal(RenderTheme.Dark.GridColor,  RenderTheme.SmithGridColor(ColorTheme.BuiltIn, ColorRole.SmithImpedanceGrid, dark: true));
        Assert.Equal(new SKColor(198, 64, 64),    RenderTheme.SmithGridColor(ColorTheme.BuiltIn, ColorRole.SmithAdmittanceGrid, dark: false));
        Assert.Contains(ColorRole.SmithImpedanceGrid,  ColorRole.All);
        Assert.Contains(ColorRole.SmithAdmittanceGrid, ColorRole.All);

        var (light, dark) = ColorTheme.BuiltIn.GetRoleMaps();
        var custom = new ColorTheme("Custom",
            new Dictionary<string, Rgba>(light) { [ColorRole.SmithAdmittanceGrid] = new(10, 20, 30) },
            new Dictionary<string, Rgba>(dark));
        Assert.Equal(new SKColor(10, 20, 30), RenderTheme.SmithGridColor(custom, ColorRole.SmithAdmittanceGrid, dark: false));

        // A host's own grid colour (harmonicaRF's panel) is kept while the role is at its built-in value.
        Assert.Equal(new SKColor(1, 2, 3), (RenderTheme.Dark with { GridColor = new SKColor(1, 2, 3) }).SmithImpedanceGridColor);
    }

    // ═════════════════════════════════════════════════════════════════════════
    //  C3 — the rings; C4 — the rulers
    // ═════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// <b>The wavelength scales, from the textbook rule</b>: moving toward the generator turns Γ
    /// clockwise by 720° per wavelength, and the scale's zero is at the short-circuit point, ∠Γ = 180°.
    /// So λ_gen = (180° − φ)/720° and λ_load = (180° + φ)/720°, each modulo ½.
    /// </summary>
    [Theory]
    [InlineData(180.0,  0.0,   0.0)]
    [InlineData(0.0,    0.25,  0.25)]
    [InlineData(90.0,   0.125, 0.375)]
    [InlineData(-90.0,  0.375, 0.125)]
    [InlineData(-180.0, 0.0,   0.0)]
    public void TheRingsReadTheWavelengthScales(double phi, double towardGenerator, double towardLoad)
    {
        Assert.Equal(towardGenerator, SmithChartPaper.WavelengthsTowardGenerator(phi), 12);
        Assert.Equal(towardLoad,      SmithChartPaper.WavelengthsTowardLoad(phi), 12);
    }

    [Fact]
    public void TheRingTicksAreAtTheirAngles()
    {
        var gen = SmithChartPaper.WavelengthTicks(towardGenerator: true, labelEvery: 10).ToList();
        Assert.Equal(250, gen.Count);                                   // every 0.002 λ round ½ λ
        Assert.Equal("0.00", gen.Single(t => Math.Abs(t.PhiDeg - 180.0) < 1e-9).Label);
        Assert.Equal("0.25", gen.Single(t => Math.Abs(t.PhiDeg) < 1e-9).Label);

        var load = SmithChartPaper.WavelengthTicks(towardGenerator: false, labelEvery: 10).ToList();
        Assert.Equal("0.25", load.Single(t => Math.Abs(t.PhiDeg) < 1e-9).Label);
        Assert.Equal("0.12", load.Single(t => Math.Abs(t.PhiDeg - (-93.6)) < 1e-9).Label);  // (180 − 93.6)/720 = 0.12

        var angle = SmithChartPaper.AngleTicks(labelEvery: 30).ToList();
        Assert.Equal(180, angle.Count);                                 // every 2°
        Assert.Equal(["-150", "-120", "-90", "-60", "-30", "0", "30", "60", "90", "120", "150", "180"],
                     angle.Where(t => t.Label is not null).Select(t => t.Label));
    }

    /// <summary><b>|Γ| = ⅓ is VSWR 2 is a return loss of 9.54 dB</b>: (1 + ⅓)/(1 − ⅓) = 2 and
    /// −20·log₁₀(⅓) = 20·log₁₀ 3 = 9.5424 dB; the mismatch loss −10·log₁₀(1 − ⅑) = 0.5115 dB.</summary>
    [Fact]
    public void TheRulersShareOneRadialMapping()
    {
        const double m = 1.0 / 3.0;
        Assert.Equal(2.0,    SmithChartPaper.VswrOf(m), 12);
        Assert.Equal(9.5424, SmithChartPaper.ReturnLossDbOf(m), 4);
        Assert.Equal(0.5115, SmithChartPaper.MismatchLossDbOf(m), 4);
        Assert.Equal(m, SmithChartPaper.MagnitudeOfVswr(2.0), 12);
        Assert.Equal(m, SmithChartPaper.MagnitudeOfReturnLossDb(20.0 * Math.Log10(3.0)), 12);
        Assert.Equal(m, SmithChartPaper.MagnitudeOfMismatchLossDb(-10.0 * Math.Log10(8.0 / 9.0)), 12);

        // On the canvas: the rulers run from the disc's left rim (|Γ| = 1) to its centre (0), at the
        // disc's own radius, so VSWR 2 is a third of the radius left of the centre.
        var plot = SmithPlot(1.0, SmithChartLook.Default with { RulerVswr = true, RulerReturnLoss = true });
        var tf   = PlotRenderer.BuildTransforms(plot, Canvas);
        var ctr  = tf.PrimaryToCanvas(0, 0);
        float r  = tf.PrimaryToCanvas(1, 0).X - ctr.X;
        Assert.Equal(ctr.X - r, SmithChartPaper.RulerX(plot, tf, Canvas, 1.0), 3);
        Assert.Equal(ctr.X,     SmithChartPaper.RulerX(plot, tf, Canvas, 0.0), 3);
        Assert.Equal(ctr.X - r / 3f, SmithChartPaper.RulerX(plot, tf, Canvas, SmithChartPaper.MagnitudeOfVswr(2.0)), 3);

        // The cursor is drawn only where there is something to read.
        var c = RenderTheme.SelectionColorFallback;
        string cursor = $"stroke=\"#{c.Red:X2}{c.Green:X2}{c.Blue:X2}\"";
        Assert.DoesNotContain(cursor, Svg(plot, RenderTheme.Light));
        plot.SmithRulerCursors = [new Complex(0, 1.0 / 3.0)];
        Assert.Contains(cursor, Svg(plot, RenderTheme.Light));
    }

    /// <summary>
    /// <b>Rings and rulers come out of the chart, not off the edge of it</b>: the disc shrinks by the
    /// band the rings take on every side and the rows the rulers take below, and the rows of labels
    /// under the chart start below the last ruler.
    /// </summary>
    [Fact]
    public void RingsAndRulersShrinkTheDisc()
    {
        double Side(SmithChartLook look) => PlotRenderer.BuildTransforms(SmithPlot(1.0, look), Canvas).Viewport.Width;

        var plain = SmithChartLook.Default;
        var all = plain with
        {
            RingAngle = true, RingTowardGenerator = true, RingTowardLoad = true,
            RulerVswr = true, RulerReturnLoss = true,
        };
        // availH = 1 − top − bottom − 2·rings − rulers, as fractions of the side: 0.01 + 0.01 + 2·3·0.042
        // + (0.02 + 2·0.05) = 0.392 taken where 0.02 was.
        Assert.Equal(1 - 0.02, Side(plain), 9);
        Assert.Equal(1 - 0.02 - 2 * 3 * SmithChartPaper.RingBandFraction
                         - (SmithChartPaper.RulerGapFraction + 2 * SmithChartPaper.RulerRowFraction),
                     Side(all), 9);

        // The label strips go outside the rings: the chart's rectangle is the disc's grown by them.
        var vp   = PlotRenderer.BuildTransforms(SmithPlot(1.0, all), Canvas).Viewport;
        var rect = PlotCanvasGeometry.ChartRect(SmithPlot(1.0, all), Canvas.W, Canvas.H);
        Assert.Equal(vp.X * Canvas.W - 3 * SmithChartPaper.RingBandFraction * Canvas.W, rect.Left, 6);
        Assert.Equal(vp.Width * Canvas.W + 6 * SmithChartPaper.RingBandFraction * Canvas.W, rect.Width, 6);

        // The rows under the chart need the same room as before: the disc shrank by what the drop adds.
        var plot = SmithPlot(1.0, all);
        Assert.Equal(PlotCanvasGeometry.BottomLabelExtraLogical(SmithPlot(1.0), 520),
                     PlotCanvasGeometry.BottomLabelExtraLogical(plot, 520), 3);   // a float drop, in logical px
    }

    // ═════════════════════════════════════════════════════════════════════════
    //  C5 — the compressed chart
    // ═════════════════════════════════════════════════════════════════════════

    [Theory]
    [InlineData(2.0)]
    [InlineData(3.16)]
    public void ACompressedChartFitsItsOuterRadius(double g)
    {
        var plot = new Plot(PlotType.Smith, FreqUnit.GHz) { SmithLook = SmithChartLook.Default with { OuterGamma = g } };
        plot.Autoscale(force: true);
        Assert.Equal(new PlotRect(-g, -g, 2 * g, 2 * g), plot.Axes.Window);

        // …and it is drawn: the rim is a circle of radius g times the unit circle's.
        var tf    = PlotRenderer.BuildTransforms(plot, Canvas);
        float unit = tf.PrimaryToCanvas(1, 0).X - tf.PrimaryToCanvas(0, 0).X;
        Assert.Equal((float)(Canvas.W * tf.Viewport.Width / 2.0), (float)(unit * g), 2);
        Assert.NotEqual(Svg(SmithPlot(g), RenderTheme.Light), Svg(plot, RenderTheme.Light));
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(25.0)]
    [InlineData(double.NaN)]
    public void AnOuterRadiusAFileCannotMeanIsReadAsOne(double g)
        => Assert.Equal(1.0, SmithChartLook.FromFile(SmithChartLook.Default with { OuterGamma = g }, false).OuterGamma);

    /// <summary><b>A grid or a density a file gives as a number this build has no value for reads as the
    /// default</b> — the reader takes numbers as well as names, and the grid drawer would otherwise throw
    /// on every frame.</summary>
    [Fact]
    public void AGridOrDensityAFileCannotMeanIsReadAsTheDefault()
    {
        var cfg = JsonSerializer.Deserialize<PlotContainerConfig>(
            """{ "SmithChart": { "Grid": 7, "Density": 9, "RulerVswr": true } }""", DataDisplayJson.Options)!;
        var look = SmithChartLook.FromFile(cfg.SmithChart, admittanceGrid: true);
        Assert.Equal(SmithChartLook.Default with { Grid = SmithGridFamily.ZY, RulerVswr = true }, look);
        Assert.Contains("VSWR", Svg(SmithPlot(look: look), RenderTheme.Light));

        var d = new SmithDesign();
        d.Generator.Rows.Add(new SmithGeneratorRow(2e9, 50.0, 0.0));
        d.Chart.Look = Busy;
        string csmith = Regex.Replace(SmithDesignIo.SerializeUnvalidated(d), "\"Paper\"", "9");
        Assert.Equal(Busy with { Density = SmithGridDensity.Normal }, SmithDesignIo.Deserialize(csmith).Chart.Look);
    }

    // ═════════════════════════════════════════════════════════════════════════
    //  B2 — the λ rays
    // ═════════════════════════════════════════════════════════════════════════

    /// <summary><b>A 90° line at its own reference frequency is a quarter wave</b>: 90/360 = 0.25 λ,
    /// and at twice the frequency it is half a wave.</summary>
    [Fact]
    public void ALambdaRayStatesTheLinesLengthInWavelengths()
    {
        Assert.Equal(0.25, SmithChartPaper.LineWavelengths(90, 2e9, 2e9), 12);
        Assert.Equal(0.5,  SmithChartPaper.LineWavelengths(90, 4e9, 2e9), 12);

        var d = new SmithDesign();
        d.Generator.Rows.Add(new SmithGeneratorRow(2e9, 25.0, 0.0));
        d.Elements.Add(new SmithElement
        {
            Kind = SmithElementKind.Tline, Placement = SmithPlacement.Series, Name = "TL1",
            Values = new SmithElementValues { Z0Ohm = 50, ElectricalLengthDeg = 90, ReferenceFrequencyHz = 2e9 },
        });

        Assert.Empty(SmithPlotBuilder.BuildScene(d, null, Canvas, null).LambdaRays);

        d.Chart.ShowLambdaRays = true;
        var ray = Assert.Single(SmithPlotBuilder.BuildScene(d, null, Canvas, null).LambdaRays);
        Assert.Equal(0.25, ray.Wavelengths, 12);
        // A quarter wave turns Γ by 180°: 25 Ω (Γ = −⅓) becomes 100 Ω (Γ = +⅓).
        Assert.Equal(-1.0 / 3.0, ray.Start.Real, 6);
        Assert.Equal( 1.0 / 3.0, ray.End.Real, 6);
    }

    // ═════════════════════════════════════════════════════════════════════════
    //  Settings — stored only when not the default, and old files read as they always did
    // ═════════════════════════════════════════════════════════════════════════

    private static readonly SmithChartLook Busy = SmithChartLook.Default with
    {
        Grid = SmithGridFamily.ZY, Density = SmithGridDensity.Paper, RingTowardGenerator = true,
        RingAngle = true, RulerVswr = true, RulerMismatchLoss = true, OuterGamma = 3.16,
    };

    [Fact]
    public void TheCddCarriesTheLookOnlyWhenItIsNotTheDefault()
    {
        var plain = new PlotContainerConfig { SmithChart = SmithChartLook.Default.ForFile() };
        Assert.DoesNotContain("SmithChart\"", JsonSerializer.Serialize(plain, DataDisplayJson.Options));

        // ZY alone is the older flag, and only that.
        var zy = SmithChartLook.Default with { Grid = SmithGridFamily.ZY };
        Assert.Null(zy.ForFile());

        var cfg  = new PlotContainerConfig { SmithChart = Busy.ForFile(), SmithAdmittanceGrid = Busy.Grid != SmithGridFamily.Z };
        string json = JsonSerializer.Serialize(cfg, DataDisplayJson.Options);
        Assert.Contains("\"Paper\"", json);
        var back = JsonSerializer.Deserialize<PlotContainerConfig>(json, DataDisplayJson.Options)!;
        Assert.Equal(Busy, SmithChartLook.FromFile(back.SmithChart, back.SmithAdmittanceGrid));

        // A file from before: no SmithChart, the flag on — the ZY chart it always was.
        Assert.Equal(zy, SmithChartLook.FromFile(null, admittanceGrid: true));
        Assert.Equal(SmithChartLook.Default, SmithChartLook.FromFile(null, admittanceGrid: false));
    }

    [Fact]
    public void TheCsmithCarriesTheLookOnlyWhenItIsNotTheDefault()
    {
        var d = new SmithDesign();
        d.Generator.Rows.Add(new SmithGeneratorRow(2e9, 50.0, 0.0));
        string plain = SmithDesignIo.SerializeUnvalidated(d);
        Assert.DoesNotContain("\"Look\"", plain);
        Assert.DoesNotContain("ShowLambdaRays", plain);

        // ZY is still the older flag on its own, so a file another build reads means the same.
        d.Chart.ShowAdmittanceGrid = true;
        string zy = SmithDesignIo.SerializeUnvalidated(d);
        Assert.DoesNotContain("\"Look\"", zy);
        Assert.Contains("\"ShowAdmittanceGrid\": true", zy);

        d.Chart.Look = Busy;
        d.Chart.ShowLambdaRays = true;
        var back = SmithDesignIo.Deserialize(SmithDesignIo.SerializeUnvalidated(d));
        Assert.Equal(Busy, back.Chart.Look);
        Assert.True(back.Chart.ShowLambdaRays);
        Assert.True(back.Chart.ShowAdmittanceGrid);

        // …and the file written without any of it reads as the default look.
        var old = SmithDesignIo.Deserialize(plain);
        Assert.Equal(SmithChartLook.Default, old.Chart.Look);
        Assert.Equal(plain, SmithDesignIo.SerializeUnvalidated(old));
    }

    /// <summary>The look reaches the Smith Chart tool's plot from its document, which is the line
    /// that makes <c>circuitrf smith</c> draw the chart paper the document was saved with.</summary>
    [Fact]
    public void TheToolsPlotTakesItsDocumentsLook()
    {
        var d = new SmithDesign();
        d.Generator.Rows.Add(new SmithGeneratorRow(2e9, 25.0, 10.0));
        d.Chart.Look = Busy;
        var plot  = SmithPlotBuilder.NewChartPlot();
        var scene = SmithPlotBuilder.BuildScene(d, null, Canvas, null);
        SmithPlotBuilder.Fill(plot, scene, d, autoscale: true);
        Assert.Equal(Busy, plot.SmithLook);
        Assert.Equal(new PlotRect(-3.16, -3.16, 6.32, 6.32), plot.Axes.Window);
        Assert.Equal(scene.NodeGamma[^1], Assert.Single(plot.SmithRulerCursors));
    }

    /// <summary><b>In the Smith Chart tool a look set in Plot Properties is the document's</b>: one undo
    /// step, kept by the next rebuild (which every edit ends in), and shown again by the rows after an undo.
    /// The chart's own menu goes through the same setter and then PlotChanged, and is still one step, with
    /// a new outer |Γ| leaving the chart fitting rather than pinned.</summary>
    [Fact]
    public void ALookSetInTheToolsPlotPropertiesIsOneUndoStepAndSurvivesARebuild()
    {
        var d = new SmithDesign();
        d.Generator.Rows.Add(new SmithGeneratorRow(2e9, 25.0, 10.0));
        var vm = new SmithChartViewModel(d);
        var rows = vm.ChartContainer.Inspector;

        rows.SmithDensityIndex = 4;   // Paper, as the Density row writes it
        Assert.Equal(SmithGridDensity.Paper, vm.Design.Chart.Look.Density);
        Assert.Equal("Undo \"Change the chart's look\"", vm.UndoRedo.UndoDescription);
        vm.RebuildChart();
        Assert.Equal(SmithGridDensity.Paper, vm.ChartPlot.SmithLook.Density);

        vm.UndoRedo.Undo();
        Assert.Equal(SmithChartLook.Default, vm.ChartPlot.SmithLook);
        Assert.Equal(2, rows.SmithDensityIndex);
        Assert.False(vm.UndoRedo.CanUndo);

        rows.SmithLook = SmithChartLook.Default with { OuterGamma = 2.0 };
        vm.CaptureChartWindow();
        Assert.Equal(2.0, vm.Design.Chart.Look.OuterGamma);
        Assert.Null(vm.Design.Chart.Window);
        vm.UndoRedo.Undo();
        Assert.Equal(1.0, vm.ChartPlot.SmithLook.OuterGamma);
        Assert.False(vm.UndoRedo.CanUndo);
    }

    /// <summary><b>The Match Designer's Smith panel keeps its look through a refill</b> (every change to
    /// the design is one) <b>and Open in Smith Chart takes it along.</b></summary>
    [Fact]
    public void TheMatchDesignersPanelKeepsItsLookAndHandsItOn()
    {
        var model = new Sch.SchematicEditModel();
        var comp  = new Sch.EditableComponent { InstanceName = "MN1", Symbol = Sch.SymbolKind.Match };
        foreach (var dp in Sch.ComponentTypeRegistry.DefaultParameters(Sch.SymbolKind.Match, 0))
            comp.Parameters.Add(new Sch.EditableParameter
            {
                Name = dp.Name, Expression = dp.Expression, Unit = dp.Unit,
                ShowOnSchematic = dp.ShowOnSchematic, Dimension = dp.Dimension,
            });
        model.Components.Add(comp);
        var designer = new MatchDesignerViewModel();
        designer.SetTarget(new CircuitRF.Ui.ViewModels.SchematicViewModel(model), comp);
        designer.WaitForAnalysis();

        designer.SmithContainer.Inspector.SmithLook = Busy;
        designer.UpdateSmith();
        Assert.Equal(Busy, designer.SmithPlot.SmithLook);
        Assert.Equal(Busy, designer.SmithChartDocumentDesign()!.Chart.Look);
    }

    // ═════════════════════════════════════════════════════════════════════════
    //  C6 — chart paper through the ordinary export
    // ═════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// <b>A blank Smith plot with rings and rulers IS the chart paper</b>, and it is a vector: the
    /// rings' and rulers' scales are text in the SVG, not pixels.
    /// </summary>
    [Fact]
    public void ChartPaperExportsAsVectors()
    {
        var look = SmithChartLook.Default with
        {
            Grid = SmithGridFamily.ZY, Density = SmithGridDensity.Paper,
            RingTowardGenerator = true, RingTowardLoad = true, RingAngle = true,
            RulerVswr = true, RulerReturnLoss = true, RulerGamma = true, RulerMismatchLoss = true,
        };
        string svg = Svg(SmithPlot(1.0, look), RenderTheme.Light, (800, 800));
        Assert.DoesNotContain("<image", svg);
        // Each is one text element; a ring's caption is bent along the ring a word at a time.
        foreach (string text in new[] { "VSWR", "RL (dB)", "ML (dB)", "wavelengths", "generator", "load", "(degrees)", "0.10" })
            Assert.Matches($@">\s*{Regex.Escape(text)}\s*<", svg);
    }

    // ═════════════════════════════════════════════════════════════════════════
    //  Frame time
    // ═════════════════════════════════════════════════════════════════════════

    /// <summary>Not an assertion — the numbers for the record (the PR quotes them). The Paper grid is
    /// built once in the Γ plane and transformed per frame, so a pan costs a path transform.</summary>
    [Fact]
    public void FrameTimes()
    {
        double Time(Plot plot)
        {
            using var bmp = new SKBitmap(800, 800);
            using var c = new SKCanvas(bmp);
            for (int i = 0; i < 5; i++) PlotRenderer.Draw(c, (800, 800), plot, PlotDetail.Full, RenderTheme.Light);
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < 40; i++)
            {
                // A pan: the window moves a little every frame, as a drag moves it.
                plot.Axes.Window = new PlotRect(plot.Axes.Window.X + (i % 2 == 0 ? 1e-3 : -1e-3), plot.Axes.Window.Y,
                                                plot.Axes.Window.Width, plot.Axes.Window.Height);
                PlotRenderer.Draw(c, (800, 800), plot, PlotDetail.Full, RenderTheme.Light);
            }
            return sw.Elapsed.TotalMilliseconds / 40;
        }

        var paper = SmithChartLook.Default with { Grid = SmithGridFamily.ZY, Density = SmithGridDensity.Paper };
        var full  = paper with { RingTowardGenerator = true, RingTowardLoad = true, RingAngle = true, RulerVswr = true, RulerReturnLoss = true };
        output.WriteLine($"ZY Normal, unit window:       {Time(SmithPlot(1.0, SmithChartLook.Default with { Grid = SmithGridFamily.ZY })):F2} ms/frame");
        output.WriteLine($"ZY Fine, unit window:         {Time(SmithPlot(1.0, paper with { Density = SmithGridDensity.Fine })):F2} ms/frame");
        output.WriteLine($"ZY Paper, unit window:        {Time(SmithPlot(1.0, paper)):F2} ms/frame");
        output.WriteLine($"ZY Paper, zoomed in 4x:       {Time(SmithPlot(0.25, paper)):F2} ms/frame");
        output.WriteLine($"ZY Paper + 3 rings + 2 rulers: {Time(SmithPlot(1.0, full)):F2} ms/frame");
    }
}
