using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Engine.Loadpull;
using RfCore;
using RfCore.Data;
using RfCore.Loadpull;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Engine.Tests.Loadpull;

/// <summary>
/// Two-tone loadpull: IM3 and OIP3 at every rung of every load, against the closed form of a cubic transconductor. The
/// device's drain current depends on its gate voltage alone, and the gate is a 50 Ω shunt matched to the 50 Ω source, so
/// with per-tone gate amplitude A = √(100·Pavl) every number below is exact: per tone I₁ = a1·A + (9/4)·a3·A³, at
/// 2f₁ − f₂ and 2f₂ − f₁ I₃ = (3/4)·a3·A³, and a product's power into the load is ½|I|²·Re Z_L.
/// </summary>
public sealed class LoadpullTwoToneTests(ITestOutputHelper output)
{
    private const double A1 = 0.1, A3 = -0.01, Tone = 1e9, Spacing = 10e6;

    private static string N(double x) => x.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>The cubic transconductor between two 50 Ω tuners; <paramref name="series"/> puts a 1 Ω resistor between the
    /// drain and the load tuner, so the load is read off the tuner's own branches through the lattice back-solver. The drain
    /// is a current source, so the power the load takes is ½|I|²·Re Z_L whatever sits in series.</summary>
    internal static string Bench(string gam, string keys, bool series = false, string tol = "1e-13") => $"""
        SDD:D1  gate 0 drain 0  I[1,0]=_v1/50  I[2,0]={N(A1)}*_v1+({N(A3)})*_v1^3
        Tuner:TS  gate 0  Zdefault=50 Z0=50 BiasTee=on Vbias=0 Z[1]=50
        {(series ? "R:RS  drain d2  R=1\nTuner:TL  d2 0  Zdefault=50 Z0=50 BiasTee=on Vbias=0 Z[1]=50"
                 : "Tuner:TL  drain 0  Zdefault=50 Z0=50 BiasTee=on Vbias=0 Z[1]=50")}
        analysis LP1 type=loadpull Tone={N(Tone)} MaxHarm=3 LoadTuner=TL SourceTuner=TS Grid="{gam}" Tol={tol} {keys}
        """;

    private const string Ladder = "PinStart=-20 PinStep=1 PinMax=20 Tickle=off Compression=3";

    private DataSet Run(string cnl, AnalysisSettings? settings = null)
    {
        var (lib, tb) = new CnlReader().Read(cnl, "tb");
        using var nl = new Elaborator(lib).Elaborate(tb);
        var lpa = tb.Analyses.OfType<LoadpullAnalysis>().Single();
        var p = LoadpullEngine.Resolve(lpa, nl.ResolvedGlobals, nl.GlobalsWithExplicitUnit);
        var ds = new LoadpullEngine(nl, tb, settings ?? new AnalysisSettings { MaxParallelism = 1 }).Run(p);
        foreach (var w in nl.Warnings.Concat(nl.Notes)) output.WriteLine($"run says: {w}");
        return ds;
    }

    private static double Dbm(double w) => 10 * Math.Log10(w) + 30;
    private static double I1(double a) => A1 * a + 2.25 * A3 * a * a * a;
    private static double I3(double a) => 0.75 * A3 * a * a * a;
    private static double Amp(double pavlDbm) => Math.Sqrt(100 * Math.Pow(10, (pavlDbm - 30) / 10));

    private static readonly Complex[] Loads = [0, new(0.3, 0.2), new(-0.4, 0.1)];

    // ── (a) the closed form, at every rung and complex loads ─────────────────

