// The two Dohertys on a die: each one's bench on circuit models at full drive at one frequency (the others read EM results, which an example does not ship). And each die and its mount
// are joined as their schematics have them.

using CircuitRF.Cli;
using CircuitRF.Core.Design;
using CircuitRF.Diagnostics;
using CircuitRF.Core.Elaboration;
using CircuitRF.Design.Circuit;
using CircuitRF.Design.Layout.Lvs;
using CircuitRF.Engine;
using Xunit;

namespace CircuitRF.Ui.Tests.Examples;

public sealed class DohertyMmicExampleTests
{
    private static string Cell(string folder, string cell) => Path.Combine(CircuitRF.Ui.Tests.Em3d.PalaceBackendTests.RepoRoot(), "examples", folder, "Doherty", cell);

    [Theory]
    [InlineData("Doherty MMIC 3.5 GHz", "qfn", "3.55e9", 30.9, 31.5)]
    [InlineData("Doherty MMIC 28 GHz", "brd flip", "27.925e9", 7.1, 7.3)]
    public void ADie_GivesWhatItsReadmeSays_AndIsJoinedAsItsSchematic(string folder, string tails, string at, double low, double high)
    {
        string name = "Doherty_die_driveup", dir = Path.Combine(Cell(folder, name), "schematic");
        var (lib, tb) = CircuitSource.FromSchematic(Path.Combine(dir, name + ".csch"));
        HbCircuitRun.ApplySet(tb, "RFfreq", at);
        var nl = new Elaborator(lib).Elaborate(tb);
        var hb = tb.Analyses.OfType<HarmonicBalanceAnalysis>().Single(a => a.Name == "HB1");
        var solve = HbCircuitRun.Solve(lib, tb, nl, hb, HbCircuitRun.Settings(), dir);
        var meas = HbCircuitRun.Measure(tb, nl, "HB1", solve.Data, solve.Run, out var errors)!;
        Assert.DoesNotContain(errors, e => e.Contains("Pout_W"));   // the phase against drive needs the sweep this leaves out
        Assert.InRange(meas["Pout_W"].RealValues[0], low, high);

        foreach (string cell in tails.Split(' ').SelectMany(t => new[] { $"Doherty_die_{t}", $"Doherty_die_{t}_blank", $"Doherty_die_{t}_eval" }).Prepend("Doherty_die"))
        {
            using var generated = GeneratedCellsRun.Prepare(Path.Combine(Cell(folder, cell), "layout", cell + ".clay"));   // a fresh copy has none of the pads' and lines' cells
            Assert.DoesNotContain(LvsRun.Run(Cell(folder, cell)).Findings, f => f.Severity == DiagnosticSeverity.Error);
        }
    }
}
