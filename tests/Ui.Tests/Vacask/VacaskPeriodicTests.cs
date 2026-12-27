using System.Numerics;
using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Design.Circuit;
using CircuitRF.Engine;
using CircuitRF.Engine.Vacask;
using RfCore.Data;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Vacask;

/// <summary>
/// brief VCK-5 gates: harmonic balance and shooting on VACASK against the native engine (diode multiplier, switched mixer, a cross-coupled
/// oscillator), each skipped with its reason where VACASK is not discovered; the refusals; and the keys' round trips.
/// </summary>
[Collection("VACASK live")]   // one at a time: the cancellation gate counts vacask processes, and another class's run would be one
public sealed class VacaskPeriodicTests(ITestOutputHelper output)
{
    private const string Multiplier = """
        V_1Tone:V1 src 0 V=1.5 Freq=1e9 Phase=0 deg
        R:RS src d R=50 Ohm
        Diode:D1 d out Is=1e-14 N=1.05 Rs=2 Cj0=0.3p Vj=0.7 M=0.4 Tt=10p
        R:RL out 0 R=200 Ohm
        C:CL out 0 C=0.2 pF
        IProbe:IP out o2
        R:R3 o2 0 R=1 Ohm
        """;

    private static DataSet Hb(string cnl, string analysis)
    {
        var (lib, tb) = new CnlReader().Read(cnl + "\n" + analysis + "\n");
        var nl = new Elaborator(lib).Elaborate(tb);
        var top = tb.Analyses.OfType<HarmonicBalanceAnalysis>().Single();
        return HbCircuitRun.Solve(lib, tb, nl, top, HbCircuitRun.Settings(), null).Data;
    }

    private static double[] Mag(DataSet ds, string node, string label = "harmonic")
    {
        var v = ds["V"];
        int n = Array.IndexOf(v.Axes[0].Labels!, node), m = v.Axes[1].Length;
        return [.. Enumerable.Range(0, m).Select(k => v.ComplexValues[n * m + k].Magnitude)];
    }

    private static double Db(double a, double b) => 20 * Math.Log10(a / b);

    [VacaskFact]
    public void Gate1_DiodeMultiplier_HarmonicPowers_NativeAgainstHbAndShooting()
    {
        var native = Hb(Multiplier, "analysis HB1 type=hb Tone=1e9 MaxHarm=32");
        var hb = Hb(Multiplier, "analysis HB1 type=hb Tone=1e9 MaxHarm=32 Solver=vacask");
        var shoot = Hb(Multiplier, "analysis HB1 type=hb Tone=1e9 MaxHarm=32 Solver=vacask Method=shooting");
        double[] n = Mag(native, "out"), h = Mag(hb, "out"), s = Mag(shoot, "out");
        double worstHb = 0, worstSh = 0;
        for (int k = 1; k <= 6; k++)
        {
            worstHb = Math.Max(worstHb, Math.Abs(Db(h[k], n[k]))); worstSh = Math.Max(worstSh, Math.Abs(Db(s[k], n[k])));
            output.WriteLine($"h{k}: native {n[k]:G6}  hb {Db(h[k], n[k]):F4} dB  shooting {Db(s[k], n[k]):F4} dB");
        }
        Assert.True(worstHb <= 0.01, $"hb worst {worstHb:F4} dB");
        Assert.True(worstSh <= 0.01, $"shooting worst {worstSh:F4} dB");
        // the probe's power, from the same cubes the native run writes
        double pn = native["Pprobe_fund_W"].RealValues[0];
        Assert.True(Math.Abs(Db(shoot["Pprobe_fund_W"].RealValues[0], pn)) <= 0.02);
        // a shooting run also holds its period
        Assert.True(shoot.ContainsGroup(VacaskRunner.PeriodGroup));
        Assert.Equal("time", shoot.CubesIn(VacaskRunner.PeriodGroup)["V"].Axes[0].Name);
    }