    /// <summary>Pout, IM3 each side in dBc and dBm at every converged rung of three loads, two of them complex; OIP3 at the
    /// lowest rung against the textbook ½·a1²·(4/3)·|a1/a3|·Re Z_L; MaxMixOrder 3 and 5 alike; and the compression stop on
    /// the rung the closed form predicts.</summary>
    [Fact]
    public void A_EveryRung_MatchesTheCubicClosedForm()
    {
        string gam = LoadpullCostTests.Gam(Loads);
        var sw = Stopwatch.StartNew();
        var o5 = Run(Bench(gam, $"ToneSpacing={N(Spacing)} MaxMixOrder=5 {Ladder}"));
        double t5 = sw.Elapsed.TotalSeconds;
        sw.Restart();
        var o3 = Run(Bench(gam, $"ToneSpacing={N(Spacing)} MaxMixOrder=3 {Ladder}"));
        double t3 = sw.Elapsed.TotalSeconds;
        output.WriteLine($"MaxMixOrder 5: {t5:F2} s; 3: {t3:F2} s");

        foreach (var ds in new[] { o3, o5 }) AssertClosedForm(ds);
        foreach (var cube in new[] { "Pout", "IM3L_dBc", "IM3U_dBc", "IM3L_dBm", "OIP3_dBm" })
            for (int i = 0; i < o3[cube].RealValues.Length; i++)
                if (!double.IsNaN(o3[cube].RealValues[i]))
                    Assert.Equal(o3[cube].RealValues[i], o5[cube].RealValues[i], Math.Abs(o3[cube].RealValues[i]) * 1e-7 + 1e-12);
        Assert.Equal("mixIndex", o5["V"].Axes[3].Name);
        Assert.Contains("(2,-1)", o5["V"].Axes[3].Labels!);
    }

    private void AssertClosedForm(DataSet ds, bool checkCompression = true)
    {
        var pin = ds["Pout"].Axes[1].Values;
        int nP = pin.Length;
        var conv = ds["Converged"].RealValues;
        double worst = 0;
        for (int gi = 0; gi < Loads.Length; gi++)
        {
            double r = ds["ZLoad"].ComplexValues[gi].Real;
            int last = -1;
            for (int pi = 0; pi < nP; pi++)
            {
                int at = gi * nP + pi;
                if (conv[at] == 0) continue;
                last = pi;
                double a = Amp(pin[pi]), i1 = I1(a), i3 = I3(a);
                double dbc = 20 * Math.Log10(Math.Abs(i3 / i1));
                worst = Math.Max(worst, Math.Abs(ds["Pout"].RealValues[at] / (i1 * i1 * r) - 1));
                Assert.Equal(1.0, ds["Pout"].RealValues[at] / (i1 * i1 * r), 2e-5);
                Assert.Equal(dbc, ds["IM3L_dBc"].RealValues[at], 1e-5);
                Assert.Equal(dbc, ds["IM3U_dBc"].RealValues[at], 1e-5);
                Assert.Equal(Dbm(0.5 * i3 * i3 * r), ds["IM3L_dBm"].RealValues[at], 1e-4);
                Assert.Equal(Dbm(0.5 * i3 * i3 * r), ds["IM3U_dBm"].RealValues[at], 1e-4);
            }
            double oip3 = Dbm(0.5 * A1 * A1 * (4.0 / 3) * Math.Abs(A1 / A3) * r);
            output.WriteLine($"Γ={Loads[gi]}: OIP3 {ds["OIP3_dBm"].RealValues[gi * nP]:F4} dBm against {oip3:F4}; last rung {pin[last]} dBm");
            Assert.Equal(oip3, ds["OIP3_dBm"].RealValues[gi * nP], 0.01);

            if (!checkCompression) continue;
            // The ladder stops on the first rung ≥ 0.1 dB past 3 dB below the first rung's gain.
            double G(double p) => 20 * Math.Log10(Math.Abs(I1(Amp(p)) / Amp(p)));
            int expect = Enumerable.Range(0, nP).First(k => G(pin[0]) - G(pin[k]) >= 3.1);
            Assert.Equal(expect, last);
            Assert.Equal(1.0, ds["StopCode"].RealValues[gi]);
        }
        // The tuner's ideal 1 F DC block beside a complex load costs ~1e-5 of relative precision (it is 2e-10 at Γ = 0).
        output.WriteLine($"worst relative Pout error {worst:E2}");
    }

    // ── (g) a load tuner behind a linear network ─────────────────────────────

