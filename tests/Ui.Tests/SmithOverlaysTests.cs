// ================================================================
//  SmithOverlaysTests.cs  —  the two overlays a Data Display Smith chart gains
//
//  • Shade: a stability circle's unstable side, filled when the trace asks for it. The side is judged
//    here by |Γout| (source plane) or |Γin| (load plane) at points either side of the circle, worked
//    out from S directly — never from the circle the renderer drew.
//  • Gain map (GammaMap): Ga, Gp or Gt over Γ, checked against Pozar's closed forms written out in
//    this file: Gt(0, 0) = |S21|², Ga at Γ_MS and Gp at Γ_ML equal MAG, Gt with one port conjugately
//    matched equals Ga or Gp, and the map is blank wherever a port sees |Γ| ≥ 1.
//  • Both persist only when set: an existing display re-saves byte for byte, and each edit is one
//    undo step.
// ================================================================

using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using CircuitRF.Render.DataDisplay;
using CircuitRF.Ui.DataDisplay;
using CircuitRF.Ui.DataDisplay.ViewModels;
using NumFlat;
using RfCore;
using RfCore.Data;
using RfCore.Export;
using SkiaSharp;
using Xunit;

namespace CircuitRF.Ui.Tests;

public sealed class SmithOverlaysTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"crf_smithov_{Guid.NewGuid():N}");

    public SmithOverlaysTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    // ── S matrices ─────────────────────────────────────────────────────────────

    private static Complex P(double mag, double deg) => Complex.FromPolarCoordinates(mag, deg * Math.PI / 180);

    private static Mat<Complex> S(Complex s11, Complex s12, Complex s21, Complex s22)
    {
        var m = new Mat<Complex>(2, 2);
        m[0, 0] = s11; m[0, 1] = s12; m[1, 0] = s21; m[1, 1] = s22;
        return m;
    }

    /// <summary>K ≈ 5.5, |Δ| ≈ 0.18: no stability circle reaches the chart.</summary>
    private static Mat<Complex> Stable => S(P(0.3, -60), P(0.03, 20), P(2.5, 80), P(0.35, -30));

    /// <summary>K ≈ 0.43, both ports below 1: both circles cut the chart, the centre outside them.</summary>
    private static Mat<Complex> PotentiallyUnstable => S(P(0.8, -120), P(0.1, 30), P(4, 60), P(0.7, -60));

    /// <summary>|S11| = 1.05: the load plane's centre (Γin = S11) is itself unstable.</summary>
    private static Mat<Complex> S11AboveOne => S(P(1.05, -150), P(0.1, 20), P(3, 60), P(0.6, -40));

    /// <summary>Both circles contain the chart's centre and cut its rim.</summary>
    private static Mat<Complex> CircleAroundOrigin => S(P(0.5, 0), P(0.4, 0), P(2, 0), P(0.3, 0));

    /// <summary>|S11|² − |Δ|² ≈ −5·10⁻⁵: radius ≈ 1.5·10⁴, drawn as its straight-line limit.</summary>
    private static Mat<Complex> NearlyStraight => S(0.5, 0.5, 1.5001, 0.5);

    private static SNP Snp(Mat<Complex> m) => new([1e9], [m], MatrixType.S, MatrixFormat.RI, new Complex(50, 0));

    // ── Pozar's forms, written out here ────────────────────────────────────────

    private static double Sq(Complex z) => z.Magnitude * z.Magnitude;
    private static Complex Delta(Mat<Complex> s) => s[0, 0] * s[1, 1] - s[0, 1] * s[1, 0];
    private static Complex GammaIn(Mat<Complex> s, Complex gl)  => s[0, 0] + s[0, 1] * s[1, 0] * gl / (1 - s[1, 1] * gl);
    private static Complex GammaOut(Mat<Complex> s, Complex gs) => s[1, 1] + s[0, 1] * s[1, 0] * gs / (1 - s[0, 0] * gs);

    /// <summary>Gt = (1 − |Γs|²)/|1 − Γin·Γs|² · |S21|² · (1 − |ΓL|²)/|1 − S22·ΓL|².</summary>
    private static double Gt(Mat<Complex> s, Complex gs, Complex gl) =>
        (1 - Sq(gs)) / Sq(1 - GammaIn(s, gl) * gs) * Sq(s[1, 0]) * (1 - Sq(gl)) / Sq(1 - s[1, 1] * gl);

    private static double K(Mat<Complex> s) =>
        (1 - Sq(s[0, 0]) - Sq(s[1, 1]) + Sq(Delta(s))) / (2 * (s[0, 1] * s[1, 0]).Magnitude);

    private static double Mag(Mat<Complex> s) =>
        (s[1, 0] / s[0, 1]).Magnitude * (K(s) - Math.Sqrt(K(s) * K(s) - 1));

    /// <summary>Γ_MS = (B1 − √(B1² − 4|C1|²))/(2C1), B1 = 1 + |S11|² − |S22|² − |Δ|², C1 = S11 − ΔS22*.</summary>
    private static Complex GammaMS(Mat<Complex> s)
    {
        double b1 = 1 + Sq(s[0, 0]) - Sq(s[1, 1]) - Sq(Delta(s));
        var c1 = s[0, 0] - Delta(s) * Complex.Conjugate(s[1, 1]);
        return (b1 - Math.Sqrt(b1 * b1 - 4 * Sq(c1))) / (2 * c1);
    }

    /// <summary>S11 and S22 exchanged, the forward gain kept: Gp over ΓL is this device's Ga over Γs (Pozar's B2/C2 for B1/C1).</summary>
    private static Mat<Complex> Swapped(Mat<Complex> s) => S(s[1, 1], s[0, 1], s[1, 0], s[0, 0]);

    // ── Shade: the unstable side ───────────────────────────────────────────────

    private const double Px = 150;   // pixels per unit of Γ, the chart's centre at (200, 200)

    private static TransformSet Tf => new()
    {
        Primary    = (Px, -Px, 200, 200),
        Secondary  = (Px, -Px, 200, 200),
        CanvasSize = (400, 400),
        Viewport   = new PlotRect(0, 0, 1, 1),
    };

    private static Trace Circle(Mat<Complex> s, bool source)
    {
        var t = new Trace(Snp(s), MatrixType.S, 0, 0, DependentVarFormat.Complex)
        {
            Derived = source ? DerivedParameters.SourceStabilityCircle : DerivedParameters.LoadStabilityCircle,
            InputPort = 1, OutputPort = 2,
        };
        t.BuildPath(PlotType.Smith, FreqUnit.GHz);
        return t;
    }

    /// <summary>An SVG canvas draws nothing for a translucent layer, so the shade is a fill with its own opacity there too.</summary>
    [Fact]
    public void TheShade_IsInAnSvgToo()
    {
        using var ms = new MemoryStream();
        using (var canvas = SKSvgCanvas.Create(new SKRect(0, 0, 400, 400), ms))
            TraceRenderer.ShadeUnstableCircles(canvas, Circle(PotentiallyUnstable, source: false), Tf, RenderTheme.Light);
        Assert.Contains("fill-opacity", System.Text.Encoding.UTF8.GetString(ms.ToArray()));
    }

    /// <summary>The shade alone, on a clear canvas: alpha is the shade's coverage.</summary>
    private static SKBitmap Shade(Trace t)
    {
        var bmp = new SKBitmap(400, 400, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.Transparent);
        TraceRenderer.ShadeUnstableCircles(canvas, t, Tf, RenderTheme.Light);
        return bmp;
    }

    public static TheoryData<string, bool> ShadeCases => new()
    {
        { nameof(Stable), true }, { nameof(Stable), false },
        { nameof(PotentiallyUnstable), true }, { nameof(PotentiallyUnstable), false },
        { nameof(S11AboveOne), true }, { nameof(S11AboveOne), false },
        { nameof(CircleAroundOrigin), true }, { nameof(CircleAroundOrigin), false },
        { nameof(NearlyStraight), true }, { nameof(NearlyStraight), false },
    };

    private static Mat<Complex> Named(string name) => name switch
    {
        nameof(Stable)              => Stable,
        nameof(PotentiallyUnstable) => PotentiallyUnstable,
        nameof(S11AboveOne)         => S11AboveOne,
        nameof(CircleAroundOrigin)  => CircleAroundOrigin,
        _                           => NearlyStraight,
    };

    [Theory]
    [MemberData(nameof(ShadeCases))]
    public void Shade_CoversExactlyTheUnstableSide(string name, bool source)
    {
        var s = Named(name);
        using var bmp = Shade(Circle(s, source));

        // The circle, only to keep clear of its antialiased edge: the verdict is |Γout| or |Γin|.
        var own = source ? s[0, 0] : s[1, 1];
        var other = source ? s[1, 1] : s[0, 0];
        double den = Sq(own) - Sq(Delta(s));
        var c = Complex.Conjugate(own - Delta(s) * Complex.Conjugate(other)) / den;
        double r = (s[0, 1] * s[1, 0]).Magnitude / Math.Abs(den);

        int shaded = 0, clear = 0;
        for (double x = -0.95; x <= 0.95; x += 0.05)
            for (double y = -0.95; y <= 0.95; y += 0.05)
            {
                var g = new Complex(x, y);
                if (g.Magnitude > 0.95 || Math.Abs((g - c).Magnitude - r) < 0.03) continue;
                double seen = source ? GammaOut(s, g).Magnitude : GammaIn(s, g).Magnitude;
                byte alpha = bmp.GetPixel((int)Math.Round(200 + Px * x), (int)Math.Round(200 - Px * y)).Alpha;
                if (seen > 1) { Assert.True(alpha > 20, $"Γ = {g}: |Γ| seen = {seen:F3} is unstable but not shaded"); shaded++; }
                else          { Assert.True(alpha == 0, $"Γ = {g}: |Γ| seen = {seen:F3} is stable but shaded");   clear++;  }
            }

        Assert.True(clear > 10);
        if (name == nameof(Stable)) Assert.Equal(0, shaded);
        else Assert.True(shaded > 10, $"{shaded} unstable points: the case does not test the shade");
    }

    [Fact]
    public void Shade_TheExactStraightLine_DrawsNothing()
    {
        // |S11| = |Δ| exactly: no circle, and so no line and no shade — said in the docs as a limit.
        using var bmp = Shade(Circle(S(0.5, 0.5, 1.5, 0.5), source: true));
        Assert.All(bmp.Pixels, p => Assert.Equal(0, p.Alpha));
    }

    [Fact]
    public void Shade_IsOffByDefault_AndDrawsOnlyWhenSet()
    {
        var t = Circle(PotentiallyUnstable, source: true);
        Assert.False(t.ShadeRegion);

        using var off = RenderSmith(t);
        t.ShadeRegion = true;
        using var on = RenderSmith(t);

        // An unstable and a stable point, both clear of the circle and of the chart's grid lines.
        var plot = SmithPlot(t);
        var tf = PlotRenderer.BuildTransforms(plot, Canvas);
        var s = PotentiallyUnstable;
        Complex unstable = FindPoint(g => GammaOut(s, g).Magnitude > 1.2);
        Complex stable   = FindPoint(g => GammaOut(s, g).Magnitude < 0.8);
        Assert.NotEqual(Pixel(off, tf, unstable), Pixel(on, tf, unstable));
        Assert.Equal(Pixel(off, tf, stable), Pixel(on, tf, stable));
    }

    private static readonly (double W, double H) Canvas = (420, 420);

    private static Plot SmithPlot(Trace t)
    {
        var plot = new Plot(PlotType.Smith, FreqUnit.GHz);
        plot.Traces.Add(t);
        return plot;
    }

    private static SKBitmap RenderSmith(Trace t)
    {
        using var surface = SKSurface.Create(new SKImageInfo((int)Canvas.W, (int)Canvas.H));
        surface.Canvas.Clear(SKColors.White);
        PlotRenderer.Draw(surface.Canvas, Canvas, SmithPlot(t), PlotDetail.Full, RenderTheme.Light, watermarkOpacity: 0f);
        return SKBitmap.FromImage(surface.Snapshot());
    }

    private static SKColor Pixel(SKBitmap b, TransformSet tf, Complex g)
    {
        var p = tf.PrimaryToCanvas(g.Real, g.Imaginary);
        return b.GetPixel((int)p.X, (int)p.Y);
    }

    private static Complex FindPoint(Func<Complex, bool> want)
    {
        for (double x = -0.8; x <= 0.8; x += 0.07)
            for (double y = -0.8; y <= 0.8; y += 0.07)
                if (new Complex(x, y) is var g && g.Magnitude < 0.85 && want(g)) return g;
        throw new InvalidOperationException("no such point");
    }

    // ── Gain map: Pozar's numbers ──────────────────────────────────────────────

    [Fact]
    public void Map_TransducerGainWithBothPortsMatched_IsS21Squared()
    {
        var s = Stable;
        double s21 = Sq(s[1, 0]);
        Assert.Equal(s21, GammaMap.TransducerGain(s, 0, 0), 12);
        Assert.Equal(s21, GammaMap.GainAt(s, GammaMapMetric.TransducerGainSource, 0), 12);
        Assert.Equal(s21, GammaMap.GainAt(s, GammaMapMetric.TransducerGainLoad, 0), 12);

        // The centre node of the grid (81 is odd, so Γ = 0 is on it).
        var (lines, _, _) = GammaMap.Grids(s, GammaMapMetric.TransducerGainSource);
        int mid = GammaMap.Resolution / 2;
        Assert.Equal(10 * Math.Log10(s21), lines.Values[mid * GammaMap.Resolution + mid], 9);
    }

    [Fact]
    public void Map_TransducerGain_MatchesPozarEverywhere()
    {
        var s = PotentiallyUnstable;
        foreach (var gs in Samples) foreach (var gl in Samples)
            if (GammaIn(s, gl).Magnitude < 1 && GammaOut(s, gs).Magnitude < 1)
                Assert.Equal(Gt(s, gs, gl), GammaMap.TransducerGain(s, gs, gl), 9);
    }

    private static readonly Complex[] Samples = [0, P(0.3, 40), P(0.6, -110), P(0.9, 170), P(0.5, 75)];

    [Fact]
    public void Map_AvailableGainPeaksAtGammaMS_WithMag()
    {
        var s = Stable;
        Assert.True(K(s) > 1 && Delta(s).Magnitude < 1);
        var gms = GammaMS(s);
        double mag = Mag(s);

        Assert.Equal(mag, GammaMap.GainAt(s, GammaMapMetric.AvailableGain, gms), 9);
        Assert.Equal(mag, Gt(s, gms, Complex.Conjugate(GammaOut(s, gms))), 9);

        // The grid's highest node is the one nearest Γ_MS, and the top it reports is within a cell of MAG.
        var (lines, _, top) = GammaMap.Grids(s, GammaMapMetric.AvailableGain);
        int best = Enumerable.Range(0, lines.Values.Length).Where(k => !double.IsNaN(lines.Values[k])).MaxBy(k => lines.Values[k]);
        var at = new Complex(lines.XSpace[best % lines.XSpace.Length], lines.YSpace[best / lines.XSpace.Length]);
        double cell = 2.0 / (GammaMap.Resolution - 1);
        Assert.True((at - gms).Magnitude <= cell, $"peak at {at}, Γ_MS = {gms}");
        Assert.InRange(10 * Math.Log10(mag) - top, 0, 0.05);
    }

    [Fact]
    public void Map_OperatingGain_IsAvailableGainWithS11AndS22Exchanged()
    {
        var s = Stable;
        var turned = Swapped(s);   // Γ_ML = Γ_MS of this
        foreach (var g in Samples)
        {
            double gp = GammaMap.GainAt(s, GammaMapMetric.OperatingGain, g);
            Assert.Equal(GammaMap.GainAt(turned, GammaMapMetric.AvailableGain, g), gp, 9);
            // With the source conjugately matched, Gt is Gp.
            Assert.Equal(Gt(s, Complex.Conjugate(GammaIn(s, g)), g), gp, 9);
        }
        Assert.Equal(Mag(s), GammaMap.GainAt(s, GammaMapMetric.OperatingGain, GammaMS(turned)), 9);

        // A symmetric device (S11 = S22, S12 = S21): Gp over ΓL and Ga over Γs are one map.
        var sym = S(P(0.4, -70), P(0.2, 30), P(0.2, 30), P(0.4, -70));
        var (gpGrid, _, _) = GammaMap.Grids(sym, GammaMapMetric.OperatingGain);
        var (gaGrid, _, _) = GammaMap.Grids(sym, GammaMapMetric.AvailableGain);
        Assert.Equal(gaGrid.Values, gpGrid.Values);
    }

    [Theory]
    [InlineData(GammaMapMetric.AvailableGain)]
    [InlineData(GammaMapMetric.OperatingGain)]
    [InlineData(GammaMapMetric.TransducerGainSource)]
    [InlineData(GammaMapMetric.TransducerGainLoad)]
    public void Map_IsBlankExactlyWhereAPortIsUnstable(GammaMapMetric metric)
    {
        var s = PotentiallyUnstable;
        var (lines, _, _) = GammaMap.Grids(s, metric);
        int blank = 0, drawn = 0;
        for (int yi = 0; yi < lines.YSpace.Length; yi++)
            for (int xi = 0; xi < lines.XSpace.Length; xi++)
            {
                var g = new Complex(lines.XSpace[xi], lines.YSpace[yi]);
                if (g.Magnitude > 1) continue;
                var (gs, gl) = metric switch
                {
                    GammaMapMetric.AvailableGain        => (g, Complex.Conjugate(GammaOut(s, g))),
                    GammaMapMetric.OperatingGain        => (Complex.Conjugate(GammaIn(s, g)), g),
                    GammaMapMetric.TransducerGainSource => (g, Complex.Zero),
                    _                                   => (Complex.Zero, g),
                };
                double worst = Math.Max(GammaIn(s, gl).Magnitude, GammaOut(s, gs).Magnitude);
                if (Math.Abs(worst - 1) < 1e-9) continue;
                bool isBlank = double.IsNaN(lines.Values[yi * lines.XSpace.Length + xi]);
                Assert.Equal(worst >= 1, isBlank);
                if (isBlank) blank++; else drawn++;
            }
        Assert.True(blank > 50 && drawn > 50, $"{blank} blank, {drawn} drawn");
    }

    [Fact]
    // Wall-clock: it read 1.2 s inside a loaded full Ui.Tests run, so it belongs to the opt-in tier with the other
    // timing gates rather than the routine one.
    [Trait("Category", "Benchmark")]
    public void Map_BuildsWellUnderASecond()
    {
        var net = Snp(PotentiallyUnstable);
        GammaMap.NewTrace("/x/amp.s2p", null, net, GammaMapMetric.AvailableGain, 0);   // warm
        var sw = System.Diagnostics.Stopwatch.StartNew();
        foreach (var m in GammaMap.All) GammaMap.NewTrace("/x/amp.s2p", null, net, m, 0);
        sw.Stop();
        Assert.True(sw.ElapsedMilliseconds < 400, $"four maps took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void Map_SaysWhyItIsEmpty()
    {
        var t = GammaMap.NewTrace("/x/amp.s2p", null, Snp(Stable), GammaMapMetric.AvailableGain, 0);
        Assert.NotNull(t.ContourData!.Grid);
        Assert.Null(t.ContourData.Status);

        GammaMap.Rebuild(t, Snp(Stable), PlotType.Rect);
        Assert.Null(t.ContourData.Grid);
        Assert.Contains("Smith", t.ContourData.Status);

        GammaMap.Rebuild(t, new SNP([1e9], 1), PlotType.Smith);
        Assert.Null(t.ContourData.Grid);
        Assert.Contains("amp.s2p", t.ContourData.Status);
    }

    // ── Persistence and undo, through a real display ───────────────────────────

    private const string Npy = "amp.npy";

    /// <summary>A display as it was saved before either overlay existed: one Smith plot, a source stability circle.</summary>
    private async Task<DisplayWindowViewModel> OpenOldDisplayAsync()
    {
        double[] freqs = [1e9, 2e9, 3e9];
        var cube = new Complex[freqs.Length * 4];
        var m = PotentiallyUnstable;
        for (int f = 0; f < freqs.Length; f++)
            (cube[f * 4], cube[f * 4 + 1], cube[f * 4 + 2], cube[f * 4 + 3]) = (m[0, 0], m[0, 1], m[1, 0], m[1, 1]);
        var ds = new DataSet();
        ds.AddToGroup("SP1", "S", new DataCube(
            [new Axis("freq", freqs, "Hz"), new Axis("i", [1, 2], "port"), new Axis("j", [1, 2], "port")], cube));
        ds.AddToGroup("SP1", "Z0", new DataCube([new Axis("port", [1, 2], "port")], [new Complex(50, 0), new Complex(50, 0)]));
        DataSetExporter.Export(ds, Path.Combine(_dir, Npy), ExportFormat.Npy);

        string cdd = Path.Combine(_dir, "old.cdd");
        File.WriteAllText(cdd, $$"""
            { "FormatVersion": 2, "SelectedDataSource": "{{Npy}}",
              "Tabs": [ { "Name": "Page 1", "Plots": [ {
                  "Left": 0, "Top": 0, "Width": 420, "Height": 420, "PlotType": "Smith", "FreqUnit": "GHz",
                  "Traces": [ { "SourcePath": "{{DataSourceRef.Selected}}", "MatrixType": "S",
                                "Derived": "SourceStabilityCircle", "InputPort": 1, "OutputPort": 2, "YAxis": "Complex" } ] } ] } ] }
            """);
        return await OpenAsync(cdd);
    }

    private async Task<DisplayWindowViewModel> OpenAsync(string cdd)
    {
        var w = new DisplayWindowViewModel();
        w.DataSourceLibrary.ResultsRootProvider = () => _dir;
        w.DataSourceLibrary.RefreshAvailableDataSources();
        await w.DataSourceLibrary.SelectDataSourceAsync(Npy);
        await w.LoadAllAsync(cdd);
        return w;
    }

    private async Task<string> SaveAsync(DisplayWindowViewModel w, string name)
    {
        string path = Path.Combine(_dir, name);
        await w.SaveAllAsync(path);
        return File.ReadAllText(path);
    }

    [Fact]
    public async Task OldDisplay_LoadsUnshaded_AndReSavesUnchanged()
    {
        var w = await OpenOldDisplayAsync();
        var circle = w.DataDisplay!.Plots[0].PlotVM.Plot.Traces.Single();
        Assert.True(circle.IsStabilityCircle);
        Assert.False(circle.ShadeRegion);

        string first = await SaveAsync(w, "a.cdd");
        Assert.DoesNotContain("ShadeRegion", first);
        Assert.DoesNotContain("\"Map\"", first);

        var again = await OpenAsync(Path.Combine(_dir, "a.cdd"));
        Assert.Equal(first, await SaveAsync(again, "b.cdd"));
    }

    [Fact]
    public async Task ShadeAndMap_AreOneUndoStepEach_AndRoundTrip()
    {
        var w = await OpenOldDisplayAsync();
        var display = w.DataDisplay!;
        var container = display.Plots[0];
        var row = container.Inspector.Traces.Single();
        Assert.True(row.ShowShadeRegion);
        Assert.Equal("Shade unstable side", row.ShadeRegionLabel);

        // Shade: one step, and undo takes it off again.
        row.ShadeRegion = true;
        Assert.True(display.UndoRedo.CanUndo);
        display.UndoRedo.Undo();
        Assert.False(display.UndoRedo.CanUndo);
        Assert.False(container.PlotVM.Plot.Traces.Single().ShadeRegion);
        container.Inspector.Traces.Single().ShadeRegion = true;

        // Map: added as the Smith menu adds it, at the middle of the sweep (no marker).
        var circle = container.PlotVM.Plot.Traces.Single();
        var net = new LibraryDataSources(w.DataSourceLibrary).NetworkFor(circle.SourcePath!)!;
        container.Inspector.AddGammaMap(circle.SourcePath!, circle.SourceRef, net, GammaMapMetric.OperatingGain);
        var map = container.PlotVM.Plot.Traces.Last();
        Assert.Equal(GammaMapMetric.OperatingGain, map.ContourData!.Map);
        Assert.Equal(1, map.ContourData.FreqIndex);
        Assert.Equal(2e9, map.ContourData.MapFrequency);
        Assert.NotNull(map.ContourData.Grid);
        Assert.StartsWith("Gp over ΓL (dB) at 2 GHz", map.ContourData.TitleString());

        var mapRow = container.Inspector.Traces.Last();
        Assert.True(mapRow.IsGammaMap);
        Assert.False(mapRow.IsLoadpullContour);
        Assert.Equal("Gp over ΓL", mapRow.SelectedGammaMapMetric);
        Assert.Equal(3, mapRow.AvailableFrequencies.Count);

        // A different metric through the card is one more step, and undo returns the first.
        int steps = 0;
        while (display.UndoRedo.CanUndo) { display.UndoRedo.Undo(); steps++; }
        Assert.Equal(2, steps);   // the shade and the map
        while (display.UndoRedo.CanRedo) display.UndoRedo.Redo();
        container.Inspector.Traces.Last().SelectedGammaMapMetric = GammaMap.Label(GammaMapMetric.TransducerGainLoad);
        Assert.Equal(GammaMapMetric.TransducerGainLoad, container.PlotVM.Plot.Traces.Last().ContourData!.Map);
        display.UndoRedo.Undo();
        Assert.Equal(GammaMapMetric.OperatingGain, container.PlotVM.Plot.Traces.Last().ContourData!.Map);
        display.UndoRedo.Redo();

        string saved = await SaveAsync(w, "c.cdd");
        Assert.Contains("\"ShadeRegion\": true", saved);
        Assert.Contains("\"Map\": \"TransducerGainLoad\"", saved);

        var back = await OpenAsync(Path.Combine(_dir, "c.cdd"));
        var traces = back.DataDisplay!.Plots[0].PlotVM.Plot.Traces;
        Assert.True(traces[0].ShadeRegion);
        Assert.Equal(GammaMapMetric.TransducerGainLoad, traces[1].ContourData!.Map);
        Assert.Equal(1, traces[1].ContourData!.FreqIndex);
        Assert.NotNull(traces[1].ContourData!.Grid);
        Assert.Equal(saved, await SaveAsync(back, "d.cdd"));
    }
}