    private const string Mixer = """
        V_1Tone:VLO lo 0 V=1.0 Freq=1e9 Phase=0 deg
        V_1Tone:VRF rf 0 V=0.01 Freq=1.1e9 Phase=0 deg
        R:RLO lo a R=50 Ohm
        R:RRF rf a R=50 Ohm
        Diode:D1 a out Is=1e-14 N=1.05 Rs=5 Cj0=0.2p Vj=0.7 M=0.4 Tt=5p
        R:RL out 0 R=200 Ohm
        C:CL out 0 C=1 pF
        """;

    /// <summary>10 mA from an ideal source into a diode overflows VACASK's harmonic balance on its first step from 0 V; from circuitRF's DC point it runs.</summary>
    [VacaskFact]
    public void AnHbThatFailsFromZero_IsRunAgainFromTheDcPoint()
    {
        var ds = Hb("""
            V_1Tone:VIN in 0 V=0.1 Freq=1 MHz
            Idc:I1 d 0 Idc=10 mA
            Diode:D1 d 0 Is=1e-16 N=1
            VCVS:E1 o 0 d 0 E=1
            R:R1 o x R=1000
            R:R2 x in R=1000
            """, "analysis HB1 type=hb Solver=vacask Tone=1 MHz MaxHarm=5");
        var x = Mag(ds, "x");
        Assert.InRange(x[0], 0.40, 0.43);     // half the junction's voltage
        Assert.Equal(0.05, x[1], 6);
    }

    [VacaskFact]
    public void Gate2_SwitchedMixer_ConversionGain_NativeAgainstShooting()
    {
        const string tones = "analysis HB1 type=hb NumFreqs=2 Tone[1]=1e9 Tone[2]=1.1e9 MaxMixOrder=5 MaxHarm=30";
        var native = Hb(Mixer, tones);
        var shoot = Hb(Mixer, tones + " Solver=vacask Method=shooting");
        double Gain(DataSet ds)
        {
            var v = ds["V"];
            int n = Array.IndexOf(v.Axes[0].Labels!, "out"), m = v.Axes[1].Length;
            int ifIdx = Array.IndexOf(v.Axes[1].Labels!, "(1,-1)");
            Assert.True(ifIdx >= 0);
            return Db(v.ComplexValues[n * m + ifIdx].Magnitude, 0.01);
        }
        double gn = Gain(native), gs = Gain(shoot);
        output.WriteLine($"conversion gain: native {gn:F4} dB, shooting {gs:F4} dB");
        Assert.True(Math.Abs(gn - gs) <= 0.01, $"{gn} vs {gs}");
        // the same shape as the native run: the mixing lattice's products, the tones
        Assert.Equal(native["V"].Axes[1].Length, shoot["V"].Axes[1].Length);
        Assert.Equal(native["ToneFreqs"].RealValues, shoot["ToneFreqs"].RealValues);
    }

    private const string CrossCoupled = """
        Vdc:VDD vdd 0 Vdc=1.8
        R:RB1 vdd d1 R=300 Ohm
        R:RB2 vdd d2 R=300 Ohm
        L:L1 d1 d2 L=2n R=1 Ohm
        C:C1 d1 d2 C=2p
        MOS1_N:M1 d1 d2 s 0 Vto=0.5 Kp=20m W=1 L=1
        MOS1_N:M2 d2 d1 s 0 Vto=0.5 Kp=20m W=1 L=1
        Idc:IT 0 s Idc=4m
        OscProbe:X1 d1 d2 Mode=shunt
        """;

    private static DataSet Osc(string solver)
    {
        var (lib, tb) = new CnlReader().Read(CrossCoupled + $"\nanalysis OSC1 type=osc Fguess=2.5 Unit=GHz MaxHarm=7 FFTOverSample=2 Tol=1e-10{solver}\n");
        var nl = new Elaborator(lib).Elaborate(tb);
        var a = tb.Analyses.OfType<OscillatorAnalysis>().Single();
        return Analysis.SolverOf(a) == Analysis.SolverVacask
            ? VacaskRunner.RunOsc(a, nl, null)
            : CircuitRF.Engine.HarmonicBalance.OscEngine.Run(nl, tb, CircuitRF.Engine.HarmonicBalance.OscEngine.Resolve(a, nl.ResolvedGlobals, nl.GlobalsWithExplicitUnit)).Data;
    }