    /// <summary>A resistor between the drain and the load tuner moves nothing: Pout and IM3 are now read off the tuner's own
    /// branches, through the lattice back-solver at every product, negative frequencies included. (1 µΩ there floors the
    /// residual near 1e-11 A and the ladder stops at −4 dBm; the current-source drain makes any value exact, so 1 Ω is
    /// used.)</summary>
    [Fact]
    public void G_LoadTunerBehindALinearNetwork_GivesTheSameNumbers()
    {
        string gam = LoadpullCostTests.Gam(Loads);
        var ds = Run(Bench(gam, $"ToneSpacing={N(Spacing)} MaxMixOrder=3 {Ladder}", series: true));
        AssertClosedForm(ds);
    }

    // ── (b) contours against the table ───────────────────────────────────────

    /// <summary>
    /// IM3L_dBm at constant drive, drawn by the Data Display's own machinery (<see cref="LoadpullSurface"/>'s fit, resampled,
    /// <see cref="ContourExtractor"/>), is the constant-resistance circle P_IM3 ∝ Re Z_L draws: centre r/(1+r), radius
    /// 1/(1+r). The fitted surface also reads the per-load cube back at every node, within the fit's own error.
    /// </summary>
    [Fact]
    public void B_Im3Contours_AreConstantResistanceCircles()
    {
        var gammas = new List<Complex> { 0 };
        for (int r = 1; r <= 7; r++)
            for (int a = 0; a < 12; a++)
                gammas.Add(Complex.FromPolarCoordinates(0.1 * r, 2 * Math.PI * a / 12));
        var ds = LoadpullPostProcessor.Enrich(Run(Bench(LoadpullCostTests.Gam(gammas),
            $"ToneSpacing={N(Spacing)} MaxMixOrder=3 PinStart=-20 PinStep=10 PinMax=-10 Tickle=off Compression=3")));

        var surface = new LoadpullSurface(ds);
        var fit = surface.Fit(0, "IM3L_dBm", new ConstraintSpec(ConstraintKind.ConstantMetric, "PavlDbm", -20), SurfacePlane.Gamma);
        Assert.NotNull(fit);

        // The fit at each node against that load's own cube value.
        int nP = ds["IM3L_dBm"].Axes[1].Length;
        double worstNode = 0;
        for (int gi = 0; gi < gammas.Count; gi++)
        {
            var g = surface.GridCoord(0, gi);
            worstNode = Math.Max(worstNode, Math.Abs(fit!.Rbf.Evaluate(g.Real, g.Imaginary) - ds["IM3L_dBm"].RealValues[gi * nP]));
        }
        output.WriteLine($"fit against the cube at the nodes: worst {worstNode:E2} dB");
        Assert.True(worstNode < 0.02, $"the fit misses a node by {worstNode:E2} dB");

        var grid = surface.Resample(fit!, new ViewBox(-0.75, 0.75, -0.75, 0.75), resolution: 151);
        double i3 = I3(Amp(-20)), worstCentre = 0, worstRadius = 0;
        foreach (double rn in new[] { 0.4, 0.7, 1.0 })
        {
            double level = Dbm(0.5 * i3 * i3 * 50 * rn);
            Complex centre = rn / (1 + rn);
            double radius = 1 / (1 + rn);
            // Inside the measured footprint only: every such circle runs out to Γ = 1, past the grid's |Γ| = 0.7.
            var pts = ContourExtractor.Extract(grid, new ContourLevelSet([level])).SelectMany(c => c.Points)
                .Select(p => new Complex(p.X, p.Y)).Where(p => p.Magnitude <= 0.65).ToList();
            Assert.True(pts.Count > 20, $"no r = {rn} contour");
            var (fc, fr) = FitCircle(pts);
            double off = pts.Max(p => Math.Abs((p - centre).Magnitude - radius));
            output.WriteLine($"r = {rn}: centre {fc:F4} (exact {centre.Real:F4}), radius {fr:F4} (exact {radius:F4}); worst point {off:E2}");
            worstCentre = Math.Max(worstCentre, (fc - centre).Magnitude);
            worstRadius = Math.Max(worstRadius, Math.Abs(fr - radius));
        }
        Assert.True(worstCentre < 5e-3, $"contour centre off by {worstCentre:E2}");
        Assert.True(worstRadius < 5e-3, $"contour radius off by {worstRadius:E2}");
    }

