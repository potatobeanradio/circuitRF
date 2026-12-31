// The "Doherty Packaged" example (DOH-16): the README's headline, the packaged drive-up bench at full drive
// at the bench's centre frequency, one HB point; cold, it lands where the swept run does. The whole bench (5 frequencies × 32 drives, about 40 s) was run when the README was written;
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
    private static string Bench => Path.Combine(CircuitRF.Ui.Tests.Em3d.PalaceBackendTests.RepoRoot(), "examples", "Doherty Packaged", "Doherty",
                                                "Doherty_pkg_driveup", "schematic", "Doherty_pkg_driveup.csch");

    /// <summary>The README's headline: about 127 W at 1987.5 MHz, the drive-up bench's centre point (the design's peak is about
    /// 540 W), because the wires the package can hold are not the network's.</summary>
    [Fact]
    public void ThePackagedAmplifier_GivesAbout127W_AtTheCentre()
    {
        var (lib, tb) = CircuitSource.FromSchematic(Bench);
        HbCircuitRun.ApplySet(tb, "RFfreq", "1987.5e6");   // the bench's centre point, 1805 to 2170 MHz in 5
        HbCircuitRun.ApplySet(tb, "vn", "1");              // full drive
        var nl = new Elaborator(lib).Elaborate(tb);
        var hb = tb.Analyses.OfType<HarmonicBalanceAnalysis>().Single(a => a.Name == "HB1");
        string dir = Path.GetDirectoryName(Bench)!;
        var solve = HbCircuitRun.Solve(lib, tb, nl, hb, HbCircuitRun.Settings(), dir);
        var meas = HbCircuitRun.Measure(tb, nl, "HB1", solve.Data, solve.Run, out var errors)!;
        Assert.All(errors, e => Assert.Contains("AMPM_deg", e));   // runs along the drive sweep, which one point has not
        double pout = meas["Pout_W"].RealValues[0], eff = meas["Eff"].RealValues[0];
        Assert.InRange(pout, 120, 133);
        Assert.InRange(eff, 0.35, 0.41);
    }
}
