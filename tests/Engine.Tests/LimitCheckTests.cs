using System.Numerics;
using CircuitRF.Core.Design;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Core.Tests.Composed;
using CircuitRF.Engine.Envelope;
using CircuitRF.Engine.HarmonicBalance;
using CircuitRF.Engine.Tests.Composed;
using CircuitRF.Engine.Transient;
using RfCore.Data;
using Xunit;

namespace CircuitRF.Engine.Tests;

/// <summary>Device limits and model ranges checked on the converged solution: DC, HB, transient and envelope.</summary>
public sealed class LimitCheckTests
{
    private const string Npn = """
        define npn (c b e)
          BJT_NPN:Q1 c b e Is=1e-16 Bf=100 {0}
          limits {1}
        end

        """;

    private static string Cell(string limits, string bjt = "") => string.Format(Npn, bjt, limits);

    private static (Library Lib, TestBench Tb) Read(string cnl) => new CnlReader().Read(cnl);

    private static DataSet Dc(string cnl, out ElaboratedNetlist nl)
    {
        var (lib, tb) = Read(cnl);
        nl = new Elaborator(lib).Elaborate(tb);
        return DcResultPacker.Pack(NonlinearDcEngine.Run(nl), nl);
    }

    private static DataSet Hb(string cnl, out ElaboratedNetlist nl)
    {
        var (lib, tb) = Read(cnl);
        nl = new Elaborator(lib).Elaborate(tb);
        var p = HbEngine.Resolve(tb.Analyses.OfType<HarmonicBalanceAnalysis>().First(), nl.ResolvedGlobals);
        return new HbEngine(nl, tb).Run(p).DataSet;
    }

    private static double Cube(DataSet ds, string cube, string label, int point = 0)
    {
        var c = ds[cube];
        var labels = c.Axes[^1].Labels!;
        return c.RealValues[point * labels.Length + Array.IndexOf(labels, label)];
    }

    private static Complex[] Spectrum(DataSet ds, string cube, string row)
    {
        var c = ds[cube];
        int r = Array.IndexOf(c.Axes[0].Labels!, row), k = c.Axes[1].Length;
        return [.. c.ComplexValues.Skip(r * k).Take(k)];
    }

    /// <summary>x(θ) = X0 + Σ Re(X_k e^{jkθ}) on a dense grid.</summary>
    private static double[] Dense(Complex[] x, int n = 1_000_000)
    {
        var v = new double[n];
        for (int t = 0; t < n; t++)
        {
            double th = 2 * Math.PI * t / n, s = x[0].Real;
            for (int k = 1; k < x.Length; k++) s += (x[k] * Complex.FromPolarCoordinates(1, k * th)).Real;
            v[t] = s;
        }
        return v;
    }

    /// <summary>The most a grid of <paramref name="n"/> samples can read a spectrum's peak low by: Σ |X_k|(1 − cos(πk/N)).</summary>
    private static double GridBound(Complex[] x, int n)
        => Enumerable.Range(1, x.Length - 1).Sum(k => x[k].Magnitude * (1 - Math.Cos(Math.PI * k / n)));

    // ── 1. a DC sweep ────────────────────────────────────────────────────────

    [Theory]
    [InlineData(5.0, 1)]
    [InlineData(2.5, 0)]
    public void ADcSweep_WarnsOnce_AndTheMarginIsTheLimitLessVcc(double stop, int warnings)
    {
        var (lib, tb) = Read(Cell("Vce_max=3 V") + $"""
            Vcc = 0
            Vdc:VCC vcc 0 Vdc=Vcc
            Vdc:VB vb 0 Vdc=0.7
            R:RB vb b R=100k
            npn:X1 vcc b 0
            analysis DC1 type=dc
            analysis SW type=parametric_sweep Var=Vcc Start=0 Stop={stop} Step=0.5 Inner=DC1
            """);
        using var nl = new Elaborator(lib).Elaborate(tb);
        var ds = ParametricSweepEngine.Run(tb.Analyses.OfType<ParametricSweepAnalysis>().Single(), lib, tb, diagnosticsInto: nl);

        var said = nl.Warnings.Where(w => w.Contains("Vce reaches", StringComparison.Ordinal)).ToList();
        Assert.Equal(warnings, said.Count);
        if (warnings > 0)
        {
            Assert.StartsWith("X1 (npn): Vce reaches", said[0]);
            Assert.Contains("its limit Vce_max is 3 V", said[0]);
            Assert.Contains("in DC at Vcc = 3.5", said[0]);   // the first point past the limit
        }
        var vcc = ds[LimitCheck.MarginCube].Axes[0].Values;
        for (int p = 0; p < vcc.Length; p++)
        {
            Assert.Equal(3 - vcc[p], Cube(ds, LimitCheck.MarginCube, "X1:Vce_max", p), 1e-9);
            Assert.Equal(vcc[p], Cube(ds, LimitCheck.PeakCube, "X1:Vce_max", p), 1e-9);
        }
        Assert.Equal(stop, Cube(ds, LimitCheck.PeakCube, "X1:Vce_max", vcc.Length - 1), 1e-9);
        if (warnings == 0) Assert.All(ds[LimitCheck.MarginCube].RealValues, m => Assert.True(m > 0));
    }

