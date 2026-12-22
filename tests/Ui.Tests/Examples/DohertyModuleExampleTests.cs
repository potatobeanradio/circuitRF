// The "Doherty Module" example (DOH-16): the README's headline, the lineup bench (driver and Doherty) at its top drive at the
// bench's centre frequency, one HB point; cold, it lands where the swept run does. The whole bench (5 frequencies × 20 drives,
// about 80 s) was run when the README was written; its table is the README's.

using CircuitRF.Cli;
using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Design.Circuit;
using CircuitRF.Engine;
using Xunit;

namespace CircuitRF.Ui.Tests.Examples;

public sealed class DohertyModuleExampleTests
{
    private static string Bench => Path.Combine(CircuitRF.Ui.Tests.Em3d.PalaceBackendTests.RepoRoot(), "examples", "Doherty Module",
                                                "Doherty_lineup", "schematic", "Doherty_lineup.csch");

    /// <summary>The README's headline: driver and Doherty reach 63.3 W and 51 % from their one supply at 2593 MHz.</summary>
    [Fact]
    public void TheLineup_Reaches63W_AtTheCentre()
    {
        var (lib, tb) = CircuitSource.FromSchematic(Bench);
        HbCircuitRun.ApplySet(tb, "RFfreq", "2593e6");   // the bench's centre point, 2496 to 2690 MHz in 5
        HbCircuitRun.ApplySet(tb, "vn", "0.3");          // the bench's top drive
        var nl = new Elaborator(lib).Elaborate(tb);
        var hb = tb.Analyses.OfType<HarmonicBalanceAnalysis>().Single(a => a.Name == "HB1");
        string dir = Path.GetDirectoryName(Bench)!;
        var solve = HbCircuitRun.Solve(lib, tb, nl, hb, HbCircuitRun.Settings(), dir);
        var meas = HbCircuitRun.Measure(tb, nl, "HB1", solve.Data, solve.Run, out var errors)!;
        Assert.Empty(errors);
        double pout = meas["Pout_W"].RealValues[0], eff = meas["Eff"].RealValues[0];
        Assert.InRange(pout, 58, 69);
        Assert.InRange(eff, 0.46, 0.56);
    }
}
