// The "Doherty Packaged" example (DOH-16): the README's headline, the packaged drive-up bench at 0.8 of full drive (its highest
// output there) at the bench's centre frequency, one HB point; cold, it lands where the swept run does. The whole bench (5 frequencies × 10 drives, about 20 s) was run when the README was written;
// its table is the README's.

using CircuitRF.Cli;
using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Design.Circuit;
using CircuitRF.Engine;
using Xunit;

namespace CircuitRF.Ui.Tests.Examples;

public sealed class DohertyPackagedExampleTests
{
    private static string Bench => Path.Combine(CircuitRF.Ui.Tests.Em3d.PalaceBackendTests.RepoRoot(), "examples", "Doherty Packaged",
                                                "Doherty_pkg_driveup", "schematic", "Doherty_pkg_driveup.csch");

    /// <summary>The README's headline: at most about 27 W at 1987.5 MHz, the drive-up bench's centre point (the design's peak is about
    /// 540 W), because the wires the package can hold are not the network's.</summary>
    [Fact]
    public void ThePackagedAmplifier_ReachesAbout27W_AtTheCentre()
    {
        var (lib, tb) = CircuitSource.FromSchematic(Bench);
        HbCircuitRun.ApplySet(tb, "RFfreq", "1987.5e6");   // the bench's centre point, 1805 to 2170 MHz in 5
        HbCircuitRun.ApplySet(tb, "vn", "0.8");            // the drive of the highest output there
        var nl = new Elaborator(lib).Elaborate(tb);
        var hb = tb.Analyses.OfType<HarmonicBalanceAnalysis>().Single(a => a.Name == "HB1");
        string dir = Path.GetDirectoryName(Bench)!;
        var solve = HbCircuitRun.Solve(lib, tb, nl, hb, HbCircuitRun.Settings(), dir);
        var meas = HbCircuitRun.Measure(tb, nl, "HB1", solve.Data, solve.Run, out var errors)!;
        Assert.Empty(errors);
        double pout = meas["Pout_W"].RealValues[0], eff = meas["Eff"].RealValues[0];
        Assert.InRange(pout, 24.5, 30);
        Assert.InRange(eff, 0.25, 0.33);
    }
}
