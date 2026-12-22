using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Core.Netlist.Vacask;
using CircuitRF.Design.Circuit;
using CircuitRF.Design.Plugins;
using CircuitRF.Engine;
using CircuitRF.Engine.Transient;
using CircuitRF.Engine.Vacask;
using CircuitRF.Ui.Schematic;
using CircuitRF.Ui.Tests.Plugins;
using CircuitRF.Ui.ViewModels;
using RfCore;
using Xunit;

namespace CircuitRF.Ui.Tests.Vacask;

/// <summary>brief VCK-7 — an S-parameter block on an external solver: snp2le's model of its file, circuitRF's fit, or a refusal.</summary>
[Collection("VACASK live")]   // one at a time: the cancellation gate counts vacask processes
public sealed class TouchstoneConversionTests : IDisposable
{
    private readonly string _ws = PluginTestKit.NewScratch();
    public void Dispose() { try { Directory.Delete(_ws, recursive: true); } catch (IOException) { } }

    private const string Filter = "Port:P1 a 0 Num=1 Z=50 Ohm\nPort:P2 b 0 Num=2 Z=50 Ohm\nL:L1 a m L=4 nH\nR:Q1 m n R=0.6\nC:C1 n b C=1.6 pF\nC:C2 b 0 C=5 pF\nL:L2 b q L=1.3 nH\nR:Q2 q 0 R=0.2\n";
    private const string Block = "Port:P1 a 0 Num=1 Z=50 Ohm\nPort:P2 b 0 Num=2 Z=50 Ohm\nSnP:X1 a b File=\"flt.s2p\" NumPorts=2\n";
    private const string Sweep = "analysis SP1 type=sparam start=0.5 stop=4 npts=36 Unit=GHz ";

    private (Library Lib, TestBench Tb, ElaboratedNetlist Nl) Read(string cnl)
    {
        var (lib, tb) = new CnlReader().Read(cnl, "bench", _ws);
        return (lib, tb, new Elaborator(lib) { BaseDirectory = _ws }.Elaborate(tb));
    }

    private void WriteFilter()
    {
        File.WriteAllText(Path.Combine(_ws, ".cws"), "{}");
        var (_, tb, nl) = Read(Filter + Sweep + "\n");
        var sp = tb.Analyses.OfType<SParameterAnalysis>().Single();
        double[] f = sp.Expand(nl.ResolvedGlobals);
        var s = SParameterEngine.Run(nl, f)["S"].ComplexValues;
        string N(Complex c) => FormattableString.Invariant($" {c.Real:R} {c.Imaginary:R}");
        File.WriteAllLines(Path.Combine(_ws, "flt.s2p"),
            ["# Hz S RI R 50", .. f.Select((x, k) => FormattableString.Invariant($"{x:R}") + N(s[4 * k]) + N(s[4 * k + 2]) + N(s[4 * k + 1]) + N(s[4 * k + 3]))]);
    }

    private static VacaskDeck Deck(ElaboratedNetlist nl, TestBench tb, ISnpModelSource? source) => VacaskDeckWriter.Write(new VacaskDeckRequest
    {
        Netlist = nl, Analyses = [.. tb.Analyses], Fits = new TransientSpiceFits(), SnpModels = source,
    });