    private static (Complex Centre, double Radius) FitCircle(List<Complex> pts)
    {
        // Least squares on [x y 1]·[D E F]ᵀ = −(x² + y²), solved by Cramer's rule.
        var a = new double[3, 3];
        var b = new double[3];
        foreach (var p in pts)
        {
            double[] row = [p.Real, p.Imaginary, 1];
            double rhs = -(p.Real * p.Real + p.Imaginary * p.Imaginary);
            for (int i = 0; i < 3; i++)
            {
                b[i] += row[i] * rhs;
                for (int j = 0; j < 3; j++) a[i, j] += row[i] * row[j];
            }
        }
        static double Det(double[,] m) =>
            m[0, 0] * (m[1, 1] * m[2, 2] - m[1, 2] * m[2, 1]) - m[0, 1] * (m[1, 0] * m[2, 2] - m[1, 2] * m[2, 0])
            + m[0, 2] * (m[1, 0] * m[2, 1] - m[1, 1] * m[2, 0]);
        double d = Det(a);
        var x = new double[3];
        for (int k = 0; k < 3; k++)
        {
            var m = (double[,])a.Clone();
            for (int i = 0; i < 3; i++) m[i, k] = b[i];
            x[k] = Det(m) / d;
        }
        var c = new Complex(-x[0] / 2, -x[1] / 2);
        return (c, Math.Sqrt(c.Real * c.Real + c.Imaginary * c.Imaginary - x[2]));
    }

    // ── (c) no key, no change ────────────────────────────────────────────────

    /// <summary>ToneSpacing absent and ToneSpacing=0 give the same cubes, value for value, and the same <c>.spl</c> bytes; a
    /// two-tone run adds the five cubes and their columns.</summary>
    [Fact]
    public void C_NoKey_NoChange_SplIncluded()
    {
        string gam = LoadpullCostTests.Gam(Loads);
        const string ladder = "PinStart=-20 PinStep=5 PinMax=0 Tickle=-50 Compression=3";
        var absent = Run(Bench(gam, ladder));
        var zero   = Run(Bench(gam, $"ToneSpacing=0 MaxMixOrder=7 {ladder}"));
        var two    = Run(Bench(gam, $"ToneSpacing={N(Spacing)} {ladder}"));

        Assert.Equal(Keys(absent), Keys(zero));
        foreach (var k in Keys(absent)) Assert.Equal(Values(absent[k]), Values(zero[k]));
        string[] im = ["IM3L_dBc", "IM3U_dBc", "IM3L_dBm", "IM3U_dBm", "OIP3_dBm"];
        Assert.Equal(Keys(absent).Concat(im).OrderBy(k => k, StringComparer.Ordinal), Keys(two));
        Assert.Equal(Spl(absent), Spl(zero));   // Enrich adds its cubes in place, so after the key checks
        string header = Spl(two).Split('\n').First(l => l.StartsWith("valid", StringComparison.Ordinal));
        foreach (var c in im) Assert.Contains(" " + c, header);

        static List<string> Keys(DataSet ds) => [.. ds.Cubes.Keys.OrderBy(k => k, StringComparer.Ordinal)];
        static string[] Values(DataCube c) => c.DataKind == DataKind.Complex
            ? [.. c.ComplexValues.Select(v => $"{v.Real:R},{v.Imaginary:R}")]
            : [.. c.RealValues.Select(v => v.ToString("R", CultureInfo.InvariantCulture))];
        static string Spl(DataSet ds)
        {
            var w = new StringWriter();
            SplWriter.WriteSpl(LoadpullPostProcessor.Enrich(ds), w);
            return w.ToString();
        }
    }

    // ── (d) refusals, one fact per code ──────────────────────────────────────

