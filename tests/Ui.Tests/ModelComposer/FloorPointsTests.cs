using CircuitRF.Core.Devices.Composed;
using CircuitRF.Design.Modeling;
using Xunit;

namespace CircuitRF.Ui.Tests.ModelComposer;

/// <summary>
/// The points an ANN Id's gm and gds are held at or above zero at: between the measured gate-voltage lines as well as on them,
/// only where the device dissipates little, and at reverse drain voltage for gds alone.
/// </summary>
public sealed class FloorPointsTests
{
    [Fact]
    public void ThePointsFillTheGapsBetweenGateLines_AtLowPower_HoldingGdsAloneInReverse()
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
        // In reverse, gds alone: gm's bound never binds there.
        Assert.Contains(floor.X, p => p[1] < 0);
        for (int k = 0; k < floor.X.Count; k++)
        {
            Assert.Equal(0.0, floor.Lower[k][1]);
            Assert.Equal(floor.X[k][1] < 0 ? CurrentFit.Unbounded : 0.0, floor.Lower[k][0]);
        }
        Assert.DoesNotContain(floor.X, p => p[1] > 1.2 && p[0] > -0.2);           // never where the power is high
        Assert.Contains(floor.X, p => p[0] > 0.0 && p[0] < 0.1 && p[1] < 0.5);    // between two lines, near vds = 0
    }

    /// <summary>With no floor, a trained current whose gds is negative just under vds = 0 is reported, naming where; gm below
    /// zero in reverse is not (it is negative there by nature); a monotone one is not reported at all.</summary>
    [Fact]
    public void WithoutTheFloor_ANegativeGdsInsideTheData_IsReported()
    {
        var points = new CircuitRF.Engine.Modeling.Ann.AnnBoundData(
            [[0.4, -0.1], [0.4, 0.5], [-0.5, -0.1], [-0.5, 1.0]], [0, 1], [[1.0, 0.0], [0.0, 1.0]],
            [[CurrentFit.Unbounded, 0.0], [0.0, 0.0], [CurrentFit.Unbounded, 0.0], [0.0, 0.0]]);
        // gds −0.6 S at (0.4, −0.1); gm −0.05 S in reverse at (−0.5, −0.1), which is no report.
        (double, double, double) Notched(double[] p) =>
            (0, p[1] < 0 && p[0] < 0 ? -0.05 : 0.1, p[1] < 0 && p[0] > 0 ? -0.6 : 0.02);
        string? line = CurrentFit.UnheldLine("Id", points, Notched);
        Assert.NotNull(line);
        Assert.Contains("gds below 0 at 1 of them, down to -0.6 S at vgs 0.4 V, vds -0.1 V", line);
        Assert.DoesNotContain("gm below", line);
        Assert.Null(CurrentFit.UnheldLine("Id", points, p => (0, 0.1, 0.02)));
    }
}