    // ── 2. a pin's current through KCL ───────────────────────────────────────

    private const string IcBench = """
        Vdc:VCC vcc 0 Vdc=3
        IProbe:IC vcc c
        npn:X1 c b 0
        R:RB vb b R=10k

        """;

    [Fact]
    public void IcThroughKcl_IsTheIProbesCurrent_AtDc()
    {
        var ds = Dc(Cell("Ic_max=1 A", "Rb=50 Re=2 Rc=10") + IcBench + "Vdc:VB vb 0 Vdc=0.8\n", out var nl);
        using (nl)
        {
            double probe = ds["I"].RealValues[Array.IndexOf(ds["I"].Axes[0].Labels!, "IC")];
            Assert.True(probe > 1e-4, $"Ic = {probe}");
            // the probe also carries the DC solve's gmin across the junctions (3 pA here), which no device conducts
            Assert.Equal(probe, Cube(ds, LimitCheck.PeakCube, "X1:Ic_max"), 1e-8 * probe);
        }
    }

    [Fact]
    public void IcThroughKcl_AgreesWithTheIProbe_WithinTheGridBound_InHb()
    {
        var ds = Hb(Cell("Ic_max=1 A", "Rb=50 Re=2 Rc=10") + IcBench
                    + "V_1Tone:VB vb 0 Vdc=0.8 Freq=1e9 V=0.3\nanalysis HB1 type=hb Tone=1e9 MaxHarm=6\n", out var nl);
        using (nl)
        {
            var i = Spectrum(ds, "I", "IC");
            double max = Dense(i, 100_000).Max(), peak = Cube(ds, LimitCheck.PeakCube, "X1:Ic_max");
            double bound = GridBound(i, LimitCheck.OneToneSamples(6)) + 1e-4 * max;
            Assert.InRange(peak, max - bound, max + 1e-4 * max);
        }
    }

    // ── 3. HB reconstruction ─────────────────────────────────────────────────

    private const string Diode = """
        define dr (a b)
          R:R1 a m R=100
          Diode:D1 m b Is=1e-14
          limits {0}
        end

        """;

    [Fact]
    public void TheOneToneSynthesis_ReadsAPureSpectrumsPeak_WithinTheGridBound()
    {
        Complex[] x = [0.1, Complex.FromPolarCoordinates(1, 0.5), Complex.FromPolarCoordinates(0.5, -1.0), Complex.FromPolarCoordinates(0.2, 2.0)];
        int n = LimitCheck.OneToneSamples(3);
        var t = new double[n];
        LimitCheck.OneTone(3)(x, t);
        double max = Dense(x).Max();
        Assert.InRange(t.Max(), max - GridBound(x, n), max + 1e-12);
    }

    [Fact]
    public void AnHbPeak_IsTheWaveformsMaximum_WithinTheGridBound()
    {
        var ds = Hb(string.Format(Diode, "Vab_max=10 V") + """
            V_1Tone:V1 a n1 Vdc=0.3 Freq=1e9 V=1 Phase=0
            V_1Tone:V2 n1 0 Vdc=0 Freq=2e9 V=0.5 Phase=40
            dr:X1 a 0
            analysis HB1 type=hb Tone=1e9 MaxHarm=4
            """, out var nl);
        using (nl)
        {
            var v = Spectrum(ds, "V", "a");
            Assert.True(v[2].Magnitude > 0.4, $"|V2| = {v[2].Magnitude}");
            double max = Dense(v).Max(), peak = Cube(ds, LimitCheck.PeakCube, "X1:Vab_max");
            Assert.InRange(peak, max - GridBound(v, LimitCheck.OneToneSamples(4)) - 1e-12, max + 1e-12);
        }
    }