    [Theory]
    [InlineData("ToneSpacing=-1e6", -1e6, 5, false, "loadpull.two-tone.spacing-not-positive")]
    [InlineData("ToneSpacing=400e6", 400e6, 5, false, "loadpull.two-tone.spacing-too-wide")]
    [InlineData("ToneSpacing=10e6 MaxMixOrder=2", 10e6, 2, false, "loadpull.two-tone.mix-order")]
    [InlineData("ToneSpacing=10e6 Noise=yes", 10e6, 5, true, "loadpull.two-tone.noise")]
    public void D_Refusals_AreCoded(string keys, double spacing, int order, bool noise, string code)
    {
        var d = LoadpullEngine.TwoToneRefusal("LP1", Tone, spacing, keys.Split(' ')[0]["ToneSpacing=".Length..], order, noise);
        Assert.Equal(code, d?.Id);
        // Resolve throws exactly that diagnostic's sentence.
        var (lib, tb) = new CnlReader().Read(Bench(LoadpullCostTests.Gam(Loads), keys + " " + Ladder), "tb");
        using var nl = new Elaborator(lib).Elaborate(tb);
        var lpa = tb.Analyses.OfType<LoadpullAnalysis>().Single();
        var ex = Assert.Throws<InvalidOperationException>(() => LoadpullEngine.Resolve(lpa, nl.ResolvedGlobals, nl.GlobalsWithExplicitUnit));
        Assert.Equal(d!.Render(), ex.Message);
        output.WriteLine($"{code}: {ex.Message}");
    }

    /// <summary>Tones that are low harmonics of one fundamental (3 and 4 GHz) are refused when the context is prepared.</summary>
    [Fact]
    public void D_CommensurateTones_AreRefused()
    {
        string gam = LoadpullCostTests.Gam(Loads);
        var (lib, tb) = new CnlReader().Read(Bench(gam, "ToneSpacing=1e9 " + Ladder).Replace($"Tone={N(Tone)}", "Tone=3.5e9")
                                                                                   .Replace("MaxHarm=3", "MaxHarm=5"), "tb");
        using var nl = new Elaborator(lib).Elaborate(tb);
        var p = LoadpullEngine.Resolve(tb.Analyses.OfType<LoadpullAnalysis>().Single(), nl.ResolvedGlobals, nl.GlobalsWithExplicitUnit);
        var ex = Assert.Throws<InvalidOperationException>(() => new LoadpullEngine(nl, tb).PrepareContext(p));
        Assert.Contains("low harmonics of one fundamental", ex.Message);
    }

    // ── (f) a sweep over the spacing ─────────────────────────────────────────

    /// <summary>A parametric sweep over the variable ToneSpacing names re-resolves the directive at each point, so the IM
    /// cubes come back on the sweep axis.</summary>
    [Fact]
    public void F_ASweepOverTheSpacing_KeepsTheImCubes()
    {
        string gam = LoadpullCostTests.Gam(Loads);
        string cnl = "DF = 10e6\n" + Bench(gam, "ToneSpacing=DF MaxMixOrder=3 PinStart=-20 PinStep=10 PinMax=-10 Tickle=off");
        var (lib, tb) = new CnlReader().Read(cnl, "tb");
        var sw = new ParametricSweepAnalysis("SW1", "DF", [5e6, 20e6], "LP1");
        var ds = ParametricSweepEngine.Run(sw, lib, tb, new AnalysisSettings { MaxParallelism = 1 });
        var im = ds.Cubes.First(kv => kv.Key.EndsWith("IM3L_dBc", StringComparison.Ordinal)).Value;
        Assert.Equal("DF", im.Axes[0].Name);
        Assert.Equal(2, im.Axes[0].Length);
        var v = ds.Cubes.First(kv => kv.Key.EndsWith("V", StringComparison.Ordinal) && kv.Value.Axes.Any(a => a.Name == "mixIndex")).Value;
        Assert.NotNull(v);
        Assert.All(im.RealValues.Where(x => !double.IsNaN(x)), x => Assert.InRange(x, -100, 0));
    }
}