    // Gates 1, 2 and 5: the answer, one conversion for two runs, and the deck on its own.
    [Snp2leFact(Vacask = true)]
    public void ABlock_RunsAsSnp2lesModel_ConvertedOnce_AndItsDeckRunsAlone()
    {
        WriteFilter();
        var entry = PluginCatalog.Read(Snp2leRepoFactAttribute.Folder, PluginSource.Linked);
        var options = PluginTestKit.Allowed(entry, Path.Combine(_ws, "scratch")) with { PythonCommand = Snp2leFactAttribute.Python };
        var source = new Snp2leModels(() => (entry, options));
        using var scope = SnpModelSource.Override(source);

        var (_, tb, nl) = Read(Block + Sweep + "Solver=vacask Noise=yes\n");
        var sp = tb.Analyses.OfType<SParameterAnalysis>().Single();
        var settings = new AnalysisSettings { OutputDirectory = _ws };
        var first = VacaskRunner.RunSParam(sp, nl, settings);
        var second = VacaskRunner.RunSParam(sp, nl, settings);

        var native = SParameterEngine.Run(nl, sp.Expand(nl.ResolvedGlobals))["S"].ComplexValues;
        var ran = first["S"].ComplexValues;
        double rms = Math.Sqrt(native.Zip(ran, (a, b) => (a - b).Magnitude * (a - b).Magnitude).Average());
        Assert.InRange(rms, 0, 2e-3);
        Assert.Contains(nl.Notes, n => n.StartsWith("VACASK ran snp2le's model of X1 (order 6, RMS error ", StringComparison.Ordinal) && n.EndsWith("noise: thermal)", StringComparison.Ordinal));

        string Record(RfCore.Data.DataSet ds) => ds[VacaskRunner.ProvenanceCube].Axes[0].Labels!.Single(l => l.StartsWith("Vacask.Touchstone", StringComparison.Ordinal));
        Assert.Contains("X1: converted", Record(first));
        Assert.Contains("X1: from the cache", Record(second));
        Assert.Single(Directory.GetDirectories(Path.Combine(_ws, "results", Snp2leModels.CacheFolder)));

        string deckPath = Path.Combine(_ws, "alone", "bench.sim");
        var deck = Deck(nl, tb, source);
        VacaskDeckFiles.Write(deckPath, deck.Text!, deck, "bench", "test");
        using var p = Process.Start(new ProcessStartInfo(VacaskLocator.Find()!.Path, ["bench.sim"])
        { WorkingDirectory = Path.GetDirectoryName(deckPath)!, RedirectStandardOutput = true, RedirectStandardError = true })!;
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.True(File.Exists(Path.Combine(_ws, "alone", deck.Written[0].RawFile)));
    }

    // Gate 3, and R-vck7-6: never a silent fit.
    [Fact]
    public void WithoutThePlugin_AndUnderRefuse_TheRunIsRefusedByName_AndAFitSaysItIsNoiseless()
    {
        WriteFilter();
        VacaskDeck Under(string keys) { var (_, tb, nl) = Read(Block + Sweep + "Solver=vacask " + keys + "\n"); return Deck(nl, tb, new Snp2leModels(() => (null, null!))); }

        Assert.Equal("X1 (SnP): Install the snp2le plugin, or set Touchstone to fit or refuse.", Assert.Single(Under("").Refusals).Message);
        Assert.StartsWith("X1 (SnP): an S-parameter block, and Touchstone (SnpAs) is set to refuse", Assert.Single(Under("SnpAs=refuse").Refusals).Message);

        var fit = Under("SnpAs=fit Noise=yes");
        Assert.Empty(fit.Refusals);
        Assert.Contains("circuitRF's noiseless fit of X1", Assert.Single(fit.Fits).Sentence);
        Assert.StartsWith("X1 is written as circuitRF's noiseless fit", Assert.Single(fit.Warnings));

        var native = Read(Block + Sweep + "SnpAs=fit\n").Tb.Analyses[0];
        Assert.Contains("external solver only", Analysis.SolverRefusal(native));
    }

    // Gate 4: the setting decides a new card's key and nothing else.
    [Fact]
    public void AutoConvertTouchstone_Unticked_ANewCardWritesRefuse_AndASavedBenchIsUntouched()
    {
        AnalysisEditorViewModel Card(Analysis? existing, bool ticked)
        {
            var model = new SchematicEditModel();
            if (existing is not null) model.Analyses.Add(existing);
            var vm = existing is null ? new AnalysisEditorViewModel(model, AnalysisEditorViewModel.AnalysisKind.AC) : new AnalysisEditorViewModel(model, existing);
            foreach (var row in new[] { vm.AcBody.SolverRow, vm.SpBody.SolverRow }) row.AutoConvertTouchstone = () => ticked;
            return vm;
        }
        string SnpAs(AnalysisEditorViewModel vm) => vm.BuildAnalyses()!.Single().SnpAs;

        var unticked = Card(null, ticked: false);
        Assert.Equal("", SnpAs(unticked));                                         // native: no key, which it would refuse
        unticked.AcBody.SolverRow.Selected = Analysis.SolverVacask;
        Assert.Equal(Analysis.SnpAsRefuse, SnpAs(unticked));
        var ticked = Card(null, ticked: true);
        ticked.AcBody.SolverRow.Selected = Analysis.SolverVacask;
        Assert.Equal("", SnpAs(ticked));

        var saved = new SParameterAnalysis("SP1", new FrequencySpec("1", "2", 3, SweepKind.Linear, "GHz", "GHz")) { Solver = Analysis.SolverVacask };
        Assert.Equal("", SnpAs(Card(saved, ticked: false)));
        saved.SnpAs = Analysis.SnpAsFit;
        Assert.Equal(Analysis.SnpAsFit, SnpAs(Card(saved, ticked: false)));
    }
}