    // ── 4. Pdiss ─────────────────────────────────────────────────────────────

    private static string PdissBench(string source) => string.Format(Diode.Replace("R:R1 a m R=100\n  Diode:D1 m b", "Diode:D1 a b"), "Pdiss_max=1 W") + $"""
        {source}
        R:RS s p R=10
        IProbe:ID p a
        dr:X1 a 0

        """;

    [Fact]
    public void Pdiss_AtDc_IsVTimesI()
    {
        var ds = Dc(PdissBench("Vdc:V1 s 0 Vdc=1"), out var nl);
        using (nl)
        {
            double v = ds["V"].RealValues[Array.IndexOf(ds["V"].Axes[0].Labels!, "a")];
            double i = ds["I"].RealValues[Array.IndexOf(ds["I"].Axes[0].Labels!, "ID")];
            // to the DC solve's own tolerance: the probe reads the solution's branch, the check the device at its voltages
            Assert.Equal(v * i, Cube(ds, LimitCheck.PeakCube, "X1:Pdiss_max"), 1e-4 * v * i);
        }
    }

    [Fact]
    public void Pdiss_InHb_IsTheMeanOfVTimesI()
    {
        var ds = Hb(PdissBench("V_1Tone:V1 s 0 Vdc=0.7 Freq=1e9 V=0.1") + "analysis HB1 type=hb Tone=1e9 MaxHarm=8\n", out var nl);
        using (nl)
        {
            var v = Spectrum(ds, "V", "a");
            var i = Spectrum(ds, "I", "ID");
            double mean = v[0].Real * i[0].Real + 0.5 * Enumerable.Range(1, v.Length - 1).Sum(k => (v[k] * Complex.Conjugate(i[k])).Real);
            Assert.Equal(mean, Cube(ds, LimitCheck.PeakCube, "X1:Pdiss_max"), 1e-4 * mean);
        }
    }

    // ── 5. Tj ────────────────────────────────────────────────────────────────

    private static readonly string SelfHeatingModel = ComposedTestModels.WriteTemp(SelfHeating(), "limits-heat.cmodel");

    private static ComposedModel SelfHeating()
    {
        var m = ComposedTestModels.Model(ModelTemperature.Range(0, 200), n0: 4);
        return m with
        {
            Thermal = ModelThermal.Single(50, 1e-9),
            Core = m.Core with
            {
                Id = Constituent.Equation(ComposedTestModels.IdEq + "*(1-0.002*(T-25))", ["vgs", "vds", "T"], ComposedTestModels.IdParams),
            },
        };
    }

    [Fact]
    public void Tj_IsTheDevicesTemperaturePlusItsThermalNode_AndALowLimitWarnsOnce()
    {
        string bench = ComposedFetEquivalenceTests.Bench(0, 6) + $"ComposedFET:X1 g d 0 t File=\"{SelfHeatingModel}\"\n";
        var ds = Dc(bench + "limits X1 Tj_max=150\n", out var nl);
        using (nl)
        {
            double rise = ds["V"].RealValues[Array.IndexOf(ds["V"].Axes[0].Labels!, "t")];
            Assert.True(rise > 1, $"ΔT = {rise}");
            Assert.Equal(nl.AmbientC + rise, Cube(ds, LimitCheck.PeakCube, "X1:Tj_max"), 1e-9);
            Assert.DoesNotContain(nl.Warnings, w => w.Contains("Tj reaches", StringComparison.Ordinal));
        }
        Dc(bench + $"limits X1 Tj_max={nl.AmbientC + 1}\n", out var hot);
        using (hot) Assert.Single(hot.Warnings, w => w.StartsWith("X1 (", StringComparison.Ordinal) && w.Contains("Tj reaches", StringComparison.Ordinal));
    }

    [Fact]
    public void ADeviceWithNoThermalNode_IsAtItsOwnTemp()
    {
        var ds = Dc(Cell("Tj_max=150", "Temp=85") + IcBench + "Vdc:VB vb 0 Vdc=0.8\n", out var nl);
        using (nl) Assert.Equal(85, Cube(ds, LimitCheck.PeakCube, "X1:Tj_max"), 1e-12);
    }

    // ── 6. transient and envelope ────────────────────────────────────────────

