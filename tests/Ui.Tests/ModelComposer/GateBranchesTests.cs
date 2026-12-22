using CircuitRF.Design.Modeling;
using Xunit;

namespace CircuitRF.Ui.Tests.ModelComposer;

/// <summary>GateSplit Junction: the share of a forward gate current the gate–drain junction carries, fitted per ambient
/// temperature from the channel being ohmic near vds = 0.</summary>
public sealed class GateBranchesTests
{
    private static double Share(double vds, double ratio, double v0) => ratio / (ratio + Math.Exp(vds / v0));

    [Fact]
    public void Junction_RecoversTheShareAtEachTemperature_AndLeavesTheChannelOnItsOhmicLine()
    {
        (double T, double Ratio, double V0)[] truth = [(25, 0.7, 0.045), (150, 1.4, 0.09)];
        var points = new List<GateBranches.Point>();
        foreach (var (t, ratio, v0) in truth)
            foreach (double vg in new[] { 0.0, 1.0, 1.5, 2.0 })
                foreach (double vds in new[] { -0.3, 0.03, 0.06, 0.1, 0.2, 0.4, 0.8, 5.0 })
                {
                    double at = vg - 0.1 * vds;   // no two points share a gate voltage, as behind a source resistance
                    double ig = at < 0.9 ? 0 : 0.2 * (at - 0.8), channel = (0.05 + 0.1 * at) * 2 * Math.Tanh(vds / 2);
                    points.Add(new($"{t}", at, vds, ig, channel - ig * Share(vds, ratio, v0), t));
                }

        var report = new List<string>();
        var branches = GateBranches.Of(GateSplit.Junction, points, report: report);

        Assert.Equal(2, report.Count);
        foreach (var (t, ratio, v0) in truth)
            foreach (double vds in new[] { -0.3, 0.03, 0.1, 0.4 })
                Assert.Equal(Share(vds, ratio, v0), branches.Drain(1.0, vds, t), 0.02);
        Assert.Equal(-1.0, branches.Drain(-1.0, 5.0, 25));   // a reverse current is the gate–drain junction's
    }

    [Fact]
    public void WithNoForwardGateCurrent_TheJunctionsAreEqual_AndTheOtherRulesAreUnchanged()
    {
        var none = GateBranches.Of(GateSplit.Junction, [new("dc", 0, 0.1, 0, 0.01, 25), new("dc", 0, 5, -1e-6, 0.1, 25)]);
        Assert.Equal(0.5, none.Drain(1.0, 0.0, 25), 1e-9);
        var sign = GateBranches.Of(GateSplit.Sign, []);
        Assert.Equal((0.0, 1.0, -1.0), (sign.Drain(1, 0.05, 25), sign.Drain(1, -0.05, 25), sign.Drain(-1, 0.05, 25)));
    }
}
