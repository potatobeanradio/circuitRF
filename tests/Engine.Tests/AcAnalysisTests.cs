using System.Numerics;
using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using RfCore.Data;
using Xunit;

namespace CircuitRF.Engine.Tests;

/// <summary>brief VCK-4 gates 1 and 2: the native AC analysis against closed forms, and a nonlinear stage against the S-parameter run.</summary>
public sealed class AcAnalysisTests
{
    private static DataSet RunAc(string cnl, double[] f, out ElaboratedNetlist nl, string name = "AC1")
    {
        var (lib, tb) = new CnlReader().Read(cnl);
        nl = new Elaborator(lib).Elaborate(tb);
        return SParameterEngine.RunAc(nl, f, name);
    }

    private static Complex At(DataSet ds, string cube, int fi, string label)
    {
        var c = ds[cube];
        var labels = c.Axes[1].Labels!;
        return c.ComplexValues[fi * labels.Length + Array.IndexOf(labels, label)];
    }

    private static readonly double[] Freqs = [1e3, 31.6e3, 159e3, 1e6, 7.3e6, 1e8];

    [Fact]
    public void RlcLowPassAndRcHighPass_MatchTheirTransferFunctions()
    {
        // low pass: V1 -R- -L- out, C to ground;  H = 1 / (1 - w²LC + jwRC)
        const double R = 10, L = 1e-6, C = 1e-9, Rh = 1e3, Ch = 1e-9;
        var ds = RunAc("""
            Vdc:V1 in 0 Vdc=0 AcMag=2 AcPhase=30
            R:R1 in m R=10 Ohm
            L:L1 m out L=1 uH
            C:C1 out 0 C=1 nF
            C:C2 in h C=1 nF
            R:R2 h 0 R=1 kOhm
            """, Freqs, out _);
        for (int fi = 0; fi < Freqs.Length; fi++)
        {
            double w = 2 * Math.PI * Freqs[fi];
            var drive = Complex.FromPolarCoordinates(2, 30 * Math.PI / 180);
            var lp = drive / new Complex(1 - w * w * L * C, w * R * C);
            var hp = drive * new Complex(0, w * Rh * Ch) / new Complex(1, w * Rh * Ch);
            Assert.True((At(ds, "V", fi, "out") - lp).Magnitude <= 1e-9 * Math.Max(1, lp.Magnitude), $"low pass at {Freqs[fi]} Hz");
            Assert.True((At(ds, "V", fi, "h") - hp).Magnitude <= 1e-9 * Math.Max(1, hp.Magnitude), $"high pass at {Freqs[fi]} Hz");
        }
    }

    [Fact]
    public void ACurrentSourceStimulusAndAnIProbe_AreRecorded()
    {
        // 1 mA into 1 kOhm || 1 nF: V = I / (1/R + jwC), and the probe in series with the resistor carries V/R
        var ds = RunAc("""
            Idc:I1 n 0 Idc=0 AcMag=1 mA
            R:R1 n p R=1 kOhm
            IProbe:IP p 0
            C:C1 n 0 C=1 nF
            """, Freqs, out _);
        for (int fi = 0; fi < Freqs.Length; fi++)
        {
            double w = 2 * Math.PI * Freqs[fi];
            var v = 1e-3 / new Complex(1e-3, w * 1e-9);
            Assert.True((At(ds, "V", fi, "n") - v).Magnitude <= 1e-9 * v.Magnitude);
            Assert.True((At(ds, "I", fi, "IP") - v / 1e3).Magnitude <= 1e-9 * (v / 1e3).Magnitude);
        }
    }

    [Fact]
    public void ABenchWithNoStimulus_IsRefusedNamingAcMag()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => RunAc("""
            Vdc:V1 in 0 Vdc=1
            R:R1 in out R=1 kOhm
            C:C1 out 0 C=1 nF
            """, Freqs, out _));
        Assert.Contains("AcMag", ex.Message);
    }

    [Fact]
    public void ASourcesDcValueAndTone_AreNotItsAcStimulus()
    {
        // V1 plays 1 V DC and a 1 MHz tone, and states no AcMag; V2 states one. Only V2 excites the response, so out = V2's share.
        var ds = RunAc("""
            Vdc:V1 a 0 Vdc=1
            V_1Tone:V3 c 0 V=1 Freq=1e6
            Vdc:V2 b 0 Vdc=0 AcMag=1
            R:R1 a out R=1 kOhm
            R:R2 b out R=1 kOhm
            R:R3 c out R=1 kOhm
            """, [1e6], out _);
        Assert.Equal(1.0 / 3, At(ds, "V", 0, "out").Real, 12);
        Assert.Equal(0.0, At(ds, "V", 0, "out").Imaginary, 12);
    }

    private const string Stage = """
        Vdc:VCC vcc 0 Vdc=5
        Vdc:VBB vb 0 Vdc=0.75
        L:LB vb b L=1 mH
        L:LC vcc out L=1 mH
        C:CIN in b C=1 uF
        C:COUT out o C=1 uF
        BJT_NPN:Q1 out b 0 Is=1e-16 Bf=100 Cje=0.5p Cjc=0.2p Tf=20p
        """;

    [Fact]
    public void ACommonEmitterStage_GainIsTheSParameterRunsS21()
    {
        // The same stage, driven by a source behind Z0 and loaded by Z0 (AC), against two Z0 terminations (S-parameters):
        // V(o) / Vs = S21 / 2, complex.
        double[] f = [1e6, 1e7, 5e7, 1e8];
        var ac = RunAc(Stage + """

            Vdc:VS s 0 Vdc=0 AcMag=1
            R:RS s in R=50 Ohm
            R:RL o 0 R=50 Ohm
            """, f, out _);
        var (lib, tb) = new CnlReader().Read(Stage + """

            Term:P1 in 0 Num=1 Z=50 Ohm
            Term:P2 o 0 Num=2 Z=50 Ohm
            """);
        var nl = new Elaborator(lib).Elaborate(tb);
        var s = SParameterEngine.Run(nl, f);
        var s21 = s["S"];
        for (int fi = 0; fi < f.Length; fi++)
        {
            Complex want = s21.ComplexValues[fi * 4 + 2] / 2;          // [freq, i, j] = [fi, 2, 1] -> S21 is row 2, col 1
            Complex got = At(ac, "V", fi, "o");
            Assert.True((got - want).Magnitude <= 1e-9 * want.Magnitude, $"{f[fi]} Hz: AC {got}, S21/2 {want}");
        }
        Assert.True(At(ac, "V", 0, "o").Magnitude > 0.1, "the stage has gain");
    }
}
