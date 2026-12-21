using System;
using System.Linq;
using System.Numerics;
using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Engine;
using RfCore.Data;
using Xunit;

namespace CircuitRF.Ui.Tests;

/// <summary>
/// brief S2L-3 R-s2l3-2 / gate 2: <c>Noise=off</c> on a resistor. In a lossy attenuator the native noise falls by exactly the switched-off resistor's
/// share, and with every resistor off there is none. (The switch is the elaborator's, shared by every part and every noise engine: the S-parameter
/// analysis, harmonic-balance noise and the oscillator's phase noise all take their sources from the one list; the external decks say <c>noisy=0</c>.)
/// </summary>
public sealed class NoiseOffResistorTests
{
    private static string Attenuator(string ra, string rb, string rc) => $"""
        Port:P1 a 0 Num=1 Z=50
        Port:P2 b 0 Num=2 Z=50
        R:RA a b R=100 {ra}
        R:RB a 0 R=300 {rb}
        R:RC b 0 R=250 {rc}
        analysis SP1 type=sparam start=1 stop=3 npts=3 Unit=GHz Noise=yes NoiseContrib=yes
        """;

    private static DataSet Run(string text)
    {
        var (lib, tb) = new CnlReader().Read(text + "\n");
        var nl = new Elaborator(lib).Elaborate(tb);
        var sp = tb.Analyses.OfType<SParameterAnalysis>().Single();
        return SParameterEngine.Run(nl, sp.Expand(nl.ResolvedGlobals), AnalysisSettings.Default.WithNoiseOf(sp));
    }

    [Fact]
    public void Gate2_ASwitchedOffResistor_TakesExactlyItsShareOfTheNoiseAway_AndAllOffIsNone()
    {
        var all = Run(Attenuator("", "", ""));
        var noRb = Run(Attenuator("", "Noise=off", ""));
        var none = Run(Attenuator("Noise=off", "Noise=off", "Noise=off"));

        var cs = all["Cs"].ComplexValues; var csNoRb = noRb["Cs"].ComplexValues;
        var ncs = all["NCs"]; int parts = ncs.Axes[1].Length;
        int rb = Array.FindIndex(ncs.Axes[1].Labels!.ToArray(), l => l == "RB");
        Assert.True(rb >= 0, string.Join(",", ncs.Axes[1].Labels!));
        int nf = all["Cs"].Axes[0].Length;
        double worst = 0, scale = cs.Max(c => c.Magnitude);
        for (int f = 0; f < nf; f++)
            for (int ij = 0; ij < 4; ij++)
            {
                Complex share = ncs.ComplexValues[((f * parts + rb) * 2 + ij / 2) * 2 + ij % 2];
                worst = Math.Max(worst, (cs[f * 4 + ij] - csNoRb[f * 4 + ij] - share).Magnitude / scale);
            }
        Assert.True(worst < 1e-12, $"Cs(all) - Cs(RB off) differs from RB's share by {worst:E2} of the noise");
        Assert.True(csNoRb.Max(c => c.Magnitude) < scale, "switching a resistor off left the noise where it was");

        Assert.True(none["Cs"].ComplexValues.All(c => c.Magnitude < 1e-30), "every resistor off: no noise");
        Assert.All(none["NF"].RealValues, nfDb => Assert.True(Math.Abs(nfDb) < 1e-9, $"NF {nfDb} dB"));
    }

    [Fact]
    public void TheKeyIsReadInEveryWritingOfIt()
    {
        var off = Run(Attenuator("Noise=no", "Noise=false", "Noise=0"));
        Assert.True(off["Cs"].ComplexValues.All(c => c.Magnitude < 1e-30));
        // a bench without the key is unchanged: yes, and the key left out, are the same run
        var a = Run(Attenuator("", "", "")); var b = Run(Attenuator("Noise=yes", "Noise=on", ""));
        Assert.Equal(a["Cs"].ComplexValues, b["Cs"].ComplexValues);
    }
}