    [VacaskFact]
    public void Gate3_CrossCoupledOscillator_FrequencyAndAmplitude_NativeAgainstShooting()
    {
        var native = Osc(""); var shoot = Osc(" Solver=vacask");
        double fn = native["Fosc"].RealValues[0], fs = shoot["Fosc"].RealValues[0];
        double an = native["Aosc"].RealValues[0], as_ = shoot["Aosc"].RealValues[0];
        output.WriteLine($"Fosc native {fn:R} shooting {fs:R} ({fs / fn - 1:E2}); Aosc {an:R} / {as_:R} ({Db(as_, an):F4} dB)");
        Assert.True(Math.Abs(fs / fn - 1) <= 1e-3);
        Assert.True(Math.Abs(Db(as_, an)) <= 0.05);
        Assert.Equal(fs, shoot["ToneFreqs"].RealValues[0]);
    }

    [Fact]
    public void Gate4_TwoIncommensurateTones_UnderShooting_AreRefused()
    {
        var (lib, tb) = new CnlReader().Read(Mixer + "\nanalysis HB1 type=hb NumFreqs=2 Tone[1]=1e9 Tone[2]=1.0314159e9 MaxMixOrder=3 Solver=vacask Method=shooting\n");
        var nl = new Elaborator(lib).Elaborate(tb);
        var ex = Assert.Throws<InvalidOperationException>(() => CircuitRF.Core.Netlist.Vacask.VacaskPeriodic.Resolve(tb.Analyses.OfType<HarmonicBalanceAnalysis>().Single(), nl));
        Assert.Contains("one period", ex.Message);
        // and the deck writer says it as a refusal of the analysis, so check does
        var deck = CircuitRF.Core.Netlist.Vacask.VacaskDeckWriter.Write(new CircuitRF.Core.Netlist.Vacask.VacaskDeckRequest { Netlist = nl, Analyses = tb.Analyses });
        Assert.False(deck.Ok);
        Assert.Contains(deck.Refusals, r => r.Message.Contains("one period"));
    }

    [Fact]
    public void Gate4_MethodAndTStab_WithNative_AreRefused_AndSoIsAnUnknownMethod()
    {
        foreach (string keys in new[] { "Method=shooting", "TStab=10n" })
        {
            var a = new CnlReader().Read(Multiplier + $"\nanalysis HB1 type=hb Tone=1e9 {keys}\n").Item2.Analyses.OfType<HarmonicBalanceAnalysis>().Single();
            Assert.Contains("read by VACASK only", Analysis.SolverRefusal(a));
        }
        var bad = new CnlReader().Read(Multiplier + "\nanalysis HB1 type=hb Tone=1e9 Solver=vacask Method=euler\n").Item2.Analyses.OfType<HarmonicBalanceAnalysis>().Single();
        Assert.Contains("Method must be hb or shooting", Analysis.SolverRefusal(bad));
        var osc = new CnlReader().Read(CrossCoupled + "\nanalysis O type=osc Fguess=2.5 Solver=vacask Method=hb\n").Item2.Analyses.OfType<OscillatorAnalysis>().Single();
        Assert.Contains("only method", Analysis.SolverRefusal(osc));
        var tstabHb = new CnlReader().Read(Multiplier + "\nanalysis HB1 type=hb Tone=1e9 Solver=vacask TStab=10n\n").Item2.Analyses.OfType<HarmonicBalanceAnalysis>().Single();
        Assert.Contains("Method=shooting", Analysis.SolverRefusal(tstabHb));
    }

