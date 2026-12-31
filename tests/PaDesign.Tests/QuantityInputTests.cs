using System.Text.Json.Nodes;
using CircuitRF.PaDesign.Plugin;

namespace CircuitRF.PaDesign.Tests;

/// <summary>A quantity sent as a string must be read or refused: read as absent, a hand-driven "0 dB" silently became the
/// parameter's default.</summary>
public class QuantityInputTests
{
    [Fact]
    public void QuantityString_IsReadOrRefused_NeverAbsent()
    {
        var p = new JsonObject { ["a"] = "0 dB", ["b"] = "2.4 GHz", ["c"] = "fast" };
        Assert.Equal(0, Inputs.Q(p, "a", 7));
        Assert.Equal(2.4e9, Inputs.Q(p, "b", 7), 3);
        Assert.Contains("c:", Assert.Throws<ArgumentException>(() => Inputs.Q(p, "c", 7)).Message);
    }

    /// <summary>A document from before the typed ratio and the two rails is the same design in the new words, and says so back.</summary>
    [Theory]
    [InlineData("classic", "two-way", "one", "1:1.51", 1.0, null)]
    [InlineData("typed", "two-way", "main and peaking", "1:1.2", 1.5, 1.2)]
    [InlineData("classic", "3-way tapped", "main and peaking", "21:39:54", 1.0, null)]
    public void AnOlderDocument_ReadsAsTheSameDesign(string alphaMode, string family, string supplies, string ratio, double nu, double? alpha)
    {
        var o = Inputs.Read(new JsonObject { ["alphaMode"] = alphaMode, ["alpha"] = 1.2, ["family"] = family, ["sizes3"] = "21, 39, 54", ["supplies"] = supplies, ["nu"] = 1.5 });
        Assert.Equal(ratio, (string?)o.Moved["ratio"]);
        Assert.Equal("ratio", (string?)o.Moved["alphaMode"]);
        Assert.Equal(nu, o.SupplyRatio, 2);
        Assert.Equal(alpha, o.Architecture.Alpha);
        Assert.Equal(family == "3-way tapped", o.ThreeWay);
    }

    /// <summary>A ratio larger than the classic one works, its efficiency peak deeper than the target back-off, and so does a smaller one on
    /// two rails: each gives the specified peak, both drains at their full swing there.</summary>
    [Theory]
    [InlineData("1:2", 48, 48, 9.54)]
    [InlineData("1:1", 28, 48, 9.54)]
    [InlineData("1:0.6", 28, 48, 8)]
    [InlineData("1:1", 48, 28, 8)]
    public void ATypedRatioOnTwoRails_ReachesTheSpecifiedPeak(string ratio, double mainVdd, double peakVdd, double dipDb)
    {
        var o = Inputs.Read(new JsonObject { ["ratio"] = ratio, ["mainVdd"] = mainVdd, ["peakVdd"] = peakVdd,
            ["bands"] = new JsonArray(new JsonObject { ["band"] = "typed", ["low"] = 2e9, ["high"] = 2.02e9 }) });
        var (p, why) = Architecture.Build(o.Architecture with { Knee = true }, o.Context, 2e9);
        Assert.Null(why);
        Assert.Equal([mainVdd, peakVdd], p!.Devices.Select(d => Math.Round(d.Vdd, 6)));
        Assert.Equal(dipDb, Architecture.DipDb(o.Architecture), 2);
        var g = Evaluator.Solve(p, [2e9], [1.0]);
        Assert.InRange(g.Pout[0] / o.PeakPower, 0.999, 1.001);
        Assert.InRange(g.SwingRatio(0, 0, 0), 0.999, 1.001);
        Assert.InRange(g.SwingRatio(0, 0, 1), 0.999, 1.001);
    }
}
