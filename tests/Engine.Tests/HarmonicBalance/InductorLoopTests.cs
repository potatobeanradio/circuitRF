using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Engine.Envelope;
using CircuitRF.Engine.HarmonicBalance;
using RfCore.Data;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Engine.Tests.HarmonicBalance;

/// <summary>A closed loop of ideal inductors is a loop of shorts at DC, and stopped DC, harmonic balance and the envelope as a singular matrix.</summary>
public sealed class InductorLoopTests(ITestOutputHelper output)
{
    private static string Bench(string supply, string match, string analysis, string source) => $"""
        {source}
        Vdc:VS s 0 Vdc=10
        {supply}
        SDD:X1 in 0 d 0 I[1,0]=_v1/50 I[2,0]=0.02*log(1+exp(5*_v1))*tanh(_v2)
        C:CB d m C=20 pF
        {match}
        C:CO m o C=20 pF
        IProbe:Iout o r
        R:RL r 0 R=50 Ohm
        {analysis}
        """;

    private const string Tone = "P1Tone:S1 in 0 Freq=3e9 Pavl=10 Z=50";

    [Theory]
    [InlineData("L:LA m 0 L=2e-9\nL:LB m 0 L=3e-9", "L:LA m 0 L=1.2e-9")]                                                   // side by side
    [InlineData("L:LA m 0 L=2e-9\nL:LB m q L=1e-9\nL:LC q 0 L=2e-9", "L:LA m 0 L=1.2e-9")]                                 // round three
    public void ALoopOfInductors_IsItsOneInductor(string loop, string one)
    {
        // the supply's own feed is two chokes side by side against their one, so the loop carries the bias current too
        const string two = "L:L1 s d L=20 nH\nL:L2 s d L=20 nH", choke = "L:L1 s d L=10 nH";

        var (lib, tb) = new CnlReader().Read(Bench(two, loop, "", Tone));
        var nl = new Elaborator(lib).Elaborate(tb);
        var dc = NonlinearDcEngine.Run(nl, new AnalysisSettings());
        Assert.True(dc.Converged);
        Assert.Equal(10, dc.NodeVoltages[nl.Nodes.TryGetIndex("d", out int d) ? d - 1 : 0], 1e-6);

        double hb = Hb(two, loop), want = Hb(choke, one), env = Env(two, loop);
        output.WriteLine($"HB {hb:R} A, envelope {env:R} A, against {want:R} A");
        Assert.True(want > 1e-3);
        Assert.Equal(want, hb, 1e-7);
        Assert.Equal(want, env, 1e-3 * want);
    }

    /// <summary>A Match whose transform leaves two shunt inductors side by side.</summary>
    [Fact]
    public void AMatchWithShuntInductorsSideBySide_Runs()
    {
        const string choke = "L:L1 s d L=10 nH", match = "Match:M1 m o1 F1=2.7 GHz F2=3.3 GHz Order=4 R1=50 Ohm R2=10 Ohm\nL:LO o1 m2 L=1e-12\n";
        string net = match + "C:CX m2 0 C=1e-15\nR:RX m2 0 R=10 Ohm";
        double hb = Hb(choke, net), env = Env(choke, net);
        output.WriteLine($"HB {hb:R} A, envelope {env:R} A");
        Assert.True(hb > 1e-6);
        Assert.Equal(hb, env, 1e-3 * hb);
    }

    private static double Hb(string supply, string match)
    {
        var (lib, tb) = new CnlReader().Read(Bench(supply, match, "analysis HB1 type=hb Tone=3e9 MaxHarm=3", Tone));
        var nl = new Elaborator(lib).Elaborate(tb);
        var ds = (DataSet)new HbEngine(nl, tb).Run(HbEngine.Resolve(tb.Analyses.OfType<HarmonicBalanceAnalysis>().Single(), nl.ResolvedGlobals));
        return ds["I"].ComplexValues[1].Magnitude;
    }

    private static double Env(string supply, string match)
    {
        var (lib, tb) = new CnlReader().Read(Bench(supply, match, "analysis ENV1 type=env Stop=0.3e-6 Accuracy=draft MaxHarm=3 Segments=1",
            "MOD_Source:S1 in 0 Fc=3e9 Pavg=10 Z=50 Record=0.5e-3 Carrier[1]=\"CW;Off=0;P=0\""));
        var nl = new Elaborator(lib).Elaborate(tb);
        var ds = EnvelopeRunner.Run(EnvelopeRunner.Resolve(tb.Analyses.OfType<EnvelopeAnalysis>().Single(), nl.ResolvedGlobals), () => new Elaborator(lib).Elaborate(tb));
        var i = ds["I"];
        int k = i.Axes[2].Length, m = i.Axes[1].Length;
        return i.ComplexValues[(i.Axes[0].Length - 1) * m * k + 1].Magnitude;
    }
}