    [Fact]
    public void ATransientPeak_IsTheMaximumOverTheAcceptedSteps()
    {
        var (lib, tb) = Read(Cell("Vce_max=1 V") + """
            V_Pulse:VP p 0 V1=0 V2=3 Delay=20n Rise=10n Fall=10n Width=60n Period=1u
            R:RC p c R=1k
            Vdc:VB vb 0 Vdc=0
            R:RB vb b R=10k
            npn:X1 c b 0
            analysis TR1 type=tran Stop=300n Step=50n SaveSteps=yes
            """);
        using var nl = new Elaborator(lib).Elaborate(tb);
        var ds = TransientRunner.Run(TransientRunner.Resolve(tb.Analyses.OfType<TransientAnalysis>().Single(), nl.ResolvedGlobals), nl);
        var steps = ds["Steps.V"];
        int c = Array.IndexOf(steps.Axes[1].Labels!, "c"), n = steps.Axes[1].Length;
        double stepMax = Enumerable.Range(0, steps.Axes[0].Length).Max(k => steps.RealValues[k * n + c]);
        Assert.Equal(stepMax, Cube(ds, LimitCheck.PeakCube, "X1:Vce_max"), 1e-12);
        Assert.Single(nl.Warnings, w => w.Contains("Vce reaches", StringComparison.Ordinal) && w.Contains("in transient", StringComparison.Ordinal));
    }

    [Fact]
    public void ACwEnvelopePeak_IsHbs()
    {
        string cell = string.Format(Diode, "Vab_max=10 V");
        var hb = Hb(cell + "P1Tone:P1 n1 0 Num=1 Pavl=10 dBm Z=50 Ohm Freq=1 GHz\ndr:X1 n1 0\nanalysis HB1 type=hb Tone=1e9 MaxHarm=3\n", out var hnl);
        hnl.Dispose();

        var (lib, tb) = Read(cell + """
            MOD_Source:S1 n1 0 Fc=1e9 Pavg=10 Z=50 Record=0.5e-3 Carrier[1]="CW;Off=0;P=0"
            dr:X1 n1 0
            analysis ENV1 type=env Stop=2e-6 Accuracy=draft MaxHarm=3 Segments=1 Warmup=0
            """);
        using var nl = new Elaborator(lib).Elaborate(tb);
        var env = EnvelopeRunner.Run(EnvelopeRunner.Resolve(tb.Analyses.OfType<EnvelopeAnalysis>().Single(), nl.ResolvedGlobals), () => nl);
        double h = Cube(hb, LimitCheck.PeakCube, "X1:Vab_max");
        Assert.True(h > 0.5, $"HB peak {h}");
        Assert.Equal(h, Cube(env, LimitCheck.PeakCube, "X1:Vab_max"), 1e-3 * h);
    }

    // ── 7. the training domain ───────────────────────────────────────────────

    private static readonly string SmallDomain =
        ComposedTestModels.WriteTemp(RuntimeTestModels.AnnModel(TrainingDomain.Rectangle(-6, 4, -5, 8)), "limits-domain.cmodel");

    private static string DomainBench(double vds) => ComposedFetEquivalenceTests.Bench(-1, vds) + $"ComposedFET:X1 g d 0 File=\"{SmallDomain}\"\n";

    [Fact]
    public void ADcPointInsideTheDomain_IsSilent_AndOneOutsideWarnsNamingTheInputAndItsWorst()
    {
        Dc(DomainBench(6), out var inside);
        using (inside) Assert.DoesNotContain(inside.Warnings, w => w.Contains("is characterised over", StringComparison.Ordinal));

        var ds = Dc(DomainBench(12), out var outside);
        using (outside)
        {
            var w = Assert.Single(outside.Warnings, w => w.Contains("is characterised over", StringComparison.Ordinal));
            Assert.StartsWith("X1 (limits-domain.cmodel) is characterised over Vds -5 V to 8 V; DC reaches Vds ", w);
            Assert.False(ds.Contains(LimitCheck.PeakCube));   // a domain alone adds no cube
        }
    }

    [Fact]
    public void AnHbRunOutsideTheDomain_WarnsOnce_AndAddsNoCube()
    {
        var ds = Hb(DomainBench(12).Replace("Port:P1 in 0 Num=1 Z=50 Ohm", "P1Tone:P1 in 0 Num=1 Pavl=10 dBm Z=50 Ohm Freq=1 GHz")
                    + "analysis HB1 type=hb Tone=1e9 MaxHarm=3\n", out var nl);
        using (nl)
        {
            var w = Assert.Single(nl.Warnings, w => w.Contains("is characterised over", StringComparison.Ordinal));
            Assert.Contains("HB reaches Vds", w);
            Assert.Contains("% of the period", w);
            Assert.False(ds.Contains(LimitCheck.PeakCube) || ds.Contains(LimitCheck.MarginCube));
        }
    }

