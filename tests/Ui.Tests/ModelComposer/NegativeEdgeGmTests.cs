using CircuitRF.Core.Devices.Composed;
using CircuitRF.Design.Modeling;
using Xunit;

namespace CircuitRF.Ui.Tests.ModelComposer;

/// <summary>
/// Review 7: the current fit says when its Id's gm is negative at the top of the data's drain-voltage lines, and what the
/// model does beyond them — flat under Tangent, falling otherwise.
/// </summary>
public sealed class NegativeEdgeGmTests
{
    private static readonly double[][] Grid =
        [.. Enumerable.Range(0, 9).SelectMany(i => Enumerable.Range(0, 5).Select(j => new[] { -1 + 0.25 * i, (double)j }))];

    // gm = 1 − vds·vgs/2.5: at the top of each line (vgs = 1) negative on vds = 3 and 4 only.
    private static (double F, double Dg, double Dd) Rolling(double[] p) => (0, 1 - p[1] * p[0] / 2.5, 0);

    [Fact]
    public void ANegativeGmAtTheTopOfALine_IsSaid_WithWhatTheModelDoesBeyondIt()
    {
        var tangent = new List<string>();
        CurrentFit.NegativeEdgeGm(Grid, Rolling, ExtrapolationMode.Tangent, tangent);
        string line = Assert.Single(tangent);
        Assert.Contains("negative at the top of 2 of the data's 5 drain-voltage lines", line);
        Assert.Contains("continues it flat (Tangent)", line);

        var local = new List<string>();
        CurrentFit.NegativeEdgeGm(Grid, Rolling, ExtrapolationMode.Local, local);
        Assert.Contains("Extrapolation Tangent continues it flat", Assert.Single(local));

        var none = new List<string>();
        CurrentFit.NegativeEdgeGm(Grid, p => (0, 0.1, 0), ExtrapolationMode.Local, none);
        Assert.Empty(none);
    }
}
