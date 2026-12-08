using CircuitRF.Core.Devices.Composed;
using CircuitRF.Design.Modeling;
using Xunit;

namespace CircuitRF.Ui.Tests.ModelComposer;

/// <summary>
/// The points an ANN Id's gm and gds are held at or above zero at: between the measured gate-voltage lines as well as on them, at
/// forward drain voltage only, and only where the device dissipates little.
/// </summary>
public sealed class FloorPointsTests
{
    [Fact]
    public void ThePointsFillTheGapsBetweenGateLines_AtForwardDrainVoltageAndLowPower()
    {
        // Gate lines every 0.1 V, drain from −2 to 2 V; Id = (vgs + 1)·vds, so the power vds·Id peaks at the top corner.
        var x = new List<double[]>();
        for (int i = 0; i <= 15; i++) for (int j = 0; j <= 8; j++) x.Add([-1 + 0.1 * i, -2 + 0.5 * j]);
        double[] id = [.. x.Select(p => (p[0] + 1) * p[1])];
        var domain = TrainingDomain.Rectangle(-1, 0.5, -2, 2);
        var iv = new CurrentFit.IvPoints
        {
            X = [.. x], Id = id, Ig = new double[x.Count], IgGs = new double[x.Count], IgGd = new double[x.Count],
            ForGate = null!, Domain = domain,
        };

        var floor = CurrentFit.FloorPoints(iv, id);

        Assert.NotNull(floor);
        Assert.All(floor.X, p => Assert.True(p[1] >= 0));                          // never in reverse
        Assert.DoesNotContain(floor.X, p => p[1] > 1.2 && p[0] > -0.2);           // never where the power is high
        Assert.Contains(floor.X, p => p[0] > 0.0 && p[0] < 0.1 && p[1] < 0.5);    // between two lines, near vds = 0
    }
}
