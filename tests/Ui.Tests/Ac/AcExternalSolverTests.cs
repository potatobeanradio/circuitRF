using System.Numerics;
using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Core.Netlist.Spice;
using CircuitRF.Core.Netlist.Vacask;
using CircuitRF.Design.Circuit;
using CircuitRF.Engine;
using CircuitRF.Engine.Transient;
using CircuitRF.Engine.Vacask;
using CircuitRF.Ui.Tests.Transient;
using CircuitRF.Ui.Tests.Vacask;
using RfCore.Data;
using Xunit;

namespace CircuitRF.Ui.Tests.Ac;

/// <summary>brief VCK-4 gate 3 (the RLC against ngspice and VACASK, skipped with a reason where one is not discovered) and the decks the
/// external routes write: the stimulus as a source in series, the sweep exactly or refused, and the directive's round trips.</summary>
public sealed class AcExternalSolverTests
{
    private const string Rlc = """
        Vdc:V1 in 0 Vdc=0 AcMag=2 AcPhase=30
        R:R1 in m R=10 Ohm
        L:L1 m out L=1 uH
        C:C1 out 0 C=1 nF
        IProbe:IP out o2
        R:R2 o2 0 R=1 kOhm
        analysis AC1 type=ac Start=1k Stop=1G Points=25 log
        """;

    private static (ElaboratedNetlist Nl, AcAnalysis Ac) Build(string cnl = Rlc)
    {
        var (lib, tb) = new CnlReader().Read(cnl);
        return (new Elaborator(lib).Elaborate(tb), tb.Analyses.OfType<AcAnalysis>().Single());
    }

    private static double WorstRelative(DataSet a, DataSet b, string cube)
    {
        var x = a[cube].ComplexValues; var y = b[cube].ComplexValues;
        Assert.Equal(x.Length, y.Length);
        double worst = 0;
        for (int i = 0; i < x.Length; i++) worst = Math.Max(worst, (x[i] - y[i]).Magnitude / Math.Max(x[i].Magnitude, 1e-30));
        return worst;
    }

    [NgspiceFact]
    public void TheRlc_OnNgspice_MatchesTheNativeRun()
    {
        var (nl, ac) = Build();
        var native = SParameterEngine.RunAc(nl, ac.Expand(nl.ResolvedGlobals), ac.Name);
        var (nl2, _) = Build();
        var ng = NgspiceRunner.RunAc(ac, nl2, Path.Combine(Path.GetTempPath(), "crf-ac-test"));
        Assert.Equal(native["V"].Axes[0].Values.Length, ng["V"].Axes[0].Values.Length);
        Assert.True(WorstRelative(native, ng, "V") < 1e-6, $"V {WorstRelative(native, ng, "V"):G3}");
        Assert.True(WorstRelative(native, ng, "I") < 1e-6, $"I {WorstRelative(native, ng, "I"):G3}");
        Assert.True(ng.Contains("OP.V"));
    }

    [VacaskFact]
    public void TheRlc_OnVacask_MatchesTheNativeRun()
    {
        var (nl, ac) = Build();
        var native = SParameterEngine.RunAc(nl, ac.Expand(nl.ResolvedGlobals), ac.Name);
        var (nl2, _) = Build();
        var vk = VacaskRunner.RunAc(ac, nl2, null);
        Assert.True(WorstRelative(native, vk, "V") < 1e-6, $"V {WorstRelative(native, vk, "V"):G3}");
        Assert.True(WorstRelative(native, vk, "I") < 1e-6, $"I {WorstRelative(native, vk, "I"):G3}");
    }

    [Fact]
    public void TheSpiceDeck_WritesTheStimulusInSeries_AndAnExactSweep()
    {
        var (nl, ac) = Build();
        var deck = SpiceDeckWriter.Write(SpiceDeckRequest.ForAc(nl, ac));
        Assert.True(deck.Ok, string.Join("; ", deck.Refusals.Select(r => r.Message)));
        var lines = deck.Text!.Split('\n');
        Assert.Contains(lines, l => l.StartsWith(".ac dec 4 1000 1000000000"));
        Assert.Contains(lines, l => l.StartsWith(".op"));
        Assert.Contains(lines, l => l.Contains(" DC 0 AC 2 30"));
    }

    [Fact]
    public void TheSpiceDeck_WritesASweepNoOneLineCanSayAsSeveral_AndRefusesANoStimulusBench()
    {
        var (nl, ac) = Build(Rlc.Replace("Points=25", "Points=20"));
        var deck = SpiceDeckWriter.Write(SpiceDeckRequest.ForAc(nl, ac));
        Assert.True(deck.Ok, string.Join("; ", deck.Refusals.Select(r => r.Message)));
        Assert.Equal(20, deck.SweepPieces.Sum(p => p.Length));
        Assert.Equal(deck.SweepPieces.Count, deck.Text!.Split('\n').Count(l => l.StartsWith(".ac ")));
        Assert.True(deck.SweepPieces.Count > 1);

        var (nl2, ac2) = Build(Rlc.Replace(" AcMag=2 AcPhase=30", ""));
        var none = SpiceDeckWriter.Write(SpiceDeckRequest.ForAc(nl2, ac2));
        Assert.Contains("AcMag", none.Refusals.Single().Message);
    }

    [Fact]
    public void TheVacaskDeck_WritesTheStimulusAndTheOperatingPoint()
    {
        var (nl, ac) = Build();
        var deck = VacaskDeckWriter.Write(new VacaskDeckRequest { Netlist = nl, Analyses = [ac] });
        Assert.True(deck.Ok, string.Join("; ", deck.Refusals.Select(r => r.Message)));
        Assert.Contains("mag=2.0 phase=30.0", deck.Text);
        Assert.Contains(" ac values=[1000.0,", deck.Text);
        Assert.Contains(" op", deck.Text);
        Assert.Single(deck.AcOperatingPoints);
    }

    [Fact]
    public void TheDirective_RoundTripsThroughTheNetlistAndTheSchematicRecord()
    {
        var (lib, tb) = new CnlReader().Read(Rlc.Replace("log", "log Solver=ngspice"));
        var ac = tb.Analyses.OfType<AcAnalysis>().Single();
        Assert.Equal("ngspice", ac.Solver);
        Assert.Equal(SweepKind.Log, ac.Freq.Kind);
        Assert.Equal(25, ac.Freq.NumPoints);
        string text = CnlWriter.Write(tb, lib);
        var again = new CnlReader().Read(text).Item2.Analyses.OfType<AcAnalysis>().Single();
        Assert.Equal(ac.Expand(), again.Expand());
        Assert.Equal("ngspice", again.Solver);
    }

    [Fact]
    public void ASolverTheTypeCannotUse_IsRefusedByName()
    {
        var ac = new AcAnalysis("A", new FrequencySpec("1", "10", 3)) { Solver = "palace" };
        Assert.Contains("Solver must be native, ngspice or vacask", Analysis.SolverRefusal(ac));
    }
}