    // Currents over Vds -5..8 (DC I-V), charges over 2..8 (S-parameters taken in saturation only).
    private static readonly string NarrowCharges = ComposedTestModels.WriteTemp(NarrowChargeModel(), "limits-charges.cmodel");

    private static ComposedModel NarrowChargeModel()
    {
        var m = RuntimeTestModels.AnnModel(TrainingDomain.Rectangle(-6, 4, -5, 8));
        var q = TrainingDomain.Rectangle(-6, 4, 2, 8);
        return m with { Core = m.Core with { Qg = m.Core.Qg with { Domain = q }, Qd = m.Core.Qd with { Domain = q } } };
    }

    private static string ChargeBench(double vds) => ComposedFetEquivalenceTests.Bench(-1, vds) + $"ComposedFET:X1 g d 0 File=\"{NarrowCharges}\"\n";

    /// <summary>No charge enters a DC operating point, so a DC point inside the currents' data is silent however narrow the
    /// charges' data is; a waveform below the charges' range names them, with the currents' range beside it.</summary>
    [Fact]
    public void ADcPointOutsideOnlyTheChargesData_IsSilent_AndAnHbRunNamesTheCharges()
    {
        Dc(ChargeBench(1), out var dc);
        using (dc) Assert.DoesNotContain(dc.Warnings, w => w.Contains("characterised over", StringComparison.Ordinal));

        Hb(ChargeBench(1).Replace("Port:P1 in 0 Num=1 Z=50 Ohm", "P1Tone:P1 in 0 Num=1 Pavl=0 dBm Z=50 Ohm Freq=1 GHz")
           + "analysis HB1 type=hb Tone=1e9 MaxHarm=3\n", out var hb);
        using (hb)
        {
            var w = Assert.Single(hb.Warnings, w => w.Contains("characterised over", StringComparison.Ordinal));
            Assert.StartsWith("X1 (limits-charges.cmodel): its charges are characterised over Vds 2 V to 8 V (its currents over Vds -5 V to 8 V); HB reaches Vds ", w);
        }
    }

    // ── 8. no limits ─────────────────────────────────────────────────────────

    [Fact]
    public void ANetlistWithoutLimits_GainsNoCube()
    {
        string bench = IcBench.Replace("npn:X1 c b 0", "BJT_NPN:Q1 c b 0 Is=1e-16 Bf=100");
        var dc = Dc(bench + "Vdc:VB vb 0 Vdc=0.8\n", out var a);
        a.Dispose();
        var hb = Hb(bench + "V_1Tone:VB vb 0 Vdc=0.8 Freq=1e9 V=0.1\nanalysis HB1 type=hb Tone=1e9 MaxHarm=3\n", out var b);
        b.Dispose();
        Assert.False(dc.Contains(LimitCheck.PeakCube) || hb.Contains(LimitCheck.PeakCube) || hb.Contains(LimitCheck.MarginCube));
        Assert.Null(LimitCheck.Summary(null, null));
    }

    // ── the summary ──────────────────────────────────────────────────────────

    [Fact]
    public void TheSummary_NamesTheWorst_FromTheMarginCube()
    {
        var (lib, tb) = Read(Cell("Vce_max=3 V Tj_max=150") + """
            Vcc = 0
            Vdc:VCC vcc 0 Vdc=Vcc
            Vdc:VB vb 0 Vdc=0.7
            R:RB vb b R=100k
            npn:X1 vcc b 0
            analysis DC1 type=dc
            analysis SW type=parametric_sweep Var=Vcc Start=0 Stop=5 Step=1 Inner=DC1
            """);
        using var nl = new Elaborator(lib).Elaborate(tb);
        var ds = ParametricSweepEngine.Run(tb.Analyses.OfType<ParametricSweepAnalysis>().Single(), lib, tb, diagnosticsInto: nl);
        Assert.Equal("limits: 1 of 2 exceeded; worst X1 Vce_max 5 V against 3 V (margin -2 V) at Vcc = 5",
                     LimitCheck.Summary(ds[LimitCheck.MarginCube], ds[LimitCheck.PeakCube]));
    }
}