    [Fact]
    public void Gate4_AFrequencyNotOnBothGrids_IsRefusedNamingIt()
    {
        int[] at = VacaskRunner.MatchGrid([0, 1e9, 2.1e9], [0, 1e9, 2e9, 3e9], out int missing);
        Assert.Equal(2, missing);
        Assert.Equal(1, at[1]);
        VacaskRunner.MatchGrid([0, 1e9], [0, 1e9 * (1 + 1e-8)], out missing);
        Assert.Equal(-1, missing);
    }

    [Fact]
    public void TheKeys_RoundTrip_ThroughTheNetlistAndTheSchematicRecord()
    {
        const string text = "analysis HB1 type=hb Tone=1e9 MaxHarm=8 Solver=vacask Method=shooting TStab=\"20n\"\n" +
                            "analysis OSC1 type=osc Fguess=2.5 Unit=GHz Solver=vacask TStab=\"50n\"\n";
        var (lib, tb) = new CnlReader().Read(CrossCoupled + "\n" + text);
        var hb = tb.Analyses.OfType<HarmonicBalanceAnalysis>().Single();
        var osc = tb.Analyses.OfType<OscillatorAnalysis>().Single();
        var (_, again) = new CnlReader().Read(CnlWriter.Write(tb, lib));
        var hb2 = again.Analyses.OfType<HarmonicBalanceAnalysis>().Single();
        var osc2 = again.Analyses.OfType<OscillatorAnalysis>().Single();
        Assert.Equal(("vacask", "shooting", "20n"), (hb2.Solver, hb2.Method, hb2.TStab));
        Assert.Equal(("vacask", "50n"), (osc2.Solver, osc2.TStab));
        var hb3 = (HarmonicBalanceAnalysis)CircuitRF.Design.Schematic.AnalysisSerialization.FromDto(CircuitRF.Design.Schematic.AnalysisSerialization.ToDto(hb));
        var osc3 = (OscillatorAnalysis)CircuitRF.Design.Schematic.AnalysisSerialization.FromDto(CircuitRF.Design.Schematic.AnalysisSerialization.ToDto(osc));
        Assert.Equal(("vacask", "shooting", "20n"), (hb3.Solver, hb3.Method, hb3.TStab));
        Assert.Equal(("vacask", "50n"), (osc3.Solver, osc3.TStab));
        // a native analysis writes none of the three
        var plain = CnlWriter.Write(new CnlReader().Read(CrossCoupled + "\nanalysis HB1 type=hb Tone=1e9\n").Item2, lib);
        Assert.DoesNotContain("Solver=", plain); Assert.DoesNotContain("Method=", plain); Assert.DoesNotContain("TStab=", plain);
    }

    [Fact]
    public void TheDeck_WritesHbAndPss_WithTheBenchsTones()
    {
        string Deck(string keys)
        {
            var (lib, tb) = new CnlReader().Read(Multiplier + $"\nanalysis HB1 type=hb Tone=1e9 MaxHarm=12 {keys}\n");
            var nl = new Elaborator(lib).Elaborate(tb);
            var d = CircuitRF.Core.Netlist.Vacask.VacaskDeckWriter.Write(new CircuitRF.Core.Netlist.Vacask.VacaskDeckRequest { Netlist = nl, Analyses = tb.Analyses });
            Assert.True(d.Ok, string.Join("; ", d.Refusals.Select(r => r.Message)));
            return d.Text!;
        }
        Assert.Contains("analysis HB1 hb freq=[1000000000.0] nharm=12 truncate=\"box\" samplefac=1 shift=0", Deck("Solver=vacask"));
        string pss = Deck("Solver=vacask Method=shooting TStab=5n");
        Assert.Contains("analysis HB1 pss driven=1 tper=1E-09 tstab=5E-09 maxacfreq=12000000000.0", pss);
        Assert.DoesNotContain(" bv=", pss);   // Bv=0 is "no breakdown": VACASK reads a written bv=0 as a breakdown at 0 V
    }
}
