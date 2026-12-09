using System.Numerics;
using CircuitRF.Core.Tests.Composed;
using CircuitRF.Design.Modeling;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.ModelComposer;

/// <summary>
/// The multi-bias fit's physical term: no device has a negative Cgs, Cgd or Cds, so one in the de-embedded data means the
/// network is wrong. With the inner drain capacitance locked 150 fF above its truth, every active point's Cds is negative
/// and the fit says so, naming the capacitance; at the truth it says nothing. The term itself is zero while every
/// capacitance is positive, which is why the multi-bias gates that fit a true network are unchanged by it.
/// </summary>
public sealed class PhysicalNetworkFitTests(ITestOutputHelper output)
{
    private static readonly double[] Freqs = [1e9, .. Enumerable.Range(1, 20).Select(i => i * 2e9)];

    private NetworkFitResult Fit(double cpdiAboveTruth, string variable = "Cpdi")
    {
        var data = SyntheticFetData.Biased(ComposedTestModels.GanNetwork, "gan", Freqs, 1e-4,
            [SyntheticFetData.PinchOffPoint, SyntheticFetData.ForwardPoint(ForwardVariant.Extreme), .. SyntheticFetData.ActivePoints]);
        var settings = new NetworkFitSettings { Starts = 1, Budget = 100, Seed = 3 };
        double truth = SyntheticFetData.Stock("gan-two-shell").Variables.Single(v => v.Name == variable).Value;
        var (cmc, doc) = SyntheticFetData.Document("gan-two-shell", settings, new Dictionary<string, double> { ["rg"] = 5.2 });
        var n = CmcExtrinsic.Network(doc);
        var vars = new Dictionary<string, NetworkVariableSettings>(n.Variables, StringComparer.Ordinal)
        {
            [variable] = n.Variables[variable] with { Value = truth + cpdiAboveTruth, Lock = true, Max = 1e-9 },
        };
        doc = CmcExtrinsic.With(doc, n with { Variables = vars });
        var r = NetworkFit.Run(cmc, doc, new Dictionary<string, NormalisedData> { ["bias"] = data });
        output.WriteLine($"{variable} {cpdiAboveTruth:G3} above its truth: {string.Join(" | ", r.Notes)}");
        return r;
    }

    /// <summary>The one rule for where no capacitance is measured, which the network fit, <c>model deembed</c> and the
    /// ANN Qd all apply: in saturation (gm 50 mS, gds 2 mS) the channel is no resistor; at Vds = 0 with the channel on (a
    /// 3 Ω channel, gm near 0) it is, and Qd's target Cds there is never negative.</summary>
    [Fact]
    public void TheChannelIsAResistor_AtVdsZeroWithTheChannelOn_AndQdsTargetCdsThereIsNeverNegative()
    {
        double w = 2 * Math.PI * 1e9;
        Assert.False(NetworkFit.ConductsAsResistor(new Complex(0.05, -w * 20e-15), new Complex(0.002, w * 50e-15)));
        Assert.True(NetworkFit.ConductsAsResistor(new Complex(-0.001, -w * 75e-15), new Complex(1 / 3.0, w * 75e-15)));
        // C12 −0.2, C22 −0.5: Cds −0.7 at both; only at the resistive point is Qd's target raised to Cds = 0.
        var data = ChargeData.Of([(-1, 3), (0.5, 0)], [1, 1], [-0.2, -0.2], [0, 0], [-0.5, -0.5]).WithResistive([false, true]);
        Assert.Equal([-0.5, 0.2], data.Row(gate: false).C2);
    }

    [Fact]
    public void ANetworkThatLeavesCdsNegative_IsReported_AndATrueOneIsNot()
    {
        Assert.Contains(Fit(150e-15).Notes, x => x.Contains("the de-embedded Cds is negative", StringComparison.Ordinal));
        Assert.DoesNotContain(Fit(0).Notes, x => x.Contains("negative", StringComparison.Ordinal));
    }

    /// <summary>The same for the transconductance delay: with the drain inductance locked well above its truth the de-embedded
    /// −Cm/Gm turns negative in saturation, and the fit says so; the truth's own delay (0.25 ps) is no report.</summary>
    [Fact]
    public void ANetworkThatLeavesTheDelayNegative_IsReported()
    {
        Assert.Contains(Fit(400e-12, "Ld").Notes, x => x.Contains("transconductance delay", StringComparison.Ordinal));
        Assert.DoesNotContain(Fit(0, "Ld").Notes, x => x.Contains("transconductance delay", StringComparison.Ordinal));
    }
}
