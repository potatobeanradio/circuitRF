// The "Doherty MMIC" example (DOH-16): the README's headline, the drive-up bench at full drive at the bench's centre
// frequency, one HB point; cold, it lands where the swept run does. The whole bench (5 frequencies × 10 drives, about 2 s)
// was run when the README was written; its table is the README's.

using CircuitRF.Cli;
using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Design.Circuit;
using CircuitRF.Engine;
using Xunit;

namespace CircuitRF.Ui.Tests.Examples;

public sealed class DohertyMmicExampleTests
{
    private static string Bench => Path.Combine(CircuitRF.Ui.Tests.Em3d.PalaceBackendTests.RepoRoot(), "examples", "Doherty MMIC",
                                                "Doherty_driveup", "schematic", "Doherty_driveup.csch");

    /// <summary>The README's headline: 38.8 W and 65 % at 3550 MHz at full drive, with no wires or leads between the devices
    /// and the combining node.</summary>
    [Fact]
    public void TheMmicAmplifier_Reaches39W_AtTheCentre()
    {
        var (lib, tb) = CircuitSource.FromSchematic(Bench);
        HbCircuitRun.ApplySet(tb, "RFfreq", "3550e6");   // the bench's centre point, 3300 to 3800 MHz in 5
        var nl = new Elaborator(lib).Elaborate(tb);
        var hb = tb.Analyses.OfType<HarmonicBalanceAnalysis>().Single(a => a.Name == "HB1");
        string dir = Path.GetDirectoryName(Bench)!;
        var solve = HbCircuitRun.Solve(lib, tb, nl, hb, HbCircuitRun.Settings(), dir);
        var meas = HbCircuitRun.Measure(tb, nl, "HB1", solve.Data, solve.Run, out var errors)!;
        Assert.Empty(errors);
        double pout = meas["Pout_W"].RealValues[0], eff = meas["Eff"].RealValues[0];
        Assert.InRange(pout, 36, 42);
        Assert.InRange(eff, 0.60, 0.70);
    }
}
